using HostDesk.Core;
using Microsoft.Win32;
using System.IO;

namespace HostDesk.App;

internal static class WslDiscovery
{
    // Enumerate registrations for this Windows user without booting a distribution
    // or triggering the installation prompt of a wsl.exe stub.
    public static WslCatalog Read()
    {
        if (!File.Exists(Path.Combine(Environment.SystemDirectory,"wsl.exe"))) return new(false,[],"");
        using var root = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss");
        if (root == null) return new(true,[],"");
        var selected = root.GetValue("DefaultDistribution") as string;
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        string defaultName = "";
        foreach (var id in root.GetSubKeyNames())
        {
            if (!Guid.TryParse(id,out _)) continue;
            using var key = root.OpenSubKey(id);
            if (key?.GetValue("DistributionName",null,RegistryValueOptions.DoNotExpandEnvironmentNames) is not string name ||
                !WslOptions.ValidDistribution(name)) continue;
            names.Add(name);
            if (id.Equals(selected,StringComparison.OrdinalIgnoreCase)) defaultName = name;
        }
        if (defaultName == "" && names.Count == 1) defaultName = names.First();
        return new(true,names.ToArray(),defaultName);
    }
}
