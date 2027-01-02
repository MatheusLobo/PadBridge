using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;
using PadBridge.Core;

namespace PadBridge.App;

/// <summary>
/// "Pedir administrador só uma vez": uma tarefa agendada com privilégios mais altos que roda no logon.
/// Criar a tarefa exige um único prompt do UAC; depois, abrir o app (logon ou atalho) não pede mais nada.
/// </summary>
public static class StartupTask
{
    public const string TaskName = "PadBridge";

    public static bool IsElevated { get; } =
        new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    public static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "PadBridge.exe");

    public static bool Exists() => Schtasks($"/Query /TN \"{TaskName}\"").ok;

    /// <summary>Dispara a tarefa (sem UAC). Retorna false se ela não existir.</summary>
    public static bool Run() => Schtasks($"/Run /TN \"{TaskName}\"").ok;

    /// <summary>Cria ou atualiza a tarefa. Precisa estar elevado.</summary>
    public static bool Create()
    {
        var user = WindowsIdentity.GetCurrent().Name;
        var xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>Inicia o PadBridge na bandeja ao entrar no Windows, com permissão para controlar o HidHide.</Description>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{SecurityElement.Escape(user)}</UserId>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{SecurityElement.Escape(user)}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>false</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <IdleSettings>
                  <StopOnIdleEnd>false</StopOnIdleEnd>
                  <RestartOnIdle>false</RestartOnIdle>
                </IdleSettings>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <RunOnlyIfIdle>false</RunOnlyIfIdle>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>5</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>"{SecurityElement.Escape(ExePath)}"</Command>
                  <Arguments>--tray</Arguments>
                </Exec>
              </Actions>
            </Task>
            """;
        var file = Path.Combine(Path.GetTempPath(), "padbridge_task.xml");
        File.WriteAllText(file, xml, Encoding.Unicode);
        try
        {
            var (ok, output) = Schtasks($"/Create /TN \"{TaskName}\" /XML \"{file}\" /F");
            Log.Info(ok ? "Tarefa de inicialização criada." : "Falha ao criar tarefa: " + output);
            return ok;
        }
        finally
        {
            try { File.Delete(file); } catch (IOException) { }
        }
    }

    /// <summary>Se a tarefa aponta para outro exe (app instalado ou movido), recria apontando para este.</summary>
    public static void EnsurePointsHere()
    {
        var (ok, xml) = Schtasks($"/Query /TN \"{TaskName}\" /XML");
        if (!ok) return;
        if (xml.Contains(SecurityElement.Escape(ExePath), StringComparison.OrdinalIgnoreCase)) return;
        Log.Info("A tarefa de inicialização apontava para outro exe; atualizando.");
        Create();
    }

    public static bool Delete()
    {
        var (ok, output) = Schtasks($"/Delete /TN \"{TaskName}\" /F");
        Log.Info(ok ? "Tarefa de inicialização removida." : "Falha ao remover tarefa: " + output);
        return ok;
    }

    /// <summary>Abre o próprio exe como administrador (mostra o prompt do UAC). False se o usuário cancelar.</summary>
    public static bool RelaunchElevated(string args)
    {
        try
        {
            Process.Start(new ProcessStartInfo(ExePath, args) { UseShellExecute = true, Verb = "runas" });
            return true;
        }
        catch (Win32Exception)
        {
            return false; // usuário cancelou o UAC
        }
    }

    private static (bool ok, string output) Schtasks(string args)
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit(10_000);
            return (p.ExitCode == 0, output.Trim());
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}
