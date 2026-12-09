[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$TestParent,
    [string]$ReleaseDirectory = (Join-Path $PSScriptRoot '..\dist')
)
$ErrorActionPreference = 'Stop'
$parent = (Resolve-Path -LiteralPath $TestParent).Path
$release = (Resolve-Path -LiteralPath $ReleaseDirectory).Path
$setup = Join-Path $release 'UsagiNotes-1.1.0-win-x64-setup.exe'
$zip = Join-Path $release 'UsagiNotes-1.1.0-win-x64-portable.zip'
$regKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\UsagiNotes'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'Usagi Notes.lnk'
if ((Test-Path $regKey) -or (Test-Path $shortcut)) { throw 'Use a test account with no existing Usagi Notes installation.' }
if (!(Test-Path $setup) -or !(Test-Path $zip)) { throw 'Release files are missing.' }
$work = [IO.Directory]::CreateDirectory((Join-Path $parent ('Usagi-QA-' + [guid]::NewGuid().ToString('N')))).FullName
$install = Join-Path $work '安装目录'
$portable = Join-Path $work '便携目录'
$profile = Join-Path $work '测试数据'
$complete = $false

function Invoke-Installer($exe, $arguments) {
    $run = Start-Process -FilePath $exe -ArgumentList $arguments -WindowStyle Hidden -PassThru -Wait
    $run.ExitCode
}
function Test-Launch($exe, $homeDir, $expectedDb) {
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $exe
    $start.UseShellExecute = $false
    if ($homeDir) { $start.EnvironmentVariables['USAGI_NOTES_HOME'] = $homeDir }
    else { $start.EnvironmentVariables.Remove('USAGI_NOTES_HOME') }
    $process = [Diagnostics.Process]::Start($start)
    try {
        $timer = [Diagnostics.Stopwatch]::StartNew()
        do {
            $process.Refresh()
            if ($process.HasExited) { throw "Unexpected exit: $($process.ExitCode)" }
            if ($process.MainWindowTitle -like 'Usagi Notes*乌萨奇便签*' -and (Test-Path $expectedDb)) { return }
            Start-Sleep -Milliseconds 150
        } until ($timer.Elapsed.TotalSeconds -gt 25)
        throw "Main window / database missing: $exe"
    } finally {
        if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }
        $process.Dispose()
    }
}

try {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $portable)
    $portableExe = Join-Path $portable 'UsagiNotes.exe'
    $pe = [IO.File]::ReadAllBytes($portableExe)
    if ([BitConverter]::ToUInt16($pe, [BitConverter]::ToInt32($pe, 0x3c) + 4) -ne 0x8664) { throw 'Expected x64 PE executable.' }
    Test-Launch $portableExe $null (Join-Path $portable 'Data\notes.db')
    'PASS x64 portable executable, bundled runtime, adjacent Data directory'

    [void][IO.Directory]::CreateDirectory($install)
    $marker = Join-Path $install 'existing.txt'
    [IO.File]::WriteAllText($marker, 'keep')
    if ((Invoke-Installer $setup @('/S', "/D=$install")) -eq 0 -or [IO.File]::ReadAllText($marker) -ne 'keep') {
        throw 'Nonempty directory protection failed.'
    }
    Remove-Item -LiteralPath $marker
    if ((Invoke-Installer $setup @('/S', "/D=$install")) -ne 0) { throw 'Installation failed.' }
    $installedExe = Join-Path $install 'UsagiNotes.exe'
    if ((Get-FileHash $installedExe).Hash -ne (Get-FileHash $portableExe).Hash) { throw 'Executable hash mismatch.' }
    if ((Get-ItemProperty $regKey).InstallLocation -ne $install -or !(Test-Path $shortcut) -or (Test-Path (Join-Path $install 'portable.flag'))) {
        throw 'Installed mode registration failed.'
    }
    Test-Launch $installedExe $profile (Join-Path $profile 'notes.db')
    "PASS installed from EXE at $install, x64 payload matches portable, main window opened"

    [IO.File]::WriteAllText($marker, 'keep')
    $databaseHash = (Get-FileHash (Join-Path $profile 'notes.db')).Hash
    if ((Invoke-Installer (Join-Path $install 'Uninstall.exe') @('/S')) -ne 0) { throw 'Uninstallation failed.' }
    if ((Test-Path $installedExe) -or (Test-Path $regKey) -or (Test-Path $shortcut) -or
        [IO.File]::ReadAllText($marker) -ne 'keep' -or (Get-FileHash (Join-Path $profile 'notes.db')).Hash -ne $databaseHash) {
        throw 'Uninstall retention or cleanup failed.'
    }
    'PASS uninstaller removed registered app and shortcut, preserved user file and database'
    $complete = $true
} finally {
    if ($complete -and (Split-Path $work -Leaf) -match '^Usagi-QA-[0-9a-f]{32}$' -and
        [IO.Path]::GetFullPath((Split-Path $work -Parent)).TrimEnd('\') -eq $parent.TrimEnd('\')) {
        Remove-Item -LiteralPath $work -Force -Recurse
    } else { Write-Output "QA files: $work" }
}
