using HostDesk.Core;
using System.Diagnostics;
using System.Text;

namespace HostDesk.Ssh;

public static class WslTools
{
    public static async Task<ServerResult> Run(WslOptions options,ServerPlan plan,CancellationToken token)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (options.Distribution == "") throw new InvalidDataException();
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"wsl.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in options.Arguments()) start.ArgumentList.Add(arg);
        start.ArgumentList.Add("--exec");
        start.ArgumentList.Add("/bin/sh");
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(plan.Command);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(plan.Changes ? 60 : 25));
        var stop = timeout.Token;
        stop.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new IOException("noWsl");
        using var cancel = stop.Register(() =>
        {
            try { process.Kill(); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        });
        try
        {
            var stdout = ServerTools.Drain(process.StandardOutput.BaseStream,plan.Log ? 512*1024 : 4*1024*1024,stop);
            var stderr = ServerTools.Drain(process.StandardError.BaseStream,65536,stop);
            using (var input = process.StandardInput)
            {
                if (plan.Input != null) await input.BaseStream.WriteAsync(Encoding.UTF8.GetBytes(plan.Input),stop);
            }
            await Task.WhenAll(process.WaitForExitAsync(stop),stdout,stderr);
            stop.ThrowIfCancellationRequested();
            return ServerTools.Result(plan,process.ExitCode,await stdout,(await stderr).Text);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new TimeoutException(); }
        finally
        {
            if (!process.HasExited) timeout.Cancel();
        }
    }
}
