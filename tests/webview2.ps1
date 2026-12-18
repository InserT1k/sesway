$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/../scripts/webview2-catalog.ps1"
$pin = Get-Content "$PSScriptRoot/../scripts/webview2.json" -Raw | ConvertFrom-Json
function New-Entry([string]$Version) {
    return [pscustomobject]@{
        version=$Version
        builds=@([pscustomobject]@{
            url=$pin.uri.Replace($pin.version,$Version)
            architecture='x64'
            sha256=$pin.sha256
        })
    }
}
function Assert-Rejected($Entry) {
    try { $null = Select-HostDeskRuntime -Entries @($Entry) -Minimum $pin }
    catch { return }
    throw 'Accepted an unsafe runtime candidate'
}
$current = New-Entry $pin.version
$next = New-Entry '999.0.100.1'
$other = New-Entry '999.0.99.1'
$result = Select-HostDeskRuntime -Entries @($current,$next,$other) -Minimum $pin
if ($result.version -ne $next.version -or $result.uri -ne $next.builds[0].url) { throw 'Incorrect x64 selection' }
$current.builds[0].sha256 = ''
if ((Select-HostDeskRuntime -Entries @($current) -Minimum $pin).sha256 -ne $pin.sha256) { throw 'Lost the pin' }
$current.builds[0].sha256 = '0'*64
Assert-Rejected $current
Assert-Rejected (New-Entry '1.0.0.0')
foreach ($bad in @('http://invalid.test/a.cab',$pin.uri,$next.builds[0].url.Replace('.com/','.com.invalid.test/'))) {
    $entry = New-Entry $next.version
    $entry.builds[0].url = $bad
    Assert-Rejected $entry
}
$entry = New-Entry $next.version
$entry.builds[0].sha256 = 'bad'
Assert-Rejected $entry
$entry = New-Entry $next.version
$entry.builds[0].architecture = 'arm64'
Assert-Rejected $entry
Write-Host 'PASS WebView2 version selection, pin, digest, HTTPS, architecture and source validation'
