namespace HostDesk.Core;

public sealed record Policy(bool DisableProfiles = false, bool DisableRdp = false,
    bool DisablePowerShell = false, bool DisableTools = false)
{
    public static Policy Resolve(Dictionary<string,bool> file, Dictionary<string,bool> registry)
    {
        bool Flag(string key) => registry.GetValueOrDefault(key,file.GetValueOrDefault(key));
        return new(Flag(nameof(DisableProfiles)),Flag(nameof(DisableRdp)),
            Flag(nameof(DisablePowerShell)),Flag(nameof(DisableTools)));
    }

    public void Check(string operation, Profile? profile = null)
    {
        if (DisableProfiles && operation is "save" or "import" or "remove" ||
            DisableRdp && operation == "rdp" ||
            DisableTools && operation == "check" ||
            DisablePowerShell && (operation == "elevate" || operation == "connect" && profile?.PowerShell != null))
            throw new UnauthorizedAccessException("managed");
    }
}
