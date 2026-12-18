[CmdletBinding()]
param([switch]$Run)
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path -Parent $PSScriptRoot)
if (![Environment]::Is64BitOperatingSystem) { throw 'Windows x64 required.' }
foreach ($tool in 'dotnet','node','npm.cmd') {
    if (!(Get-Command $tool -ErrorAction SilentlyContinue)) {
        throw "Missing $tool. Install the prerequisites in README.md and reopen PowerShell."
    }
}
function Invoke-HostDeskStep {
    param([string]$Command, [string[]]$Arguments)
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Command failed ($LASTEXITCODE)." }
}
Invoke-HostDeskStep dotnet @('--version')
Invoke-HostDeskStep npm.cmd @('ci','--ignore-scripts')
Invoke-HostDeskStep npm.cmd @('run','assets')
Invoke-HostDeskStep npm.cmd @('test')
Invoke-HostDeskStep dotnet @('restore','--locked-mode')
Invoke-HostDeskStep dotnet @('build','-c','Release','--no-restore')
Invoke-HostDeskStep dotnet @('test','tests/HostDesk.Tests','-c','Release','--no-build','--filter','FullyQualifiedName!~ConnectionTests')
Invoke-HostDeskStep dotnet @('publish','src/HostDesk.App','-c','Release','--no-build','--no-restore','-o','artifacts/app')
& (Join-Path $PSScriptRoot "bundle-webview2.ps1") -PublishDirectory artifacts/app
Invoke-HostDeskStep node @('scripts/check-package.mjs','artifacts/app')
$exe = (Resolve-Path 'artifacts/app/HostDesk.App.exe').Path
Write-Host "HostDesk: $exe"
if ($Run) { Start-Process -FilePath $exe }
