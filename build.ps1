param(
    [switch]$Test,
    [switch]$FrameworkDependent,
    [switch]$Installer
)
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
    $version = '0.3.0'
    $dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
    if (!(Test-Path $dotnet)) { throw '需要安装 .NET 10 SDK x64' }
    $env:MSBuildEnableWorkloadResolver='false'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'

    & $dotnet build WindowsTimeMachine.slnx -m:1 -c Release -p:UseSharedCompilation=false
    if ($LASTEXITCODE) { throw 'Build failed' }

    if ($Test) {
        & $dotnet tests/bin/Release/net10.0-windows/Tests.dll
        if ($LASTEXITCODE) { throw 'Test failed' }
    }

    $artifactsRoot = Join-Path $PSScriptRoot 'artifacts'
    New-Item -ItemType Directory -Force -Path $artifactsRoot | Out-Null

    $running = Get-Process -ErrorAction SilentlyContinue | Where-Object {
        try { $_.Path -and $_.Path.StartsWith($artifactsRoot, [StringComparison]::OrdinalIgnoreCase) } catch { $false }
    }
    if ($running) {
        $names = ($running | Select-Object -ExpandProperty ProcessName -Unique) -join ', '
        throw "检测到 artifacts 目录中的程序仍在后台运行（$names），无法覆盖旧 EXE。请先在右下角托盘右键退出程序后再运行 ./build.ps1。"
    }

    $portableTarget = Join-Path $artifactsRoot "ReFilesForWindows-$version-免安装版.exe"
    $portableStage = Join-Path $artifactsRoot '.portable-stage'
    if (Test-Path $portableStage) { Remove-Item -LiteralPath $portableStage -Recurse -Force }

    $selfContained = if ($FrameworkDependent) { 'false' } else { 'true' }
    $publishArgs = @(
        'publish', 'src/TimeBackup.csproj',
        '-c', 'Release',
        '-r', 'win-x64',
        '--self-contained', $selfContained,
        '-p:PublishSingleFile=true',
        '-p:EnableSingleFileAnalyzer=false',
        '-p:DebugType=None',
        '-p:DebugSymbols=false',
        '-p:UseSharedCompilation=false',
        '-o', $portableStage
    )
    if (!$FrameworkDependent) {
        $publishArgs += @(
            '-p:IncludeNativeLibrariesForSelfExtract=true',
            '-p:EnableCompressionInSingleFile=true'
        )
    }

    try {
        & $dotnet @publishArgs
        if ($LASTEXITCODE) { throw 'Publish failed' }
        Move-Item -LiteralPath (Join-Path $portableStage 'ReFilesForWindows.exe') -Destination $portableTarget -Force
    } finally {
        if (Test-Path $portableStage) { Remove-Item -LiteralPath $portableStage -Recurse -Force }
    }
    Get-Item -LiteralPath $portableTarget | Select-Object FullName,Length

    if ($Installer) {
        $iscc = $null
        $cmd = Get-Command iscc -ErrorAction SilentlyContinue
        if ($cmd) { $iscc = $cmd.Source }
        if (!$iscc) {
            foreach ($candidate in @(
                (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
                (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'),
                (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
            )) {
                if ($candidate -and (Test-Path $candidate)) { $iscc = $candidate; break }
            }
        }
        if (!$iscc) {
            throw '未找到 Inno Setup 6 (ISCC.exe)。请先运行 winget install JRSoftware.InnoSetup 安装后再执行 ./build.ps1 -Installer'
        }

        $stageDir = Join-Path $artifactsRoot '.installer-stage'
        if (Test-Path $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force }
        & $dotnet publish src/TimeBackup.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false -p:UseSharedCompilation=false -o $stageDir
        if ($LASTEXITCODE) { throw 'Installer stage publish failed' }

        try {
            & $iscc "/DAppVersion=$version" "/DStageDir=$stageDir" "/DOutputDir=$artifactsRoot" 'installer/ReFilesForWindows.iss'
            if ($LASTEXITCODE) { throw 'Inno Setup build failed' }
            $setupTarget = Join-Path $artifactsRoot "ReFilesForWindows-$version-安装版.exe"
            Get-Item -LiteralPath $setupTarget | Select-Object FullName,Length
        } finally {
            if (Test-Path $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force }
        }
    }
} finally { Pop-Location }
