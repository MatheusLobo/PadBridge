using PadBridge.Core.Mapping;

namespace PadBridge.Mapping;

/// <summary>Escolhe o perfil a partir do programa em primeiro plano.</summary>
public static class AutoProfiles
{
    /// <summary>Normaliza "C:\Jogos\Cemu.EXE" ou "Cemu" para "cemu.exe".</summary>
    public static string Normalize(string exeOrPath)
    {
        var name = Path.GetFileName(exeOrPath.Trim().Trim('"')).ToLowerInvariant();
        return name.EndsWith(".exe", StringComparison.Ordinal) ? name : name + ".exe";
    }

    /// <summary>Perfil associado ao programa, ou null se nenhum perfil o lista.</summary>
    public static Profile? Match(IEnumerable<Profile> profiles, string exe)
    {
        if (string.IsNullOrWhiteSpace(exe)) return null;
        var key = Normalize(exe);
        return profiles.FirstOrDefault(p => p.Apps.Any(a => Normalize(a) == key));
    }

    /// <summary>
    /// Perfil que deve ficar ativo: o do programa, se houver; senão o escolhido pelo usuário.
    /// </summary>
    public static Profile Resolve(IEnumerable<Profile> profiles, string exe, Profile manual) =>
        Match(profiles, exe) ?? manual;
}
