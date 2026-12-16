using System.Security.Cryptography;
using HostDesk.Ssh;
using System.Diagnostics;
using System.IO;
using System.Text;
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
    public HostDesk.Ssh.ITerminal StartShell(HostDesk.Core.Profile profile, uint cols, uint rows) =>
        new ConPty(profile, cols, rows);

    public KeyVault Vault { get; } = new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HostDesk", "Keys"),
        bytes => ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser),
        bytes => ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser));

    public async Task Generate(string path, string algorithm, string comment)
    {
        if (File.Exists(path) || File.Exists(path + ".pub")) throw new IOException("exists");
        if (algorithm is not ("ed25519" or "3072" or "4096") || comment.Any(char.IsControl))
            throw new InvalidDataException();
        var executable = Path.Combine(Environment.SystemDirectory,"OpenSSH","ssh-keygen.exe");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = true,
            ArgumentList = { "-o", "-a", "64", "-f", path, "-C", comment, "-t", algorithm == "ed25519" ? "ed25519" : "rsa" }
        };
        if (algorithm != "ed25519")
        {
            start.ArgumentList.Add("-b");
            start.ArgumentList.Add(algorithm);
        }
        using var process = Process.Start(start) ?? throw new IOException();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new IOException();
    }

    public void LaunchRdp(string content)
    {
        var client = Path.Combine(Environment.SystemDirectory, "mstsc.exe");
        if (!File.Exists(client)) throw new FileNotFoundException(null, "mstsc.exe");
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HostDesk");
        var temporary = Path.Combine(folder, Guid.NewGuid() + ".rdp");
        var started = false;
        try
        {
            File.WriteAllText(temporary, content, Encoding.Unicode);
            using var process = Process.Start(new ProcessStartInfo(client)
            {
                UseShellExecute = false, ArgumentList = { temporary }
            }) ?? throw new IOException();
            started = true;
            try { process.WaitForInputIdle(10000); }
            catch (InvalidOperationException) { /* The client may already have exited. */ }
        }
        finally
        {
            if (started) Thread.Sleep(500);
            File.Delete(temporary);
        }
    }

    public void Copy(string text) => Clipboard.SetText(text);
}
