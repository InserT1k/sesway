namespace Sesway.Core;

public sealed record PowerShellOptions(string Shell = "auto", string Folder = "", bool Remote = false,
    bool Ssl = true, string Authentication = "Default", string Configuration = "")
{
    public void Validate()
    {
        // "system" is the user's own shell on Linux and macOS; Windows treats it like "auto".
        if (Shell is not ("auto" or "pwsh" or "powershell" or "system")
            || Folder is null || Folder.Length > 1024 || Folder.Any(char.IsControl)
            || Authentication is not ("Default" or "Kerberos" or "Negotiate")
            || Configuration is null || Configuration.Length > 128
            || Configuration.Any(c => !char.IsAsciiLetterOrDigit(c) && !"_.-".Contains(c)))
            throw new InvalidDataException();
    }

    public string[] Arguments(Profile profile)
    {
        Validate();
        profile.Validate();
        if (!Remote) return ["-NoLogo"];
        var command = $"Enter-PSSession -ComputerName '{profile.Host}' -Port {profile.Port} -Authentication {Authentication}";
        if (Ssl) command += " -UseSSL";
        if (Configuration.Length > 0) command += $" -ConfigurationName '{Configuration}'";
        return ["-NoLogo", "-NoExit", "-Command",command];
    }
}
