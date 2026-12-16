$ErrorActionPreference = 'Stop'
dotnet build src/HostDesk.App --no-restore -c Release -p:WindowsSmoke=true
if ($LASTEXITCODE) { throw 'Smoke build failed' }
$process = Start-Process -FilePath 'src/HostDesk.App/bin/Release/net10.0-windows/win-x64/HostDesk.App.exe' -PassThru
if (!$process.WaitForExit(90000)) {
    $process.Kill()
    Write-Host "::error::Native smoke timed out"
    throw 'Smoke timeout'
}
if ($process.ExitCode -ne 0 -or !(Test-Path 'artifacts/smoke/passed.txt')) {
    if (Test-Path 'artifacts/smoke/error.txt') { Write-Host "::error::$(Get-Content artifacts/smoke/error.txt -TotalCount 1)" }
    throw 'Native Windows smoke failed'
}
