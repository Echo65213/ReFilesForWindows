param(
    [switch]$Test,
    [switch]$FrameworkDependent,
    [switch]$Installer
)
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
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

    $outDir = 'artifacts/v0.3'
    $artifactsRoot = Join-Path $PSScriptRoot 'artifacts'
    $running = Get-Process -Name 'ReFilesForWindows','ReFilesForWindowns' -ErrorAction SilentlyContinue | Where-Object {
        try { !$_.Path -or $_.Path.StartsWith($artifactsRoot, [StringComparison]::OrdinalIgnoreCase) } catch { $true }
    }
    if ($running) {
        throw "检测到 ReFilesForWindows 仍在后台（系统托盘）运行，无法覆盖旧 EXE。请先在右下角托盘右键退出程序，或执行 Stop-Process -Name ReFilesForWindows -Force 后再重新运行 ./build.ps1。"
    }

    if (Test-Path $outDir) {
        try {
            Get-ChildItem -LiteralPath $outDir -File -ErrorAction SilentlyContinue | Remove-Item -Force
        } catch {
            throw "无法清理 $outDir（文件可能正被占用，请先退出正在运行的 ReFilesForWindows 程序后重试）：$($_.Exception.Message)"
        }
    }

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
        '-o', $outDir
    )
    if (!$FrameworkDependent) {
        $publishArgs += @(
            '-p:IncludeNativeLibrariesForSelfExtract=true',
            '-p:EnableCompressionInSingleFile=true'
        )
    }

    & $dotnet @publishArgs
    if ($LASTEXITCODE) { throw 'Publish failed' }

    Copy-Item -LiteralPath artifacts/v0.3/ReFilesForWindows.exe -Destination artifacts/ReFilesForWindows.exe -Force
    Get-Item artifacts/v0.3/ReFilesForWindows.exe | Select-Object FullName,Length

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

        $stageDir = 'artifacts/installer-stage'
        if (Test-Path $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force }
        & $dotnet publish src/TimeBackup.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false -p:UseSharedCompilation=false -o $stageDir
        if ($LASTEXITCODE) { throw 'Installer stage publish failed' }

        try {
            & $iscc 'installer/ReFilesForWindows.iss'
            if ($LASTEXITCODE) { throw 'Inno Setup build failed' }
            Copy-Item -LiteralPath artifacts/ReFilesForWindows-Setup-0.3.0.exe -Destination artifacts/ReFilesForWindows-Setup.exe -Force
            Get-Item artifacts/ReFilesForWindows-Setup-0.3.0.exe | Select-Object FullName,Length
        } finally {
            if (Test-Path $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force }
        }
    }
} finally { Pop-Location }
