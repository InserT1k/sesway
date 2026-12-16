namespace HostDesk.Ssh;

public interface ITerminal : IDisposable
{
    string Algorithms { get; }
    RemoteFiles? Files { get; }
    Task Read(Func<byte[], Task> receive, CancellationToken token);
    void Write(string text);
    void Resize(uint columns, uint rows);
}
