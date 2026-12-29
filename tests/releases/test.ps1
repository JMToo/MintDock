param([switch]$Live)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$framework = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$sdk = dotnet --version
$compiler = Join-Path (Split-Path (Get-Command dotnet.exe).Source) "sdk\$sdk\Roslyn\bincore\csc.dll"
$temp = Join-Path $PSScriptRoot ('check-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($temp) | Out-Null
try {
    $runner = Join-Path $temp 'ReleaseTests.exe'
    $options = @('/nologo','/nostdlib+','/target:exe','/warnaserror+','/codepage:65001',"/out:$runner")
    foreach ($assembly in @('mscorlib','System','System.Core','System.Net.Http','System.Web.Extensions')) {
        $options += ('/reference:' + (Join-Path $framework ($assembly + '.dll')))
    }
    dotnet $compiler @options (Join-Path $root 'src\GitHubReleases.cs') (Join-Path $PSScriptRoot 'Test.csharp')
    if ($LASTEXITCODE -ne 0) { throw 'Release test compile failed' }
    if ($Live) { & $runner --live } else { & $runner }
    if ($LASTEXITCODE -ne 0) { throw 'Release tests failed' }
} finally {
    $full = (Resolve-Path -LiteralPath $temp).Path
    if ([IO.Path]::GetDirectoryName($full) -eq $PSScriptRoot -and [IO.Path]::GetFileName($full) -match '^check-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $full -Recurse -Force
    }
}
