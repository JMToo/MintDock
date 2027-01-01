param([string]$Binary, [string]$SyntheticFixtures)
$ErrorActionPreference = 'Stop'
if (-not $Binary) { $Binary = Join-Path $PSScriptRoot '..\..\src\bin\Release\net48\PokeCatchLauncher.exe' }
$framework = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$temp = Join-Path $PSScriptRoot ('favorite-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($temp) | Out-Null
try {
    # Load the assembly as a library. Only the fixture runs, without Edge or an account.
    $launcher = Join-Path $temp 'PokeCatchLauncher.exe'
    Copy-Item -LiteralPath $Binary -Destination $launcher
    $runner = Join-Path $temp 'DockCheck.exe'
    & (Join-Path $framework 'csc.exe') /nologo /target:exe /warnaserror+ /codepage:65001 "/out:$runner" "/r:$launcher" /r:System.Web.Extensions.dll (Join-Path $PSScriptRoot 'Favorite.csharp')
    if ($LASTEXITCODE -ne 0) { throw 'Favorite check compile failed.' }
    & $runner
    if ($LASTEXITCODE -ne 0) { throw 'Favorite migration check failed.' }
    $fx = Join-Path $framework 'WPF'
    & (Join-Path $framework 'csc.exe') /nologo /target:exe /warnaserror+ /codepage:65001 "/out:$runner" "/r:$launcher" /r:System.Xaml.dll "/r:$fx\WindowsBase.dll" "/r:$fx\PresentationFramework.dll" "/r:$fx\PresentationCore.dll" (Join-Path $PSScriptRoot 'Prompt.csharp')
    if ($LASTEXITCODE -ne 0) { throw 'WPF check compile failed.' }
    if ($SyntheticFixtures) { & $runner (Resolve-Path -LiteralPath $SyntheticFixtures).Path } else { & $runner }
    if ($LASTEXITCODE -ne 0) { throw 'WPF prompt check failed.' }
} finally {
    $full = (Resolve-Path -LiteralPath $temp).Path
    if ([IO.Path]::GetDirectoryName($full) -eq $PSScriptRoot -and [IO.Path]::GetFileName($full) -match '^favorite-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $full -Recurse -Force
    }
}
