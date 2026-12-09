param([Parameter(Mandatory)][string]$Exe, [string]$ChecksExe, [switch]$CompactOnly, [string]$LegacyExe)
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class UsagiQaWindow {
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct Monitor { public int Size; public Rect Screen, Work; public uint Flags; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out Rect r);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll", EntryPoint="GetMonitorInfoW")] public static extern bool GetMonitorInfo(IntPtr h, ref Monitor info);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetWindowDpiAwarenessContext(IntPtr h);
    [DllImport("user32.dll")] public static extern bool AreDpiAwarenessContextsEqual(IntPtr a, IntPtr b);
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll", EntryPoint="GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("ntdll.dll")] public static extern int NtSuspendProcess(IntPtr process);
    [DllImport("ntdll.dll")] public static extern int NtResumeProcess(IntPtr process);
    private delegate bool EnumWindow(IntPtr handle, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindow callback, IntPtr data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle, out int pid);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, uint message, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, System.Text.StringBuilder buf, int size);
    public static IntPtr NamedWindow(int target, string title) {
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, d) => {
            int owner;
            GetWindowThreadProcessId(h, out owner);
            if (owner != target) return true;
            var buf = new System.Text.StringBuilder(180);
            GetWindowText(h,buf,buf.Capacity);
            if (buf.ToString() == title) { found=h; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }
    public static void ResumeNotification(int target) {
        EnumWindows((h, d) => {
            int owner;
            GetWindowThreadProcessId(h, out owner);
            if (target == owner) PostMessage(h, 0x0218, new IntPtr(7), IntPtr.Zero);
            return true;
        }, IntPtr.Zero);
    }
}
'@
$perMonitorV2 = [IntPtr](-4)
$originalDpi = [UsagiQaWindow]::SetThreadDpiAwarenessContext($perMonitorV2)
$exePath = (Resolve-Path -LiteralPath $Exe).ProviderPath
$tempDirectory = Join-Path ([System.IO.Path]::GetTempPath()) ("UsagiUI-" + [Guid]::NewGuid().ToString("N"))
[void][IO.Directory]::CreateDirectory($tempDirectory)
$qaProcess = $null
$passed = $false
function Start-QaApp {
    $info = New-Object Diagnostics.ProcessStartInfo
    $info.FileName = $exePath
    $info.WorkingDirectory = Split-Path -LiteralPath $exePath
    $info.UseShellExecute = $false
    $info.EnvironmentVariables["USAGI_NOTES_HOME"] = $tempDirectory
    $script:qaProcess = [Diagnostics.Process]::Start($info)
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        $qaProcess.Refresh()
        if ($qaProcess.HasExited) { throw "应用提前退出($($qaProcess.ExitCode))" }
        if ($qaProcess.MainWindowHandle -ne [IntPtr]::Zero) {
            $candidate = [Windows.Automation.AutomationElement]::FromHandle($qaProcess.MainWindowHandle)
            if ($candidate.Current.AutomationId -eq "MainWindow") { return $candidate }
        }
        Start-Sleep -Milliseconds 200
    } until ($watch.Elapsed.TotalSeconds -ge 35)
    throw "未找到 MainWindow；最近窗口为 $($qaProcess.MainWindowTitle)"
}
function Find-Control($window, [string]$id) {
    $cond = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::AutomationIdProperty), $id
    $control = $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $cond)
    if ($null -eq $control) { throw "界面中缺少 $id" }
    return $control
}
function Value-Of($control) {
    return $control.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
}
function Find-Named($window, [string]$name) {
    $cond = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::NameProperty), $name
    $control = $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $cond)
    if ($null -eq $control) { throw "界面中缺少 $name" }
    return $control
}
function Wait-Window([string]$title) {
    for ($i = 0; $i -lt 50; $i++) {
        $handle = [UsagiQaWindow]::NamedWindow($qaProcess.Id, $title)
        if ($handle -ne [IntPtr]::Zero) { return [Windows.Automation.AutomationElement]::FromHandle($handle) }
        Start-Sleep -Milliseconds 100
    }
    throw "未打开对话框 $title"
}
function Set-Text($window, $id, $value) {
    (Find-Control $window $id).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($value)
}
function Stop-QaApp {
    if ($null -ne $script:qaProcess) {
        if (!$script:qaProcess.HasExited) {
            $script:qaProcess.Kill()
            if (!$script:qaProcess.WaitForExit(5000)) { throw "无法终止 QA 进程" }
        }
        $script:qaProcess.Dispose()
        $script:qaProcess = $null
    }
}
function Verify-Window {
    $hwnd = $qaProcess.MainWindowHandle
    if (![UsagiQaWindow]::AreDpiAwarenessContextsEqual([UsagiQaWindow]::GetWindowDpiAwarenessContext($hwnd), $perMonitorV2)) {
        throw "主窗口未采用 PerMonitorV2"
    }
    $display = New-Object UsagiQaWindow+Monitor
    $display.Size = [Runtime.InteropServices.Marshal]::SizeOf($display)
    $bounds = New-Object UsagiQaWindow+Rect
    if (![UsagiQaWindow]::GetWindowRect($hwnd, [ref]$bounds) -or
        ![UsagiQaWindow]::GetMonitorInfo([UsagiQaWindow]::MonitorFromWindow($hwnd, 2), [ref]$display)) {
        throw "无法检查窗口物理坐标"
    }
    $work = $display.Work
    if ($bounds.Left -lt $work.Left-12 -or $bounds.Right -gt $work.Right+12 -or
        $bounds.Top -lt $work.Top-12 -or $bounds.Bottom -gt $work.Bottom+12) { throw "窗口超出工作区" }
    Write-Output ("PASS {0}dpi, {1} monitor(s), PerMonitorV2, work area {2}x{3}, window {4}x{5}" -f
        [UsagiQaWindow]::GetDpiForWindow($hwnd),[UsagiQaWindow]::GetSystemMetrics(80),
        ($work.Right-$work.Left),($work.Bottom-$work.Top),($bounds.Right-$bounds.Left),($bounds.Bottom-$bounds.Top))
}
try {
    if ($CompactOnly) {
        . (Join-Path $PSScriptRoot 'compact.ps1')
        Test-CompactDesktop
        $passed = $true
        return
    }
    $main = Start-QaApp
    Verify-Window
    $title = "初春收件箱" + [Guid]::NewGuid().ToString("N").Substring(0,8)
    $body = "午饭后买胡萝卜，核对发票。"+[Environment]::NewLine+"第二行：折叠伞🐇。"
    Set-Text $main "NoteTitle" $title
    Set-Text $main "NoteBody" $body
    (Find-Control $main 'AddTodo').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    (Find-Named $main '待办内容').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue('购买小白菜')
    (Find-Named $main '完成待办').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        Start-Sleep -Milliseconds 150
        $status = (Find-Control $main "SaveStatus").Current.Name
        if ($status -match "已保存|已自动保存|已存|保存于") { break }
    } until ($watch.Elapsed.TotalSeconds -ge 8)
    if ($status -notmatch "已保存|已自动保存|已存|保存于") { throw "未报告保存完成：$status" }
    Stop-QaApp
    [IO.File]::WriteAllText((Join-Path $tempDirectory 'settings.json'), '{"Monitor":"QA-disconnected-monitor","Width":9900,"Height":9900,"X":-2,"Y":3}')
    $main = Start-QaApp
    Verify-Window
    Write-Output "PASS 拔除显示器的保存配置、越界位置及超大窗口回退"
    if ((Value-Of (Find-Control $main "NoteTitle")) -ne $title -or
        (Value-Of (Find-Control $main "NoteBody")) -ne $body) { throw "强杀后编辑内容未完整恢复" }
    if ((Value-Of (Find-Named $main '待办内容')) -ne '购买小白菜' -or
        (Find-Named $main '完成待办').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -ne [Windows.Automation.ToggleState]::On) { throw '待办内容或勾选状态恢复失败' }
    Write-Output "PASS 实际 WPF 客户端中文标题、多段正文、编辑后自动保存、强杀重开"
    Write-Output "PASS 新增中文待办、勾选并重启核对"
    (Find-Control $main 'PinButton').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 200
    $hwnd = $qaProcess.MainWindowHandle
    if (([UsagiQaWindow]::GetWindowLongPtr($hwnd,-20).ToInt64() -band 8) -eq 0) { throw '置顶样式没有生效' }
    (Find-Named $main '隐藏到系统托盘').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    $hideWatch = [Diagnostics.Stopwatch]::StartNew()
    while ([UsagiQaWindow]::IsWindowVisible($hwnd) -and $hideWatch.Elapsed.TotalSeconds -lt 5) { Start-Sleep -Milliseconds 100 }
    if ([UsagiQaWindow]::IsWindowVisible($hwnd) -or $qaProcess.HasExited) { throw '隐藏至托盘失败' }
    $relaunch = New-Object Diagnostics.ProcessStartInfo
    $relaunch.FileName = $exePath
    $relaunch.UseShellExecute = $false
    $relaunch.EnvironmentVariables['USAGI_NOTES_HOME'] = $tempDirectory
    $other = [Diagnostics.Process]::Start($relaunch)
    try {
        if (!$other.WaitForExit(10000) -or $other.ExitCode -ne 0) { throw '重复启动未正常转交给已有实例' }
    } finally {
        if (!$other.HasExited) { $other.Kill(); $other.WaitForExit() }
        $other.Dispose()
    }
    if (![UsagiQaWindow]::IsWindowVisible($hwnd)) { throw '已有窗口未显示' }
    Write-Output "PASS Win32 置顶、隐藏到托盘、再次启动激活同一窗口"
    (Find-Named $main '设置与备份').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    $settings = Wait-Window '设置与备份'
    (Find-Named $settings '窗口不透明度').GetCurrentPattern([Windows.Automation.RangeValuePattern]::Pattern).SetValue(.65)
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\Microsoft\Windows\CurrentVersion\Run', $true)
    try {
        if ($null -ne $key -and $null -eq $key.GetValue('UsagiNotes')) {
            $startup = (Find-Named $settings '登录 Windows 时启动并收至托盘').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
            $expected = '"' + $exePath + '" --tray'
            try {
                $startup.Toggle()
                Start-Sleep -Milliseconds 120
                if ($key.GetValue('UsagiNotes') -ne $expected) { throw '未写入预期的登录启动命令' }
                $startup.Toggle()
                Start-Sleep -Milliseconds 120
                if ($null -ne $key.GetValue('UsagiNotes')) { throw '关闭后仍保留登录启动项' }
                Write-Output 'PASS 可选登录启动设置，命令指向当前程序且带 --tray，关闭后清除'
            } finally {
                if ($key.GetValue('UsagiNotes') -eq $expected) { $key.DeleteValue('UsagiNotes', $false) }
            }
        } else { Write-Output 'SKIP 当前账户已有启动项或无法安全修改，保留原设置' }
    } finally { if ($null -ne $key) { $key.Dispose() } }
    (Find-Named $settings '完成').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 200
    $preferences = [IO.File]::ReadAllText((Join-Path $tempDirectory 'settings.json')) | ConvertFrom-Json
    if ([Math]::Abs($preferences.Opacity - .65) -gt .001) { throw '透明度设置未保存' }
    Write-Output 'PASS 设置页调整不透明度至 65% 并写入配置'
    Set-Text $main 'NoteBody' '等待从历史恢复的测试修改'
    (Find-Named $main '历史').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    $history = Wait-Window '版本历史'
    (Find-Named $history '恢复此版本').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 150
    if ((Value-Of (Find-Control $main 'NoteBody')) -ne $body) { throw '未从历史窗口恢复上一个正文版本' }
    Write-Output 'PASS 从历史窗口恢复上一版本并核对正文'
    (Find-Control $main "AddNote").GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Set-Text $main "NoteTitle" "另一张便签"
    Set-Text $main "SearchNotes" $title
    $list = Find-Control $main "NoteList"
    $itemType = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ControlTypeProperty), ([Windows.Automation.ControlType]::ListItem)
    $items = $list.FindAll([Windows.Automation.TreeScope]::Children, $itemType)
    if ($items.Count -ne 1) { throw "搜索后预期一条记录，实际 $($items.Count) 条" }
    $items[0].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    if ((Value-Of (Find-Control $main "NoteTitle")) -ne $title) { throw "搜索定位了错误便签" }
    Write-Output "PASS 新增、搜索并重新选中目标便签"
    if ($ChecksExe) {
        $checks = (Resolve-Path -LiteralPath $ChecksExe).ProviderPath
        Stop-QaApp
        $db = Join-Path $tempDirectory 'notes.db'
        $due = [long](& $checks '--seed-reminder' $db)
        if ($LASTEXITCODE -ne 0) { throw '无法生成隔离提醒便签' }
        $main = Start-QaApp
        if ([DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds() -ge $due) { throw '启动耗时越过了测试提醒，无法验证暂停' }
        if ([UsagiQaWindow]::NtSuspendProcess($qaProcess.Handle) -ne 0) { throw '无法暂停 QA 进程' }
        try {
            Start-Sleep -Milliseconds ([int]($due-[DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()+250))
        } finally {
            if ([UsagiQaWindow]::NtResumeProcess($qaProcess.Handle) -ne 0) { throw '无法恢复 QA 进程' }
        }
        [UsagiQaWindow]::ResumeNotification($qaProcess.Id)
        $pidCond = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ProcessIdProperty), ([int]$qaProcess.Id)
        $idCond = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::AutomationIdProperty), 'ReminderWindow'
        $cond = New-Object Windows.Automation.AndCondition $pidCond, $idCond
        $watch = [Diagnostics.Stopwatch]::StartNew()
        do {
            $reminder = [Windows.Automation.AutomationElement]::RootElement.FindFirst([Windows.Automation.TreeScope]::Children, $cond)
            if ($reminder) { break }
            Start-Sleep -Milliseconds 200
        } until ($watch.Elapsed.TotalSeconds -gt 20)
        if (!$reminder -or (Find-Control $reminder 'ReminderTitle').Current.Name -ne 'QA 跨时刻提醒') { throw '未出现预期补发提醒' }
        (Find-Control $reminder 'AcknowledgeReminder').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        for ($i = 0; $i -lt 30; $i++) {
            Start-Sleep -Milliseconds 120
            if (![Windows.Automation.AutomationElement]::RootElement.FindFirst([Windows.Automation.TreeScope]::Children, $cond)) { break }
        }
        & $checks '--check-acknowledged' $db
        if ($LASTEXITCODE -ne 0) { throw '确认后未持久化下一日提醒' }
        Write-Output 'PASS 暂停 QA 客户端跨越到期时间，恢复后投递电源消息，核验实际弹窗、确认与下次日期'
    }
    $passed = $true
} finally {
    Stop-QaApp
    if ($originalDpi -ne [IntPtr]::Zero) { [void][UsagiQaWindow]::SetThreadDpiAwarenessContext($originalDpi) }
    if ($passed) {
        $root = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
        $target = [IO.Path]::GetFullPath($tempDirectory)
        if ($target.StartsWith($root,[StringComparison]::OrdinalIgnoreCase) -and
            [IO.Path]::GetFileName($target) -match '^UsagiUI-[0-9a-f]{32}$') {
            Remove-Item -LiteralPath $target -Recurse -Force
        }
    } else { Write-Output "本次隔离配置保存在 $tempDirectory" }
}
