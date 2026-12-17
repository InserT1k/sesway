using System.IO;
using System.Text;
using HostDesk.Core;

namespace HostDesk.App;

internal sealed class SessionCapture
{
    private readonly SemaphoreSlim gate = new(1);
    private FileStream? file;
    private TerminalText? text;

    public async Task Start(string path, bool raw, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            if (file != null) throw new InvalidOperationException();
            file = new FileStream(path,FileMode.Create,FileAccess.Write,FileShare.Read,4096,FileOptions.Asynchronous);
            text = raw ? null : new TerminalText();
        }
        finally { gate.Release(); }
    }

    public async Task Write(byte[] bytes, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            if (file == null) return;
            var data = text == null ? bytes : Encoding.UTF8.GetBytes(text.Extract(bytes));
            if (file.Position + data.Length > 128 * 1024 * 1024) throw new IOException("tooLarge");
            await file.WriteAsync(data,token);
        }
        finally { gate.Release(); }
    }

    public async Task Stop()
    {
        await gate.WaitAsync();
        try
        {
            var current = file;
            file = null;
            text = null;
            if (current != null) await current.DisposeAsync();
        }
        finally { gate.Release(); }
    }
}
