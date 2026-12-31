# Run under Windows PowerShell (STA / .NET Framework), without opening a window.
[CmdletBinding()]
param([switch]$Preview, [switch]$Live, [switch]$ExportDocs)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework
$path = Join-Path (Split-Path -Parent $PSScriptRoot) 'dist\PowerDesk.exe'
$assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($path))
$flags = [Reflection.BindingFlags]'NonPublic,Public,Instance'
$probe = [Activator]::CreateInstance($assembly.GetType('PowerDesk.Interop.WindowsPowerProbe', $true), $true)
$type = $assembly.GetType('PowerDesk.UI.MainShell', $true)
$stringsType = $assembly.GetType('PowerDesk.Core.Strings', $true)
$langEnum = $assembly.GetType('PowerDesk.Core.AppLanguage', $true)
$zhLang = [Enum]::Parse($langEnum, 'ZhCn')
$enLang = [Enum]::Parse($langEnum, 'EnUs')
$shell = [Activator]::CreateInstance($type, $flags, $null, [object[]]@($probe), $null)
$type.GetField('PersistLanguage', $flags).SetValue($shell, $false)
$setLang = $type.GetMethod('SetLanguage', $flags)
$setLang.Invoke($shell, [object[]]@($zhLang, $false))
$window = $type.GetField('Window', $flags).GetValue($shell)
function Set-ShellField([string]$name, $value) {
    $type.GetField($name, $flags).SetValue($shell, $value)
}
function Set-Capability([string]$name, $value) {
    $machine = $type.GetField('machine', $flags).GetValue($shell)
    $machine.GetType().GetProperty($name).SetValue($machine, $value)
}
function Reset-VisualMeasure([Windows.Media.Visual]$visual) {
    if ($visual -is [Windows.UIElement]) { $visual.InvalidateMeasure(); $visual.InvalidateVisual() }
    for ($n=0; $n -lt [Windows.Media.VisualTreeHelper]::GetChildrenCount($visual); $n++) {
        Reset-VisualMeasure ([Windows.Media.VisualTreeHelper]::GetChild($visual,$n))
    }
}
function Get-Rendering([Windows.Size]$size, [double]$scale = 1.0) {
    # Update WPF layout DPI before measuring. Merely enlarging a 96-DPI bitmap
    # cannot test per-monitor font rounding or reflow.
    [Windows.Media.VisualTreeHelper]::SetRootDpi($view,[Windows.DpiScale]::new($scale,$scale))
    Reset-VisualMeasure $view
    $view.Measure($size)
    $view.Arrange([Windows.Rect]::new($size))
    $view.UpdateLayout()
    $badge = $window.FindName('PageState')
    $sample = [Windows.Controls.TextBlock]::new()
    [Windows.Media.VisualTreeHelper]::SetRootDpi($sample,[Windows.DpiScale]::new($scale,$scale))
    [Windows.Media.TextOptions]::SetTextFormattingMode($sample,[Windows.Media.TextOptions]::GetTextFormattingMode($badge))
    $sample.FontSize = $badge.FontSize
    $sample.FontFamily = $badge.FontFamily
    $sample.FontWeight = $badge.FontWeight
    $sample.Text = $badge.Text
    $sample.Measure([Windows.Size]::new(1000,1000))
    if ($sample.DesiredSize.Width -gt $badge.ActualWidth+1 -or $badge.ActualWidth+17 -gt $badge.Parent.ActualWidth) {
        throw 'Page state text cropped by previous badge size'
    }
    if ([Math]::Abs([Windows.Media.VisualTreeHelper]::GetDpi($badge).DpiScaleX - $scale) -gt 0.0001) {
        throw 'Layout DPI did not propagate to the badge'
    }
    $w = [int][Math]::Ceiling($size.Width*$scale)
    $h = [int][Math]::Ceiling($size.Height*$scale)
    $image = [Windows.Media.Imaging.RenderTargetBitmap]::new($w,$h,96*$scale,96*$scale,[Windows.Media.PixelFormats]::Pbgra32)
    $image.Render($view)
    return $image
}
function Save-Rendering($image, [string]$fileName) {
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($image))
    $artifacts = Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts'
    [IO.Directory]::CreateDirectory($artifacts) | Out-Null
    $file = [IO.File]::Create((Join-Path $artifacts $fileName))
    try { $encoder.Save($file) } finally { $file.Dispose() }
}
function Save-DocRendering($image, [string]$relativePath) {
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($image))
    $docsImg = Join-Path (Split-Path -Parent $PSScriptRoot) 'docs\images'
    $target = Join-Path $docsImg $relativePath
    [IO.Directory]::CreateDirectory((Split-Path -Parent $target)) | Out-Null
    $file = [IO.File]::Create($target)
    try { $encoder.Save($file) } finally { $file.Dispose() }
}
function New-Model([string]$kind, [object[]]$values = @()) {
    return [Activator]::CreateInstance($assembly.GetType("PowerDesk.$kind",$true),$flags,$null,$values,$null)
}
function Set-ModelField($model,[string]$field,$value) {
    $model.GetType().GetField($field,$flags).SetValue($model,$value)
}
function Assert-PageFields([string]$page,[Windows.Size]$size,[string[]]$names) {
    $boxes = @{}
    foreach ($name in $names) {
        $field = $window.FindName($name)
        if ($field.Visibility -ne 'Visible' -or $field.ActualHeight -le 0 -or $field.ActualWidth -le 0) { throw "Hidden $page $name" }
        $box = $field.TransformToAncestor($view).TransformBounds([Windows.Rect]::new($field.RenderSize))
        if ($box.Left -lt -1 -or $box.Right -gt $size.Width+1 -or $box.Top -lt -1 -or $box.Bottom -gt $size.Height+1) {
            throw "Offscreen $page $name"
        }
        if ($field -is [Windows.Controls.TextBlock]) {
            $edge = $field.ContentEnd.GetCharacterRect([Windows.Documents.LogicalDirection]::Backward)
            if ($name -match '^Label[0-3]$' -and $field.DesiredSize.Width -gt $field.Parent.ActualWidth+1) {
                throw "Metric wider than card in $page $name"
            }
            if (-not $field.Text -or $edge.X -gt $field.ActualWidth+1 -or $edge.Bottom -gt $field.ActualHeight+1) {
                throw "Clipped text in $page $name (DPI $([Windows.Media.VisualTreeHelper]::GetDpi($field).DpiScaleX), $edge vs $($field.RenderSize))"
            }
        }
        if ($field -is [Windows.Controls.ListBox] -and ($field.Items.Count -eq 0 -or $field.ActualHeight -lt 22)) {
            throw "Empty data or row clipped in $page $name"
        }
        if ($field -is [Windows.Controls.ListBox]) {
            $last = $field.ItemContainerGenerator.ContainerFromIndex($field.Items.Count-1)
            if (-not $last -or $last.TransformToAncestor($field).TransformBounds([Windows.Rect]::new($last.RenderSize)).Bottom -gt $field.ActualHeight+1) {
                throw "Fixture rows clipped in $page $name"
            }
        }
        if ($field -is [Windows.Controls.Button] -and $field.Content -is [string]) {
            $label = [Windows.Controls.TextBlock]::new()
            [Windows.Media.VisualTreeHelper]::SetRootDpi($label,[Windows.Media.VisualTreeHelper]::GetDpi($field))
            [Windows.Media.TextOptions]::SetTextFormattingMode($label,[Windows.Media.TextOptions]::GetTextFormattingMode($field))
            $label.FontFamily = $field.FontFamily
            $label.FontSize = $field.FontSize
            $label.Text = $field.Content
            $label.Measure([Windows.Size]::new(1000,1000))
            if ($label.DesiredSize.Width + $field.Padding.Left + $field.Padding.Right -gt $field.ActualWidth+1 -or
                $label.DesiredSize.Height + $field.Padding.Top + $field.Padding.Bottom -gt $field.ActualHeight+1) {
                throw "Button text clipped in $page $name"
            }
        }
        $box.Inflate(-0.5,-0.5)
        foreach ($other in $boxes.Keys) {
            if ($boxes[$other].IntersectsWith($box)) { throw "Overlap $page $name $other" }
        }
        $boxes[$name] = $box
    }
}
function Assert-Layout([string]$scenario, [Windows.Size]$size) {
    $bounds = @{}
    foreach ($name in 'Heading','PageState','Workflow','LanguageToggle','Refresh','Updated','Battery','Packs','Source','Highlight','Description','Health','Capacity',
        'Cycles','Voltage','Scheme','Standby','TrendSummary','Plot','Collect','Day0','Day1','Day2','Duration0','Duration1',
        'Duration2','Energy0','Energy1','Energy2','NoUsage','ReportStatus','Privilege','Device','ActivePlan') {
        $field = $window.FindName($name)
        if ($field.Visibility -ne 'Visible') { continue }
        if ($field -is [Windows.Controls.TextBlock]) {
            if (-not $field.Text) { continue }
            $edge = $field.ContentEnd.GetCharacterRect([Windows.Documents.LogicalDirection]::Backward)
            if ($edge.X -gt $field.ActualWidth + 1 -or $edge.Bottom -gt $field.ActualHeight + 1) {
                throw "Clipped text in $scenario/$name (DPI $([Windows.Media.VisualTreeHelper]::GetDpi($field).DpiScaleX), $edge vs $($field.RenderSize))"
            }
        }
        $box = $field.TransformToAncestor($view).TransformBounds([Windows.Rect]::new($field.RenderSize))
        if ($box.Left -lt -1 -or $box.Right -gt $size.Width + 1 -or $box.Top -lt -1 -or
            $box.Bottom -gt $size.Height + 1 -or $box.Width -le 0 -or $box.Height -le 0) {
            throw "Out of bounds in $scenario/$name"
        }
        $box.Inflate(-0.5,-0.5)
        foreach ($other in $bounds.Keys) {
            if ($box.IntersectsWith($bounds[$other])) { throw "Overlap in $scenario/$name and $other" }
        }
        $bounds[$name] = $box
    }
    $chart = $window.FindName('Plot').Children[0]
    $drawing = [Windows.Media.VisualTreeHelper]::GetDrawing($chart)
    $labels = @()
    foreach ($item in $drawing.Children) {
        # WPF may wrap a formatted label in a group of glyphs for font fallback.
        if ($item -isnot [Windows.Media.GlyphRunDrawing] -and $item -isnot [Windows.Media.DrawingGroup]) { continue }
        $box = $item.Bounds
        if ($box.Left -lt -1 -or $box.Right -gt $chart.ActualWidth + 1 -or $box.Top -lt -1 -or $box.Bottom -gt $chart.ActualHeight + 1) {
            throw "Chart label clipped in $scenario"
        }
        foreach ($other in $labels) {
            $intersection = [Windows.Rect]::Intersect($other, $box)
            if ($intersection.Width -gt 1 -and $intersection.Height -gt 1) { throw "Chart label overlap in $scenario" }
        }
        $labels += $box
    }
    $minimum = if ($scenario -in 'single','multiple','win11') { 3 } else { 1 }
    if ($labels.Count -lt $minimum) { throw "Missing chart labels in $scenario" }
}
try {
    $view = $window.Content
    $licenseStream = $assembly.GetManifestResourceStream('PowerDesk.LICENSE')
    if (!$licenseStream) { throw 'The portable executable is missing the license notice' }
    $licenseReader = [IO.StreamReader]::new($licenseStream,[Text.Encoding]::UTF8)
    try { $licenseText = $licenseReader.ReadToEnd() } finally { $licenseReader.Dispose() }
    $sourceLicense = [IO.File]::ReadAllText((Join-Path (Split-Path -Parent $PSScriptRoot) 'LICENSE'))
    if ($licenseText -cne $sourceLicense -or !$licenseText.StartsWith('MIT License')) { throw 'Portable license mismatch' }
    $xamlReader = [IO.StreamReader]::new($assembly.GetManifestResourceStream('PowerDesk.MainWindow.xaml'),[Text.Encoding]::UTF8)
    try { $packagedLayout = $xamlReader.ReadToEnd() } finally { $xamlReader.Dispose() }
    if (!$packagedLayout.Contains(('v'+$assembly.GetName().Version.ToString(3)+'"'))) { throw 'Visual version mismatch' }
    Write-Host '[PASS] Portable MIT license equals repository notice, embedded UI version matches the assembly'
    $initialMachine = $type.GetField('machine',$flags).GetValue($shell)
    if ($null -ne $initialMachine.IsAdministrator -or $null -ne $initialMachine.HasBattery -or
        $null -ne $initialMachine.ActivePlan -or $window.FindName('Approve').IsEnabled) {
        throw 'Shell construction probed the local computer before the dispatcher started'
    }
    Set-Capability 'IsAdministrator' $false
    $headings = @()
    foreach ($tab in 'Sleep','Wake','Policy','Overview') {
        $button = $window.FindName($tab)
        $button.IsChecked = $true
        $heading = $window.FindName('Heading').Text
        if (-not $heading -or $heading -ne [Windows.Automation.AutomationProperties]::GetName($button) -or
            $headings -contains $heading) { throw "Navigation failed for $tab" }
        $headings += $heading
        foreach ($size in @([Windows.Size]::new(790,555), [Windows.Size]::new(982,626))) {
            $view.Measure($size)
            $view.Arrange([Windows.Rect]::new($size))
            $view.UpdateLayout()
            foreach ($control in 'Source','Battery','Standby','Scheme','Highlight','Description','Privilege','Device','ActivePlan') {
                $field = $window.FindName($control)
                if (-not $field.Text -or $field.ActualWidth -le 0 -or $field.ActualHeight -le 0) {
                    throw "Empty or hidden field $control in $tab"
                }
            }
        }
    }
    Write-Host '[PASS] Embedded WPF shell, 4 pages, 2 sizes and status fields (offscreen)'
    if (![object]::ReferenceEquals($initialMachine,$type.GetField('machine',$flags).GetValue($shell))) {
        throw 'Hidden navigation replaced the injected fixture with a live machine probe'
    }
    Write-Host '[PASS] Offscreen startup and tab changes never run a synchronous host probe'
    $parser = [Activator]::CreateInstance($assembly.GetType('PowerDesk.Parsers.BatteryReportParser'))
    $statusType = $assembly.GetType('PowerDesk.Core.BatteryStatus')
    $small = [Windows.Size]::new(790,555)
    $large = [Windows.Size]::new(982,626)
    $planId = [guid]'381b4222-f694-41f0-9685-ff5bb260df2e'
    $plan = New-Model 'Core.PowerPlan' @($planId,'Balanced')
    Set-Capability 'ActivePlan' $plan
    Set-Capability 'SupportsModernStandby' $true
    $render = $type.GetMethod('Render',$flags)
    foreach ($scenario in 'desktop','missing','single','multiple','win11') {
        $present = $scenario -ne 'desktop'
        $source = if ($present) { $scenario } else { 'win11' }
        $reader = [IO.File]::OpenText((Join-Path $PSScriptRoot "fixtures\$source.xml"))
        try { $report = $parser.Parse($reader) } finally { $reader.Dispose() }
        if (-not $report.Success) { throw "Cannot prepare $scenario" }
        $status = $statusType.GetConstructors()[0].Invoke([object[]]@($present,$true,$false,85,$null))
        Set-Capability 'Battery' $status
        Set-ShellField 'report' $report.Value
        Set-ShellField 'collected' ([datetime]::new(2026,4,30,18,0,0))
        $render.Invoke($shell,$null)
        $window.FindName('Updated').Text = '18:00:00 ' + [char]0x66F4 + [char]0x65B0
        $zhDesktop = ([string][char]0x53F0) + [char]0x5F0F + [char]0x673A
        if (-not $present -and ($window.FindName('Collect').IsEnabled -or $window.FindName('DayRows').Visibility -ne 'Collapsed' -or
            $window.FindName('Device').Text -notin 'Desktop',$zhDesktop -or $window.FindName('Health').Text -match '\d')) { throw 'Unsafe desktop view' }
        if ($scenario -eq 'multiple') {
            $selector = $window.FindName('Packs')
            if ($selector.Items.Count -ne 2 -or $window.FindName('Health').Text -ne '80%') { throw 'Missing first pack' }
            $selector.SelectedIndex = 1
            if ($window.FindName('Health').Text -ne '95%') { throw 'Missing second pack' }
        }
        foreach ($size in $small,$large) {
            $image = Get-Rendering $size
            Assert-Layout $scenario $size
            if ($Preview -and -not $Live -and $scenario -eq 'win11') {
                $name = if ($size.Width -eq 790) { 'ShellPreview-small.png' } else { 'ShellPreview.png' }
                Save-Rendering $image $name
            }
            if ($scenario -eq 'win11') {
                foreach ($factor in 125,150) {
                    $image = Get-Rendering $size ($factor / 100.0)
                    Assert-Layout $scenario $size
                    $suffix = if ($size.Width -eq 790) { '-small' } else { '' }
                    if ($Preview -and -not $Live) { Save-Rendering $image ("ShellPreview$suffix-$factor.png") }
                }
            }
        }
    }
    Write-Host '[PASS] 2A: desktop, empty history, one point, multi-pack selection and usage in both sizes'
    $chart = $window.FindName('Plot').Children[0]
    $points = $chart.GetType().GetField('points',$flags)
    $knownPoints = $points.GetValue($chart)
    $chart.ToolTip = 'hover fixture'
    for ($n=0; $n -lt 12; $n++) { $render.Invoke($shell,$null) }
    if ($chart.ToolTip -ne 'hover fixture' -or ![object]::ReferenceEquals($knownPoints, $points.GetValue($chart))) {
        throw 'Unchanged telemetry cleared the chart hover or rebuilt its history'
    }
    $chart.ToolTip = $null
    Write-Host '[PASS] Unchanged history and hover persist over repeated telemetry updates'
    $fixture = New-Model 'Interop.PowerInspection'
    $planList = [Array]::CreateInstance($plan.GetType(),1)
    $planList[0] = $plan
    Set-ModelField $fixture 'Active' $plan
    Set-ModelField $fixture 'Plans' $planList
    Set-ModelField $fixture 'ListVerified' $true
    $static = [Reflection.BindingFlags]'NonPublic,Static'
    $settings = $assembly.GetType('PowerDesk.Core.PolicySetting').GetField('All',$static).GetValue($null)
    $values = $fixture.GetType().GetField('Values',$flags).GetValue($fixture)
    foreach ($index in 0..3) {
        $acdc = [Nullable[uint32][]]@(@(1,100,1,1)[$index],@(1,100,1,2)[$index])
        $values.Add($settings[$index],$acdc)
    }
    $powerParser = New-Model 'Parsers.PowerRequestsParser'
    $sleepParser = New-Model 'Parsers.SleepStudyParser'
    $inventory = New-Model 'Interop.DeviceInventory'
    foreach ($file in 'sleep-en.xml','requests-en.txt','wake-en.txt','devices-en.txt') {
        $reader = [IO.File]::OpenText((Join-Path $PSScriptRoot "fixtures\$file"))
        try {
            if ($file -eq 'sleep-en.xml') {
                $sleepRows = $sleepParser.Parse($reader).Value
                $set = [Array]::CreateInstance($assembly.GetType('PowerDesk.Core.SleepSession'),$sleepRows.Count)
                $sleepRows.CopyTo($set,0)
                Set-ShellField 'sessions' $set
            } elseif ($file -eq 'requests-en.txt') {
                $req = $powerParser.Parse($reader).Value
                $set = [Array]::CreateInstance($assembly.GetType('PowerDesk.Core.PowerRequest'),$req.Count)
                $req.CopyTo($set,0)
                Set-ShellField 'requests' $set
            } elseif ($file -eq 'wake-en.txt') { Set-ModelField $fixture 'Wake' $powerParser.ParseLastWake($reader).Value }
            else {
                $names = $powerParser.ParseDevices($reader).Value
                foreach ($key in 'Armed','Programmable','All') { Set-ModelField $inventory $key $names }
            }
        } finally { $reader.Dispose() }
    }
    Set-ModelField $fixture 'Devices' $inventory
    $events = [Array]::CreateInstance($assembly.GetType('PowerDesk.Core.PowerEvent'),3)
    foreach ($index in 0..2) {
        $e = New-Model 'Core.PowerEvent'
        $e.Time = $sleepRows[0].End.AddMinutes(-$index)
        $e.Id = @(1,107,507)[$index]
        $events[$index] = $e
    }
    Set-ModelField $fixture 'Events' $events
    $diagnostics = New-Model 'Safety.Diagnostics'
    foreach ($property in 'Sessions','Requests','Batteries','Wake','Armed','Events') {
        $payload = $null
        if ($property -eq 'Batteries') { $payload = $type.GetField('packs',$flags).GetValue($shell) }
        elseif ($property -eq 'Armed') { $payload = $names }
        elseif ($property -eq 'Events') { $payload = $events }
        elseif ($property -eq 'Wake') { $payload = $fixture.GetType().GetField('Wake',$flags).GetValue($fixture) }
        else { $payload = $type.GetField($property.ToLowerInvariant(),$flags).GetValue($shell) }
        $diagnostics.GetType().GetProperty($property,$flags).SetValue($diagnostics,$payload)
    }
    $exportMethod = $diagnostics.GetType().GetMethod('Export',$flags)
    $reportFolder = Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts'
    [IO.Directory]::CreateDirectory($reportFolder) | Out-Null
    foreach ($format in 'md','json') {
        $samplePath = [IO.Path]::Combine($reportFolder, ('FixtureDiagnostic.' + $format))
        $exportMethod.Invoke($diagnostics,[object[]]@($samplePath,($format -eq 'json')))
        $share = [IO.File]::ReadAllText($samplePath)
        if ($share -match 'Keyboard|Audio|Stream.exe|HID-PRIVATE|PrivateVendor|HarddiskVolume|<SleepStudy|PD-80') {
            throw 'Raw source in report'
        }
        if ($format -eq 'json') {
            $doc = ConvertFrom-Json -InputObject $share
            if ($doc.batteries[0].healthPct -ne 90 -or $doc.sessions[0].dripsPct -ne 75 -or
                $doc.requests.Count -ne 4 -or $doc.offenders.Count -ne 4 -or $doc.events.Count -ne 3 -or
                $doc.lastWake[0].sourceCount -ne 1 -or $doc.armed.Count -ne 3) { throw 'Incomplete JSON report' }
        } elseif ($share -notmatch 'dripsPct' -or $share -notmatch 'Source-1') { throw 'Incomplete Markdown report' }
    }
    Write-Host '[PASS] Integrated diagnostic exports, JSON round trip, Markdown sections and redaction'
    $save = $type.GetMethod('SaveReportAsync',$flags)
    if (!$save) { throw 'Diagnostic writing still runs synchronously on the UI thread' }
    $oldContext = [Threading.SynchronizationContext]::Current
    $pump = [Windows.Threading.DispatcherFrame]::new()
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $timer = [Windows.Threading.DispatcherTimer]::new()
    $timer.Interval = [TimeSpan]::FromMilliseconds(20)
    $jsonPath = [IO.Path]::Combine($reportFolder,'FixtureDiagnostic.json')
    $expected = [IO.File]::ReadAllText($jsonPath)
    try {
        [Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new())
        Set-ShellField 'inspection' $fixture
        $saving = $save.Invoke($shell,[object[]]@($jsonPath))
        $duplicate = $save.Invoke($shell,[object[]]@($jsonPath))
        if ($saving.IsCompleted -or !$duplicate.IsCompleted -or $window.FindName('Export').IsEnabled -or
            $window.FindName('Refresh').IsEnabled) { throw 'Export did not enter exclusive background mode' }
        $timer.add_Tick({ if ($saving.IsCompleted -or $watch.Elapsed.TotalSeconds -gt 10) { $pump.Continue = $false } })
        $timer.Start()
        [Windows.Threading.Dispatcher]::PushFrame($pump)
        if (!$saving.IsCompleted -or $saving.IsFaulted -or $type.GetField('failed',$flags).GetValue($shell) -or
            !$window.FindName('Export').IsEnabled -or !$window.FindName('Refresh').IsEnabled -or
            [IO.File]::ReadAllText($jsonPath) -cne $expected) { throw 'Export did not finish cleanly' }
    } finally {
        $timer.Stop()
        [Threading.SynchronizationContext]::SetSynchronizationContext($oldContext)
    }
    Write-Host '[PASS] Dispatcher remains available during export, concurrent save rejected and JSON verified'
    $preset = $assembly.GetType('PowerDesk.Core.Preset').GetField('All',$static).GetValue($null)[0]
    $change = New-Model 'Core.PowerDiff' @($planId,$preset,[uint32]100,$null)
    $recordType = $assembly.GetType('PowerDesk.Core.ChangeRecord')
    $records = [Array]::CreateInstance($recordType,1)
    $state = [Enum]::Parse($assembly.GetType('PowerDesk.Core.SnapshotState'),'RolledBack')
    $records[0] = New-Model 'Core.ChangeRecord' @([guid]'12345678-1234-4123-8123-0123456789ab',
        [DateTimeOffset]::Parse('2026-04-30T07:00:00Z').UtcDateTime,$change,('A'*64),$state)
    Set-ShellField 'history' $records
    Set-ShellField 'inspection' $fixture
    foreach ($field in 'studyAt','requestsAt','inspected') { Set-ShellField $field ([datetime]::new(2026,4,30,18,0,0)) }
    $type.GetMethod('UpdateLists',$flags).Invoke($shell,$null)
    $common = @('Heading','PageState','Workflow','LanguageToggle','Refresh','Updated','Source','Battery','Highlight','Description','Health','Capacity','Cycles','Voltage',
        'Scheme','Standby','Label0','Label1','Label2','Label3','ActivePlan','Device','Privilege')
    $checks = @{
        Sleep = @('Study','CopySummary','Export','TimelineTitle','Timeline','SleepHintPanel','TopTitle','Offenders','EventTitle','Events')
        Wake = @('RequestsButton','RequestTitle','Requests','DevicesTitle','Devices','EnableWake','DisableWake')
        Policy = @('PlanTitle','Plans','PresetTitle','Presets','Preview','Scope','HistoryTitle','History','Rollback')
        Review = @('ReviewTitle','Diff','ReviewDetail','Approve','Cancel')
    }
    foreach ($tab in 'Sleep','Wake','Policy','Review') {
        if ($tab -eq 'Review') {
            if (-not $window.FindName('Preview').IsEnabled) { throw 'No eligible preset' }
            $window.FindName('Preview').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
        } else {
            $window.FindName($tab).IsChecked = $true
            Set-Capability 'ActivePlan' $plan
            Set-Capability 'Battery' $status
            Set-Capability 'SupportsModernStandby' $true
            $type.GetMethod('Render',$flags).Invoke($shell,$null)
            $type.GetMethod('Controls',$flags).Invoke($shell,$null)
        }
        if ($tab -eq 'Sleep') {
            if ($window.FindName('Offenders').Items.Count -ne 3 -or $window.FindName('Events').Items.Count -ne 3) { throw 'No session detail' }
            $window.FindName('Timeline').SelectedIndex = 1
            if ($window.FindName('Offenders').Items.Count -ne 1) { throw 'Stale selection' }
            $window.FindName('Timeline').SelectedIndex = 0
        }
        if ($tab -eq 'Wake' -and (-not $window.FindName('DisableWake').IsEnabled -or $window.FindName('EnableWake').IsEnabled)) {
            throw 'Unsafe wake controls'
        }
        foreach ($size in $small,$large) {
            $image = Get-Rendering $size
            Assert-PageFields $tab $size ($common + $checks[$tab])
            if ($Preview -and -not $Live) {
                $suffix = if ($size.Width -eq 790) { '-small.png' } else { '.png' }
                Save-Rendering $image ($tab + 'Preview' + $suffix)
            }
            foreach ($factor in 125,150) {
                $image = Get-Rendering $size ($factor / 100.0)
                Assert-PageFields $tab $size ($common + $checks[$tab])
                $suffix = if ($size.Width -eq 790) { '-small' } else { '' }
                if ($Preview -and -not $Live) {
                    Save-Rendering $image ($tab + 'Preview' + $suffix + "-$factor.png")
                }
            }
        }
    }
    Write-Host '[PASS] WPF root DPI propagation, 125% and 150% layout, 4 pages plus review at 2 sizes'
    # Goal 1: switch language to en-US via LanguageToggle and verify all 4 pages + Review at 2 sizes and 100%/125%/150% DPI
    $window.FindName('LanguageToggle').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    if ($window.FindName('NavSleepText').Text -cne 'Sleep Audit' -or
        $window.FindName('RefreshLabel').Text -cne 'Refresh' -or
        $window.FindName('Device').Text -cne 'Laptop') {
        throw 'LanguageToggle did not switch UI to en-US'
    }
    $window.FindName('Cancel').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    foreach ($tab in 'Overview','Sleep','Wake','Policy','Review') {
        if ($tab -eq 'Review') {
            if (-not $window.FindName('Preview').IsEnabled) { throw 'No eligible preset (en-US)' }
            $window.FindName('Preview').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
        } else {
            $window.FindName($tab).IsChecked = $true
            Set-Capability 'ActivePlan' $plan
            Set-Capability 'Battery' $status
            Set-Capability 'SupportsModernStandby' $true
            $type.GetMethod('Render',$flags).Invoke($shell,$null)
            $type.GetMethod('Controls',$flags).Invoke($shell,$null)
        }
        foreach ($size in $small,$large) {
            foreach ($factor in 100,125,150) {
                $image = Get-Rendering $size ($factor / 100.0)
                if ($tab -eq 'Overview') {
                    Assert-Layout 'en-US' $size
                } else {
                    Assert-PageFields ('en-' + $tab) $size ($common + $checks[$tab])
                }
            }
        }
    }
    $zhSleep = ([string][char]0x7761) + [char]0x7720 + [char]0x5BA1 + [char]0x8BA1
    $zhConfirm = ([string][char]0x786E) + [char]0x8BA4 + [char]0x5DEE + [char]0x5F02
    $window.FindName('LanguageToggle').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    if ($window.FindName('NavSleepText').Text -cne $zhSleep -or
        !$window.FindName('ReviewTitle').Text.Contains($zhConfirm)) {
        throw 'LanguageToggle did not switch UI and active review back to zh-CN'
    }
    $window.FindName('Cancel').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    $window.FindName('Policy').IsChecked = $true
    $window.FindName('Preview').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    Write-Host '[PASS] Goal 1: bilingual zh-CN/en-US toggle, active review refresh and zero-clip layout (2 sizes x 100/125/150% DPI)'
    $drift = New-Model 'Core.PowerPlan' @([guid]'11111111-1111-4111-8111-111111111111','Different')
    Set-Capability 'ActivePlan' $drift
    $type.GetMethod('Controls',$flags).Invoke($shell,$null)
    if ($window.FindName('Approve').IsEnabled -or -not $window.FindName('Cancel').IsEnabled) {
        throw 'Stale preview still offers authorization'
    }
    Set-Capability 'ActivePlan' $plan
    $type.GetMethod('Controls',$flags).Invoke($shell,$null)
    if ($window.FindName('Approve').IsEnabled) { throw 'Reverted plan revived a stale preview' }
    $window.FindName('Cancel').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    if ($window.FindName('Review').Visibility -ne 'Collapsed') { throw 'Review was not cancelled' }
    $window.FindName('Overview').IsChecked = $true
    Write-Host '[PASS] 2B/2C: populated audit, wake, policy and Dry-Run layout at both sizes, selection and cancel'
    for ($i=0; $i -lt 5; $i++) {
        foreach ($tab in 'Policy','Wake','Sleep','Overview') {
            $window.FindName($tab).IsChecked = $true
            if ($window.FindName('Review').Visibility -ne 'Collapsed' -or
                $window.FindName('Heading').Text -ne [Windows.Automation.AutomationProperties]::GetName($window.FindName($tab))) {
                throw 'Stale page after rapid navigation'
            }
        }
    }
    Write-Host '[PASS] Preview drift is terminal, repeated page changes cannot restore a stale approval'
    $window.FindName('Wake').IsChecked = $true
    $disable = $window.FindName('DisableWake')
    $enable = $window.FindName('EnableWake')
    $devices = $window.FindName('Devices')
    $devices.SelectedIndex = 0
    if (!$disable.IsEnabled -or $enable.IsEnabled) { throw 'Armed device has the wrong action' }
    $disable.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    if ($window.FindName('Review').Visibility -ne 'Visible' -or !$window.FindName('Diff').Text.Contains($names[0]) -or
        !$window.FindName('Approve').IsEnabled -or $disable.IsEnabled) { throw 'No locked device preview' }
    $window.FindName('Cancel').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    $deviceKey = $inventory.GetType().GetMethod('Key',$static).Invoke($null,[object[]]@($names[0]))
    $recovery = [Array]::CreateInstance($recordType,1)
    $applied = [Enum]::Parse($assembly.GetType('PowerDesk.Core.SnapshotState'),'Applied')
    $recovery[0] = New-Model 'Core.ChangeRecord' @([guid]'42345678-1234-4123-8123-0123456789ab',
        [DateTimeOffset]::Parse('2026-04-30T07:00:00Z').UtcDateTime,$change,('C'*64),$applied)
    Set-ShellField 'history' $recovery
    $cpuValues = $values[$settings[1]]
    $cpuValues[1] = [uint32]61
    $type.GetMethod('UpdateLists',$flags).Invoke($shell,$null)
    if ($window.FindName('Rollback').IsEnabled -or $window.FindName('Preview').IsEnabled -or
        !$window.FindName('Rollback').ToolTip) { throw 'A third value offered policy rollback' }
    $cpuValues[1] = [uint32]80
    $type.GetMethod('Controls',$flags).Invoke($shell,$null)
    if (!$window.FindName('Rollback').IsEnabled) { throw 'Target value refused policy rollback' }
    $cpuValues[1] = [uint32]100
    Set-ModelField $inventory 'Armed' ([string[]]@($names[1],$names[2]))
    foreach ($id in $planId,$drift.Id) {
        $wakeDiff = New-Model 'Core.PowerDiff' @($id,$null,[uint32]1,$deviceKey)
        $recovery[0] = New-Model 'Core.ChangeRecord' @([guid]'22345678-1234-4123-8123-0123456789ab',
            [DateTimeOffset]::Parse('2026-04-30T07:00:00Z').UtcDateTime,$wakeDiff,('B'*64),$applied)
        Set-ShellField 'history' $recovery
        $type.GetMethod('UpdateLists',$flags).Invoke($shell,$null)
        $devices.SelectedIndex = 2
        if ($id -ne $planId) {
            if ($enable.IsEnabled -or $disable.IsEnabled) { throw 'Wake restore offered on a different active plan' }
            continue
        }
        if ($disable.IsEnabled -or !$enable.IsEnabled) { throw 'No recoverable device' }
        $enable.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
        if (!$window.FindName('ReviewDetail').Text.Contains('22345678-1234-4123-8123-0123456789ab') -or
            !$window.FindName('Approve').IsEnabled) { throw 'Wrong device snapshot selected' }
        $window.FindName('Cancel').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    }
    Set-ShellField 'history' $records
    Set-ModelField $inventory 'Armed' $names
    Write-Host '[PASS] Device disable and restore previews, cancelled without UAC, active-plan mismatch blocked'
    $longName = 'HID test ' + ('keyboard ' * 14) + 'end'
    $names[0] = $longName
    $req[1].Owner = $longName
    $type.GetMethod('UpdateLists',$flags).Invoke($shell,$null)
    $image = Get-Rendering $small
    foreach ($key in 'Devices','Requests') {
        $rowIndex = if ($key -eq 'Devices') { 0 } else { 1 }
        $row = $window.FindName($key).Items[$rowIndex]
        $last = $row.Children[$row.Children.Count-1]
        if (-not $row.ToolTip.Contains($longName) -or $last.TextTrimming -ne 'CharacterEllipsis' -or
            $last.ActualWidth -le 0 -or $last.ActualWidth -gt $row.ActualWidth) { throw "Unsafe long name in $key" }
    }
    Set-ModelField $fixture 'Events' $null
    $window.FindName('Sleep').IsChecked = $true
    Set-Capability 'SupportsModernStandby' $false
    Set-ShellField 'sessions' $null
    $type.GetMethod('UpdateLists',$flags).Invoke($shell,$null)
    $render.Invoke($shell,$null)
    $image = Get-Rendering $small
    if ($window.FindName('Study').IsEnabled -or $window.FindName('Events').Items.Count -ne 1 -or
        -not $window.FindName('Events').Items[0].Text) { throw 'No fallback for unavailable events or S3' }
    $window.FindName('Overview').IsChecked = $true
    Write-Host '[PASS] Long device and driver ellipsis with full tooltip, S3 and unavailable event log states'
    # BUG-01: Dry-Run review surfaces portable/user-writable location notice outside Program Files
    $window.FindName('Policy').IsChecked = $true
    Set-Capability 'ActivePlan' $plan
    Set-Capability 'SupportsModernStandby' $true
    Set-ShellField 'history' $records
    Set-ShellField 'inspection' $fixture
    $type.GetMethod('UpdateLists',$flags).Invoke($shell,$null)
    $window.FindName('Preview').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    if ($window.FindName('Review').Visibility -ne 'Visible' -or
        !$window.FindName('ReviewDetail').Text.Contains('Program Files')) {
        throw 'Dry-Run preview did not show portable directory trust notice'
    }
    $window.FindName('Cancel').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    Write-Host '[PASS] BUG-01: Dry-Run preview surfaces portable/user-writable directory trust notice'
    # BUG-08: Interrupted device snapshot while device is still Armed exposes recovery directly on Wake page
    $window.FindName('Wake').IsChecked = $true
    $armedKey = $inventory.GetType().GetMethod('Key',$static).Invoke($null,[object[]]@($names[1]))
    Set-ModelField $inventory 'Armed' $names
    $interruptedState = [Enum]::Parse($assembly.GetType('PowerDesk.Core.SnapshotState'),'RecoveryRequired')
    $wakeDiff2 = New-Model 'Core.PowerDiff' @($planId,$null,[uint32]1,$armedKey)
    $interruptedHistory = [Array]::CreateInstance($recordType,1)
    $interruptedHistory[0] = New-Model 'Core.ChangeRecord' @([guid]'52345678-1234-4123-8123-0123456789ab',
        [DateTimeOffset]::Parse('2026-04-30T08:00:00Z').UtcDateTime,$wakeDiff2,('D'*64),$interruptedState)
    Set-ShellField 'history' $interruptedHistory
    $type.GetMethod('UpdateLists',$flags).Invoke($shell,$null)
    $devices.SelectedIndex = 1
    if ($disable.IsEnabled -or !$enable.IsEnabled) { throw 'Interrupted armed device recovery unreachable on Wake page' }
    $enable.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    if (!$window.FindName('ReviewDetail').Text.Contains('52345678-1234-4123-8123-0123456789ab')) {
        throw 'Wake page did not open recovery preview for interrupted armed device'
    }
    $window.FindName('Cancel').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    Set-ShellField 'history' $records
    Write-Host '[PASS] BUG-08: interrupted armed device exposes direct recovery preview on Wake page'
    # BUG-09: concurrent RefreshProbeAsync queues a follow-up probe instead of silently dropping manual refresh
    $oldSync = [Threading.SynchronizationContext]::Current
    $qPump = [Windows.Threading.DispatcherFrame]::new()
    $qTimer = [Windows.Threading.DispatcherTimer]::new()
    $qTimer.Interval = [TimeSpan]::FromMilliseconds(20)
    $qWatch = [Diagnostics.Stopwatch]::StartNew()
    try {
        [Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new())
        $refreshProbe = $type.GetMethod('RefreshProbeAsync',$flags)
        $first = $refreshProbe.Invoke($shell,$null)
        $second = $refreshProbe.Invoke($shell,$null)
        $queued = $type.GetField('refreshQueued',$flags).GetValue($shell)
        $qTimer.add_Tick({ if ($first.IsCompleted -or $qWatch.Elapsed.TotalSeconds -gt 10) { $qPump.Continue = $false } })
        $qTimer.Start()
        [Windows.Threading.Dispatcher]::PushFrame($qPump)
        if (!$first.IsCompleted -or $first.IsFaulted -or !$second.IsCompleted -or !$queued -or
            $type.GetField('refreshQueued',$flags).GetValue($shell)) {
            throw 'Queued refresh probe did not run follow-up detection cleanly'
        }
    } finally {
        $qTimer.Stop()
        [Threading.SynchronizationContext]::SetSynchronizationContext($oldSync)
    }
    Write-Host '[PASS] BUG-09: concurrent manual refresh queues and executes follow-up probe cleanly'
    # Goal 3: CopySummary redacted clipboard export, SleepAdvisor hint visibility, keyboard navigation and long plan tooltip
    $script:copied = $null
    $type.GetField('ClipboardWriter', $flags).SetValue($shell, [Action[string]]{ param($text) $script:copied = $text })
    $window.FindName('Sleep').IsChecked = $true
    $sr = [IO.File]::OpenText((Join-Path $PSScriptRoot 'fixtures\sleep-en.xml'))
    try { $sleepList = $sleepParser.Parse($sr).Value } finally { $sr.Dispose() }
    $goal3Sessions = [Array]::CreateInstance($assembly.GetType('PowerDesk.Core.SleepSession'), $sleepList.Count)
    $sleepList.CopyTo($goal3Sessions, 0)
    Set-ShellField 'sessions' $goal3Sessions
    Set-ShellField 'inspection' $fixture
    $type.GetMethod('UpdateLists',$flags).Invoke($shell,$null)
    $window.FindName('Timeline').SelectedIndex = 0
    $hintPanel = $window.FindName('SleepHintPanel')
    $hintText = $window.FindName('SleepHint')
    if ($hintPanel.Visibility -ne 'Visible' -or -not $hintText.Text -or $hintText.ToolTip -ne $hintText.Text) {
        throw 'SleepHintPanel did not display factual guidance on anomalous session'
    }
    $window.FindName('Timeline').SelectedIndex = 1
    if ($hintPanel.Visibility -ne 'Collapsed') {
        throw 'SleepHintPanel remained visible on normal session'
    }
    $window.FindName('Timeline').SelectedIndex = 0
    $window.FindName('CopySummary').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    if (-not $script:copied -or !$script:copied.StartsWith('# PowerDesk') -or
        $script:copied -match 'Keyboard|Audio|Stream\.exe|HID-PRIVATE|PrivateVendor|HarddiskVolume|<SleepStudy|PD-80') {
        throw 'CopySummary produced empty or unredacted output'
    }
    $setLang.Invoke($shell, [object[]]@($enLang, $false))
    $window.FindName('CopySummary').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    if (-not $script:copied -or !$script:copied.StartsWith('# PowerDesk Redacted Diagnostics')) {
        throw 'CopySummary did not localize to en-US'
    }
    $setLang.Invoke($shell, [object[]]@($zhLang, $false))
    $type.GetField('ClipboardWriter', $flags).SetValue($shell, $null)
    # Test Ctrl+1..4, F5 (guarded by Refresh.IsEnabled/authorizing) and Esc closing review via HandleKey
    $handleKey = $type.GetMethod('HandleKey', $flags)
    $noMod = [Windows.Input.ModifierKeys]::None
    $ctrlMod = [Windows.Input.ModifierKeys]::Control
    $ctrlPairs = @(@('D1','Overview'),@('D2','Sleep'),@('D3','Wake'),@('D4','Policy'),@('NumPad1','Overview'),@('NumPad4','Policy'))
    foreach ($pair in $ctrlPairs) {
        $k = [Enum]::Parse([Windows.Input.Key], $pair[0])
        if (-not $handleKey.Invoke($shell, [object[]]@($k, $ctrlMod)) -or -not $window.FindName($pair[1]).IsChecked) {
            throw "Ctrl+$($pair[0]) did not switch to $($pair[1])"
        }
    }
    $longPlanName = 'Custom Energy Profile ' + ('Balanced ' * 8) + 'End'
    $longPlan = New-Model 'Core.PowerPlan' @($planId, $longPlanName)
    Set-Capability 'ActivePlan' $longPlan
    $type.GetMethod('Render',$flags).Invoke($shell,$null)
    if ($window.FindName('ActivePlan').ToolTip -ne $longPlanName) {
        throw 'Long power plan name missing status bar tooltip'
    }
    $window.FindName('Overview').IsChecked = $true
    $type.GetMethod('Render',$flags).Invoke($shell,$null)
    if ($window.FindName('Scheme').ToolTip -ne $longPlanName) {
        throw 'Long power plan name missing overview card tooltip'
    }
    Set-Capability 'ActivePlan' $plan
    $type.GetMethod('Render',$flags).Invoke($shell,$null)
    $window.FindName('Policy').IsChecked = $true
    $window.FindName('Preview').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    if ($window.FindName('Review').Visibility -ne 'Visible') { throw 'Preview did not open before Escape check' }
    if ($handleKey.Invoke($shell, [object[]]@([Windows.Input.Key]::F5, $noMod))) {
        throw 'F5 triggered while Dry-Run review was open'
    }
    Set-ShellField 'authorizing' $true
    if ($handleKey.Invoke($shell, [object[]]@([Windows.Input.Key]::Escape, $noMod))) {
        throw 'Escape cancelled review while authorizing'
    }
    Set-ShellField 'authorizing' $false
    if (-not $handleKey.Invoke($shell, [object[]]@([Windows.Input.Key]::Escape, $noMod)) -or
        $window.FindName('Review').Visibility -ne 'Collapsed') {
        throw 'Escape did not cancel Dry-Run review'
    }
    if ($window.FindName('Refresh').ToolTip -notmatch 'F5' -or $window.FindName('Policy').ToolTip -notmatch 'Ctrl\+4') {
        throw 'Shortcut tooltips missing'
    }
    Write-Host '[PASS] Goal 3: redacted clipboard summary, factual sleep hints, Ctrl+1..4/F5/Esc shortcuts and long plan tooltip'
    # BUG-14 & GAP-10: live language switch re-translates active notice, Updated, report error, clipboard COM error and Chinese SleepStudy types
    $setLang.Invoke($shell, [object[]]@($zhLang, $false))
    $window.FindName('Policy').IsChecked = $true
    $window.FindName('Preview').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    $setLang.Invoke($shell, [object[]]@($enLang, $false))
    if (!$window.FindName('Battery').Text.Contains('Not applied')) {
        throw 'Active Dry-Run notice stayed in previous language after toggle'
    }
    $window.FindName('Cancel').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    $type.GetField('ClipboardWriter', $flags).SetValue($shell, [Action[string]]{
        param($text)
        throw [Runtime.InteropServices.COMException]::new('CLIPBRD_E_CANT_OPEN', -2147221040)
    })
    $window.FindName('Sleep').IsChecked = $true
    $setLang.Invoke($shell, [object[]]@($zhLang, $false))
    $window.FindName('CopySummary').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    if (-not $type.GetField('failed', $flags).GetValue($shell) -or $window.FindName('Battery').Text.Contains('Copy failed')) {
        throw 'Clipboard COMException did not degrade to localized zh-CN error notice'
    }
    $setLang.Invoke($shell, [object[]]@($enLang, $false))
    if (!$window.FindName('Battery').Text.Contains('Copy failed')) {
        throw 'Clipboard error notice did not re-translate to en-US'
    }
    $type.GetField('ClipboardWriter', $flags).SetValue($shell, $null)
    Set-ShellField 'probedAt' ([datetime]::new(2026,4,30,18,5,6))
    Set-ShellField 'error' 'Error.BatteryTimeout'
    $window.FindName('Overview').IsChecked = $true
    $setLang.Invoke($shell, [object[]]@($zhLang, $false))
    $zhUpdated = $window.FindName('Updated').Text
    $zhErr = $window.FindName('ReportStatus').Text
    $setLang.Invoke($shell, [object[]]@($enLang, $false))
    if ($window.FindName('Updated').Text -ceq $zhUpdated -or !$window.FindName('Updated').Text.Contains('18:05:06') -or
        $window.FindName('ReportStatus').Text -ceq $zhErr -or !$window.FindName('ReportStatus').Text.Contains('timed out')) {
        throw 'Overview Updated timestamp or report error stayed in previous language'
    }
    Set-ShellField 'error' $null
    $zhStudyReader = [IO.File]::OpenText((Join-Path $PSScriptRoot 'fixtures\sleep-zh.xml'))
    try { $zhStudyRows = $sleepParser.Parse($zhStudyReader).Value } finally { $zhStudyReader.Dispose() }
    $zhStudyArr = [Array]::CreateInstance($assembly.GetType('PowerDesk.Core.SleepSession'), $zhStudyRows.Count)
    $zhStudyRows.CopyTo($zhStudyArr, 0)
    Set-ShellField 'sessions' $zhStudyArr
    $window.FindName('Sleep').IsChecked = $true
    $type.GetMethod('UpdateLists',$flags).Invoke($shell,$null)
    $window.FindName('Timeline').SelectedIndex = 0
    $zhRowText = $window.FindName('Timeline').Items[0].Children[$window.FindName('Timeline').Items[0].Children.Count-1].Text
    $zhOffText = $window.FindName('Offenders').Items[0].Children[$window.FindName('Offenders').Items[0].Children.Count-1].Text
    if ($zhRowText -cne 'Modern Standby' -or !$zhOffText.Contains('Device')) {
        throw "Chinese SleepStudy types leaked into en-US UI: row=$zhRowText off=$zhOffText"
    }
    $setLang.Invoke($shell, [object[]]@($zhLang, $false))
    Write-Host '[PASS] BUG-14: hot language switch re-translates notice, Updated, error, COMException fallback and Chinese SleepStudy types'
    # BUG-16: open ComboBox suppresses hotkeys, Escape requires no modifiers, exporting notice survives tab switch
    $handleKeyCore = $type.GetMethod('HandleKeyCore', $flags)
    $window.FindName('Policy').IsChecked = $true
    # Offscreen unshown WPF windows coerce ComboBox.IsDropDownOpen to false until Loaded;
    # exercise the shared guard directly to keep the test side-effect free (no live PowerInspection).
    if ($handleKeyCore.Invoke($shell, [object[]]@([Windows.Input.Key]::F5, $noMod, $true)) -or
        $handleKeyCore.Invoke($shell, [object[]]@([Windows.Input.Key]::D1, $ctrlMod, $true)) -or
        $handleKeyCore.Invoke($shell, [object[]]@([Windows.Input.Key]::Escape, $noMod, $true))) {
        throw 'Hotkeys fired while ComboBox dropdown was open'
    }
    $window.FindName('Preview').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    if ($handleKey.Invoke($shell, [object[]]@([Windows.Input.Key]::Escape, $ctrlMod)) -or
        $window.FindName('Review').Visibility -ne 'Visible') {
        throw 'Modified Ctrl+Escape cancelled Dry-Run review'
    }
    if (-not $handleKey.Invoke($shell, [object[]]@([Windows.Input.Key]::Escape, $noMod)) -or
        $window.FindName('Review').Visibility -ne 'Collapsed') {
        throw 'Unmodified Escape did not cancel Dry-Run review'
    }
    Set-ShellField 'exporting' $true
    Set-ShellField 'notice' 'Notice.Exporting'
    $window.FindName('Wake').IsChecked = $true
    if ($type.GetField('notice', $flags).GetValue($shell) -cne 'Notice.Exporting') {
        throw 'Tab switch wiped active exporting notice'
    }
    Set-ShellField 'exporting' $false
    Set-ShellField 'notice' $null
    Set-ShellField 'sessions' $goal3Sessions
    Write-Host '[PASS] BUG-16: open ComboBox guards hotkeys, Escape checks modifiers and tab switch preserves exporting notice'
    # Goal 4: deterministic async concurrency, language switch during refresh, and window close cancellation
    $fw = @('Framework64', 'Framework') | ForEach-Object {
        Join-Path ([Environment]::GetFolderPath('Windows')) ("Microsoft.NET\{0}\v4.0.30319" -f $_)
    } | Where-Object { Test-Path -LiteralPath (Join-Path $_ 'csc.exe') } | Select-Object -First 1
    if (-not $fw) { throw 'System .NET Framework 4.x csc.exe missing' }
    $probeDir = Join-Path ([IO.Path]::GetTempPath()) ('PowerDesk-Probe-' + [Guid]::NewGuid().ToString('N'))
    [IO.Directory]::CreateDirectory($probeDir) | Out-Null
    $probeCs = Join-Path $probeDir 'GatedMachineProbe.cs'
    $probeDll = Join-Path $probeDir 'GatedProbe.dll'
    [IO.File]::WriteAllText($probeCs, @'
using System;
using System.Threading;
using PowerDesk.Core;
namespace PowerDesk.Tests {
    public sealed class GatedMachineProbe : IMachineProbe {
        public readonly ManualResetEventSlim Started = new ManualResetEventSlim(false);
        public readonly ManualResetEventSlim Release = new ManualResetEventSlim(false);
        public OperationResult<BatteryStatus> ReadBattery() {
            Started.Set();
            Release.Wait(5000);
            return OperationResult<BatteryStatus>.Ok(new BatteryStatus(true, true, false, 85, null));
        }
        public OperationResult<bool> ReadModernStandby() { return OperationResult<bool>.Ok(true); }
        public OperationResult<bool> ReadAdministrator() { return OperationResult<bool>.Ok(false); }
        public OperationResult<PowerPlan> ReadActivePlan() {
            return OperationResult<PowerPlan>.Ok(new PowerPlan(new Guid("381b4222-f694-41f0-9685-ff5bb260df2e"), "Balanced"));
        }
    }
}
'@, [Text.Encoding]::UTF8)
    $resolveHandler = [ResolveEventHandler]{
        param($sender, $eventArgs)
        if ($eventArgs.Name.StartsWith('PowerDesk,', [StringComparison]::Ordinal)) { return $assembly }
        return $null
    }
    try {
        & (Join-Path $fw 'csc.exe') /nologo /noconfig /nostdlib+ /langversion:5 /warn:4 /warnaserror+ /target:library "/reference:$fw\mscorlib.dll" "/reference:$fw\System.dll" "/reference:$path" "/out:$probeDll" $probeCs
        if ($LASTEXITCODE -ne 0) { throw "GatedMachineProbe compile failed ($LASTEXITCODE)" }
        $probeAsm = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($probeDll))
    } finally {
        if (Test-Path -LiteralPath $probeDir) { Remove-Item -LiteralPath $probeDir -Recurse -Force }
    }
    $gatedProbeType = $null
    $oldSync4 = [Threading.SynchronizationContext]::Current
    [AppDomain]::CurrentDomain.add_AssemblyResolve($resolveHandler)
    try {
        $gatedProbeType = $probeAsm.GetType('PowerDesk.Tests.GatedMachineProbe', $true)
        $probe1 = [Activator]::CreateInstance($gatedProbeType)
        $s1 = [Activator]::CreateInstance($type, $flags, $null, [object[]]@($probe1), $null)
        $type.GetField('PersistLanguage', $flags).SetValue($s1, $false)
        $setLang.Invoke($s1, [object[]]@($zhLang, $false))
        $w1 = $type.GetField('Window', $flags).GetValue($s1)
        try {
            [Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new())
            $t1 = $type.GetMethod('RefreshProbeAsync', $flags).Invoke($s1, $null)
            if (-not $probe1.Started.Wait(5000)) { throw 'Gated probe did not start' }
            if (-not $type.GetField('probing', $flags).GetValue($s1)) { throw 'Shell did not enter probing state' }
            $w1.FindName('LanguageToggle').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
            if ($w1.FindName('NavSleepText').Text -cne 'Sleep Audit') { throw 'Mid-flight toggle to en-US failed' }
            $w1.FindName('LanguageToggle').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
            $w1.FindName('LanguageToggle').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
            $probe1.Release.Set()
            $pump1 = [Windows.Threading.DispatcherFrame]::new()
            $watch1 = [Diagnostics.Stopwatch]::StartNew()
            $tick1 = [Windows.Threading.DispatcherTimer]::new()
            $tick1.Interval = [TimeSpan]::FromMilliseconds(15)
            $tick1.add_Tick({ if ($t1.IsCompleted -or $watch1.Elapsed.TotalSeconds -gt 8) { $pump1.Continue = $false } })
            $tick1.Start()
            try { [Windows.Threading.Dispatcher]::PushFrame($pump1) } finally { $tick1.Stop() }
            if (-not $t1.IsCompleted -or $t1.IsFaulted -or $type.GetField('probing', $flags).GetValue($s1) -or
                $w1.FindName('Device').Text -cne 'Laptop' -or $w1.FindName('Privilege').Text -cne 'Standard' -or
                $w1.FindName('Source').Text -cne 'AC Power') {
                throw 'Language switch during in-flight async refresh failed or reverted language'
            }
        } finally {
            $probe1.Release.Set()
            $w1.Close()
            [Threading.SynchronizationContext]::SetSynchronizationContext($oldSync4)
        }
        $probe2 = [Activator]::CreateInstance($gatedProbeType)
        $s2 = [Activator]::CreateInstance($type, $flags, $null, [object[]]@($probe2), $null)
        $type.GetField('PersistLanguage', $flags).SetValue($s2, $false)
        $w2 = $type.GetField('Window', $flags).GetValue($s2)
        try {
            [Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new())
            $type.GetField('authorizing', $flags).SetValue($s2, $true)
            $w2.Close()
            if ($type.GetField('closed', $flags).GetValue($s2)) { throw 'Window closed while authorizing' }
            $type.GetField('authorizing', $flags).SetValue($s2, $false)
            $t2 = $type.GetMethod('RefreshProbeAsync', $flags).Invoke($s2, $null)
            if (-not $probe2.Started.Wait(5000)) { throw 'Second gated probe did not start' }
            $w2.Close()
            $life2 = $type.GetField('lifetime', $flags).GetValue($s2)
            $timer2 = $type.GetField('timer', $flags).GetValue($s2)
            if (-not $type.GetField('closed', $flags).GetValue($s2) -or -not $life2.IsCancellationRequested -or $timer2.IsEnabled) {
                throw 'Window.Close did not cancel lifetime or stop timer'
            }
            $probe2.Release.Set()
            $pump2 = [Windows.Threading.DispatcherFrame]::new()
            $watch2 = [Diagnostics.Stopwatch]::StartNew()
            $tick2 = [Windows.Threading.DispatcherTimer]::new()
            $tick2.Interval = [TimeSpan]::FromMilliseconds(15)
            $tick2.add_Tick({ if ($t2.IsCompleted -or $watch2.Elapsed.TotalSeconds -gt 8) { $pump2.Continue = $false } })
            $tick2.Start()
            try { [Windows.Threading.Dispatcher]::PushFrame($pump2) } finally { $tick2.Stop() }
            $disposed = $false
            try { $life2.Cancel() } catch [ObjectDisposedException] { $disposed = $true }
            if (-not $disposed) {
                try { $null = $life2.Token.WaitHandle } catch [ObjectDisposedException] { $disposed = $true }
            }
            if (-not $t2.IsCompleted -or $t2.IsFaulted -or $type.GetField('probing', $flags).GetValue($s2) -or
                -not $type.GetField('stopped', $flags).GetValue($s2) -or -not $disposed) {
                throw 'Window close cleanup did not complete or dispose lifetime'
            }
        } finally {
            $probe2.Release.Set()
            if (-not $type.GetField('closed', $flags).GetValue($s2)) { $w2.Close() }
            [Threading.SynchronizationContext]::SetSynchronizationContext($oldSync4)
        }
    } finally {
        [AppDomain]::CurrentDomain.remove_AssemblyResolve($resolveHandler)
    }
    Write-Host '[PASS] Goal 4: mid-flight async language switch, close blocking during UAC and cancellation cleanup'
    $window.FindName('Overview').IsChecked = $true
    if ($ExportDocs) {
        $docSize = [Windows.Size]::new(982,626)
        $zhBalanced = ([string][char]0x5E73) + [char]0x8861
        foreach ($langTag in 'zh','en') {
            $isEn = $langTag -eq 'en'
            $langVal = if ($isEn) { $enLang } else { $zhLang }
            $docPlan = New-Model 'Core.PowerPlan' @($planId, $(if ($isEn) { 'Balanced' } else { $zhBalanced }))
            $docXml = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'fixtures\win11.xml'))
            if ($isEn) {
                $zhVendor = ([string][char]0x793A) + [char]0x4F8B + [char]0x80FD + [char]0x6E90
                $docXml = $docXml.Replace($zhVendor, 'Sample Energy')
            }
            $docReader = [IO.StringReader]::new($docXml)
            try { $docReport = $parser.Parse($docReader) } finally { $docReader.Dispose() }
            if (-not $docReport.Success) { throw 'Cannot parse win11 doc fixture' }
            $docStatus = $statusType.GetConstructors()[0].Invoke([object[]]@($true,$true,$false,85,$null))
            Set-Capability 'Battery' $docStatus
            Set-Capability 'ActivePlan' $docPlan
            Set-Capability 'SupportsModernStandby' $true
            Set-ShellField 'report' $docReport.Value
            Set-ShellField 'collected' ([datetime]::new(2026,4,30,18,0,0))
            Set-ModelField $fixture 'Active' $docPlan
            $planList[0] = $docPlan
            Set-ModelField $fixture 'Plans' $planList
            $names[0] = 'USB Keyboard'
            $req[1].Owner = 'Audio'
            Set-ModelField $inventory 'Armed' $names
            Set-ModelField $inventory 'Programmable' $names
            Set-ModelField $inventory 'All' $names
            Set-ModelField $fixture 'Events' $events
            Set-ShellField 'inspection' $fixture
            Set-ShellField 'history' $records
            Set-ShellField 'notice' $null
            Set-ShellField 'failed' $false
            $sleepReader = [IO.File]::OpenText((Join-Path $PSScriptRoot 'fixtures\sleep-en.xml'))
            try { $sleepRows = $sleepParser.Parse($sleepReader).Value } finally { $sleepReader.Dispose() }
            $sArr = [Array]::CreateInstance($assembly.GetType('PowerDesk.Core.SleepSession'),$sleepRows.Count)
            $sleepRows.CopyTo($sArr,0)
            Set-ShellField 'sessions' $sArr
            $setLang.Invoke($shell, [object[]]@($langVal, $false))
            $type.GetMethod('UpdateLists',$flags).Invoke($shell,$null)
            $prefix = if ($isEn) { 'en\' } else { '' }
            foreach ($pair in @(@('Overview','shell.png'),@('Sleep','sleep.png'),@('Wake','wake.png'),@('Policy','policy.png'),@('Review','review.png'))) {
                $viewName = $pair[0]
                $fileName = $pair[1]
                if ($viewName -eq 'Review') {
                    $window.FindName('Policy').IsChecked = $true
                    $window.FindName('Preview').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
                } else {
                    $window.FindName($viewName).IsChecked = $true
                    $type.GetMethod('Render',$flags).Invoke($shell,$null)
                    $type.GetMethod('Controls',$flags).Invoke($shell,$null)
                    if ($viewName -eq 'Overview') {
                        $window.FindName('Updated').Text = if ($isEn) { '18:00:00' } else { '18:00:00 ' + [char]0x66F4 + [char]0x65B0 }
                    }
                    if ($viewName -eq 'Sleep') { $window.FindName('Timeline').SelectedIndex = 0 }
                }
                $docImg = Get-Rendering $docSize 1.5
                Save-DocRendering $docImg ($prefix + $fileName)
                if ($viewName -eq 'Review') {
                    $window.FindName('Cancel').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
                }
            }
        }
        $setLang.Invoke($shell, [object[]]@($zhLang, $false))
        $window.FindName('Overview').IsChecked = $true
        Write-Host '[EXPORT] Saved 10 bilingual HiDPI preview images to docs/images/'
    }
    if ($Live) {
        $liveMachine = $initialMachine.GetType().GetMethod('Detect').Invoke($null,[object[]]@($probe))
        $type.GetMethod('ApplyMachine',$flags).Invoke($shell,[object[]]@($liveMachine))
        $liveProbe = [Activator]::CreateInstance($assembly.GetType('PowerDesk.Interop.WmiBatteryProbe'),$true)
        $packs = $liveProbe.GetType().GetMethod('Read',$flags,$null,[type[]]@([Nullable[bool]]),$null).Invoke($liveProbe,[object[]]@($true))
        if (-not $packs.Success) { throw 'Live WMI unavailable' }
        Set-ShellField 'live' $packs.Value
        Set-ShellField 'report' $null
        Set-ShellField 'collected' $null
        $render.Invoke($shell,$null)
        $button = $window.FindName('Collect')
        $priorContext = [Threading.SynchronizationContext]::Current
        $priorTemp = $env:TEMP
        $priorTmp = $env:TMP
        $clock = [Diagnostics.Stopwatch]::StartNew()
        $frame = [Windows.Threading.DispatcherFrame]::new()
        $poll = [Windows.Threading.DispatcherTimer]::new()
        $poll.Interval = [timespan]::FromMilliseconds(40)
        $poll.add_Tick({ if ($button.IsEnabled -or $clock.Elapsed.TotalSeconds -gt 40) { $frame.Continue = $false } })
        try {
            $env:TEMP = [IO.Path]::GetDirectoryName($path)
            $env:TMP = $env:TEMP
            [Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new())
            $button.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
            if ($button.IsEnabled) { throw 'Report click did not enter asynchronous collection' }
            $poll.Start()
            [Windows.Threading.Dispatcher]::PushFrame($frame)
            if (-not $button.IsEnabled -or -not $type.GetField('report',$flags).GetValue($shell) -or
                -not $type.GetField('collected',$flags).GetValue($shell)) { throw 'Live collection unavailable' }
        } finally {
            $poll.Stop()
            $env:TEMP = $priorTemp
            $env:TMP = $priorTmp
            [Threading.SynchronizationContext]::SetSynchronizationContext($priorContext)
        }
        foreach ($size in $small,$large) {
            $image = Get-Rendering $size
            Assert-Layout 'live' $size
            $name = if ($size.Width -eq 790) { 'ShellPreview-small.png' } else { 'ShellPreview.png' }
            if ($Preview) { Save-Rendering $image $name }
        }
        Write-Host '[PASS] Live WMI, asynchronous report button and both render sizes'
    }
} finally {
    $window.Close()
}
