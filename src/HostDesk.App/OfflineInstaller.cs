using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;

namespace HostDesk.App;

internal static class OfflineInstaller
{
    // Run in a separate unelevated process. Windows Installer handles its own elevation.
    // Keep the verified file open without write/delete sharing through the installer exit.
    private const string Script = """
        $ErrorActionPreference = 'Stop'
        $reader = $null
        $staged = $env:HOSTDESK_UPDATE_STAGE
        $started = $false
        $phase = 'self'
        function Announce($data) {
          [Console]::Out.WriteLine(($data | ConvertTo-Json -Compress))
          [Console]::Out.Flush()
        }
        function Property($db,$name) {
          $query = 'SELECT {0}Value{0} FROM {0}Property{0} WHERE {0}Property{0} = ''{1}''' -f ([char]96),$name
          $view = $db.OpenView($query)
          try {
            [void]$view.Execute()
            $record = $view.Fetch()
            if ($null -eq $record) { throw 'Missing Windows Installer property.' }
            return $record.GetType().InvokeMember('StringData',[Reflection.BindingFlags]::GetProperty,$null,$record,@(1))
          } finally { [void]$view.Close() }
        }
        try {
          $expected = Get-AuthenticodeSignature -LiteralPath $env:HOSTDESK_UPDATE_EXE
          if ($expected.Status -ne 'Valid') { Announce @{ error='updateSigned' }; exit 1 }
          $phase = 'stage'
          $source = Get-Item -LiteralPath $env:HOSTDESK_UPDATE_SOURCE
          if ($source.Extension -ine '.msi' -or $source.Length -gt 1073741824 -or $source.PSIsContainer) {
            Announce @{ error='invalid' }; exit 1
          }
          $inputFile = [IO.File]::OpenRead($source.FullName)
          try {
            if ($inputFile.Length -gt 1073741824) { throw 'Package too large.' }
            $copy = [IO.File]::Open($staged,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
            try { $inputFile.CopyTo($copy) } finally { $copy.Dispose() }
          } finally { $inputFile.Dispose() }
          $reader = [IO.File]::OpenRead($staged)
          $phase = 'signature'
          $actual = Get-AuthenticodeSignature -LiteralPath $staged
          if ($actual.Status -ne 'Valid' -or $actual.SignerCertificate.Thumbprint -ne $expected.SignerCertificate.Thumbprint) {
            Announce @{ error='updateSigned' }; exit 1
          }
          $phase = 'msi'
          $installer = New-Object -ComObject WindowsInstaller.Installer
          $db = $installer.OpenDatabase($staged,0)
          $family = Property $db 'UpgradeCode'
          $version = Property $db 'ProductVersion'
          [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($db)
          [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($installer)
          $upgradeCode = [guid]::Empty
          $candidate = $null
          $running = [version]$env:HOSTDESK_UPDATE_VERSION
          if (![guid]::TryParse([string]$family,[ref]$upgradeCode) -or
              $upgradeCode -ne [guid]'D972777D-D1C1-41BC-A542-F4CC06682622' -or
              ![version]::TryParse([string]$version,[ref]$candidate) -or
              $candidate.Revision -gt 0 -or $candidate.Build -lt 0 -or $candidate -le $running) {
            $detail = 'UpgradeCode={0}; ProductVersion={1}; Running={2}' -f $upgradeCode,$candidate,$running
            Announce @{ error='updateVersion'; phase='msi'; code=$detail }; exit 1
          }
          $version = $candidate.ToString(3)
          $phase = 'ready'
          $parent = Get-Process -Id ([int]$env:HOSTDESK_UPDATE_PID)
          $null = $parent.Handle
          $publisher = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($actual.SignerCertificate.Subject))
          Announce @{ version=$version; publisher=$publisher }
          if ([Console]::ReadLine() -ne 'install') { exit 0 }
          if (!$parent.WaitForExit(30000)) { exit 1 }
          $started = $true
          $args = '/i "' + $staged + '" /norestart'
          $process = Start-Process -FilePath (Join-Path $env:SystemRoot 'System32\msiexec.exe') -ArgumentList $args -PassThru -Wait
          $result = if ($process.ExitCode -in @(0,3010)) { 'success' } else { 'updateFailed' }
          $line = @{ utc=[DateTimeOffset]::UtcNow.ToString('O'); operation='updateInstall'; status=$result } | ConvertTo-Json -Compress
          Add-Content -LiteralPath $env:HOSTDESK_UPDATE_LOG -Value $line -Encoding UTF8
        } catch {
          if (!$started) { Announce @{ error='updateFailed'; phase=$phase; code=$_.Exception.GetType().Name } }
          exit 1
        } finally {
          if ($reader) { $reader.Dispose() }
          if ([IO.File]::Exists($staged)) { [IO.File]::Delete($staged) }
        }
        """;

    public static async Task<bool> Prepare(string source, string local,
        Func<string,string,Task<bool>> confirm, CancellationToken token)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException();
        // Release builds carry an embedded signature. Presence alone does not establish trust.
        using (var image = new PEReader(File.OpenRead(executable)))
            if (image.PEHeaders.PEHeader?.CertificateTableDirectory.Size is not > 0)
                throw new IOException("updateSigned");
        var version = Assembly.GetExecutingAssembly().GetName().Version ?? throw new InvalidOperationException();
        var powershell = Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe");
        var stage = Path.Combine(local,Guid.NewGuid() + ".msi");
        var processInfo = new ProcessStartInfo(powershell)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardInput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            ArgumentList = { "-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand",
                Convert.ToBase64String(Encoding.Unicode.GetBytes(Script)) }
        };
        processInfo.Environment["PSModulePath"] = Path.Combine(Path.GetDirectoryName(powershell)!,"Modules");
        processInfo.Environment["HOSTDESK_UPDATE_STAGE"] = stage;
        processInfo.Environment["HOSTDESK_UPDATE_SOURCE"] = source;
        processInfo.Environment["HOSTDESK_UPDATE_EXE"] = executable;
        processInfo.Environment["HOSTDESK_UPDATE_VERSION"] = version.ToString(3);
        processInfo.Environment["HOSTDESK_UPDATE_PID"] = Environment.ProcessId.ToString();
        processInfo.Environment["HOSTDESK_UPDATE_LOG"] = Path.Combine(local,"events.jsonl");
        using var process = Process.Start(processInfo) ?? throw new IOException("updateFailed");
        var stderr = process.StandardError.ReadToEndAsync();
        bool committed = false;
        try
        {
            string? answer;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(TimeSpan.FromMinutes(3));
                answer = await process.StandardOutput.ReadLineAsync(timeout.Token);
            }
            if (answer == null)
            {
                var failure = new IOException("updateFailed");
#if WINDOWS_SMOKE
                var diagnostic = await stderr;
                var summary = string.Join(" ",diagnostic.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
                failure.Data["verification"] = summary[..Math.Min(300,summary.Length)];
#endif
                throw failure;
            }
            using var report = JsonDocument.Parse(answer);
            if (report.RootElement.TryGetProperty("error",out var error))
            {
                var reason = new IOException(error.GetString());
#if WINDOWS_SMOKE
                if (report.RootElement.TryGetProperty("phase",out var phase))
                    reason.Data["verification"] = phase.GetString() + " " + report.RootElement.GetProperty("code").GetString();
#endif
                throw reason;
            }
            var packageVersion = report.RootElement.GetProperty("version").GetString()!;
            var encodedPublisher = report.RootElement.GetProperty("publisher").GetString()!;
            var publisher = Encoding.UTF8.GetString(Convert.FromBase64String(encodedPublisher));
            if (!await confirm(packageVersion,publisher)) return false;
            token.ThrowIfCancellationRequested();
            await process.StandardInput.WriteLineAsync("install");
            committed = true;
            return true;
        }
        finally
        {
            try { process.StandardInput.Close(); }
            catch (IOException) when (!committed) { /* The verifier can close the pipe on refusal. */ }
            if (!committed)
            {
                process.WaitForExit(2000);
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree:true);
                    process.WaitForExit(2000);
                }
                File.Delete(stage);
            }
        }
    }
}
