param([switch]$Restore,[string]$Dotnet='dotnet',[string]$RuntimeDotnet='dotnet',[string]$DalamudLibPath="$env:APPDATA\XIVLauncherCN\addon\Hooks\dev")
$ErrorActionPreference='Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
if($Restore){
& $Dotnet restore (Join-Path $PSScriptRoot 'CrescentPotBridge\CrescentPotBridge.csproj') --configfile (Join-Path $PSScriptRoot 'NuGet.Config') --nologo
if($LASTEXITCODE -ne 0){throw '插件依赖检查失败'}
& $Dotnet restore (Join-Path $PSScriptRoot 'CrescentPotBridge.Tests\CrescentPotBridge.Tests.csproj') --configfile (Join-Path $PSScriptRoot 'NuGet.Config') --nologo
if($LASTEXITCODE -ne 0){throw '测试依赖检查失败'}
}
& $Dotnet build (Join-Path $PSScriptRoot 'CrescentPotBridge\CrescentPotBridge.csproj') -c Release --no-restore --nologo "-p:DalamudLibPath=$DalamudLibPath"
if($LASTEXITCODE -ne 0){throw '插件编译失败'}
& $Dotnet build (Join-Path $PSScriptRoot 'CrescentPotBridge.Tests\CrescentPotBridge.Tests.csproj') -c Release --no-restore --nologo
if($LASTEXITCODE -ne 0){throw '测试编译失败'}
& $RuntimeDotnet (Join-Path $PSScriptRoot 'CrescentPotBridge.Tests\bin\Release\net10.0\CrescentPotBridge.Tests.dll')
if($LASTEXITCODE -ne 0){throw '自动测试失败'}