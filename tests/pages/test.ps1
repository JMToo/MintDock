param([switch]$Live, [string]$Binary, [string]$Html)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
if (-not $Binary) { $Binary = Join-Path $root 'src\bin\Release\net48\PokeCatchLauncher.exe' }
$framework = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$temp = Join-Path $PSScriptRoot ('check-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($temp) | Out-Null
try {
    $launcher = Join-Path $temp 'PokeCatchLauncher.exe'
    Copy-Item -LiteralPath $Binary -Destination $launcher
    $runner = Join-Path $temp 'DockCheck.exe'
    & (Join-Path $framework 'csc.exe') /nologo /target:exe /warnaserror+ /codepage:65001 "/out:$runner" "/r:$launcher" /r:System.Net.Http.dll (Join-Path $PSScriptRoot 'Test.csharp')
    if ($LASTEXITCODE -ne 0) { throw 'Test compile failed' }
    $flags = @()
    if ($Html) { $flags += (Resolve-Path -LiteralPath $Html).Path }
    if ($Live) { $flags += '--live' }
    & $runner @flags
    if ($LASTEXITCODE -ne 0) { throw 'Planner page tests failed' }
} finally {
    $full = (Resolve-Path -LiteralPath $temp).Path
    if ([IO.Path]::GetDirectoryName($full) -eq $PSScriptRoot -and [IO.Path]::GetFileName($full) -match '^check-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $full -Recurse -Force
    }
}
