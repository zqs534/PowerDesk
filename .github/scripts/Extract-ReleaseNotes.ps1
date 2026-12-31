[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$Tag,
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$OutFile,
    [string]$ChangelogPath
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = (Get-Item -LiteralPath $PSScriptRoot).Parent.Parent.FullName
if ([string]::IsNullOrWhiteSpace($ChangelogPath)) {
    $ChangelogPath = Join-Path $root 'CHANGELOG.md'
}

function Set-NotesOutput([string]$Value) {
    if (![string]::IsNullOrWhiteSpace($env:GITHUB_OUTPUT)) {
        "found=$Value" | Out-File -LiteralPath $env:GITHUB_OUTPUT -Encoding utf8 -Append
    }
}

function Clear-OutFile {
    if (Test-Path -LiteralPath $OutFile -PathType Leaf) {
        Remove-Item -LiteralPath $OutFile -Force
    }
}

if (!(Test-Path -LiteralPath $ChangelogPath -PathType Leaf)) {
    Clear-OutFile
    Set-NotesOutput 'false'
    Write-Host "[NOTES] CHANGELOG.md not found; falling back to auto-generated release notes."
    exit 0
}

$lines = @(Get-Content -LiteralPath $ChangelogPath -Encoding UTF8)
$headingPattern = '^##\s+' + [regex]::Escape($Tag) + '(?:\s|\(|$)'
$startIndex = -1
for ($i = 0; $i -lt $lines.Count; $i++) {
    if ($lines[$i] -cmatch $headingPattern) {
        $startIndex = $i + 1
        break
    }
}

if ($startIndex -lt 0) {
    Clear-OutFile
    Set-NotesOutput 'false'
    Write-Host "[NOTES] No changelog section matched '$Tag'; falling back to auto-generated release notes."
    exit 0
}

$section = New-Object 'System.Collections.Generic.List[string]'
for ($j = $startIndex; $j -lt $lines.Count; $j++) {
    if ($lines[$j] -cmatch '^##\s+') {
        break
    }
    $section.Add($lines[$j])
}

while ($section.Count -gt 0 -and [string]::IsNullOrWhiteSpace($section[0])) {
    $section.RemoveAt(0)
}
while ($section.Count -gt 0 -and [string]::IsNullOrWhiteSpace($section[$section.Count - 1])) {
    $section.RemoveAt($section.Count - 1)
}

if ($section.Count -eq 0) {
    Clear-OutFile
    Set-NotesOutput 'false'
    Write-Host "[NOTES] Changelog section for '$Tag' is empty; falling back to auto-generated release notes."
    exit 0
}

$version = $Tag.TrimStart('v')
$setupName = "PowerDesk-Setup-$version.exe"
$verifyHeading = '### Verify SHA-256 / ' + [regex]::Unescape('\u6821\u9a8c\u4e0b\u8f7d\u6587\u4ef6')
$body = @(
    ($section -join "`n"),
    '',
    '---',
    '',
    $verifyHeading,
    '',
    'Both executables are unsigned. Verify hashes against `SHA256SUMS.txt` before running or approving UAC:',
    '',
    '```powershell',
    'Get-Content .\SHA256SUMS.txt',
    "Get-FileHash -Algorithm SHA256 .\PowerDesk.exe, .\$setupName |",
    '    ForEach-Object { "{0}  {1}" -f $_.Hash.ToLowerInvariant(), (Split-Path -Leaf $_.Path) }',
    '```'
) -join "`n"

$parentDir = Split-Path -Parent ([IO.Path]::GetFullPath($OutFile))
if ($parentDir -and !(Test-Path -LiteralPath $parentDir)) {
    New-Item -ItemType Directory -Force -Path $parentDir | Out-Null
}
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[IO.File]::WriteAllText([IO.Path]::GetFullPath($OutFile), $body + "`n", $utf8NoBom)
Set-NotesOutput 'true'
Write-Host "[NOTES] Extracted changelog section for $Tag -> $OutFile"
