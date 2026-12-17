# Run in an STA PowerShell session on Windows. Happy.svg is the editable source.
param([string]$Preview)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
$culture=[Globalization.CultureInfo]::InvariantCulture
function Read-Number([string]$Value) { [double]::Parse($Value,$culture) }
function Read-Point([string]$X,[string]$Y) { [Windows.Point]::new((Read-Number $X),(Read-Number $Y)) }
function Read-Color([string]$Value) { [Windows.Media.ColorConverter]::ConvertFromString($Value) }
[xml]$doc=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Happy.svg') -Raw -Encoding UTF8
$brushes=@{}
foreach($def in $doc.svg.defs.ChildNodes) {
 if ($def.gradientUnits -ne 'userSpaceOnUse') { throw 'Use absolute SVG gradients' }
 if ($def.LocalName -eq 'linearGradient') {
  $brush=[Windows.Media.LinearGradientBrush]::new()
  $brush.StartPoint=Read-Point $def.x1 $def.y1
  $brush.EndPoint=Read-Point $def.x2 $def.y2
 } elseif ($def.LocalName -eq 'radialGradient') {
  $brush=[Windows.Media.RadialGradientBrush]::new()
  $brush.Center=Read-Point $def.cx $def.cy
  $brush.GradientOrigin=$brush.Center
  $brush.RadiusX=Read-Number $def.r
  $brush.RadiusY=$brush.RadiusX
 } else { throw 'Unexpected paint' }
 $brush.MappingMode='Absolute'
 foreach ($stop in $def.stop) {
  $brush.GradientStops.Add([Windows.Media.GradientStop]::new((Read-Color $stop.'stop-color'),(Read-Number $stop.offset)))
 }
 $brushes[$def.id]=$brush
}
$art=[Windows.Media.DrawingGroup]::new()
foreach ($path in $doc.svg.path) {
 if ($path.fill -match '^url\(#([a-z]+)\)$') { $paint=$brushes[$Matches[1]] }
 else { $paint=[Windows.Media.SolidColorBrush]::new((Read-Color $path.fill)) }
 if (!$paint) {throw 'Missing SVG brush'}
 $geometry=[Windows.Media.Geometry]::Parse('F1 '+$path.d)
 $art.Children.Add([Windows.Media.GeometryDrawing]::new($paint,$null,$geometry))
}
$art.Freeze()
# A vector resource for the WPF sidebar, including high DPI displays.
$markup=[Windows.Markup.XamlWriter]::Save([Windows.Media.DrawingImage]::new($art))
$markup=$markup.Replace('<DrawingImage ','<DrawingImage x:Key="HappyMark" ')
[xml]$type=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'HappyWordmark.svg') -Raw -Encoding UTF8
$letters=[Windows.Media.Geometry]::Parse('F0 '+$type.svg.path.d)
$word='<PathGeometry x:Key="HappyType" Figures="'+$letters.ToString($culture).Replace('F0','')+'" FillRule="EvenOdd"/>'
$dict='<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">'+$markup+$word+'</ResourceDictionary>'
[IO.File]::WriteAllText((Join-Path $PSScriptRoot 'HappyMark.xaml'),$dict)
function Get-MarkBytes([int]$Size) {
 $visual=[Windows.Media.DrawingVisual]::new()
 $dc=$visual.RenderOpen()
 $dc.PushTransform([Windows.Media.ScaleTransform]::new($Size/128.0,$Size/128.0))
 $dc.DrawDrawing($art)
 $dc.Pop()
 $dc.Close()
 $bmp=[Windows.Media.Imaging.RenderTargetBitmap]::new($Size,$Size,96,96,[Windows.Media.PixelFormats]::Pbgra32)
 $bmp.Render($visual)
 $png=[Windows.Media.Imaging.PngBitmapEncoder]::new()
 $png.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp))
 $stream=[IO.MemoryStream]::new()
 try { $png.Save($stream); return ,$stream.ToArray() } finally { $stream.Dispose() }
}
if($Preview){
 [IO.File]::WriteAllBytes($Preview,(Get-MarkBytes 384))
 $dest=Split-Path $Preview -Parent
 foreach($scheme in 'light','dark'){
  $ink=if($scheme -eq 'light'){'#19171F'}else{'#F6F5FA'}
  $lockup=(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Happy.svg') -Raw -Encoding UTF8).Replace('0 0 128 128','0 0 460 128')
  $lockup=$lockup.Replace('</svg>','  <path transform="translate(150 23)" fill-rule="evenodd" fill="'+$ink+'" d="'+$type.svg.path.d+'"/>'+"</svg>")
  [IO.File]::WriteAllText((Join-Path $dest "Happy-$scheme.svg"),$lockup)
 }
}
$images=foreach($n in 16,20,24,28,32,40,48,64,96,128,256){
 [PSCustomObject]@{Size=($n%256);Data=(Get-MarkBytes $n)}
}
$writer=[IO.BinaryWriter]::new([IO.File]::Create((Join-Path $PSScriptRoot 'Happy.ico')))
try{
 $writer.Write([byte[]](0,0,1,0,$images.Count,0))
 $offset=6+16*$images.Count
 foreach($icon in $images){
  $writer.Write([byte[]]($icon.Size,$icon.Size,0,0,1,0,32,0))
  $writer.Write([int]$icon.Data.Length)
  $writer.Write([int]$offset)
  $offset+=$icon.Data.Length
 }
 foreach($icon in $images){$writer.Write([byte[]]$icon.Data)}
}finally{$writer.Dispose()}
