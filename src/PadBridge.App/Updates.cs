using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.Win32;
using PadBridge.Core;

namespace PadBridge.App;

public enum UpdateComponent { PadBridge, DotNet, ViGEmBus, HidHide }

/// <summary>Versão instalada e a mais nova de um componente, e de onde baixar.</summary>
public sealed class ComponentStatus
{
    public required UpdateComponent Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public Version? Installed { get; init; }
    public Version? Latest { get; set; }
    public string? DownloadUrl { get; set; }
    public string? FileName { get; set; }
    /// <summary>"sha256:…" ou "sha512:…" quando a fonte publica o hash.</summary>
    public string? ExpectedHash { get; set; }
    /// <summary>Nome que precisa aparecer no certificado da assinatura digital do instalador.</summary>
    public string? ExpectedSigner { get; init; }
    public string? ReleasePage { get; set; }
    public string? Error { get; set; }
    /// <summary>Não se aplica (ex.: .NET embutido no app autocontido).</summary>
    public string? NotApplicable { get; init; }

    public bool IsMissing => NotApplicable is null && Installed is null;
    public bool HasUpdate => NotApplicable is null && Latest is not null && (Installed is null || Updates.Normalize(Latest) > Updates.Normalize(Installed));
}

/// <summary>
/// Procura e instala atualizações do PadBridge e das dependências (.NET Desktop Runtime, ViGEmBus, HidHide),
/// sempre das fontes oficiais e conferindo o arquivo antes de rodar: hash publicado e/ou assinatura digital do autor.
/// </summary>
public sealed class Updates
{
    public const string Repo = "MatheusLobo/PadBridge";
    private const string SetupAsset = "PadBridge-Setup.exe";

    // Antes do HttpClient: o User-Agent usa a versão (campos estáticos inicializam na ordem em que aparecem).
    public static Version CurrentVersion { get; } = Normalize(typeof(Updates).Assembly.GetName().Version ?? new Version(0, 0, 0));

    private static readonly HttpClient Http = CreateClient();

    public IReadOnlyList<ComponentStatus> Last { get; private set; } = Array.Empty<ComponentStatus>();
    public DateTime? LastChecked { get; private set; }
    public bool Checking { get; private set; }
    public event Action? Changed;

    /// <summary>Publicado com o .NET embutido (zip "autocontido"): o runtime vem junto com o app.</summary>
    public static bool IsSelfContained { get; } =
        typeof(Updates).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Any(a => a.Key == "SelfContained" && string.Equals(a.Value, "true", StringComparison.OrdinalIgnoreCase));

    /// <summary>Instalado pelo PadBridge-Setup.exe (tem desinstalador): pode se atualizar sozinho.</summary>
    public static bool IsInstalledBySetup => File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));

    public int AvailableCount => Last.Count(c => c.HasUpdate);

    public async Task CheckAsync()
    {
        if (Checking) return;
        Checking = true;
        Changed?.Invoke();
        try
        {
            var list = new List<ComponentStatus>
            {
                await CheckPadBridge(),
                await CheckDotNet(),
                await CheckNefarius(UpdateComponent.ViGEmBus, "ViGEmBus", "Controle virtual Xbox 360 / DS4", "nefarius/ViGEmBus", "ViGEm Bus Driver"),
                await CheckNefarius(UpdateComponent.HidHide, "HidHide", "Esconde o controle físico dos jogos", "nefarius/HidHide", "HidHide"),
            };
            Last = list;
            LastChecked = DateTime.Now;
            Log.Info("Atualizações: " + string.Join(", ", list.Select(c => $"{c.Name} {c.Installed?.ToString() ?? "-"} → {c.Latest?.ToString() ?? c.Error ?? "?"}")));
        }
        finally
        {
            Checking = false;
            Changed?.Invoke();
        }
    }

    // ---------------- Verificação ----------------

    private static async Task<ComponentStatus> CheckPadBridge()
    {
        var c = new ComponentStatus
        {
            Id = UpdateComponent.PadBridge,
            Name = "PadBridge",
            Description = IsInstalledBySetup ? "Este app" : "Este app (versão zip: a atualização abre a página de download)",
            Installed = CurrentVersion,
            ReleasePage = $"https://github.com/{Repo}/releases/latest",
        };
        try
        {
            using var doc = await GetJson($"https://api.github.com/repos/{Repo}/releases/latest");
            var root = doc.RootElement;
            c.Latest = ParseVersion(root.GetProperty("tag_name").GetString());
            c.ReleasePage = root.GetProperty("html_url").GetString() ?? c.ReleasePage;
            foreach (var asset in root.GetProperty("assets").EnumerateArray())
            {
                if (asset.GetProperty("name").GetString() != SetupAsset) continue;
                c.DownloadUrl = asset.GetProperty("browser_download_url").GetString();
                c.FileName = SetupAsset;
                c.ExpectedHash = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
            }
        }
        catch (Exception ex) { c.Error = Friendly(ex); }
        return c;
    }

    private static async Task<ComponentStatus> CheckDotNet()
    {
        int major = Environment.Version.Major;
        if (IsSelfContained)
        {
            return new ComponentStatus
            {
                Id = UpdateComponent.DotNet, Name = $".NET Desktop Runtime {major}", Description = "Necessário para o app rodar",
                Installed = Environment.Version, NotApplicable = "Já vem dentro do app (versão autocontida)",
            };
        }
        var c = new ComponentStatus
        {
            Id = UpdateComponent.DotNet,
            Name = $".NET Desktop Runtime {major}",
            Description = "Necessário para o app rodar",
            Installed = InstalledDesktopRuntime(major),
            ExpectedSigner = "Microsoft Corporation",
            ReleasePage = $"https://dotnet.microsoft.com/download/dotnet/{major}.0",
        };
        try
        {
            using var doc = await GetJson($"https://dotnetcli.blob.core.windows.net/dotnet/release-metadata/{major}.0/releases.json");
            var release = doc.RootElement.GetProperty("releases")[0];
            var wd = release.GetProperty("windowsdesktop");
            c.Latest = ParseVersion(wd.GetProperty("version").GetString());
            foreach (var f in wd.GetProperty("files").EnumerateArray())
            {
                if (f.GetProperty("rid").GetString() != "win-x64" || !(f.GetProperty("name").GetString() ?? "").EndsWith(".exe")) continue;
                c.DownloadUrl = f.GetProperty("url").GetString();
                c.FileName = Path.GetFileName(new Uri(c.DownloadUrl!).LocalPath);
                c.ExpectedHash = "sha512:" + f.GetProperty("hash").GetString();
            }
        }
        catch (Exception ex) { c.Error = Friendly(ex); }
        return c;
    }

    private static async Task<ComponentStatus> CheckNefarius(UpdateComponent id, string name, string description, string repo, string displayName)
    {
        var c = new ComponentStatus
        {
            Id = id,
            Name = name,
            Description = description,
            Installed = InstalledProgramVersion(displayName),
            ExpectedSigner = "Nefarius Software Solutions e.U.",
            ReleasePage = $"https://github.com/{repo}/releases/latest",
        };
        try
        {
            using var doc = await GetJson($"https://api.github.com/repos/{repo}/releases/latest");
            var root = doc.RootElement;
            c.Latest = ParseVersion(root.GetProperty("tag_name").GetString());
            c.ReleasePage = root.GetProperty("html_url").GetString() ?? c.ReleasePage;
            foreach (var asset in root.GetProperty("assets").EnumerateArray())
            {
                var n = asset.GetProperty("name").GetString() ?? "";
                if (!n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                c.DownloadUrl = asset.GetProperty("browser_download_url").GetString();
                c.FileName = n;
                c.ExpectedHash = asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
                break;
            }
        }
        catch (Exception ex) { c.Error = Friendly(ex); }
        return c;
    }

    // ---------------- Instalação ----------------

    /// <summary>Baixa o instalador para uma pasta nova e confere hash e assinatura. Retorna o caminho do arquivo.</summary>
    public static async Task<string> DownloadVerifiedAsync(ComponentStatus c, IProgress<double>? progress, CancellationToken ct = default)
    {
        if (c.DownloadUrl is null || c.FileName is null) throw new InvalidOperationException("Sem arquivo para baixar.");
        if (c.ExpectedHash is null && c.ExpectedSigner is null)
            throw new InvalidOperationException("A fonte não publicou hash nem assinatura para conferir; use a página de download.");

        var dir = Path.Combine(Path.GetTempPath(), "PadBridge-updates", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, Path.GetFileName(c.FileName));

        using (var resp = await Http.GetAsync(c.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            long? total = resp.Content.Headers.ContentLength;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(file);
            var buffer = new byte[81920];
            long done = 0;
            int read;
            while ((read = await src.ReadAsync(buffer, ct)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                done += read;
                if (total > 0) progress?.Report((double)done / total.Value);
            }
        }

        if (c.ExpectedHash is { } expected) VerifyHash(file, expected);
        if (c.ExpectedSigner is { } signer) VerifySignature(file, signer);
        Log.Info($"Baixado e conferido: {file}");
        return file;
    }

    /// <summary>Roda o instalador. Drivers abrem a janela do próprio instalador; o .NET instala sem perguntar.</summary>
    public static Task<int> RunInstallerAsync(ComponentStatus c, string file) => Task.Run(() =>
    {
        var psi = new ProcessStartInfo(file) { UseShellExecute = true };
        if (c.Id == UpdateComponent.DotNet) psi.Arguments = "/install /quiet /norestart";
        // Sem admin, o Windows pede o UAC para o instalador.
        if (!StartupTask.IsElevated) psi.Verb = "runas";
        using var p = Process.Start(psi)!;
        p.WaitForExit();
        Log.Info($"Instalador de {c.Name} terminou com código {p.ExitCode}");
        return p.ExitCode;
    });

    /// <summary>Atualiza o próprio PadBridge: roda o setup em silêncio; ele fecha este app, instala e abre de novo.</summary>
    public static void StartSelfUpdate(string setupFile)
    {
        var psi = new ProcessStartInfo(setupFile, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS") { UseShellExecute = true };
        if (!StartupTask.IsElevated) psi.Verb = "runas";
        Process.Start(psi);
    }

    private static void VerifyHash(string file, string expected)
    {
        var parts = expected.Split(':', 2);
        if (parts.Length != 2) throw new InvalidOperationException("Hash publicado em formato desconhecido.");
        using var fs = File.OpenRead(file);
        byte[] actual = parts[0].ToLowerInvariant() switch
        {
            "sha256" => SHA256.HashData(fs),
            "sha512" => SHA512.HashData(fs),
            _ => throw new InvalidOperationException("Tipo de hash desconhecido: " + parts[0]),
        };
        if (!Convert.ToHexString(actual).Equals(parts[1], StringComparison.OrdinalIgnoreCase))
        {
            TryDelete(file);
            throw new InvalidOperationException("O arquivo baixado não confere com o hash publicado. Nada foi instalado.");
        }
    }

    private static void VerifySignature(string file, string expectedSigner)
    {
        if (!Authenticode.IsTrusted(file))
        {
            TryDelete(file);
            throw new InvalidOperationException("A assinatura digital do instalador não é válida. Nada foi instalado.");
        }
        string subject;
        try
        {
#pragma warning disable SYSLIB0057
            subject = X509Certificate.CreateFromSignedFile(file).Subject;
#pragma warning restore SYSLIB0057
        }
        catch (CryptographicException)
        {
            subject = "";
        }
        // Compara o nome comum (CN) do certificado, não um trecho qualquer do texto.
        bool match = subject.Equals($"CN={expectedSigner}", StringComparison.OrdinalIgnoreCase)
            || subject.StartsWith($"CN={expectedSigner},", StringComparison.OrdinalIgnoreCase)
            || subject.StartsWith($"CN=\"{expectedSigner}\",", StringComparison.OrdinalIgnoreCase);
        if (!match)
        {
            TryDelete(file);
            throw new InvalidOperationException($"O instalador não foi assinado por {expectedSigner}. Nada foi instalado.");
        }
    }

    // ---------------- Versões instaladas ----------------

    private static Version? InstalledDesktopRuntime(int major)
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "shared", "Microsoft.WindowsDesktop.App");
        if (!Directory.Exists(root)) return null;
        return Directory.GetDirectories(root)
            .Select(d => Version.TryParse(Path.GetFileName(d), out var v) ? v : null)
            .Where(v => v is not null && v.Major == major)
            .Max();
    }

    /// <summary>Versão de um programa pela lista "Aplicativos instalados" do Windows.</summary>
    private static Version? InstalledProgramVersion(string displayName)
    {
        Version? best = null;
        foreach (var path in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
        {
            using var key = Registry.LocalMachine.OpenSubKey(path);
            if (key is null) continue;
            foreach (var sub in key.GetSubKeyNames())
            {
                using var k = key.OpenSubKey(sub);
                if (k?.GetValue("DisplayName") is not string name || !name.Equals(displayName, StringComparison.OrdinalIgnoreCase)) continue;
                var v = ParseVersion(k.GetValue("DisplayVersion") as string);
                if (v is not null && (best is null || v > best)) best = v;
            }
        }
        return best;
    }

    // ---------------- Utilitários ----------------

    /// <summary>"v1.5.230.0" → 1.5.230; compara só major.minor.build.</summary>
    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var digits = new string(text.TrimStart('v', 'V').TakeWhile(ch => char.IsDigit(ch) || ch == '.').ToArray()).Trim('.');
        return Version.TryParse(digits.Contains('.') ? digits : digits + ".0", out var v) ? Normalize(v) : null;
    }

    public static Version Normalize(Version v) => new(v.Major, Math.Max(v.Minor, 0), Math.Max(v.Build, 0));

    private static async Task<JsonDocument> GetJson(string url)
    {
        using var resp = await Http.GetAsync(url);
        resp.EnsureSuccessStatusCode();
        await using var s = await resp.Content.ReadAsStreamAsync();
        return await JsonDocument.ParseAsync(s);
    }

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"PadBridge/{CurrentVersion}");
        return c;
    }

    private static string Friendly(Exception ex) => ex switch
    {
        HttpRequestException h when h.StatusCode is System.Net.HttpStatusCode.Forbidden => "Limite de consultas do GitHub; tente mais tarde",
        HttpRequestException or TaskCanceledException => "Sem conexão",
        _ => "Não foi possível verificar",
    };

    private static void TryDelete(string file)
    {
        try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Confere a assinatura digital (Authenticode) de um arquivo com o próprio Windows.</summary>
internal static class Authenticode
{
    public static bool IsTrusted(string file)
    {
        var fileInfo = new WINTRUST_FILE_INFO
        {
            cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
            pcwszFilePath = file,
        };
        IntPtr pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        try
        {
            Marshal.StructureToPtr(fileInfo, pFile, false);
            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = 2,            // WTD_UI_NONE
                fdwRevocationChecks = 0,   // WTD_REVOKE_NONE
                dwUnionChoice = 1,         // WTD_CHOICE_FILE
                pFile = pFile,
                dwStateAction = 0,
                dwProvFlags = 0x00000010,  // WTD_REVOCATION_CHECK_NONE
            };
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
            return WinVerifyTrust(IntPtr.Zero, ref action, ref data) == 0;
        }
        finally
        {
            Marshal.FreeHGlobal(pFile);
        }
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WINTRUST_DATA data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }
}
