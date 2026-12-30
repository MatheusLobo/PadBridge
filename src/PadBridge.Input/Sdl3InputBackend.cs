using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using PadBridge.Core;
using PadBridge.Core.Input;
using SDL;
using static SDL.SDL3;

namespace PadBridge.Input;

/// <summary>
/// Leitura de controles via SDL3, numa thread dedicada.
/// O SDL3 enxerga botões extras (paddles), giroscópio e bateria em % em muitos controles graças aos drivers HIDAPI.
/// Todas as chamadas ao SDL acontecem nesta thread; os outros métodos só enfileiram comandos.
/// </summary>
public sealed unsafe class Sdl3InputBackend : IInputBackend
{
    /// <summary>Intervalo do loop com um controle aberto (ms). 2 ms ≈ 500 Hz.</summary>
    public int ActiveIntervalMs { get; set; } = 2;
    /// <summary>Intervalo quando não há controle aberto: quase sem CPU.</summary>
    public int IdleIntervalMs { get; set; } = 200;

    private readonly IReadOnlyDictionary<string, string> _hints;
    private readonly ConcurrentQueue<Action> _commands = new();
    private readonly object _devLock = new();
    private readonly List<ControllerInfo> _devices = new();
    private readonly HashSet<(ushort, ushort)> _ignored = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private Thread? _thread;
    private volatile bool _running;
    private volatile bool _batteryRequested;

    private SDL_Gamepad* _pad;
    private SDL_Joystick* _joy;
    private uint? _selected;
    private bool _gyroOn, _accelOn;
    private readonly InputSnapshot _snap = new();

    public event Action<InputSnapshot>? Snapshot;
    public event Action<ControllerInfo>? DeviceAdded;
    public event Action<uint>? DeviceRemoved;
    public event Action<BatteryReading>? Battery;

    /// <param name="extraHints">Hints do SDL para sobrescrever os padrões (vêm do settings.json, útil para testar controles).</param>
    public Sdl3InputBackend(IReadOnlyDictionary<string, string>? extraHints = null)
    {
        var hints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // Continua lendo o controle com a janela fechada (app na bandeja).
            ["SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS"] = "1",
            // Drivers HIDAPI: botões extras, giroscópio e bateria detalhada.
            ["SDL_JOYSTICK_HIDAPI"] = "1",
            ["SDL_XINPUT_ENABLED"] = "1",
            // RawInput e WGI passam por componentes do sistema que o HidHide pode bloquear mesmo com o app liberado.
            // Abrindo o dispositivo direto no nosso processo (XInput/HIDAPI/DirectInput), a whitelist do HidHide funciona.
            ["SDL_JOYSTICK_RAWINPUT"] = "0",
            ["SDL_JOYSTICK_WGI"] = "0",
            ["SDL_JOYSTICK_THREAD"] = "1",
        };
        if (extraHints is not null)
            foreach (var (k, v) in extraHints) hints[k] = v;
        _hints = hints;
    }

    public IReadOnlyList<ControllerInfo> Devices
    {
        get { lock (_devLock) return _devices.ToArray(); }
    }

    public uint? SelectedDeviceId => _selected;

    public void Start()
    {
        if (_thread is not null) return;
        _running = true;
        _thread = new Thread(Run) { IsBackground = true, Name = "PadBridge SDL input", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public void Select(uint? deviceId) => _commands.Enqueue(() => OpenDevice(deviceId));

    public void RequestBattery() => _batteryRequested = true;

    public void Rumble(byte large, byte small, uint durationMs) => _commands.Enqueue(() =>
    {
        ushort lo = (ushort)(large * 257), hi = (ushort)(small * 257);
        if (_pad is not null) SDL_RumbleGamepad(_pad, lo, hi, durationMs);
        else if (_joy is not null) SDL_RumbleJoystick(_joy, lo, hi, durationMs);
    });

    public void SetIgnoredDevices(IEnumerable<(ushort vid, ushort pid)> devices)
    {
        var list = devices.ToList();
        _commands.Enqueue(() =>
        {
            _ignored.Clear();
            foreach (var d in list) _ignored.Add(d);
        });
    }

    private void Run()
    {
        try
        {
            foreach (var (k, v) in _hints) SDL_SetHint(k, v);
            if (!SDL_Init(SDL_InitFlags.SDL_INIT_GAMEPAD | SDL_InitFlags.SDL_INIT_JOYSTICK | SDL_InitFlags.SDL_INIT_SENSOR))
            {
                Log.Error("SDL_Init falhou: " + SDL_GetError());
                return;
            }
            Log.Info("SDL3 iniciado.");

            SDL_Event e;
            while (_running)
            {
                while (_commands.TryDequeue(out var cmd))
                {
                    try { cmd(); } catch (Exception ex) { Log.Error("Comando de input falhou", ex); }
                }

                bool open = _pad is not null || _joy is not null;
                if (SDL_WaitEventTimeout(&e, open ? ActiveIntervalMs : IdleIntervalMs))
                {
                    do HandleEvent(ref e);
                    while (SDL_PollEvent(&e));
                }

                if (_pad is not null || _joy is not null)
                {
                    ReadState();
                    try { Snapshot?.Invoke(_snap); }
                    catch (Exception ex) { Log.Error("Erro ao processar entrada", ex); }
                }

                if (_batteryRequested)
                {
                    _batteryRequested = false;
                    ReadBattery();
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("Thread de input caiu", ex);
        }
        finally
        {
            CloseDevice();
            SDL_Quit();
        }
    }

    private void HandleEvent(ref SDL_Event e)
    {
        switch (e.Type)
        {
            case SDL_EventType.SDL_EVENT_JOYSTICK_ADDED:
                OnAdded(e.jdevice.which);
                break;
            case SDL_EventType.SDL_EVENT_JOYSTICK_REMOVED:
                OnRemoved((uint)e.jdevice.which);
                break;
            case SDL_EventType.SDL_EVENT_JOYSTICK_BATTERY_UPDATED:
                if ((uint)e.jbattery.which == _selected) _batteryRequested = true;
                break;
        }
    }

    private void OnAdded(SDL_JoystickID id)
    {
        lock (_devLock)
            if (_devices.Any(d => d.Id == (uint)id)) return;

        bool isPad = SDL_IsGamepad(id);
        SDL_Gamepad* gp = null;
        SDL_Joystick* js;
        if (isPad)
        {
            gp = SDL_OpenGamepad(id);
            js = gp is null ? null : SDL_GetGamepadJoystick(gp);
        }
        else
        {
            js = SDL_OpenJoystick(id);
        }
        if (js is null)
        {
            Log.Warn($"Não foi possível abrir o dispositivo {id}: {SDL_GetError()}");
            return;
        }

        // Abre só para ler as capacidades; quem decide qual controle fica aberto é Select().
        var info = BuildInfo((uint)id, gp, js);
        if (gp is not null) SDL_CloseGamepad(gp);
        else SDL_CloseJoystick(js);

        if (_ignored.Contains((info.Vendor, info.Product)))
        {
            Log.Info($"Ignorando {info.Name} ({info.DeviceKey}): é um controle virtual.");
            return;
        }

        lock (_devLock) _devices.Add(info);
        Log.Info($"Controle conectado: {info.Name} [{info.DeviceKey}] gamepad={info.IsGamepad} " +
                 $"botões={info.JoyButtonCount} eixos={info.JoyAxisCount} hats={info.JoyHatCount} gyro={info.HasGyro} " +
                 $"extras=[{string.Join(",", info.AvailablePadButtons.Where(b => b >= PadButton.Misc1))}] path={info.Path}");
        DeviceAdded?.Invoke(info);
    }

    private void OnRemoved(uint id)
    {
        bool known;
        lock (_devLock) known = _devices.RemoveAll(d => d.Id == id) > 0;
        if (_selected == id) CloseDevice();
        if (known)
        {
            Log.Info($"Controle desconectado: {id}");
            DeviceRemoved?.Invoke(id);
        }
    }

    private static ControllerInfo BuildInfo(uint id, SDL_Gamepad* gp, SDL_Joystick* js)
    {
        var available = new List<PadButton>();
        bool gyro = false, accel = false;
        if (gp is not null)
        {
            for (int i = 0; i < InputSnapshot.PadButtonCount; i++)
                if (SDL_GamepadHasButton(gp, (SDL_GamepadButton)i)) available.Add((PadButton)i);
            gyro = SDL_GamepadHasSensor(gp, SDL_SensorType.SDL_SENSOR_GYRO);
            accel = SDL_GamepadHasSensor(gp, SDL_SensorType.SDL_SENSOR_ACCEL);
        }
        return new ControllerInfo
        {
            Id = id,
            Name = (gp is not null ? SDL_GetGamepadName(gp) : SDL_GetJoystickName(js)) ?? "Controle",
            Vendor = SDL_GetJoystickVendor(js),
            Product = SDL_GetJoystickProduct(js),
            Path = SDL_GetJoystickPath(js) ?? "",
            IsGamepad = gp is not null,
            Connection = MapConnection(SDL_GetJoystickConnectionState(js)),
            HasGyro = gyro,
            HasAccel = accel,
            JoyButtonCount = Math.Max(0, SDL_GetNumJoystickButtons(js)),
            JoyAxisCount = Math.Max(0, SDL_GetNumJoystickAxes(js)),
            JoyHatCount = Math.Max(0, SDL_GetNumJoystickHats(js)),
            AvailablePadButtons = available,
        };
    }

    private void OpenDevice(uint? id)
    {
        CloseDevice();
        _selected = id;
        if (id is not { } raw) return;

        var sid = (SDL_JoystickID)raw;
        if (SDL_IsGamepad(sid))
        {
            _pad = SDL_OpenGamepad(sid);
            if (_pad is not null)
            {
                _gyroOn = SDL_GamepadHasSensor(_pad, SDL_SensorType.SDL_SENSOR_GYRO) &&
                          SDL_SetGamepadSensorEnabled(_pad, SDL_SensorType.SDL_SENSOR_GYRO, true);
                _accelOn = SDL_GamepadHasSensor(_pad, SDL_SensorType.SDL_SENSOR_ACCEL) &&
                           SDL_SetGamepadSensorEnabled(_pad, SDL_SensorType.SDL_SENSOR_ACCEL, true);
            }
        }
        else
        {
            _joy = SDL_OpenJoystick(sid);
        }

        var js = Joystick;
        if (js is null)
        {
            Log.Warn($"Não foi possível abrir o controle {raw}: {SDL_GetError()}");
            return;
        }
        _snap.DeviceId = raw;
        _snap.JoyButtons = new bool[Math.Max(0, SDL_GetNumJoystickButtons(js))];
        _snap.JoyAxes = new float[Math.Max(0, SDL_GetNumJoystickAxes(js))];
        _snap.JoyHats = new byte[Math.Max(0, SDL_GetNumJoystickHats(js))];
        Array.Clear(_snap.PadButtons);
        Array.Clear(_snap.PadAxes);
        _batteryRequested = true;
    }

    private SDL_Joystick* Joystick => _pad is not null ? SDL_GetGamepadJoystick(_pad) : _joy;

    private void CloseDevice()
    {
        if (_pad is not null) SDL_CloseGamepad(_pad);
        if (_joy is not null) SDL_CloseJoystick(_joy);
        _pad = null;
        _joy = null;
        _gyroOn = _accelOn = false;
    }

    private void ReadState()
    {
        _snap.TimestampMs = _clock.ElapsedMilliseconds;
        if (_pad is not null)
        {
            for (int i = 0; i < InputSnapshot.PadButtonCount; i++)
                _snap.PadButtons[i] = SDL_GetGamepadButton(_pad, (SDL_GamepadButton)i);
            for (int i = 0; i < InputSnapshot.PadAxisCount; i++)
                _snap.PadAxes[i] = Math.Clamp(SDL_GetGamepadAxis(_pad, (SDL_GamepadAxis)i) / 32767f, -1f, 1f);

            float* v = stackalloc float[3];
            if (_gyroOn && SDL_GetGamepadSensorData(_pad, SDL_SensorType.SDL_SENSOR_GYRO, v, 3))
                _snap.Gyro = new Vector3(v[0], v[1], v[2]);
            if (_accelOn && SDL_GetGamepadSensorData(_pad, SDL_SensorType.SDL_SENSOR_ACCEL, v, 3))
                _snap.Accel = new Vector3(v[0], v[1], v[2]);
        }

        var js = Joystick;
        if (js is null) return;
        for (int i = 0; i < _snap.JoyButtons.Length; i++) _snap.JoyButtons[i] = SDL_GetJoystickButton(js, i);
        for (int i = 0; i < _snap.JoyAxes.Length; i++) _snap.JoyAxes[i] = Math.Clamp(SDL_GetJoystickAxis(js, i) / 32767f, -1f, 1f);
        for (int i = 0; i < _snap.JoyHats.Length; i++) _snap.JoyHats[i] = SDL_GetJoystickHat(js, i);
    }

    private void ReadBattery()
    {
        var js = Joystick;
        if (js is null || _selected is not { } id) return;
        int pct = -1;
        var state = SDL_GetJoystickPowerInfo(js, &pct);
        var status = state switch
        {
            SDL_PowerState.SDL_POWERSTATE_ON_BATTERY => PowerStatus.OnBattery,
            SDL_PowerState.SDL_POWERSTATE_NO_BATTERY => PowerStatus.NoBattery,
            SDL_PowerState.SDL_POWERSTATE_CHARGING => PowerStatus.Charging,
            SDL_PowerState.SDL_POWERSTATE_CHARGED => PowerStatus.Charged,
            _ => PowerStatus.Unknown,
        };
        var reading = new BatteryReading(id, pct >= 0 ? pct : null, status,
            MapConnection(SDL_GetJoystickConnectionState(js)), DateTime.Now);
        Battery?.Invoke(reading);
    }

    private static ConnectionKind MapConnection(SDL_JoystickConnectionState s) => s switch
    {
        SDL_JoystickConnectionState.SDL_JOYSTICK_CONNECTION_WIRED => ConnectionKind.Wired,
        SDL_JoystickConnectionState.SDL_JOYSTICK_CONNECTION_WIRELESS => ConnectionKind.Wireless,
        _ => ConnectionKind.Unknown,
    };

    public void Dispose()
    {
        _running = false;
        _thread?.Join(1000);
        _thread = null;
    }
}
