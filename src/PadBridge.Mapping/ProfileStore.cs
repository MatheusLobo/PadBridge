using System.Text;
using PadBridge.Core;
using PadBridge.Core.Mapping;

namespace PadBridge.Mapping;

/// <summary>Perfis em JSON (um arquivo por perfil) e mapas físicos por modelo de controle.</summary>
public sealed class ProfileStore
{
    private readonly string _profilesDir;
    private readonly string _devicesDir;

    public ProfileStore(string profilesDir, string devicesDir)
    {
        _profilesDir = profilesDir;
        _devicesDir = devicesDir;
        Directory.CreateDirectory(_profilesDir);
        Directory.CreateDirectory(_devicesDir);
    }

    /// <summary>Cria os perfis de exemplo na primeira execução.</summary>
    public void EnsureDefaults()
    {
        if (Directory.EnumerateFiles(_profilesDir, "*.json").Any()) return;
        foreach (var p in DefaultProfiles.All()) Save(p);
    }

    public List<Profile> LoadAll()
    {
        var list = new List<Profile>();
        foreach (var file in Directory.EnumerateFiles(_profilesDir, "*.json"))
        {
            if (Json.Load<Profile>(file) is { } p)
            {
                if (Migrate(p)) Json.Save(file, p);
                list.Add(p);
            }
        }
        return list.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Nomes antigos de slots (até 0.1): as borboletas eram P1/P2, hoje L5/R5.</summary>
    private static readonly (string from, string to)[] Renamed = { ("P1", Slots.L5), ("P2", Slots.R5) };

    private static bool RenameKeys<T>(Dictionary<string, T> dict)
    {
        bool changed = false;
        foreach (var (from, to) in Renamed)
        {
            if (dict.Remove(from, out var value))
            {
                dict.TryAdd(to, value);
                changed = true;
            }
        }
        return changed;
    }

    internal static bool Migrate(Profile p)
    {
        bool changed = RenameKeys(p.Bindings);
        foreach (var layer in p.Layers)
        {
            changed |= RenameKeys(layer.Bindings);
            foreach (var (from, to) in Renamed)
                if (layer.HoldSlot == from) { layer.HoldSlot = to; changed = true; }
        }
        return changed;
    }

    public void Save(Profile p) => Json.Save(PathFor(p.Name), p);

    public void Delete(string name)
    {
        var path = PathFor(name);
        if (File.Exists(path)) File.Delete(path);
    }

    public void Rename(string oldName, Profile p)
    {
        if (!string.Equals(FileNameFor(oldName), FileNameFor(p.Name), StringComparison.OrdinalIgnoreCase)) Delete(oldName);
        Save(p);
    }

    public DeviceMap LoadDeviceMap(string deviceKey, string? name)
    {
        var map = Json.Load<DeviceMap>(Path.Combine(_devicesDir, deviceKey + ".json"));
        if (map is null) return new DeviceMap { DeviceKey = deviceKey, DeviceName = name };
        if (RenameKeys(map.Sources)) SaveDeviceMap(map);
        return map;
    }

    public void SaveDeviceMap(DeviceMap map) => Json.Save(Path.Combine(_devicesDir, map.DeviceKey + ".json"), map);

    private string PathFor(string name) => Path.Combine(_profilesDir, FileNameFor(name) + ".json");

    /// <summary>"Desktop mídia" → "desktop_midia".</summary>
    public static string FileNameFor(string name)
    {
        var normalized = name.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var c in normalized)
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
            sb.Append(char.IsLetterOrDigit(c) ? c : '_');
        }
        var s = sb.ToString().Trim('_');
        return s.Length == 0 ? "perfil" : s;
    }
}

public static class DefaultProfiles
{
    public static IEnumerable<Profile> All()
    {
        yield return X360Padrao();
        yield return DesktopMidia();
    }

    /// <summary>Controle Xbox 360 virtual; botões extras sem ação (o usuário escolhe).</summary>
    public static Profile X360Padrao() => new()
    {
        Name = "X360 padrão",
        OutputMode = OutputMode.Xbox360,
    };

    /// <summary>Usar o PC do sofá: analógico esquerdo vira mouse, direito rola, botões viram mídia.</summary>
    public static Profile DesktopMidia() => new()
    {
        Name = "Desktop mídia",
        OutputMode = OutputMode.KeyboardMedia,
        Bindings =
        {
            [Slots.A] = new() { Tap = ActionSpec.OfMouse(MouseAction.Left) },
            [Slots.B] = new() { Tap = ActionSpec.OfMouse(MouseAction.Right) },
            [Slots.X] = new() { Tap = ActionSpec.OfMedia(MediaKey.PlayPause) },
            [Slots.Y] = new() { Tap = ActionSpec.Key(VKey.LeftWin), Hold = ActionSpec.Key(VKey.LeftWin, VKey.D) },
            [Slots.L1] = new() { Tap = ActionSpec.OfMedia(MediaKey.Previous) },
            [Slots.R1] = new() { Tap = ActionSpec.OfMedia(MediaKey.Next) },
            [Slots.L2] = new() { Tap = ActionSpec.OfMedia(MediaKey.VolumeDown) },
            [Slots.R2] = new() { Tap = ActionSpec.OfMedia(MediaKey.VolumeUp) },
            [Slots.L3] = new() { Tap = ActionSpec.OfMouse(MouseAction.Middle) },
            [Slots.R3] = new() { Tap = ActionSpec.OfMedia(MediaKey.Mute) },
            [Slots.View] = new() { Tap = ActionSpec.Key(VKey.LeftAlt, VKey.Tab) },
            [Slots.Menu] = new() { Tap = ActionSpec.Key(VKey.Enter) },
            [Slots.DUp] = new() { Tap = ActionSpec.Key(VKey.Up) },
            [Slots.DDown] = new() { Tap = ActionSpec.Key(VKey.Down) },
            [Slots.DLeft] = new() { Tap = ActionSpec.Key(VKey.Left) },
            [Slots.DRight] = new() { Tap = ActionSpec.Key(VKey.Right) },
            [Slots.L4] = new() { Tap = ActionSpec.OfMouse(MouseAction.X1) },
            [Slots.R4] = new() { Tap = ActionSpec.OfMouse(MouseAction.X2) },
            [Slots.L5] = new() { Tap = ActionSpec.Key(VKey.Escape) },
            [Slots.R5] = new() { Tap = ActionSpec.Key(VKey.F11) },
        },
        Sticks =
        {
            [Slots.LeftStick] = new() { Mode = StickMode.Mouse, Sensitivity = 16, Deadzone = 0.15f },
            [Slots.RightStick] = new() { Mode = StickMode.Scroll, Sensitivity = 10, Deadzone = 0.2f },
        },
    };
}
