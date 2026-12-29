$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase
$source = [Windows.Media.Imaging.BitmapImage]::new([Uri]::new((Resolve-Path (Join-Path $PSScriptRoot '..\src\Art\Compass.png')).Path))
$images = @()
foreach ($px in @(16,20,24,32,40,48,64,96,128,256)){
    $grid=[Windows.Controls.Image]::new()
    $grid.Source=$source
    [Windows.Media.RenderOptions]::SetBitmapScalingMode($grid, [Windows.Media.BitmapScalingMode]::NearestNeighbor)
    $dim=[Windows.Size]::new(128,128)
    $grid.Measure($dim)
    $grid.Arrange([Windows.Rect]::new($dim))
    $grid.UpdateLayout()
    $bitmap=[Windows.Media.Imaging.RenderTargetBitmap]::new($px,$px,96.0*$px/128,96.0*$px/128,[Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($grid)
    $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $s=[IO.MemoryStream]::new()
    $encoder.Save($s)
    $images+= [pscustomobject]@{Size=$px; Data=$s.ToArray()}
    $s.Dispose()
}
$w=[IO.BinaryWriter]::new([IO.File]::Create((Join-Path $PSScriptRoot '..\src\Launcher.ico')))
try {
   $w.Write([uint16]0)
   $w.Write([uint16]1)
   $w.Write([uint16]$images.Count)
   $offset=6+16*$images.Count
   foreach($im in $images){
       $w.Write([byte]($im.Size % 256))
       $w.Write([byte]($im.Size % 256))
       $w.Write([uint16]0)
       $w.Write([uint16]1)
       $w.Write([uint16]32)
       $w.Write([int]$im.Data.Length)
       $w.Write([int]$offset)
       $offset+=$im.Data.Length
   }
   foreach($im in $images){$w.Write([byte[]]$im.Data)}
} finally {$w.Dispose()}
