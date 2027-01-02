using PadBridge.Core;
using PadBridge.Core.Battery;
using PadBridge.Core.Input;
using PadBridge.Core.Mapping;
using PadBridge.HidHide;
using PadBridge.Input;
using PadBridge.Mapping;
using PadBridge.Output;

namespace PadBridge.App;

/// <summary>
/// Liga os módulos: Input (SDL3) → Mapping → Output (ViGEm / SendInput), mais HidHide e bateria.
/// Vive o tempo todo (a janela pode ser destruída e recriada).
/// </summary>
public sealed class AppHost : IDisposable
{
    private readonly object _snapLock = new();
    private InputSnapshot? _uiSnapshot;
    private long _lastUiCopyMs;
    private Timer? _batteryTimer;
    private bool _deviceConnected;
    private bool _disposed;

    public AppSettings Settings { get; } = AppSettings.Load();
    public ProfileStore Store { get; } = new(AppPaths.Profiles, AppPaths.Devices);
    public Sdl3InputBackend Input { get; }
    public MappingEngine Engine { get; }
    public ViGEmPadOutput Pad { get; } = new();
    public SendInputOutput Keyboard { get; } = new();
    public HidHideService HidHide { get; } = new();
    public BatteryTracker Battery { get; } = new();
    public DsuServer Dsu { get; } = new();
    public Updates Updates { get; } = new();

    public List<Profile> Profiles { get; private set; } = new();
    public Profile ActiveProfile { get; private set; } = DefaultProfiles.X360Padrao();
    /// <summary>Perfil escolhido pelo usuário: a troca automática volta para ele ao sair de um programa associado.</summary>
    public Profile ManualProfile { get; private set; } = DefaultProfiles.X360Padrao();
    /// <summary>Programa que ativou o perfil atual automaticamente (null = escolhido à mão).</summary>
    public string? AutoApp { get; private set; }
    private string? _foregroundExe;
    public ControllerInfo? ActiveDevice { get; private set; }
    public bool DeviceConnected => _deviceConnected;
    public DeviceMap DeviceMap { get; private set; } = new();
    public bool ProfileDirty { get; private set; }

    /// <summary>Algo mudou (controle, perfil, modo, HidHide, bateria). Pode vir de qualquer thread.</summary>
    public event Action? StateChanged;

    public AppHost()
    {
        Input = new Sdl3InputBackend(Settings.SdlHints);
        Engine = new MappingEngine(Keyboard);
    }

    public void Start()
    {
        HidHide.RecoverIfNeeded();
        if (HidHide.Status != CloakStatus.NotInstalled && HidHide.Status != CloakStatus.NeedsAdmin)
            HidHide.RegisterApp(StartupTask.ExePath);

        Store.EnsureDefaults();
        Profiles = Store.LoadAll();
        if (Profiles.Count == 0) Profiles.Add(DefaultProfiles.X360Padrao());
        ActiveProfile = Profiles.FirstOrDefault(p => p.Name == Settings.ActiveProfile) ?? Profiles[0];
        ManualProfile = ActiveProfile;

        Pad.Rumble += OnRumble;
        Engine.NextProfileRequested += () => System.Windows.Application.Current?.Dispatcher.BeginInvoke(NextProfile);
        HidHide.StatusChanged += RaiseChanged;
        Battery.Changed += _ => { UpdateDsuDevice(); RaiseChanged(); };

        Input.SetIgnoredDevices(Pad.VirtualDeviceIds);
        Input.DeviceAdded += OnDeviceAdded;
        Input.DeviceRemoved += OnDeviceRemoved;
        Input.Snapshot += OnSnapshot;
        Input.Battery += Battery.OnReading;
        Input.Start();

        var interval = TimeSpan.FromSeconds(Math.Clamp(Settings.BatteryIntervalSeconds, 15, 30));
        _batteryTimer = new Timer(_ => { if (_deviceConnected) Input.RequestBattery(); }, null, interval, interval);

        PushToEngine();
        Log.Info($"PadBridge iniciado. Admin={StartupTask.IsElevated} ViGEm={Pad.IsAvailable} HidHide={HidHide.Status}");
    }

    // ---------- Controle físico ----------

    private void OnDeviceAdded(ControllerInfo info)
    {
        // Reconexão do mesmo modelo, ou primeiro controle visto.
        bool sameAsActive = ActiveDevice?.DeviceKey == info.DeviceKey;
        bool preferred = Settings.LastDeviceKey is null || Settings.LastDeviceKey == info.DeviceKey;
        if (_deviceConnected && !sameAsActive) { RaiseChanged(); return; }
        if (sameAsActive || preferred || ActiveDevice is null) SelectDevice(info);
        else RaiseChanged();
    }

    private void OnDeviceRemoved(uint id)
    {
        // Chamado na thread de input: seguro mexer no Engine aqui.
        if (ActiveDevice?.Id == id)
        {
            _deviceConnected = false;
            Engine.ReleaseAll();
            Pad.Disconnect();       // o jogo percebe a desconexão
            Battery.OnDisconnected();
            UpdateDsuDevice();
            // O HidHide continua ativo: ao reconectar, o controle já volta oculto.
        }
        RaiseChanged();
    }

    public void SelectDevice(ControllerInfo info)
    {
        bool changedModel = ActiveDevice?.DeviceKey != info.DeviceKey;
        ActiveDevice = info;
        _deviceConnected = true;
        Settings.LastDeviceKey = info.DeviceKey;
        DeviceMap = Store.LoadDeviceMap(info.DeviceKey, info.Name);
        if (changedModel)
        {
            Battery.Reset();
            HidHide.Release();
        }
        Battery.OnConnected();
        UpdateDsuDevice();
        PushToEngine();
        Input.Select(info.Id);
        ApplyOutputMode();
        SaveSettings();
    }

    public void UpdateDeviceMap(DeviceMap map)
    {
        DeviceMap = map;
        Store.SaveDeviceMap(map);
        PushToEngine();
        RaiseChanged();
    }

    private void OnSnapshot(InputSnapshot s)
    {
        var pad = Engine.Process(s, s.TimestampMs);
        if (Pad.ConnectedMode is not null) Pad.Submit(pad);
        if (Dsu.IsRunning) Dsu.Update(pad, s.Gyro, s.Accel, s.TimestampMs * 1000);

        // Cópia para a interface no máximo ~30 vezes por segundo.
        if (s.TimestampMs - _lastUiCopyMs >= 33)
        {
            _lastUiCopyMs = s.TimestampMs;
            var copy = s.Clone();
            lock (_snapLock) _uiSnapshot = copy;
        }
    }

    public InputSnapshot? LatestSnapshot
    {
        get { lock (_snapLock) return _deviceConnected ? _uiSnapshot : null; }
    }

    private void OnRumble(byte large, byte small)
    {
        if (!Settings.Vibration) return;
        Input.Rumble(large, small, large == 0 && small == 0 ? 0u : 5000u);
    }

    // ---------- Saída e HidHide ----------

    public void ApplyOutputMode()
    {
        var mode = ActiveProfile.OutputMode;
        bool virtualMode = mode != OutputMode.KeyboardMedia;

        if (!virtualMode || !_deviceConnected) Pad.Disconnect();
        else Pad.Connect(mode);

        ApplyGyroSigns();
        if (mode == OutputMode.SwitchDsu)
        {
            Dsu.Start(Settings.DsuPort);
            UpdateDsuDevice();
        }
        else Dsu.Stop();

        var device = ActiveDevice;
        Task.Run(() =>
        {
            try
            {
                if (virtualMode && Settings.HidHideEnabled && device is not null && _deviceConnected && Pad.IsAvailable)
                    HidHide.Engage(device.Vendor, device.Product, StartupTask.ExePath);
                else if (!virtualMode || !Settings.HidHideEnabled)
                    HidHide.Release();
            }
            catch (Exception ex)
            {
                Log.Error("Erro no HidHide", ex);
            }
            RaiseChanged();
        });
        RaiseChanged();
    }

    public void SetHidHideEnabled(bool enabled)
    {
        Settings.HidHideEnabled = enabled;
        SaveSettings();
        ApplyOutputMode();
    }

    /// <summary>Antes de instalar ViGEmBus/HidHide: solta o controle virtual e mostra o físico, para o instalador trocar o driver.</summary>
    public void PrepareForDriverInstall()
    {
        Engine.ReleaseAll();
        Pad.Disconnect();
        Dsu.Stop();
        HidHide.Release();
        RaiseChanged();
    }

    /// <summary>Botão/atalho de emergência: mostra o controle físico de volta, aconteça o que acontecer.</summary>
    public bool Emergency()
    {
        Settings.HidHideEnabled = false;
        SaveSettings();
        bool ok = HidHide.Emergency();
        RaiseChanged();
        return ok;
    }

    // ---------- Perfis ----------

    /// <summary>Troca feita pelo usuário (janela, bandeja ou botão do controle).</summary>
    public void SetActiveProfile(Profile p)
    {
        ManualProfile = p;
        Settings.ActiveProfile = p.Name;
        SaveSettings();
        Activate(p, autoApp: null);
    }

    private void Activate(Profile p, string? autoApp)
    {
        if (ProfileDirty) SaveActiveProfile();
        AutoApp = autoApp;
        if (ReferenceEquals(p, ActiveProfile)) { RaiseChanged(); return; }
        ActiveProfile = p;
        EditLayer = -1;
        PushToEngine();
        ApplyOutputMode();
    }

    /// <summary>Outro programa veio para o primeiro plano (chamado na thread da interface).</summary>
    public void OnForegroundApp(string exe)
    {
        _foregroundExe = exe;
        if (!Settings.AutoProfiles) return;
        var matched = AutoProfiles.Match(Profiles, exe);
        var target = matched ?? ManualProfile;
        bool switching = !ReferenceEquals(target, ActiveProfile);
        Activate(target, matched is null ? null : exe);
        if (switching)
        {
            Log.Info(matched is null ? $"Perfil de volta para \"{target.Name}\"" : $"Perfil \"{target.Name}\" ativado por {exe}");
            ProfileSwitched?.Invoke(target);
        }
    }

    /// <summary>Reaplica as regras ao programa em primeiro plano (depois de editar a lista de programas).</summary>
    public void ReapplyAutoProfile()
    {
        if (_foregroundExe is { } exe) OnForegroundApp(exe);
        else RaiseChanged();
    }

    public void SetAutoProfiles(bool enabled)
    {
        Settings.AutoProfiles = enabled;
        SaveSettings();
        if (enabled) ReapplyAutoProfile();
        else Activate(ManualProfile, null);
    }

    /// <summary>Define os programas de um perfil. Um programa só pode pertencer a um perfil.</summary>
    public void SetProfileApps(Profile target, IEnumerable<string> apps)
    {
        var list = apps.Select(AutoProfiles.Normalize).Distinct().ToList();
        foreach (var other in Profiles.Where(p => !ReferenceEquals(p, target)))
        {
            if (other.Apps.RemoveAll(a => list.Contains(AutoProfiles.Normalize(a))) > 0)
                Store.Save(other);
        }
        target.Apps = list;
        if (ReferenceEquals(target, ActiveProfile)) SaveActiveProfile();
        else Store.Save(target);
        ReapplyAutoProfile();
    }

    public void NextProfile()
    {
        if (Profiles.Count < 2) return;
        var i = Profiles.IndexOf(ActiveProfile);
        SetActiveProfile(Profiles[(i + 1) % Profiles.Count]);
        ProfileSwitched?.Invoke(ActiveProfile);
    }

    /// <summary>Para mostrar o aviso rápido (OSD/notificação) ao trocar de perfil pelo controle.</summary>
    public event Action<Profile>? ProfileSwitched;

    public void SetOutputMode(OutputMode mode)
    {
        if (ActiveProfile.OutputMode == mode) return;
        ActiveProfile.OutputMode = mode;
        MarkDirty();
        ApplyOutputMode();
    }

    // ---------- Giroscópio ----------

    private void ApplyGyroSigns()
    {
        float h = Settings.GyroInvertHorizontal ? -1 : 1;
        float v = Settings.GyroInvertVertical ? -1 : 1;
        Dsu.GyroSign = Settings.DsuGyroSign.ToVector() * new System.Numerics.Vector3(v, h, h);
        Dsu.AccelSign = Settings.DsuAccelSign.ToVector();
        Dsu.GyroBias = Settings.GyroBias.ToVector();
        Dsu.GyroScale = Math.Clamp(Settings.GyroSensitivity, MinGyroSensitivity, MaxGyroSensitivity);
    }

    public const float MinGyroSensitivity = 0.25f, MaxGyroSensitivity = 3f;

    /// <summary>Muda a sensibilidade na hora; <paramref name="save"/> grava no settings.json.</summary>
    public void SetGyroSensitivity(float value, bool save)
    {
        Settings.GyroSensitivity = Math.Clamp(value, MinGyroSensitivity, MaxGyroSensitivity);
        Dsu.GyroScale = Settings.GyroSensitivity;
        if (save) SaveSettings();
    }

    /// <summary>Grava o desvio medido com o controle parado (rad/s, eixos do SDL).</summary>
    public void SetGyroBias(System.Numerics.Vector3 bias)
    {
        Settings.GyroBias = new AxisValues(bias.X, bias.Y, bias.Z);
        Dsu.GyroBias = bias;
        SaveSettings();
        Log.Info($"Giroscópio calibrado: desvio {bias.X * 57.3f:0.00} {bias.Y * 57.3f:0.00} {bias.Z * 57.3f:0.00} °/s");
        RaiseChanged();
    }

    public void SetGyroInvert(bool horizontal, bool vertical)
    {
        Settings.GyroInvertHorizontal = horizontal;
        Settings.GyroInvertVertical = vertical;
        SaveSettings();
        ApplyGyroSigns();
        Log.Info($"Giroscópio: inverter horizontal={horizontal} vertical={vertical}");
        RaiseChanged();
    }

    // ---------- Camadas ----------

    public const int MaxLayers = 4;

    /// <summary>Camada que a janela está editando (-1 = base).</summary>
    public int EditLayer { get; private set; } = -1;

    /// <summary>A camada em edição, ou null na base.</summary>
    public Layer? EditingLayer => EditLayer >= 0 && EditLayer < ActiveProfile.Layers.Count ? ActiveProfile.Layers[EditLayer] : null;

    public void SetEditLayer(int index)
    {
        EditLayer = index >= 0 && index < ActiveProfile.Layers.Count ? index : -1;
        RaiseChanged();
    }

    /// <summary>Cria uma camada ativada por um botão livre (de preferência as borboletas e L4/R4).</summary>
    public void AddLayer()
    {
        var layers = ActiveProfile.Layers;
        if (layers.Count >= MaxLayers) return;
        var used = layers.Select(l => l.HoldSlot).ToHashSet();
        var hold = new[] { Slots.L5, Slots.R5, Slots.L4, Slots.R4 }.Concat(Slots.Buttons).First(s => !used.Contains(s));
        int n = 2;
        while (layers.Any(l => l.Name == $"Camada {n}")) n++;
        layers.Add(new Layer { Name = $"Camada {n}", HoldSlot = hold });
        EditLayer = layers.Count - 1;
        MarkDirty();
    }

    public void RenameLayer(int index, string name)
    {
        if (index < 0 || index >= ActiveProfile.Layers.Count || string.IsNullOrWhiteSpace(name)) return;
        ActiveProfile.Layers[index].Name = name.Trim();
        MarkDirty();
    }

    /// <summary>Troca o botão que ativa a camada. Se outra camada usava esse botão, as duas trocam entre si.</summary>
    public void SetLayerHold(int index, string slot)
    {
        var layers = ActiveProfile.Layers;
        if (index < 0 || index >= layers.Count || layers[index].HoldSlot == slot) return;
        var other = layers.FirstOrDefault(l => l.HoldSlot == slot);
        if (other is not null) other.HoldSlot = layers[index].HoldSlot;
        layers[index].HoldSlot = slot;
        MarkDirty();
    }

    public void DeleteLayer(int index)
    {
        if (index < 0 || index >= ActiveProfile.Layers.Count) return;
        ActiveProfile.Layers.RemoveAt(index);
        EditLayer = -1;
        MarkDirty();
    }

    /// <summary>A interface alterou o perfil ativo: aplica na hora (o Engine recebe uma cópia).</summary>
    public void MarkDirty()
    {
        ProfileDirty = true;
        PushToEngine();
        RaiseChanged();
    }

    public void SaveActiveProfile()
    {
        Store.Save(ActiveProfile);
        ProfileDirty = false;
        RaiseChanged();
    }

    public Profile CreateProfile(string name)
    {
        var p = ActiveProfile.DeepClone();
        p.Name = UniqueName(name);
        p.Apps.Clear();   // um programa só ativa um perfil
        Store.Save(p);
        Profiles = Store.LoadAll();
        var created = Profiles.First(x => x.Name == p.Name);
        SetActiveProfile(created);
        return created;
    }

    public void DeleteActiveProfile()
    {
        if (Profiles.Count <= 1) return;
        Store.Delete(ActiveProfile.Name);
        ProfileDirty = false;
        Profiles = Store.LoadAll();
        SetActiveProfile(Profiles[0]);
    }

    public void ResetActiveProfileBindings()
    {
        ActiveProfile.Bindings.Clear();
        ActiveProfile.Sticks.Clear();
        ActiveProfile.Layers.Clear();
        EditLayer = -1;
        MarkDirty();
    }

    private string UniqueName(string name)
    {
        name = string.IsNullOrWhiteSpace(name) ? "Novo perfil" : name.Trim();
        var candidate = name;
        for (int i = 2; Profiles.Any(p => ProfileStore.FileNameFor(p.Name) == ProfileStore.FileNameFor(candidate)); i++)
            candidate = $"{name} {i}";
        return candidate;
    }

    private void PushToEngine()
    {
        // O Engine roda em outra thread: recebe cópias, nunca os objetos que a interface edita.
        Engine.SetProfile(ActiveProfile.DeepClone(), CloneMap(DeviceMap));
    }

    private static DeviceMap CloneMap(DeviceMap m) => new()
    {
        DeviceKey = m.DeviceKey,
        DeviceName = m.DeviceName,
        Sources = new Dictionary<string, string>(m.Sources),
        StickSources = m.StickSources.ToDictionary(kv => kv.Key, kv => new StickSources { X = kv.Value.X, Y = kv.Value.Y }),
    };

    private void UpdateDsuDevice()
    {
        var b = Battery.Current;
        bool full = b.Full || b.Percent >= 100;
        Dsu.SetDevice(
            _deviceConnected,
            ActiveDevice?.Connection != ConnectionKind.Wired,
            DsuServer.BatteryFrom(b.Percent, b.Charge == ChargeIndicator.Charging && !full, b.Charge != ChargeIndicator.None && full));
    }

    public void SaveSettings()
    {
        try { Settings.Save(); }
        catch (Exception ex) { Log.Error("Falha ao salvar configurações", ex); }
    }

    private void RaiseChanged()
    {
        try { StateChanged?.Invoke(); }
        catch (Exception ex) { Log.Error("Erro ao atualizar a interface", ex); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _batteryTimer?.Dispose();
        Input.Dispose();          // para a thread de input
        Engine.ReleaseAll();      // nada fica apertado
        Pad.Dispose();
        Dsu.Dispose();
        HidHide.Release();        // controle físico visível de novo
        if (ProfileDirty) SaveActiveProfile();
        SaveSettings();
        Log.Info("PadBridge encerrado.");
    }
}
