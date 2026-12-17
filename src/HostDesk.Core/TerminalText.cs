using System.Text;

namespace HostDesk.Core;

public sealed class TerminalText
{
    private enum Mode { Text, Escape, Intermediate, Sequence, ControlString, ControlEnd }
    private readonly Decoder decoder = Encoding.UTF8.GetDecoder();
    private Mode mode;

    public string Extract(ReadOnlySpan<byte> bytes)
    {
        var decoded = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
        int count = decoder.GetChars(bytes,decoded,flush:false);
        var output = new StringBuilder(count);
        foreach (char c in decoded.AsSpan(0,count))
        {
            switch (mode)
            {
                case Mode.Text:
                    if (c == '\x1b') mode = Mode.Escape;
                    else if (c == '\x9b') mode = Mode.Sequence;
                    else if (c is '\x90' or '\x98' or '\x9d' or '\x9e' or '\x9f') mode = Mode.ControlString;
                    else if (c is '\n' or '\t' || !char.IsControl(c)) output.Append(c);
                    break;
                case Mode.Escape:
                    mode = c switch
                    {
                        '[' => Mode.Sequence,
                        ']' or 'P' or 'X' or '^' or '_' => Mode.ControlString,
                        >= ' ' and <= '/' => Mode.Intermediate,
                        '\x1b' => Mode.Escape,
                        _ => Mode.Text
                    };
                    break;
                case Mode.Intermediate:
                    if (c is >= '0' and <= '~') mode = Mode.Text;
                    else if (c == '\x1b') mode = Mode.Escape;
                    break;
                case Mode.Sequence:
                    if (c is >= '@' and <= '~' or '\x18' or '\x1a') mode = Mode.Text;
                    else if (c == '\x1b') mode = Mode.Escape;
                    break;
                case Mode.ControlString:
                    if (c is '\a' or '\x9c' or '\x18' or '\x1a') mode = Mode.Text;
                    else if (c == '\x1b') mode = Mode.ControlEnd;
                    break;
                case Mode.ControlEnd:
                    mode = c is '\\' or '\x9c' ? Mode.Text : c == '\x1b' ? Mode.ControlEnd : Mode.ControlString;
                    break;
            }
        }
        return output.ToString();
    }
}
