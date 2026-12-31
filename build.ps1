param([switch]$Test)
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
    & $dotnet publish src/TimeBackup.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:EnableSingleFileAnalyzer=false -p:DebugType=None -p:DebugSymbols=false -p:UseSharedCompilation=false -o artifacts/v0.3
    if ($LASTEXITCODE) { throw 'Publish failed' }
    Copy-Item -LiteralPath artifacts/v0.3/ReFilesForWindowns.exe -Destination artifacts/ReFilesForWindowns.exe -Force
    Get-Item artifacts/v0.3/ReFilesForWindowns.exe | Select-Object FullName,Length
} finally { Pop-Location }
