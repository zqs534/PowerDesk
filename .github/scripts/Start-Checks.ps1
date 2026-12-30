# Hosted Windows starts as admin. This bootstrap never elevates and accepts no command line.
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = (Get-Item -LiteralPath $PSScriptRoot).Parent.Parent.FullName
Set-Location -LiteralPath $root
[Environment]::CurrentDirectory = $root
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if ($admin -and ($env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted')) {
    throw 'Local checks require a non-administrative shell.'
}
function Confirm-CheckedPayload([int]$Result) {
    if ($Result -eq 21) { throw 'Standard-token verification could not prepare the workspace or temporary directory.' }
    if ($Result -notin 0, 22) { throw "Standard-token startup failed (exit $Result)." }
    $log = 'artifacts\ci.txt'
    if (!(Test-Path -LiteralPath $log -PathType Leaf)) { throw 'Missing verification log.' }
    $lines = @(Get-Content -LiteralPath $log -Encoding UTF8)
    $lines | Write-Output
    if ($Result -ne 0 -or !$lines.Count -or $lines[-1] -cne 'Checked release payload.') {
        throw "Standard-token verification failed (exit $Result)."
    }
    $version = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $root 'dist\PowerDesk.exe')).Version.ToString(3)
    $setup = "dist/PowerDesk-Setup-$version.exe"
    if (!(Test-Path -LiteralPath $setup -PathType Leaf)) { throw 'Missing versioned installer.' }
    if ($env:GITHUB_ACTIONS -ceq 'true') {
        "setup=$setup" | Out-File -LiteralPath $env:GITHUB_OUTPUT -Encoding utf8 -Append
    }
}

if (!$admin) {
    # Do not try to restrict an already sandboxed token a second time.
    $shell = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell\v1.0\powershell.exe'
    & $shell -NoLogo -NoProfile -NonInteractive -File .\.github\scripts\Verify.ps1
    Confirm-CheckedPayload $LASTEXITCODE
    return
}
$framework = Join-Path ([Environment]::GetFolderPath('Windows')) 'Microsoft.NET\Framework64\v4.0.30319'
$bootstrap = Join-Path ([IO.Path]::GetTempPath()) ('PowerDesk-Runner-' + [Guid]::NewGuid().ToString('N') + '.exe')
try {
    $flags = @('/nologo', '/noconfig', '/nostdlib+', '/langversion:5', '/warn:4', '/warnaserror+', '/target:exe',
        '/codepage:65001', "/reference:$framework\mscorlib.dll", "/out:$bootstrap", '.github\scripts\StandardRunner.cs')
    & "$framework\csc.exe" @flags
    if ($LASTEXITCODE -ne 0) { throw 'CI bootstrap compilation failed.' }
    & $bootstrap
    Confirm-CheckedPayload $LASTEXITCODE
} finally {
    if (Test-Path -LiteralPath $bootstrap) { Remove-Item -LiteralPath $bootstrap -Force }
}
