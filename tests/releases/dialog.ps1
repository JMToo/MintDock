param([string]$ExpectedRepository='', [switch]$Shots, [string]$Binary)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
if (-not $Binary) { $Binary = Join-Path $root 'dist\PokeCatchLauncher.exe' }
$framework = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$sdk = dotnet --version
$compiler = Join-Path (Split-Path (Get-Command dotnet.exe).Source) "sdk\$sdk\Roslyn\bincore\csc.dll"
$temp = Join-Path $PSScriptRoot ('check-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($temp) | Out-Null
try {
    $launcher = Join-Path $temp 'PokeCatchLauncher.exe'
    Copy-Item -LiteralPath $Binary -Destination $launcher
    $runner = Join-Path $temp 'DockCheck.exe'
    $options = @('/nologo','/nostdlib+','/target:exe','/warnaserror+','/codepage:65001',"/out:$runner","/reference:$launcher")
    foreach ($assembly in @('mscorlib','System','System.Core','System.Xaml','WPF\PresentationFramework','WPF\PresentationCore','WPF\WindowsBase')) {
        $options += ('/reference:' + (Join-Path $framework ($assembly + '.dll')))
    }
    dotnet $compiler @options (Join-Path $PSScriptRoot 'Dialog.csharp')
    if ($LASTEXITCODE -ne 0) { throw 'Dialog test compile failed' }
    if (-not $ExpectedRepository) { $ExpectedRepository='-' }
    $params=@($temp,$ExpectedRepository)
    if ($Shots) {
        $params += [IO.Directory]::CreateDirectory((Join-Path $root 'work\updates-preview')).FullName
    }
    & $runner @params
    if ($LASTEXITCODE -ne 0) { throw 'Dialog tests failed' }
} finally {
    $full = (Resolve-Path -LiteralPath $temp).Path
    if ([IO.Path]::GetDirectoryName($full) -eq $PSScriptRoot -and [IO.Path]::GetFileName($full) -match '^check-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $full -Recurse -Force
    }
}
