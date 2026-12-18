[CmdletBinding()]
param([Parameter(Mandatory)][string]$PublishDirectory,[switch]$Refresh,[switch]$CheckCatalog)

$ErrorActionPreference = 'Stop'
$pin = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'webview2.json') -Raw | ConvertFrom-Json
$version = $pin.version
$uri = $pin.uri
$sha256 = $pin.sha256
if ($Refresh -or $CheckCatalog) {
    . (Join-Path $PSScriptRoot 'webview2-catalog.ps1')
    try {
        $candidate = Get-HostDeskRuntime -Minimum $pin
        $update = [version]$candidate.version -gt [version]$pin.version
        Write-Host "::notice::Microsoft WebView2 Fixed x64 $($candidate.version) (pinned $version)"
        if ($Refresh -and $update) {
            $version = $candidate.version
            $uri = $candidate.uri
            $sha256 = $candidate.sha256
        }
    }
    catch {
        if ($Refresh) { throw }
        Write-Warning "::warning::Could not check for WebView2 updates. Using the verified pin."
    }
}
$publish = (Resolve-Path -LiteralPath $PublishDirectory).Path
$destination = Join-Path $publish 'WebView2Runtime'
$staging = Join-Path (Split-Path -Parent $publish) ('HostDesk-WebView2-' + [Guid]::NewGuid())
$null = New-Item -ItemType Directory -Path $staging
try {
    $cab = Join-Path $staging 'webview2.cab'
    Invoke-WebRequest -Uri $uri -UseBasicParsing -OutFile $cab -TimeoutSec 240
    $actual = (Get-FileHash -LiteralPath $cab -Algorithm SHA256).Hash.ToLowerInvariant()
    if (!$sha256) {
        # Some catalog responses omit the checksum. Accept only a signed
        # Microsoft cabinet in that case, before expanding its contents.
        $cabSignature = Get-AuthenticodeSignature -LiteralPath $cab
        if ($cabSignature.Status -ne 'Valid' -or $cabSignature.SignerCertificate.GetNameInfo('SimpleName',$false) -ne 'Microsoft Corporation') {
            throw 'Microsoft catalog omitted SHA-256 and cabinet signature verification failed.'
        }
        $sha256 = $actual
    }
    if ($actual -ne $sha256) {
        throw 'The Microsoft WebView2 package does not match the pinned SHA-256 hash.'
    }

    $unpacked = Join-Path $staging 'unpacked'
    $null = New-Item -ItemType Directory -Path $unpacked
    & "$env:SystemRoot\System32\expand.exe" $cab '-F:*' $unpacked | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not extract WebView2 ($LASTEXITCODE)." }
    $browser = @(Get-ChildItem -LiteralPath $unpacked -Filter msedgewebview2.exe -File -Recurse)
    if ($browser.Count -ne 1 -or $browser[0].VersionInfo.ProductVersion -ne $version) {
        throw "Expected a single WebView2 $version executable."
    }
    $signature = Get-AuthenticodeSignature -LiteralPath $browser[0].FullName
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.GetNameInfo('SimpleName', $false) -ne 'Microsoft Corporation') {
        throw 'The WebView2 executable must have a valid Microsoft signature.'
    }

    $source = $browser[0].Directory.FullName
    $inventory = @(Get-ChildItem -LiteralPath $source -File -Recurse -Force | ForEach-Object {
        [ordered]@{
            path = 'WebView2Runtime/' + $_.FullName.Substring($source.Length + 1).Replace('\','/')
            sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        }
    })
    $inventory | ConvertTo-Json | Set-Content -LiteralPath (Join-Path (Split-Path -Parent $publish) 'browser-files.json') -Encoding utf8
    if (Test-Path -LiteralPath $destination) { Remove-Item -LiteralPath $destination -Recurse -Force }
    Move-Item -LiteralPath $browser[0].Directory.FullName -Destination $destination
    [ordered]@{ version=$version; architecture='x64'; sha256=$sha256 } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $publish 'webview2-runtime.json') -Encoding utf8
    if ($env:GITHUB_STEP_SUMMARY) {
        "WebView2 Fixed x64 $version · CAB SHA-256 $sha256" >> $env:GITHUB_STEP_SUMMARY
        Write-Host "::notice::Bundled WebView2 $version · $uri · $sha256"
    }
    Write-Host "Bundled Microsoft WebView2 Fixed Version $version x64"
}
finally { Remove-Item -LiteralPath $staging -Recurse -Force }
