using PadBridge.Output;
using PadBridge.Core;

namespace PadBridge.App;

/// <summary>Configurações gerais, em %APPDATA%\PadBridge\settings.json.</summary>
public sealed class AppSettings
{
    public string? LastDeviceKey { get; set; }
    public string? ActiveProfile { get; set; }
    public bool Vibration { get; set; } = true;
    /// <summary>Procurar atualizações do app e das dependências uma vez por dia.</summary>
    public bool AutoCheckUpdates { get; set; } = true;
    public DateTime? LastUpdateCheck { get; set; }
    /// <summary>Versões já avisadas na bandeja (para não repetir o mesmo aviso todo dia).</summary>
    public string? LastUpdateNotice { get; set; }
    /// <summary>Já mostrou, uma vez, a tela de instalar ViGEmBus/HidHide que estavam faltando.</summary>
    public bool DepsPromptShown { get; set; }
    /// <summary>Ocultar o controle físico (HidHide) nos modos de controle virtual.</summary>
    public bool HidHideEnabled { get; set; } = true;
    /// <summary>Ao iniciar com o Windows, ficar só na bandeja.</summary>
    public bool StartMinimized { get; set; } = true;
    /// <summary>Intervalo da leitura de bateria (15–30 s), fora do loop de input.</summary>
    public int BatteryIntervalSeconds { get; set; } = 20;
    public bool ShowDiagnostics { get; set; }
    /// <summary>Trocar de perfil sozinho conforme o programa em primeiro plano (lista "Apps" de cada perfil).</summary>
    public bool AutoProfiles { get; set; } = true;
    /// <summary>Hints extras do SDL3 (avançado, para testar controles). Ex.: "SDL_JOYSTICK_HIDAPI_XBOX": "1".</summary>
    public Dictionary<string, string> SdlHints { get; set; } = new();
    /// <summary>Porta do servidor DSU (Cemuhook) no modo Switch Pro + giroscópio.</summary>
    public int DsuPort { get; set; } = DsuServer.DefaultPort;
    /// <summary>Giroscópio: virar/inclinar para os lados sai invertido (yaw e roll).</summary>
    public bool GyroInvertHorizontal { get; set; }
    /// <summary>Giroscópio: para cima vira para baixo, como em jogo de avião (pitch).</summary>
    public bool GyroInvertVertical { get; set; }
    /// <summary>Sensibilidade do giroscópio enviado aos emuladores (0,25× a 3×).</summary>
    public float GyroSensitivity { get; set; } = 1f;
    /// <summary>Desvio do giroscópio parado, em rad/s (eixos do SDL), medido em "Calibrar".</summary>
    public AxisValues GyroBias { get; set; } = new(0, 0, 0);
    /// <summary>Ajuste fino por eixo (1 ou -1), aplicado junto com as opções de inverter. Avançado.</summary>
    public AxisSigns DsuGyroSign { get; set; } = new(1, 1, 1);
    public AxisSigns DsuAccelSign { get; set; } = new(-1, -1, -1);

    public static AppSettings Load() => Json.Load<AppSettings>(AppPaths.Settings) ?? new AppSettings();
    public void Save() => Json.Save(AppPaths.Settings, this);
}

public sealed record AxisValues(float X, float Y, float Z)
{
    public System.Numerics.Vector3 ToVector() => new(X, Y, Z);
}

public sealed record AxisSigns(float X, float Y, float Z)
{
    public System.Numerics.Vector3 ToVector() => new(Math.Sign(X) == 0 ? 1 : Math.Sign(X), Math.Sign(Y) == 0 ? 1 : Math.Sign(Y), Math.Sign(Z) == 0 ? 1 : Math.Sign(Z));
}
