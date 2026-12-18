[CmdletBinding()]
param([switch]$Run)
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path -Parent $PSScriptRoot)
if (![Environment]::Is64BitOperatingSystem) { throw 'Windows x64 required.' }
foreach ($tool in 'dotnet','node','npm.cmd') {
    if (!(Get-Command $tool -ErrorAction SilentlyContinue)) {
        throw "Missing $tool. Install the prerequisites in CONTRIBUTING.md and reopen PowerShell."
    }
}
function Invoke-SeswayStep {
    param([string]$Command, [string[]]$Arguments)
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Command failed ($LASTEXITCODE)." }
}
Invoke-SeswayStep dotnet @('--version')
Invoke-SeswayStep npm.cmd @('ci','--ignore-scripts')
Invoke-SeswayStep npm.cmd @('run','assets')
Invoke-SeswayStep npm.cmd @('test')
Invoke-SeswayStep dotnet @('restore','--locked-mode')
Invoke-SeswayStep dotnet @('build','-c','Release','--no-restore')
Invoke-SeswayStep dotnet @('test','tests/Sesway.Tests','-c','Release','--no-build','--filter','FullyQualifiedName!~ConnectionTests')
Invoke-SeswayStep dotnet @('publish','src/Sesway.App','-c','Release','--no-build','--no-restore','-o','artifacts/app')
& (Join-Path $PSScriptRoot "bundle-webview2.ps1") -PublishDirectory artifacts/app
Invoke-SeswayStep node @('scripts/check-package.mjs','artifacts/app')
$exe = (Resolve-Path 'artifacts/app/Sesway.App.exe').Path
Write-Host "Sesway: $exe"
if ($Run) { Start-Process -FilePath $exe }
