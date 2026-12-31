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
    if (Test-Path $outDir) {
        Get-ChildItem -LiteralPath $outDir -File -ErrorAction SilentlyContinue | Remove-Item -Force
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
