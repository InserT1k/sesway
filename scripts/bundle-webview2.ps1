[CmdletBinding()]
param([Parameter(Mandatory)][string]$PublishDirectory)

$ErrorActionPreference = 'Stop'
$version = '159.0.4402.55'
$uri = 'https://msedge.sf.dl.delivery.mp.microsoft.com/filestreamingservice/files/23187849-6448-4ddb-a795-f73e2e5381e5/Microsoft.WebView2.FixedVersionRuntime.159.0.4402.55.x64.cab'
$sha256 = '959cd7b6a485455e48c4434c8a91d41d35d2f46412ab4c9a75def82320be3fe4'
$publish = (Resolve-Path -LiteralPath $PublishDirectory).Path
$destination = Join-Path $publish 'WebView2Runtime'
$staging = Join-Path (Split-Path -Parent $publish) ('HostDesk-WebView2-' + [Guid]::NewGuid())
$null = New-Item -ItemType Directory -Path $staging
try {
    $cab = Join-Path $staging 'webview2.cab'
    Invoke-WebRequest -Uri $uri -UseBasicParsing -OutFile $cab -TimeoutSec 240
    if ((Get-FileHash -LiteralPath $cab -Algorithm SHA256).Hash -ne $sha256) {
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
    Write-Host "Bundled Microsoft WebView2 Fixed Version $version x64"
}
finally { Remove-Item -LiteralPath $staging -Recurse -Force }
