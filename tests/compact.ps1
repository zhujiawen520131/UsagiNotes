# Loaded by desktop.ps1 -CompactOnly, which owns the process and the isolated profile.
function Get-QaRect($hwnd) {
    $r = New-Object UsagiQaWindow+Rect
    if (![UsagiQaWindow]::GetWindowRect($hwnd, [ref]$r)) { throw 'GetWindowRect failed' }
    return $r
}
function Invoke-Control($window, $id) {
    (Find-Control $window $id).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 180
}
function Assert-DipSize($hwnd, $width, $height) {
    $r = Get-QaRect $hwnd
    $scale = [UsagiQaWindow]::GetDpiForWindow($hwnd) / 96
    $actualW = ($r.Right - $r.Left) / $scale
    $actualH = ($r.Bottom - $r.Top) / $scale
    if ([Math]::Abs($actualW - $width) -gt 2 -or [Math]::Abs($actualH - $height) -gt 2) {
        throw ("Expected {0}x{1} DIP, got {2}x{3}" -f $width,$height,$actualW,$actualH)
    }
}
function Assert-Onscreen($window, $id) {
    $control = Find-Control $window $id
    $bounds = $control.Current.BoundingRectangle
    $frame = $window.Current.BoundingRectangle
    if ($control.Current.IsOffscreen -or $bounds.IsEmpty -or $bounds.Width -lt 1 -or
        $bounds.Left -lt $frame.Left - 2 -or $bounds.Right -gt $frame.Right + 2 -or
        $bounds.Top -lt $frame.Top - 2 -or $bounds.Bottom -gt $frame.Bottom + 2) {
        throw "Control clipped or offscreen: $id ($bounds) in $frame"
    }
}
function Test-CompactDesktop {
    $settingsFile = Join-Path $tempDirectory 'settings.json'
    # Existing 1.0.x data written before compact mode existed.
    [IO.File]::WriteAllText($settingsFile, '{"Width":720,"Height":480,"X":0.2,"Y":0.3,"Monitor":"QA-disconnected","Pinned":true,"Opacity":0.8}')
    if ($LegacyExe) {
        $newExecutable = $exePath
        $exePath = (Resolve-Path -LiteralPath $LegacyExe).ProviderPath
        $oldWindow = Start-QaApp
        Set-Text $oldWindow 'NoteTitle' '旧版本便签'
        Set-Text $oldWindow 'NoteBody' '来自 1.0.0 的本地加密数据'
        Stop-QaApp
        $exePath = $newExecutable
    }
    $main = Start-QaApp
    if ($LegacyExe -and (Value-Of (Find-Control $main 'NoteBody')) -ne '来自 1.0.0 的本地加密数据') { throw 'Legacy note lost during upgrade' }
    $hwnd = $qaProcess.MainWindowHandle
    Assert-DipSize $hwnd 720 480
    if (([UsagiQaWindow]::GetWindowLongPtr($hwnd,-20).ToInt64() -band 8) -eq 0) { throw 'Existing pin lost' }
    Assert-Onscreen $main 'NoteList'
    Set-Text $main 'NoteTitle' '第一张中文便签'
    Set-Text $main 'NoteBody' '窄窗口回归数据。'
    Invoke-Control $main 'AddNote'
    Set-Text $main 'NoteTitle' '第二张中文便签'
    $dpi = [UsagiQaWindow]::GetDpiForWindow($hwnd)
    $scale = $dpi / 96
    if (![UsagiQaWindow]::SetWindowPos($hwnd, [IntPtr]::Zero, 0, 0, [int](300 * $scale), [int](480 * $scale), 0x16)) { throw 'Resize failed' }
    Start-Sleep -Milliseconds 250
    Assert-DipSize $hwnd 300 480
    foreach ($id in 'CompactList','CollapseNote','NoteTitle','NoteBody') { Assert-Onscreen $main $id }
    Invoke-Control $main 'CompactList'
    foreach ($id in 'SearchNotes','NoteList','AddNote') { Assert-Onscreen $main $id }
    $list = Find-Control $main 'NoteList'
    if (![UsagiQaWindow]::SetWindowPos($hwnd,[IntPtr]::Zero,0,0,[int](300*$scale),[int](260*$scale),0x16)) { throw 'Minimum resize failed' }
    Start-Sleep -Milliseconds 150
    Assert-DipSize $hwnd 300 260
    $itemType = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ControlTypeProperty),([Windows.Automation.ControlType]::ListItem)
    $items = $list.FindAll([Windows.Automation.TreeScope]::Children,$itemType)
    if ($items.Count -ne 2) { throw 'Expected two notes in compact list' }
    $hit = $items[0].GetClickablePoint()
    $hitControl = [Windows.Automation.AutomationElement]::FromPoint($hit)
    if ($items[0].Current.IsOffscreen -or $hitControl.Current.ProcessId -ne $qaProcess.Id -or
        $list.Current.BoundingRectangle.Height -lt (25 * $scale)) { throw 'Minimum window prevents list item interaction' }
    Write-Output "PASS 300x260 DIP list has a clickable note ($($list.Current.BoundingRectangle.Height) physical pixels tall)"
    if (![UsagiQaWindow]::SetWindowPos($hwnd,[IntPtr]::Zero,0,0,[int](300*$scale),[int](480*$scale),0x16)) { throw 'Resize failed' }
    Start-Sleep -Milliseconds 150
    $selected = $false
    foreach ($item in $items) {
        $p = $item.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)
        if (!$p.Current.IsSelected) { $p.Select(); $selected = $true; break }
    }
    Start-Sleep -Milliseconds 200
    if (!$selected -or (Value-Of (Find-Control $main 'NoteTitle')) -ne '第一张中文便签') { throw 'Compact selection failed' }
    Set-Text $main 'NoteBody' '折叠后请保留我。'
    Invoke-Control $main 'CollapseNote'
    Assert-DipSize $hwnd 220 44
    Assert-Onscreen $main 'ExpandNote'
    $r = Get-QaRect $hwnd
    $hitPoint = [int]($r.Left + 28*$scale) -bor ([int]($r.Top + 21*$scale) -shl 16)
    if ([UsagiQaWindow]::SendMessage($hwnd,0x84,[IntPtr]::Zero,[IntPtr]$hitPoint).ToInt32() -ne 2) { throw 'Folded bar does not provide a native drag target' }
    if (![UsagiQaWindow]::SetWindowPos($hwnd,[IntPtr]::Zero,($r.Left+18),($r.Top+16),0,0,0x15)) { throw 'Move failed' }
    Invoke-Control $main 'ExpandNote'
    Assert-DipSize $hwnd 300 480
    $expanded = Get-QaRect $hwnd
    if ([Math]::Abs($expanded.Left-($r.Left+18)) -gt 3 -or [Math]::Abs($expanded.Top-($r.Top+16)) -gt 3) { throw 'Expanded window lost moved position' }
    if ((Value-Of (Find-Control $main 'NoteBody')) -ne '折叠后请保留我。') { throw 'Expansion lost edit' }
    Add-Type -AssemblyName System.Windows.Forms
    $origin = [System.Windows.Forms.Screen]::FromHandle($hwnd).DeviceName
    $alternate = [System.Windows.Forms.Screen]::AllScreens | Where-Object DeviceName -ne $origin | Select-Object -First 1
    if ($alternate) {
        Invoke-Control $main 'CollapseNote'
        $work = $alternate.WorkingArea
        if (![UsagiQaWindow]::SetWindowPos($hwnd,[IntPtr]::Zero,($work.Right-[int](220*$scale)),($work.Bottom-[int](44*$scale)),0,0,0x15)) { throw 'Move to alternate display failed' }
        Start-Sleep -Milliseconds 250
        Invoke-Control $main 'ExpandNote'
        if ([System.Windows.Forms.Screen]::FromHandle($hwnd).DeviceName -ne $alternate.DeviceName) { throw 'Expanded on the wrong display' }
        Assert-DipSize $hwnd 300 480
        Verify-Window
        Write-Output "PASS folded bar moved to second live display; expansion fits its work area ($([UsagiQaWindow]::GetDpiForWindow($hwnd)) DPI)"
    }
    Invoke-Control $main 'CollapseNote'
    Stop-QaApp
    $saved = [IO.File]::ReadAllText($settingsFile) | ConvertFrom-Json
    if (!$saved.Pinned -or [Math]::Abs($saved.Opacity-.8) -gt .001) { throw 'Existing preferences were lost' }
    $main = Start-QaApp
    Start-Sleep -Milliseconds 500
    Assert-DipSize $qaProcess.MainWindowHandle 300 480
    if ($alternate -and [System.Windows.Forms.Screen]::FromHandle($qaProcess.MainWindowHandle).DeviceName -ne $alternate.DeviceName) { throw 'Restart lost the saved monitor' }
    if ((Value-Of (Find-Control $main 'NoteBody')) -ne '折叠后请保留我。') { throw 'Collapsed exit lost saved note' }
    Verify-Window
    Write-Output "PASS 1.0.x preferences; two notes, 300 DIP navigation and editing; 220x44 DIP collapse; move and expand; preserved size, pin, opacity and content after forced exit at $dpi DPI."
}
