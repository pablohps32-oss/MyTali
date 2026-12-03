[CmdletBinding()]
param([string]$ReportDirectory = 'artifacts/reports')

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$output = New-Item -ItemType Directory -Force $ReportDirectory
$archivePath = Join-Path $output.FullName 'MyTali-source.zip'
$commit = & git -C $repo rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw 'Cannot resolve the source commit.' }
$tree = & git -C $repo -c core.quotePath=false ls-tree -r $commit
if ($LASTEXITCODE -ne 0) { throw 'Cannot read the source tree.' }
$blobs = [Collections.Generic.Dictionary[string, string]]::new([StringComparer]::Ordinal)
foreach ($line in $tree) {
    if ($line -notmatch '^100(?:644|755) blob ([a-f0-9]{40})\t(.+)$') { throw "Unsupported archive entry: $line" }
    $blobs.Add($Matches[2], $Matches[1])
}

& git -C $repo -c core.autocrlf=false -c core.eol=lf archive --format=zip "--output=$archivePath" $commit
if ($LASTEXITCODE -ne 0) { throw 'git archive failed.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($archivePath)
$sha = [Security.Cryptography.SHA1]::Create()
$checked = 0
try {
    foreach ($entry in $zip.Entries) {
        if ($entry.FullName.EndsWith('/')) { continue }
        $content = [IO.MemoryStream]::new()
        $stream = $entry.Open()
        try {
            $header = [Text.Encoding]::ASCII.GetBytes("blob $($entry.Length)" + [char]0)
            $content.Write($header, 0, $header.Length)
            $stream.CopyTo($content)
            $content.Position = 0
            $hash = [BitConverter]::ToString($sha.ComputeHash($content)).Replace('-', '')
            if (!$blobs.ContainsKey($entry.FullName) -or $blobs[$entry.FullName] -ne $hash) {
                throw "Archive content does not match the Git blob: $($entry.FullName)"
            }
            $blobs.Remove($entry.FullName) | Out-Null
            $checked++
        } finally {
            $stream.Dispose()
            $content.Dispose()
        }
    }
    if ($blobs.Count -ne 0) { throw "Missing files in the archive: $($blobs.Keys -join ', ')" }
} finally {
    $sha.Dispose()
    $zip.Dispose()
}
@(
    "commit=$commit"
    "files=$checked"
    "sha256=$((Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash)"
) | Tee-Object -FilePath (Join-Path $output.FullName 'archive-verification.txt')
