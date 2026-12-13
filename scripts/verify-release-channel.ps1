# Public metadata assertion only. Verify the signatures and installer bytes separately.
[CmdletBinding()]
param([Parameter(Mandatory)][ValidatePattern('^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$')][string]$Version)
$ErrorActionPreference='Stop'
$anchor = '0.8.94'
if ([version]$Version -lt [version]$anchor) {throw 'Expected v0.8.94 or a later release'}
$repo='jhham0322/HermesDevDesk'
$endpoint="https://api.github.com/repos/$repo/releases"
function Get-ReleaseMetadata([string]$url) {
    Invoke-RestMethod -Uri $url -Headers @{Accept='application/vnd.github+json';'User-Agent'='HermesDevDesk-ChannelCheck'} -MaximumRedirection 0 -TimeoutSec 25
}
function Assert-Release($release,[string]$expected) {
    if($release.tag_name -cne "v$expected" -or $release.draft -ne $false -or $release.prerelease -ne $false) {throw "Missing stable v$expected"}
    $asset="HermesDevDesk-$expected-win-x64-Setup.exe"
    foreach ($file in @($asset,"$asset.manifest.json","$asset.manifest.sig")) {
        $match=@($release.assets|Where-Object { $_.name -ceq $file -and $_.state -ceq 'uploaded' -and $_.browser_download_url -ceq "https://github.com/$repo/releases/download/v$expected/$file" })
        if ($match.Count -ne 1) {throw "Missing or duplicate $file"}
    }
}
Assert-Release (Get-ReleaseMetadata "$endpoint/latest") $anchor
$list=Get-ReleaseMetadata ($endpoint+'?per_page=20')
if ($list.Count -gt 20) {throw 'Unexpected release list'}
$tags=@($list | Where-Object { $_.draft -eq $false -and $_.prerelease -eq $false -and $_.tag_name -cmatch '^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$' } |
    Sort-Object { [version]$_.tag_name.Substring(1) } -Descending)
if (@($tags|Where-Object tag_name -CEQ "v$Version").Count -ne 1) {throw "Expected exactly one v$Version"}
Assert-Release $tags[0] $Version
[pscustomobject]@{legacyLatest=$anchor;appTarget=$Version;metadataOnly=$true} | ConvertTo-Json -Compress
