# Called by the Windows builder only. HostDesk never contacts the catalog.
function Select-HostDeskRuntime {
    param([object[]]$Entries,[object]$Minimum)
    $entry = $Entries | Where-Object { $_.version -match '^[0-9]+(\.[0-9]+){3}$' } |
        Sort-Object { [version]$_.version } -Descending | Select-Object -First 1
    if (!$entry -or [version]$entry.version -lt [version]$Minimum.version) {
        throw 'Microsoft catalog is empty or older than the pinned runtime.'
    }
    $build = @($entry.builds | Where-Object architecture -eq 'x64')
    if ($build.Count -ne 1) { throw 'Expected one Windows x64 runtime.' }
    $uri = [string]$build[0].url
    $version = [string]$entry.version
    $file = [regex]::Escape("Microsoft.WebView2.FixedVersionRuntime.$version.x64.cab")
    if ($uri -notmatch ("^https://msedge[.]sf[.]dl[.]delivery[.]mp[.]microsoft[.]com/filestreamingservice/files/[0-9a-f-]{36}/"+$file+'\z')) {
        throw 'Untrusted Microsoft Fixed Version download URL.'
    }
    $digest = [string]$build[0].sha256
    if ($digest -and $digest -notmatch '^[a-f0-9]{64}\z') { throw 'Malformed SHA-256.' }
    if ([version]$version -eq [version]$Minimum.version) {
        if ($digest -and $digest -ne $Minimum.sha256) { throw 'Catalog hash conflicts with the pinned runtime.' }
        return $Minimum
    }
    return [pscustomobject]@{version=$version;uri=$uri;sha256=$digest.ToLowerInvariant()}
}

function Get-HostDeskRuntime {
    param([object]$Minimum)
    foreach ($catalog in @('https://developer.microsoft.com/microsoft-edge/api/webview2',
                           'https://explore.microsoft.com/microsoft-edge/api/webview2')) {
        try {
            $entries = Invoke-RestMethod -Uri $catalog -TimeoutSec 30
            return Select-HostDeskRuntime -Entries $entries -Minimum $Minimum
        }
        catch { Write-Host "::warning::WebView2 catalog check failed at $catalog ($($_.Exception.GetType().Name))" }
    }
    throw 'No usable Microsoft WebView2 catalog. Refusing a stale scheduled build.'
}
