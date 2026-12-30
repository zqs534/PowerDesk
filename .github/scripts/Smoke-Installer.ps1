# Hosted-CI silent install/uninstall smoke test. Refuses to run on developer machines.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$SetupPath
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ($env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted') {
    throw 'Installer smoke test only runs on GitHub-hosted Windows runners.'
}
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Hosted installer smoke test requires an elevated runner token.'
}

$root = (Get-Item -LiteralPath $PSScriptRoot).Parent.Parent.FullName
$setupFull = if ([IO.Path]::IsPathRooted($SetupPath)) { $SetupPath } else { Join-Path $root $SetupPath }
$distExe = Join-Path $root 'dist\PowerDesk.exe'
$repoLicense = Join-Path $root 'LICENSE'
foreach ($required in $setupFull, $distExe, $repoLicense) {
    if (!(Test-Path -LiteralPath $required -PathType Leaf)) { throw "Missing required file: $required" }
}
$setupHashBefore = (Get-FileHash -LiteralPath $setupFull -Algorithm SHA256).Hash
$exeHash = (Get-FileHash -LiteralPath $distExe -Algorithm SHA256).Hash
$programFiles = [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles)
$installDir = Join-Path $programFiles 'PowerDesk'
$snapshotsDir = Join-Path $programFiles 'PowerDesk.Snapshots.v2'
$marker = Join-Path $snapshotsDir '.ci-smoke-keep'
$shortcut = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\PowerDesk.lnk'
$uninstallKey = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{B752EDED-1175-4487-8EBF-D96A5FF277B8}_is1'

$createdSnapshotsDir = $false
$installed = $false
$uninstaller = $null
try {
    if (!(Test-Path -LiteralPath $snapshotsDir -PathType Container)) {
        New-Item -ItemType Directory -Path $snapshotsDir | Out-Null
        $createdSnapshotsDir = $true
    }
    Set-Content -LiteralPath $marker -Value 'ci-preserve-check' -Encoding ASCII

    $installProc = Start-Process -FilePath $setupFull -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-' -WindowStyle Hidden -Wait -PassThru
    if ($installProc.ExitCode -ne 0) { throw "Silent install failed with exit code $($installProc.ExitCode)." }
    $installed = $true

    $installedExe = Join-Path $installDir 'PowerDesk.exe'
    $installedLicense = Join-Path $installDir 'LICENSE.txt'
    if (!(Test-Path -LiteralPath $installedExe -PathType Leaf)) { throw 'Installed PowerDesk.exe missing.' }
    if ((Get-FileHash -LiteralPath $installedExe -Algorithm SHA256).Hash -cne $exeHash) { throw 'Installed PowerDesk.exe hash mismatch.' }
    if (!(Test-Path -LiteralPath $installedLicense -PathType Leaf)) { throw 'Installed LICENSE.txt missing.' }
    if ((Get-FileHash -LiteralPath $installedLicense -Algorithm SHA256).Hash -cne (Get-FileHash -LiteralPath $repoLicense -Algorithm SHA256).Hash) {
        throw 'Installed LICENSE.txt mismatch.'
    }
    if (Test-Path -LiteralPath (Join-Path $installDir 'PowerDesk.SelfTest.exe')) { throw 'SelfTest binary leaked into installation.' }
    $uninst = @(Get-ChildItem -LiteralPath $installDir -Filter 'unins*.exe' -File)
    if ($uninst.Count -lt 1) { throw 'Uninstaller missing.' }
    $uninstaller = $uninst[0].FullName
    if (!(Test-Path -LiteralPath $shortcut -PathType Leaf)) { throw 'Start Menu shortcut missing.' }
    $reg = Get-ItemProperty -LiteralPath $uninstallKey
    if ($reg.DisplayName -cne 'PowerDesk') { throw 'Uninstall registry entry DisplayName mismatch.' }

    $asm = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($distExe))
    $storeType = $asm.GetType('PowerDesk.Safety.ChangeStore', $true)
    $checkMethod = $storeType.GetMethod('IsProtectedLocation', [Reflection.BindingFlags]'NonPublic,Public,Static')
    if (-not $checkMethod.Invoke($null, [object[]]@($installDir))) {
        throw 'Install directory failed ChangeStore.IsProtectedLocation check.'
    }
    Write-Host '[PASS] Hosted installer smoke: silent install, payload, hashes, shortcut, registry and ACL protection'

    $removeProc = Start-Process -FilePath $uninstaller -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -WindowStyle Hidden -Wait -PassThru
    if ($removeProc.ExitCode -ne 0) { throw "Silent uninstall failed with exit code $($removeProc.ExitCode)." }
    $installed = $false

    if (Test-Path -LiteralPath $installedExe) { throw 'PowerDesk.exe remained after uninstall.' }
    if (Test-Path -LiteralPath $installedLicense) { throw 'LICENSE.txt remained after uninstall.' }
    if (Test-Path -LiteralPath $shortcut) { throw 'Start Menu shortcut remained after uninstall.' }
    if (Test-Path -LiteralPath $uninstallKey) { throw 'Uninstall registry entry remained after uninstall.' }
    if (!(Test-Path -LiteralPath $marker -PathType Leaf)) { throw 'Uninstall deleted recovery snapshot marker.' }
    if ((Get-FileHash -LiteralPath $setupFull -Algorithm SHA256).Hash -cne $setupHashBefore) { throw 'Setup binary changed during smoke test.' }
    Write-Host '[PASS] Hosted installer smoke: silent uninstall removed program artifacts and preserved snapshot directory'
} finally {
    if ($installed -and $uninstaller -and (Test-Path -LiteralPath $uninstaller -PathType Leaf)) {
        try { Start-Process -FilePath $uninstaller -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -WindowStyle Hidden -Wait | Out-Null } catch { }
    }
    if (Test-Path -LiteralPath $marker -PathType Leaf) { Remove-Item -LiteralPath $marker -Force }
    if ($createdSnapshotsDir -and (Test-Path -LiteralPath $snapshotsDir -PathType Container)) {
        if (@(Get-ChildItem -LiteralPath $snapshotsDir -Force).Count -eq 0) {
            Remove-Item -LiteralPath $snapshotsDir -Force
        }
    }
}
