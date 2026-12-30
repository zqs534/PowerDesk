[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run fixture checks under a standard token.' }
$project = Split-Path -Parent $PSScriptRoot
& (Join-Path $project 'build.ps1')
foreach ($file in 'PowerDesk.exe','PowerDesk.SelfTest.exe') {
    if ((Get-Item -LiteralPath (Join-Path $project "dist\$file")).Length -lt 1) { throw "Missing $file" }
}
Write-Host '[PASS] C# 5 framework-only build, both executables'
$package = Join-Path $project 'installer\Package.ps1'
$appVersion = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $project 'dist\PowerDesk.exe')).Version
$tag = 'v' + $appVersion.ToString(3)
& $package -Tag $tag -CheckOnly
$installer = Get-Content -LiteralPath (Join-Path $project 'installer\PowerDesk.iss') -Raw -Encoding UTF8
if ($installer -notmatch '(?m)^PrivilegesRequired=admin\r?$' -or
    $installer -notmatch '(?m)^DefaultDirName=\{autopf\}\\PowerDesk\r?$' -or
    $installer -match '(?im)^\s*(PrivilegesRequiredOverridesAllowed|\[(?:Run|UninstallRun|UninstallDelete|InstallDelete|Registry)\])' -or
    $installer -match 'SelfTest|\.pow|\*\.exe' -or [regex]::Matches($installer, '(?im)^Source:').Count -ne 2) {
    throw 'Unexpected installer scope or payload.'
}
Write-Host '[PASS] M4: asInvoker manifest, release versions and admin-protected Program Files installer scope'
foreach ($candidate in 'v65535.0.1', 'v0.1', '0.1.0', 'V0.1.0', 'v00.1.0', 'v0.1.0-rc', ($tag + [char]10), ($tag + '/..'), ($tag + ' & whoami')) {
    $rejected = $false
    try { & $package -Tag $candidate -CheckOnly } catch {
        if ($_.Exception.Message -notin 'Invalid release tag.', 'Tag, changelog, installer, manifest or executable mismatch.') { throw }
        $rejected = $true
    }
    if (!$rejected) { throw 'Release accepted a mismatched or noncanonical tag.' }
}
Write-Host '[PASS] M4: malformed, injected and mismatched tags rejected'
$workflowOk = $true
foreach ($workflow in 'ci','release') {
    $yaml = Get-Content -LiteralPath (Join-Path $project ".github\workflows\$workflow.yml") -Raw -Encoding UTF8
    $paths = @([regex]::Matches($yaml, '(?m)^            (dist/.+|\x24\{\{.+\}\})\r?$') |
        ForEach-Object { $_.Groups[1].Value.Trim() })
    if (($paths -join '|') -cne 'dist/PowerDesk.exe|${{ steps.verify.outputs.setup }}|dist/SHA256SUMS.txt' -or
        $yaml -cnotmatch '(?m)^        id: verify\r?$' -or $yaml -match 'dist/[^\r\n]*\*' -or
        $yaml -cnotmatch '(?m)^  contents: read\r?$' -or $yaml -cnotmatch '(?m)^          persist-credentials: false\r?$' -or
        [regex]::Matches($yaml, '(?m)^        uses: actions/(?:checkout|upload-artifact)@[0-9a-f]{40} ').Count -ne 3) {
        $workflowOk = $false
    }
}
$runner = Get-Content -LiteralPath (Join-Path $project '.github\scripts\Start-Checks.ps1') -Raw -Encoding UTF8
if ($runner -cnotmatch 'GITHUB_OUTPUT' -or !$workflowOk) {
    Write-Host '[FAIL] M4: workflow must select only the versioned, verified installer'
    $workflowOk = $false
} else { Write-Host '[PASS] M4: workflows upload only the verified version and pin read-only actions' }
$readmeOk = $true
foreach ($docName in 'README.md','README.zh-CN.md') {
    $docPath = Join-Path $project $docName
    $docText = Get-Content -LiteralPath $docPath -Raw -Encoding UTF8
    $refs = @([regex]::Matches($docText, 'docs/images/[A-Za-z0-9_/-]+\.png') | ForEach-Object { $_.Value } | Sort-Object -Unique)
    if ($refs.Count -lt 5) {
        Write-Host "[FAIL] Goal 2: $docName references fewer than 5 images"
        $readmeOk = $false
    }
    foreach ($rel in $refs) {
        $imgPath = Join-Path $project ($rel -replace '/', '\')
        if (!(Test-Path -LiteralPath $imgPath -PathType Leaf) -or (Get-Item -LiteralPath $imgPath).Length -le 10240) {
            Write-Host "[FAIL] Goal 2: missing or tiny image $rel referenced by $docName"
            $readmeOk = $false
        }
    }
    if ($docText -match '(?i)C:\\Users\\') {
        Write-Host "[FAIL] Goal 2: $docName contains local user path"
        $readmeOk = $false
    }
    foreach ($secret in $env:USERNAME, $env:COMPUTERNAME) {
        if ($secret -and $secret.Length -ge 4 -and $docText.IndexOf($secret, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
            Write-Host "[FAIL] Goal 2: $docName contains local host/user identity"
            $readmeOk = $false
        }
    }
}
if ($readmeOk) { Write-Host '[PASS] Goal 2: README bilingual image links exist (>10 KB) and contain no local paths/identities' }
$smokeOk = $true
$ciYaml = Get-Content -LiteralPath (Join-Path $project '.github\workflows\ci.yml') -Raw -Encoding UTF8
$smokeScript = Join-Path $project '.github\scripts\Smoke-Installer.ps1'
if ($ciYaml -notmatch 'Smoke-Installer\.ps1' -or
    $ciYaml -notmatch "env\.RUNNER_ENVIRONMENT == 'github-hosted'" -or
    !(Test-Path -LiteralPath $smokeScript -PathType Leaf)) {
    Write-Host '[FAIL] Goal 4: ci.yml missing hosted-only Smoke-Installer.ps1 step'
    $smokeOk = $false
} elseif ($env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted') {
    $blocked = $false
    try { & $smokeScript -SetupPath (Join-Path $project 'dist\PowerDesk.exe') } catch {
        if ($_.Exception.Message -ceq 'Installer smoke test only runs on GitHub-hosted Windows runners.') {
            $blocked = $true
        } else { throw }
    }
    if (!$blocked) {
        Write-Host '[FAIL] Goal 4: Smoke-Installer.ps1 did not fail closed outside hosted CI'
        $smokeOk = $false
    }
}
if ($smokeOk) { Write-Host '[PASS] Goal 4: hosted-only installer smoke step wired and fails closed locally' }
$lines = @(& (Join-Path $project 'dist\PowerDesk.SelfTest.exe'))
$testExit = $LASTEXITCODE
$lines | ForEach-Object { Write-Host $_ }
$checks = @($lines | Where-Object { $_ -match '^\[(PASS|FAIL)\]' }).Count
$passed = @($lines | Where-Object { $_ -match '^\[PASS\]' }).Count
$windowsPowerShell = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell\v1.0\powershell.exe'
$uiLines = @(& $windowsPowerShell -NoProfile -NonInteractive -STA -File (Join-Path $PSScriptRoot 'ShellChecks.ps1') -Preview)
$uiExit = $LASTEXITCODE
$uiLines | ForEach-Object { Write-Host $_ }
$uiPassed = @($uiLines | Where-Object { $_ -match '^\[PASS\]' }).Count
$batteryChecks = @($lines | Where-Object { $_ -match '^\[(PASS|FAIL)\] 2A:' }).Count
$auditChecks = @($lines | Where-Object { $_ -match '^\[(PASS|FAIL)\] 2B:' }).Count
$transactionChecks = @($lines | Where-Object { $_ -match '^\[(PASS|FAIL)\] 2C:' }).Count
$hardeningChecks = @($lines | Where-Object { $_ -match '^\[(PASS|FAIL)\] M2:' }).Count
$stressChecks = @($lines | Where-Object { $_ -match '^\[(PASS|FAIL)\] M6:' }).Count
$expectedUi = 18
$total = 6 + $expectedUi + $checks
$passed += 3 + [int]$workflowOk + [int]$readmeOk + [int]$smokeOk + $uiPassed
if ($uiExit -ne 0 -or $uiPassed -ne $expectedUi) { Write-Host '[FAIL] Offscreen WPF checks incomplete' }
Write-Host ("FixtureChecks: {0}/{1} passed" -f $passed, $total)
if ($testExit -ne 0 -or $uiExit -ne 0 -or $uiPassed -ne $expectedUi -or !$readmeOk -or !$smokeOk -or
    $checks - $batteryChecks - $auditChecks - $transactionChecks - $hardeningChecks - $stressChecks -lt 25 -or
    $hardeningChecks -lt 14 -or $stressChecks -lt 33 -or
    $batteryChecks -lt 10 -or $auditChecks -lt 19 -or $transactionChecks -lt 17 -or $passed -ne $total) {
    throw 'Fixture checks failed.'
}
