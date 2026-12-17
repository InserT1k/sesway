$ErrorActionPreference = 'Stop'
Get-ChildItem -LiteralPath "Registry::HKEY_CLASSES_ROOT\CLSID" -ErrorAction SilentlyContinue | Where-Object { $_.GetValue("") -match "RDP Client Control" } | ForEach-Object { Write-Host "::notice::$($_.PSChildName) $($_.GetValue(""))" }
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
