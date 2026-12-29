param([switch]$Tests, [string]$UpdateRepository = '')
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$env:DOTNET_CLI_HOME = Join-Path $PSScriptRoot 'work\.cli'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = '1'
$env:MSBuildEnableWorkloadResolver = 'false'
$env:NUGET_PACKAGES = Join-Path $PSScriptRoot 'work\packages'
New-Item -ItemType Directory -Force -Path 'work\offline', 'dist' | Out-Null
if ($UpdateRepository -and ($UpdateRepository -cnotmatch '\A[a-zA-Z0-9](?:[a-zA-Z0-9]|-(?!-)){0,38}(?<!-)/[a-zA-Z0-9_.-]{1,100}\z' -or
    $UpdateRepository -match '/\.{1,2}$|\.git$')) {
    throw 'Use -UpdateRepository owner/repo (no URL or .git suffix).'
}
function Build-LocalProject([string]$ProjectPath) {
    dotnet build $ProjectPath -c Release --nologo --source (Join-Path $PSScriptRoot 'work\offline') "-p:UpdateRepository=$UpdateRepository"
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
}
Build-LocalProject 'src\PokeCatchLauncher.csproj'
Copy-Item -LiteralPath 'src\bin\Release\net48\PokeCatchLauncher.exe' -Destination 'dist\PokeCatchLauncher.exe' -Force
if ($Tests) {
    Build-LocalProject 'tests\LauncherTests.csproj'
    & '.\tests\bin\Release\net48\LauncherTests.exe'
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
}
