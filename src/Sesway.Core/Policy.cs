namespace Sesway.Core;

public sealed record Policy(bool DisableProfiles = false, bool DisableRdp = false,
    bool DisablePowerShell = false, bool DisableTools = false,
    bool DisableLegacy = false, bool ForcePasteConfirmation = false, bool DisableUpdates = false, bool DisablePasswordSaving = false, bool DisableWsl = false, bool DisableVnc = false)
{
    public static Policy Resolve(Dictionary<string,bool> file, Dictionary<string,bool> registry)
    {
        bool Flag(string key) => registry.GetValueOrDefault(key,file.GetValueOrDefault(key));
        return new(Flag(nameof(DisableProfiles)),Flag(nameof(DisableRdp)),
            Flag(nameof(DisablePowerShell)),Flag(nameof(DisableTools)),Flag(nameof(DisableLegacy)),
            Flag(nameof(ForcePasteConfirmation)),Flag(nameof(DisableUpdates)),Flag(nameof(DisablePasswordSaving)),Flag(nameof(DisableWsl)),Flag(nameof(DisableVnc)));
    }

    public void Check(string operation, Profile? profile = null)
    {
        if (DisableProfiles && operation is "backupSettings" or "restoreSettings" or "save" or "import" or "remove" or "folder" ||
            DisablePasswordSaving && operation is "saveSecret" or "copySecret" ||
            DisableRdp && operation == "rdp" ||
            DisableVnc && operation == "vnc" ||
            DisableTools && operation is "check" or "server" or "localResources" or "linuxScript" or "catalog" or "probe" or "alert" or "databasePorts" or "tunnel" or "podForward" ||
            DisableUpdates && operation is "offlineUpdate" or "releaseCheck" or "openRelease" ||
            DisableLegacy && operation == "connect" && profile?.Legacy == true ||
            DisableWsl && (operation == "wslList" || operation == "connect" && profile?.Wsl != null) ||
            DisablePowerShell && (operation == "elevate" || operation == "connect" && profile?.PowerShell != null))
            throw new UnauthorizedAccessException("managed");
    }
}
