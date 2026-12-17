namespace HostDesk.Core;

public sealed record Rdp(string Domain = "", string Gateway = "", string Screen = "full",
    int Width = 1280, int Height = 800, bool Clipboard = false, bool Drives = false, bool Admin = false, bool External = false)
{
    public void Validate()
    {
        if (Domain is null || Domain.Length > 255 || Domain.Any(c => !char.IsLetterOrDigit(c) && !"._-".Contains(c))
            || Gateway is null || Gateway != "" && Uri.CheckHostName(Gateway) == UriHostNameType.Unknown
            || Screen is not ("full" or "window" or "multi")
            || Width is < 200 or > 8192 || Height is < 200 or > 8192)
            throw new InvalidDataException();
    }

    public string Render(Profile profile)
    {
        profile.Validate();
        Validate();
        var address = profile.Host.Contains(':') ? $"[{profile.Host}]" : profile.Host;
        var user = Domain == "" ? profile.User : Domain + "\\" + profile.User;
        return string.Join("\r\n",
            $"full address:s:{address}:{profile.Port}",
            $"username:s:{user}",
            $"gatewayhostname:s:{Gateway}",
            $"gatewayusagemethod:i:{(Gateway == "" ? 0 : 1)}",
            $"screen mode id:i:{(Screen == "window" ? 1 : 2)}",
            $"use multimon:i:{(MultiMonitor ? 1 : 0)}",
            $"desktopwidth:i:{Width}",
            $"desktopheight:i:{Height}",
            $"redirectclipboard:i:{(Clipboard ? 1 : 0)}",
            $"drivestoredirect:s:{(Drives ? "*" : "")}",
            $"administrative session:i:{(Admin ? 1 : 0)}",
            "prompt for credentials:i:1", "authentication level:i:1", "");
    }

    private bool MultiMonitor => Screen == "multi";
}
