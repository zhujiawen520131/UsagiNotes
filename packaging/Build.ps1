[CmdletBinding()]
param(
    [string]$Dotnet = 'dotnet',
    [string]$MakeNsis = 'makensis',
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '..\dist')
)
$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$output = [IO.Directory]::CreateDirectory($OutputDirectory).FullName
$stageRoot = [IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) 'UsagiNotes-build')).FullName
$stage = [IO.Directory]::CreateDirectory((Join-Path $stageRoot ([guid]::NewGuid().ToString('N')))).FullName
$payload = Join-Path $stage 'app'
$project = Join-Path $root 'src\UsagiNotes.App\UsagiNotes.App.csproj'
$version = '1.1.0'
$prefix = "UsagiNotes-$version-win-x64"
$utf8 = [Text.UTF8Encoding]::new($false)

try {
    & $Dotnet publish $project -c Release -r win-x64 --self-contained true -o $payload -p:DebugType=None -p:DebugSymbols=false -p:SatelliteResourceLanguages=zh-Hans -p:NuGetAudit=false
    if ($LASTEXITCODE) { throw "dotnet publish failed ($LASTEXITCODE)" }

    $notices = [IO.Directory]::CreateDirectory((Join-Path $payload 'Notices')).FullName
    $assets = Get-Content (Join-Path $root 'src\UsagiNotes.App\obj\project.assets.json') -Raw | ConvertFrom-Json
    $runtime = Get-Content (Join-Path $payload 'UsagiNotes.runtimeconfig.json') -Raw | ConvertFrom-Json
    foreach ($framework in $runtime.runtimeOptions.includedFrameworks) {
        $id = $framework.name + '.Runtime.win-x64'
        $packagePath = $null
        foreach ($folder in $assets.packageFolders.PSObject.Properties.Name) {
            $candidate = Join-Path (Join-Path $folder $id.ToLowerInvariant()) $framework.version
            if (Test-Path $candidate -PathType Container) { $packagePath = $candidate; break }
        }
        if (!$packagePath) { throw "Missing package files: $id" }
        foreach ($file in Get-ChildItem $packagePath -File | Where-Object { $_.Name -match '^(LICENSE|THIRD-PARTY-NOTICES)' }) {
            $fileName = if ($file.Extension) { $file.Name } else { $file.Name + '.txt' }
            Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $notices ($id + '-' + $fileName))
        }
    }
    Copy-Item -LiteralPath (Join-Path $root 'README.md') -Destination $payload
    $docs = [IO.Directory]::CreateDirectory((Join-Path $payload 'docs')).FullName
    Copy-Item -LiteralPath (Join-Path $root 'docs\界面.png') -Destination $docs
    $removal = Join-Path $stage 'remove-files.nsh'
    $commands = @(
        foreach ($file in Get-ChildItem $payload -Recurse -File) {
            $relative = $file.FullName.Substring($payload.Length + 1)
            if ($relative -ne 'UsagiNotes.exe') { 'Delete "$INSTDIR\' + $relative + '"' }
        }
        foreach ($dir in Get-ChildItem $payload -Recurse -Directory | Sort-Object { $_.FullName.Length } -Descending) {
            'RMDir "$INSTDIR\' + $dir.FullName.Substring($payload.Length + 1) + '"'
        }
    )
    [IO.File]::WriteAllLines($removal, [string[]]$commands, $utf8)
    $setup = Join-Path $stage "$prefix-setup.exe"
    & $MakeNsis /INPUTCHARSET UTF8 /V2 "/DPayload=$payload" "/DRemovalList=$removal" "/DOutputExe=$setup" (Join-Path $PSScriptRoot 'UsagiNotes.nsi')
    if ($LASTEXITCODE -or !(Test-Path $setup)) { throw "NSIS compilation failed ($LASTEXITCODE)" }

    [IO.File]::WriteAllText((Join-Path $payload 'portable.flag'), '', $utf8)
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $portable = Join-Path $stage "$prefix-portable.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($payload, $portable, [IO.Compression.CompressionLevel]::Optimal, $false)
    foreach ($asset in @($setup, $portable)) {
        Copy-Item -LiteralPath $asset -Destination $output -Force
        Write-Output (Join-Path $output ([IO.Path]::GetFileName($asset)))
    }
} finally {
    if ((Split-Path $stage -Parent) -eq $stageRoot -and (Split-Path $stage -Leaf) -match '^[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
