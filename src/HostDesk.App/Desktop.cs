using System.Windows;
using Microsoft.Win32;

namespace HostDesk.App;

internal sealed class Desktop(Window window) : IDesktop
{
    private string Pick(FileDialog dialog) =>
        dialog.ShowDialog(window) == true ? dialog.FileName : throw new OperationCanceledException();

    public string OpenFile() => Pick(new OpenFileDialog());
    public string SaveFile(string name) => Pick(new SaveFileDialog { FileName = name, OverwritePrompt = true });
    public string ReadClipboard() => Clipboard.GetText();
    public void Copy(string text) => Clipboard.SetText(text);
}
