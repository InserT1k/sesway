$ErrorActionPreference = 'Stop'
try {
    $root = [Microsoft.Win32.Registry]::ClassesRoot.OpenSubKey('CLSID')
    foreach ($id in $root.GetSubKeyNames()) {
        try {
            $entry = $root.OpenSubKey($id)
            $title = $entry.GetValue('')
            if ($title -match 'RDP Client Control') { Write-Host "::notice::$id $title" }
            $entry.Dispose()
        } catch { continue }
    }
} catch { Write-Host "::notice::RDP registration lookup unavailable." }
dotnet build src/HostDesk.App --no-restore -c Release -p:WindowsSmoke=true -o artifacts/native-test
if ($LASTEXITCODE) { throw 'Smoke build failed' }
Copy-Item -LiteralPath 'artifacts/app/WebView2Runtime' -Destination 'artifacts/native-test/WebView2Runtime' -Recurse
Copy-Item -LiteralPath 'artifacts/app/webview2-runtime.json' -Destination 'artifacts/native-test/'
$process = Start-Process -FilePath 'artifacts/native-test/HostDesk.App.exe' -PassThru
if (!$process.WaitForExit(90000)) {
    $process.Kill()
    Write-Host "::error::Native smoke timed out"
    throw 'Smoke timeout'
}
if ($process.ExitCode -ne 0 -or !(Test-Path 'artifacts/smoke/passed.txt')) {
    if (Test-Path 'artifacts/smoke/error.txt') { Write-Host "::error::$(Get-Content artifacts/smoke/error.txt -TotalCount 1)" }
    throw 'Native Windows smoke failed'
}
