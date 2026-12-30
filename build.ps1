[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Build under a standard token.' }

$framework = @('Framework64', 'Framework') | ForEach-Object {
    Join-Path ([Environment]::GetFolderPath('Windows')) ("Microsoft.NET\{0}\v4.0.30319" -f $_)
} | Where-Object {
    (Test-Path -LiteralPath (Join-Path $_ 'csc.exe')) -and
    (Test-Path -LiteralPath (Join-Path $_ 'WPF\PresentationFramework.dll'))
} | Select-Object -First 1
if (-not $framework) { throw 'Windows .NET Framework 4.x csc.exe and WPF are required.' }
$compiler = Join-Path $framework 'csc.exe'
$stage = Join-Path $PSScriptRoot ('.build-' + [Guid]::NewGuid().ToString('N'))
$dist = Join-Path $PSScriptRoot 'dist'
$previousTemp = $env:TEMP
$previousTmp = $env:TMP
$common = @('/nologo','/noconfig','/nostdlib+','/langversion:5','/codepage:65001',
    '/warn:4','/warnaserror+','/optimize+','/platform:anycpu',
    ('/win32manifest:' + (Join-Path $PSScriptRoot 'app.manifest')))
foreach ($ref in 'mscorlib','System','System.Core','System.Xml','System.Xml.Linq','System.Management') {
    $common += '/reference:' + (Join-Path $framework ($ref + '.dll'))
}
$wpf = @()
foreach ($ref in 'System.Xaml','WPF\WindowsBase','WPF\PresentationCore','WPF\PresentationFramework') {
    $wpf += '/reference:' + (Join-Path $framework ($ref + '.dll'))
}
$shared = @(foreach ($area in 'Core','Interop','Elevation','Safety','Parsers') {
    Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot "src\$area") -Filter '*.cs' -File -Recurse |
        Sort-Object FullName | Select-Object -ExpandProperty FullName
})
$ui = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src\UI') -File -Filter '*.cs' | Select-Object -ExpandProperty FullName)
$tests = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'tests') -File -Filter '*.cs' | Select-Object -ExpandProperty FullName)
$fixtures = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'tests\fixtures') -File | Where-Object { $_.Extension -in '.xml','.txt' } |
    ForEach-Object { '/resource:' + $_.FullName + ',Fixtures.' + $_.Name })
$window = '/resource:' + (Join-Path $PSScriptRoot 'src\UI\MainWindow.xaml') + ',PowerDesk.MainWindow.xaml'
$license = '/resource:' + (Join-Path $PSScriptRoot 'LICENSE') + ',PowerDesk.LICENSE'
Write-Host 'Compiler .NET Framework 4.x csc.exe /langversion:5 /noconfig /nostdlib+ /warnaserror+'
New-Item -ItemType Directory -Path $stage | Out-Null
try {
    $env:TEMP = $stage
    $env:TMP = $stage
    & $compiler @common @wpf /target:winexe "/out:$stage\PowerDesk.exe" $window $license @shared @ui
    if ($LASTEXITCODE -ne 0) { throw "PowerDesk compilation failed ($LASTEXITCODE)." }
    & $compiler @common /define:SELFTEST /target:exe "/out:$stage\PowerDesk.SelfTest.exe" @fixtures @shared @tests
    if ($LASTEXITCODE -ne 0) { throw "SelfTest compilation failed ($LASTEXITCODE)." }
    New-Item -ItemType Directory -Path $dist -Force | Out-Null
    foreach ($file in 'PowerDesk.exe','PowerDesk.SelfTest.exe') {
        Copy-Item -LiteralPath (Join-Path $stage $file) -Destination $dist -Force
        $artifact = Get-Item -LiteralPath (Join-Path $dist $file)
        Write-Host ("Built {0} ({1} bytes)" -f $artifact.Name, $artifact.Length)
    }
} finally {
    $env:TEMP = $previousTemp
    $env:TMP = $previousTmp
    if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($stage)) -eq $PSScriptRoot) {
        Remove-Item -LiteralPath $stage -Force -Recurse
    }
}
