[CmdletBinding(DefaultParameterSetName = 'Package')]
param(
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$Tag,
    [Parameter(Mandatory, ParameterSetName = 'Package')][string]$Compiler,
    [Parameter(Mandatory, ParameterSetName = 'Check')][switch]$CheckOnly,
    [Parameter(Mandatory, ParameterSetName = 'Verify')][switch]$VerifyOnly
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Package under a standard token.' }
if ($Tag -cnotmatch '\Av(?:0|[1-9][0-9]{0,4})(?:\.(?:0|[1-9][0-9]{0,4})){2}\z') { throw 'Invalid release tag.' }
$version = $Tag.Substring(1)
$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root 'dist'
$app = Join-Path $dist 'PowerDesk.exe'
$setupName = "PowerDesk-Setup-$version.exe"
$setup = Join-Path $dist $setupName
$checksums = Join-Path $dist 'SHA256SUMS.txt'
$script = Join-Path $PSScriptRoot 'PowerDesk.iss'
$assembly = [Reflection.AssemblyName]::GetAssemblyName($app)
[xml]$manifest = Get-Content -LiteralPath (Join-Path $root 'app.manifest') -Raw -Encoding UTF8
$level = $manifest.assembly.trustInfo.security.requestedPrivileges.requestedExecutionLevel
if ($assembly.Name -cne 'PowerDesk' -or $assembly.Version.ToString() -cne "$version.0" -or
    $manifest.assembly.assemblyIdentity.version -cne "$version.0" -or
    $level.level -cne 'asInvoker' -or $level.uiAccess -cne 'false' -or
    (Get-Content -LiteralPath $script -Encoding UTF8) -cnotcontains ('#define AppVersion "' + $version + '"') -or
    !(Select-String -LiteralPath (Join-Path $root 'CHANGELOG.md') -CaseSensitive -Pattern ('^## ' + [regex]::Escape($Tag) + '( |$)'))) {
    throw 'Tag, changelog, installer, manifest or executable mismatch.'
}
Write-Host "Verified PowerDesk $Tag and asInvoker manifest."
if ($CheckOnly) { return }

function Get-ReleaseHashes {
    foreach ($path in $app, $setup) {
        $file = Get-Item -LiteralPath $path
        if ($file.VersionInfo.FileVersion.Trim() -cne "$version.0" -or $file.Length -lt 1) {
            throw 'Release artifact version mismatch.'
        }
        $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash.ToLowerInvariant()
        "$hash  $($file.Name)"
    }
}
if (!$VerifyOnly) {
    $iscc = Get-Item -LiteralPath $Compiler
    if ($iscc.Name -ine 'ISCC.exe' -or $iscc.PSIsContainer) { throw 'Specify the Inno Setup compiler ISCC.exe.' }
    $before = (Get-FileHash -Algorithm SHA256 -LiteralPath $app).Hash
    $stage = Join-Path $dist ('.package-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $stage | Out-Null
    try {
        & $iscc.FullName /Q "/O$stage" $script
        if ($LASTEXITCODE -ne 0 -or (Get-FileHash -Algorithm SHA256 -LiteralPath $app).Hash -cne $before) {
            throw 'Installer compilation failed or the application changed during packaging.'
        }
        Copy-Item -LiteralPath (Join-Path $stage $setupName) -Destination $setup -Force
        Set-Content -LiteralPath $checksums -Value @(Get-ReleaseHashes) -Encoding ASCII
    } finally {
        if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($stage)) -ceq $dist) {
            Remove-Item -LiteralPath $stage -Force -Recurse
        }
    }
}
$actual = @(Get-Content -LiteralPath $checksums -Encoding ASCII)
$expected = @(Get-ReleaseHashes)
if ($actual.Count -ne 2 -or $actual[0] -cne $expected[0] -or $actual[1] -cne $expected[1]) {
    throw 'Release checksums do not match.'
}
Write-Host 'Verified installer and portable SHA-256.'
