namespace Sesway.Core;

public sealed record Rdp(string Domain = "", string Gateway = "", string Screen = "full",
    int Width = 1280, int Height = 800, bool Clipboard = false, bool Drives = false, bool Admin = false, bool External = false,
    bool ServerSignIn = false)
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

    // Name under HKCU\Software\Microsoft\Terminal Server Client\Servers where the Windows
    // client keeps the SHA-256 of a certificate accepted with "Don't ask me again".
    // The Windows client uses the host name alone, whatever the port.
    public static string WindowsServerKey(string host)
    {
        var name = host.Trim().ToLowerInvariant();
        if (name.Length == 0 || name.Length > 255 || name.Any(c => char.IsControl(c) || c is '\\' or '/' or '*' or '?'))
            throw new InvalidDataException();
        return name;
    }
}

// Bind the control's authentication policy to the origin and destination of
// this credential. A failed strict attempt must never replay it in warning mode.
// Verified: Sesway confirmed a certificate that Windows also trusts, so Windows checks strictly.
// Guarded: Sesway confirmed a private certificate and recorded it for the Windows client.
// Windows honours that record only in warning mode (level 2), so the embedded client
// treats any Windows certificate warning as a refusal and never shows it.
public sealed class RdpCredential
{
    private RdpCredential(string password,bool fromVault,bool remember,bool verified,bool guarded,bool credSsp = true)
    {
        Password = password;
        CredSsp = credSsp;
        Remember = remember;
        Guarded = guarded;
        AuthenticationLevel = guarded ? 2u : fromVault || remember || verified ? Rdp.RequireAuthentication : 2u;
    }

    public string Password { get; }
    public bool Remember { get; }
    public bool Guarded { get; }
    public uint AuthenticationLevel { get; }
    // Off only when the password is typed on the server's own sign-in screen. The server
    // must then accept connections without Network Level Authentication.
    public bool CredSsp { get; }

    public static RdpCredential Stored(string password,bool guarded = false) => new(password,true,false,true,guarded);
    public static RdpCredential Entered(string password,bool remember,bool once,bool verified = false,bool guarded = false) =>
        new(password,false,remember && !once && password.Length > 0,verified,guarded);
    public static RdpCredential OnServer(bool verified = false,bool guarded = false) => new("",false,false,verified,guarded,false);
}
