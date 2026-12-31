#Requires -Version 7.2
param(
    [Parameter(Mandatory)][ValidatePattern('^v[0-9]+\.[0-9]+\.[0-9]+$')][string]$Tag,
    [Parameter(Mandatory)][string]$Directory,
    [switch]$CheckOnly
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$repo = 'zhangfulei/ReFilesForWindows'
$gitUrl = "https://gitee.com/$repo.git"
$api = "https://gitee.com/api/v5/repos/$repo/releases"
$release = Get-Content -LiteralPath "$Directory/release.json" -Raw | ConvertFrom-Json
if ($release.tagName -cne $Tag -or $release.isDraft -ne $false -or $release.isPrerelease -ne $false -or !$release.name -or !$release.body) {
    throw 'Expected a published GitHub release with matching tag and notes.'
}
$commit = git rev-parse --verify "refs/tags/$Tag^{commit}"
if ($LASTEXITCODE) { throw "Missing local tag $Tag" }
$version = $Tag.Substring(1)
$manifest = 'SHA256SUMS.txt'
$files = @("ReFilesForWindows-$version-Setup-win-x64.exe", "ReFilesForWindows-$version-Portable-win-x64.exe", $manifest)
$lines = @(Get-Content -LiteralPath "$Directory/$manifest")
if ($lines.Count -ne 2) { throw 'Expected two checksums.' }
$hashes = @{}
foreach ($name in $files) {
    $hash = (Get-FileHash -LiteralPath "$Directory/$name" -Algorithm SHA256).Hash
    if ($name -ne $manifest -and $lines -notcontains "$hash  $name") { throw "GitHub checksum mismatch: $name" }
    $hashes[$name] = $hash
}
Write-Host "Verified GitHub release $Tag ($commit)"
$refs = git ls-remote $gitUrl refs/heads/main "refs/tags/$Tag" "refs/tags/$Tag^{}"
if ($LASTEXITCODE) { throw 'Cannot read Gitee refs.' }
$remote = @{}
foreach ($line in $refs) {
    $sha,$ref = $line -split "`t"
    $remote[$ref] = $sha
}
$remoteTag = $remote["refs/tags/$Tag^{}"] ?? $remote["refs/tags/$Tag"]
if ($remoteTag -and $remoteTag -ne $commit) { throw "Conflicting Gitee tag $Tag" }
$existing = Invoke-RestMethod "$api/tags/$Tag" -TimeoutSec 30
if ($existing -and (!$existing.id -or $existing.tag_name -cne $Tag -or $existing.prerelease)) {
    throw 'Unexpected Gitee release or prerelease.'
}
if ($CheckOnly) {
    Write-Host "Gitee tag: $remoteTag, release id: $($existing.id). No changes made."
    return
}
if ([string]::IsNullOrWhiteSpace($env:GITEE_TOKEN)) { throw 'Configure the GITEE_TOKEN Actions secret.' }

# Fast-forward only. Never put credentials in a git URL, config file or command line.
$main = git rev-parse --verify refs/remotes/origin/main
if ($LASTEXITCODE) { throw 'Missing origin/main.' }
$pushRefs = @()
if ($remote['refs/heads/main'] -ne $main) { $pushRefs += "${main}:refs/heads/main" }
if (!$remoteTag) { $pushRefs += "refs/tags/$Tag" }
if ($pushRefs.Count) {
    $basic = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes("zhangfulei:$env:GITEE_TOKEN"))
    Write-Host "::add-mask::$basic"
    $env:GITEE_AUTH = "Authorization: Basic $basic"
    try {
        git --config-env=http.https://gitee.com/.extraHeader=GITEE_AUTH -c http.followRedirects=false push $gitUrl @pushRefs
        if ($LASTEXITCODE) { throw 'Gitee rejected the push. Check permissions and branch history.' }
    } finally { Remove-Item Env:GITEE_AUTH }
}

function Send-GiteeForm([string]$Uri, [hashtable]$Fields) {
    $Fields.access_token = $env:GITEE_TOKEN
    try {
        if ($Fields.file) {
            Invoke-RestMethod -Method Post -Uri $Uri -Form $Fields -MaximumRedirection 0 -TimeoutSec 300
        } else {
            $json = $Fields | ConvertTo-Json -Compress
            Invoke-RestMethod -Method Post -Uri $Uri -ContentType 'application/json; charset=utf-8' -Body $json -MaximumRedirection 0 -TimeoutSec 60
        }
    } catch {
        throw "Gitee POST $Uri failed (HTTP $([int]$_.Exception.Response.StatusCode)). Check access and upload limits, then rerun."
    }
}
if (!$existing) {
    $existing = Send-GiteeForm $api @{
        tag_name = $Tag
        target_commitish = $commit
        name = $release.name
        body = $release.body
        prerelease = $false
    }
}
if (!$existing.id -or $existing.tag_name -cne $Tag) { throw 'Gitee did not return the expected release.' }
$attachments = "$api/$($existing.id)/attach_files"
$uploaded = Invoke-RestMethod "${attachments}?per_page=100" -TimeoutSec 30
foreach ($name in $files) {
    $matchesByName = @($uploaded | Where-Object name -eq $name)
    if ($matchesByName.Count -gt 1) { throw "Duplicate Gitee asset: $name" }
    $file = Get-Item -LiteralPath "$Directory/$name"
    if (!$matchesByName.Count) {
        Write-Host "Uploading $name"
        $asset = Send-GiteeForm $attachments @{ file = $file }
    } else {
        $asset = $matchesByName[0]
    }
    if ($asset.name -cne $name -or $asset.size -ne $file.Length) { throw "Unexpected Gitee asset: $name" }
    # Public download only. Do not forward the publishing token to storage redirects.
    $copy = "$Directory/verified-$name"
    Invoke-WebRequest "https://gitee.com/$repo/releases/download/$Tag/$name" -OutFile $copy -TimeoutSec 300 -MaximumRetryCount 2 -RetryIntervalSec 5
    if ((Get-FileHash -LiteralPath $copy).Hash -ne $hashes[$name]) { throw "Gitee checksum mismatch: $name" }
    Write-Host "Verified Gitee asset $name"
}
Write-Host "https://gitee.com/$repo/releases/tag/$Tag"
