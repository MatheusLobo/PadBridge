using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PadBridge.Core;

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static T? Load<T>(string path) where T : class
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) : null;
        }
        catch (Exception ex)
        {
            Log.Warn($"Não foi possível ler {path}: {ex.Message}");
            return null;
        }
    }

    /// <summary>Grava de forma atômica (arquivo temporário + troca), para não corromper perfis se o PC desligar.</summary>
    public static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, Options), new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }
}

public static class AppPaths
{
    /// <summary>%APPDATA%\PadBridge: perfis, configurações e mapas de controle (vale a pena fazer backup).</summary>
    public static string Roaming { get; } = Ensure(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PadBridge"));
    /// <summary>%LOCALAPPDATA%\PadBridge: log e estado de sessão do HidHide.</summary>
    public static string Local { get; } = Ensure(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PadBridge"));

    public static string Profiles => Ensure(Path.Combine(Roaming, "profiles"));
    public static string Devices => Ensure(Path.Combine(Roaming, "devices"));
    public static string Settings => Path.Combine(Roaming, "settings.json");
    public static string CloakSession => Path.Combine(Local, "cloak_session.json");
    public static string LogFile => Path.Combine(Local, "padbridge.log");
    /// <summary>Arquivo que outra instância (sem admin) cria para pedir que a janela apareça.</summary>
    public static string ShowRequest => Path.Combine(Local, "show.request");

    private static string Ensure(string dir)
    {
        Directory.CreateDirectory(dir);
        return dir;
    }
}

/// <summary>Log simples em arquivo, com rotação em 1 MB. Sem dependências.</summary>
public static class Log
{
    private static readonly object Lock = new();

    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);
    public static void Error(string msg, Exception? ex = null) => Write("ERRO", ex is null ? msg : $"{msg}: {ex}");

    private static void Write(string level, string msg)
    {
        try
        {
            lock (Lock)
            {
                var path = AppPaths.LogFile;
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > 1_000_000) File.Move(path, path + ".old", overwrite: true);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {msg}{Environment.NewLine}");
            }
        }
        catch
        {
            // log nunca derruba o app
        }
        System.Diagnostics.Debug.WriteLine($"[{level}] {msg}");
    }
}
