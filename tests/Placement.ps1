param([string]$Assembly = "$PSScriptRoot\..\publish\win-x64\Luma.dll")
$ErrorActionPreference = 'Stop'
$dll = [Reflection.Assembly]::LoadFrom((Resolve-Path $Assembly).Path)
$taskbar = $dll.GetType('Luma.Taskbar', $true)
$detect = $taskbar.GetMethod('Detect', [Reflection.BindingFlags]'Static,NonPublic')
$position = $taskbar.GetMethod('Position', [Reflection.BindingFlags]'Static,NonPublic')
$available = $taskbar.GetMethod('AvailableArea', [Reflection.BindingFlags]'Static,NonPublic')
$empty = [Drawing.Rectangle]::Empty
$count = 0
foreach ($origin in 0,-1920) {
    $screen = [Drawing.Rectangle]::new($origin, -120, 1920, 1080)
    foreach ($case in @(
        @('Top', 0,0,1920,40, 0,40,1920,1040, 1532,48),
        @('Bottom', 0,1040,1920,40, 0,0,1920,1040, 1532,832),
        @('Left', 0,0,60,1080, 60,0,1860,1080, 68,872),
        @('Right', 1860,0,60,1080, 0,0,1860,1080, 1472,872)
    )) {
        $bar = [Drawing.Rectangle]::new(($origin+$case[1]), ($case[2]-120), $case[3], $case[4])
        $work = [Drawing.Rectangle]::new(($origin+$case[5]), ($case[6]-120), $case[7], $case[8])
        foreach ($mode in 'Shell','WorkArea','AutoHideShown','AutoHideMoving','AutoHideHidden','ConflictingOffset') {
            $area = if ($mode -like 'AutoHide*') { $screen } else { $work }
            $window = if ($mode -eq 'WorkArea') { $empty } else { $bar }
            if ($mode -in 'AutoHideMoving','AutoHideHidden') {
                $size = [Math]::Min($bar.Width,$bar.Height)
                $shift = if ($mode -eq 'AutoHideMoving') { [int]($size/2) } else { $size-2 }
                switch ($case[0]) {
                    'Top' { $window.Y -= $shift }
                    'Bottom' { $window.Y += $shift }
                    'Left' { $window.X -= $shift }
                    'Right' { $window.X += $shift }
                }
            }
            if ($mode -eq 'ConflictingOffset') { $area.Height -= 40 }
            $edge = $detect.Invoke($null, @($screen,$area,$window))
            if ($edge.ToString() -ne $case[0]) { throw "Detected $edge for $case ($mode)" }
            $safe = $available.Invoke($null, @($screen,$area,$window,$edge))
            if ($mode -like 'AutoHide*' -and $safe -ne $work) { throw "Unexpected area $safe for $mode" }
            $p = $position.Invoke($null, @($safe,$edge,380,200))
            $expectedX = $origin+$case[9]
            $expectedY = $case[10]-120
            if ($mode -eq 'ConflictingOffset' -and $edge -ne 'Top') { $expectedY -= 40 }
            if ($p.Item1 -ne $expectedX -or $p.Item2 -ne $expectedY) {
                throw "Unexpected position $p for $case ($mode)"
            }
            $count++
        }
    }
}
Write-Output "$count placement checks passed"
