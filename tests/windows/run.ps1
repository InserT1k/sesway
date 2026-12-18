$ErrorActionPreference = 'Stop'
# Publish the smoke variant like a release, so the test runs the same single-file layout.
dotnet publish src/Sesway.App --no-restore -c Release -p:WindowsSmoke=true -o artifacts/native-test
if ($LASTEXITCODE) { throw 'Smoke build failed' }
Remove-Item -LiteralPath 'artifacts/native-test/WebView2Runtime' -Recurse -Force -ErrorAction SilentlyContinue
Copy-Item -LiteralPath 'artifacts/app/WebView2Runtime' -Destination 'artifacts/native-test/WebView2Runtime' -Recurse
Copy-Item -LiteralPath 'artifacts/app/webview2-runtime.json' -Destination 'artifacts/native-test/'
$process = Start-Process -FilePath 'artifacts/native-test/Sesway.App.exe' -PassThru
if (!$process.WaitForExit(240000)) {
    $process.Kill()
    Write-Host "::error::Native smoke timed out"
    throw 'Smoke timeout'
}
if (Test-Path 'artifacts/smoke/rdp-prompt.txt') {
    Write-Host "::notice::$(Get-Content artifacts/smoke/rdp-prompt.txt -TotalCount 1)"
}
if (Test-Path 'artifacts/smoke/rdp-trust.txt') {
    Get-Content artifacts/smoke/rdp-trust.txt | ForEach-Object { Write-Host "::notice::$_" }
}
if ($process.ExitCode -ne 0 -or !(Test-Path 'artifacts/smoke/passed.txt')) {
    if (Test-Path 'artifacts/smoke/error.txt') { Write-Host "::error::$(Get-Content artifacts/smoke/error.txt -TotalCount 1)" }
    throw 'Native Windows smoke failed'
}
