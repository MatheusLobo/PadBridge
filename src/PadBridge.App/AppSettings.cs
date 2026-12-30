using PadBridge.Core;

namespace PadBridge.App;

/// <summary>Configurações gerais, em %APPDATA%\PadBridge\settings.json.</summary>
public sealed class AppSettings
{
    public string? LastDeviceKey { get; set; }
    public string? ActiveProfile { get; set; }
    public bool Vibration { get; set; } = true;
    /// <summary>Ocultar o controle físico (HidHide) nos modos de controle virtual.</summary>
    public bool HidHideEnabled { get; set; } = true;
    /// <summary>Ao iniciar com o Windows, ficar só na bandeja.</summary>
    public bool StartMinimized { get; set; } = true;
    /// <summary>Intervalo da leitura de bateria (15–30 s), fora do loop de input.</summary>
    public int BatteryIntervalSeconds { get; set; } = 20;
    public bool ShowDiagnostics { get; set; }
    /// <summary>Hints extras do SDL3 (avançado, para testar controles). Ex.: "SDL_JOYSTICK_HIDAPI_XBOX": "1".</summary>
    public Dictionary<string, string> SdlHints { get; set; } = new();

    public static AppSettings Load() => Json.Load<AppSettings>(AppPaths.Settings) ?? new AppSettings();
    public void Save() => Json.Save(AppPaths.Settings, this);
}
