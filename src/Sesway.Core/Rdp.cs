namespace Sesway.Core;

public sealed record Rdp(string Domain = "", string Gateway = "", string Screen = "full",
    int Width = 1280, int Height = 800, bool Clipboard = false, bool Drives = false, bool Admin = false, bool External = false)
{
    // mstsc and any sign-in involving the vault require successful server authentication.
    public const uint RequireAuthentication = 1;
    public void Validate()
    {
        if (Domain is null || Domain.Length > 255 || Domain.Any(c => !char.IsLetterOrDigit(c) && !"._-".Contains(c))
            || Gateway is null || Gateway != "" && Uri.CheckHostName(Gateway) == UriHostNameType.Unknown
            || Screen is not ("full" or "window" or "multi")
            || Width is < 200 or > 8192 || Height is < 200 or > 8192)
            throw new InvalidDataException();
    }

    public (string Domain,string User) Identity(string value)
    {
        var user = value.Trim();
        var parts = user.Split('\\');
        if (parts.Length>2 || parts.Any(string.IsNullOrWhiteSpace)) throw new InvalidDataException();
        if (parts.Length==2)
        {
            if (Domain.Length>0 && !Domain.Equals(parts[0],StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            return (parts[0],parts[1]);
        }
        if (user.Contains('@')) return ("",user);
        return (Domain,user);
    }

    public string Render(Profile profile)
    {
        profile.Validate();
        Validate();
        var address = profile.Host.Contains(':') ? $"[{profile.Host}]" : profile.Host;
        var identity = Identity(profile.User);
        var user = identity.Domain == "" ? identity.User : identity.Domain + "\\" + identity.User;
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
            "prompt for credentials:i:1", "enablecredsspsupport:i:1", $"authentication level:i:{RequireAuthentication}", "");
    }

    private bool MultiMonitor => Screen == "multi";

    // Name under HKCU\Software\Microsoft\Terminal Server Client\Servers that the Windows
    // client consults for a certificate the user already accepted for this server.
    public static string WindowsServerKey(string host,int port)
    {
        var name = host.Trim().ToLowerInvariant();
        if (name.Length == 0 || name.Length > 255 || name.Any(c => char.IsControl(c) || c is '\\' or '/' or '*' or '?'))
            throw new InvalidDataException();
        return port == 3389 ? name : (name.Contains(':') ? $"[{name}]" : name) + ":" + port;
    }
}

// Bind the control's authentication policy to the origin and destination of
// this credential. A failed strict attempt must never replay it in warning mode.
// A certificate that Sesway verified itself (trusted chain or a confirmed fingerprint
// handed to the Windows client) also runs in strict mode, so Windows never asks again.
public sealed class RdpCredential
{
    private RdpCredential(string password,bool fromVault,bool remember,bool verified)
    {
        Password = password;
        Remember = remember;
        AuthenticationLevel = fromVault || remember || verified ? Rdp.RequireAuthentication : 2u;
    }

    public string Password { get; }
    public bool Remember { get; }
    public uint AuthenticationLevel { get; }

    public static RdpCredential Stored(string password) => new(password,true,false,true);
    public static RdpCredential Entered(string password,bool remember,bool once,bool verified = false) =>
        new(password,false,remember && !once && password.Length > 0,verified);
}
