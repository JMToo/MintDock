$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$framework = Join-Path $env:SystemRoot 'Microsoft.NET\Framework\v4.0.30319'
# Use SDK Roslyn, as PlannerHost uses C# 7+ syntax.
$sdk = dotnet --version
$csc = Join-Path (Split-Path (Get-Command dotnet.exe).Source) "sdk\$sdk\Roslyn\bincore\csc.dll"
$source = [IO.Path]::GetFullPath((Join-Path $root '..\..\src\PlannerHost.cs'))
$work = Join-Path $root ('fixture-' + [Guid]::NewGuid().ToString('N'))
$oldTemp = $env:TEMP
$oldTmp = $env:TMP
[IO.Directory]::CreateDirectory($work) | Out-Null
try {
    $env:TEMP = $work
    $env:TMP = $work
    $fixture = Join-Path $work 'fixture.gz'
    $bytes = [Text.Encoding]::UTF8.GetBytes('<title>fixture</title>')
    $file = [IO.File]::Create($fixture)
    try {
        $gzip = [IO.Compression.GZipStream]::new($file,[IO.Compression.CompressionMode]::Compress)
        try { $gzip.Write($bytes,0,$bytes.Length) } finally { $gzip.Dispose() }
    } finally { $file.Dispose() }
    $exe = Join-Path $work 'TestDock.exe'
    $options = @('/nologo','/noconfig','/target:exe','/optimize+','/warnaserror+','/codepage:65001','/nostdlib+')
    foreach ($assembly in @('mscorlib','System','System.Core')) {
        $options += ('/reference:' + (Join-Path $framework ($assembly + '.dll')))
    }
    $options += @('/resource:' + $fixture + ',DockPlanner.gz')
    $options += @('/out:' + $exe)
    # Keep the real launcher running. Reserve a private loopback port through
    # compilation and rewrite only the copies used by this disposable fixture.
    $reservation = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    try {
        $reservation.ExclusiveAddressUse = $true
        $reservation.Start()
        $port = $reservation.LocalEndpoint.Port
        if ($port -eq 48372) { throw 'Refusing to test on the launcher port.' }
        $sources = foreach ($path in @($source, (Join-Path $root 'Tests.csharp'))) {
            $text = [IO.File]::ReadAllText($path)
            if (-not $text.Contains('48372')) { throw "Expected a launcher port in $path" }
            $copy = Join-Path $work ([IO.Path]::GetFileName($path))
            [IO.File]::WriteAllText($copy, $text.Replace('48372', [string]$port))
            $copy
        }
        # The relay suite exercises HTTP, accounts and acknowledgements offline.
        # It must never fetch a website or read the launcher's page cache.
        $pages = Join-Path $work 'PlannerPages.cs'
        [IO.File]::WriteAllText($pages, @'
namespace PokeCatchLauncher
{
    internal sealed class PlannerPages : System.IDisposable
    {
        private readonly byte[] fallback;
        internal PlannerPages(byte[] fallback) { this.fallback = fallback; }
        internal byte[] GetPage() { return fallback; }
        public void Dispose() {}
    }
}
'@
        )
        & dotnet $csc @options @sources $pages
        if ($LASTEXITCODE -ne 0) { throw 'Test compile failed.' }
    } finally { $reservation.Stop() }
    Write-Output "Relay fixture on 127.0.0.1:$port"
    & $exe $work
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
}
finally {
    $env:TEMP = $oldTemp
    $env:TMP = $oldTmp
    $full = (Resolve-Path -LiteralPath $work).Path
    if ([IO.Path]::GetDirectoryName($full) -eq $root -and [IO.Path]::GetFileName($full) -match '^fixture-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $full -Recurse -Force
    }
}
