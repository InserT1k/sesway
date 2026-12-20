namespace Sesway.Core;

// A VNC desktop shown in a Sesway tab. The password is typed for each connection and never saved.
public sealed record Vnc(bool ViewOnly = false, bool Clipboard = false, string Scale = "fit", string Quality = "auto")
{
    public void Validate()
    {
        if (Scale is not ("fit" or "resize" or "none") || Quality is not ("auto" or "high" or "low"))
            throw new InvalidDataException();
    }
}
