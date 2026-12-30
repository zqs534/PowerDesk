# All product work, including the installer, is done by this standard-token child.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Refusing an administrative build.' }
$prepared = $false
try {
    $root = (Get-Item -LiteralPath $PSScriptRoot).Parent.Parent.FullName
    Set-Location -LiteralPath $root
    New-Item -ItemType Directory -Force -Path 'artifacts' | Out-Null
    $log = Join-Path $root 'artifacts\ci.txt'
    $work = Join-Path ([IO.Path]::GetTempPath()) ('PowerDesk-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $work | Out-Null
    $prepared = $true
    & {
        Write-Host 'Standard token verified.'
        & .\build.ps1
        & .\tests\FixtureChecks.ps1
        $tag = 'v' + [Reflection.AssemblyName]::GetAssemblyName((Join-Path $root 'dist\PowerDesk.exe')).Version.ToString(3)
        if ($env:GITHUB_REF_TYPE -ceq 'tag') {
            if ($env:GITHUB_REF -cne ('refs/tags/' + $env:GITHUB_REF_NAME) -or $tag -cne $env:GITHUB_REF_NAME) {
                throw 'Tag does not match the build.'
            }
            $tag = $env:GITHUB_REF_NAME
        }
        & .\installer\Package.ps1 -Tag $tag -CheckOnly
        if ($env:GITHUB_ACTIONS -ceq 'true') {
            $ProgressPreference = 'SilentlyContinue'
            [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
            $download = Join-Path $work 'innosetup-6.7.4.exe'
            $uri = 'https://github.com/jrsoftware/issrc/releases/download/is-6_7_4/innosetup-6.7.4.exe'
            Invoke-WebRequest -UseBasicParsing -Uri $uri -OutFile $download -TimeoutSec 120
            if ((Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash -ne
                'a549929319f9120716677c685535ca4671e4b937b5fdc87e2585f32d8eb30e8c') {
                throw 'Unexpected Inno Setup download.'
            }
            $signature = Get-AuthenticodeSignature -FilePath $download
            if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '^CN=Pyrsys B\.V\.,') {
                throw 'Untrusted Inno Setup signature.'
            }
            $tool = Join-Path $work 'compiler'
            $options = '/CURRENTUSER /PORTABLE=1 /VERYSILENT /SUPPRESSMSGBOXES /SP- /NORESTART /NOICONS /DIR="' + $tool + '"'
            $proc = Start-Process -FilePath $download -WindowStyle Hidden -Wait -PassThru -ArgumentList $options
            if ($proc.ExitCode -ne 0) { throw 'Could not extract portable Inno Setup.' }
            $compiler = Join-Path $tool 'ISCC.exe'
        } else {
            # An offline local rehearsal never downloads or installs a tool.
            $compiler = $env:POWERDESK_ISCC
        }
        & .\installer\Package.ps1 -Tag $tag -Compiler $compiler
        & .\installer\Package.ps1 -Tag $tag -VerifyOnly
        Write-Host 'Checked release payload.'
    } *>&1 | Out-File -LiteralPath $log -Encoding UTF8 -Width 240
} catch {
    if (!$prepared) { exit 21 }
    Add-Content -LiteralPath $log -Encoding UTF8 -Value ('Verification failed at line ' + $_.InvocationInfo.ScriptLineNumber + ' (' + $_.Exception.GetType().Name + ').')
    exit 22
} finally {
    if ($prepared -and [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($work)) -ieq [IO.Path]::GetTempPath().TrimEnd('\')) {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
