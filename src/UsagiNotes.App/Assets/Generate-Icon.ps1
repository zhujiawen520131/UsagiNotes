# Rebuild the original Usagi Notes application icon with Windows GDI+.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$images = @()
foreach ($size in @(16, 24, 32, 48, 64, 128, 256)) {
  $bmp = [Drawing.Bitmap]::new($size,$size)
  $g = [Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'
  $g.ScaleTransform($size/96.0,$size/96.0)
  $ink = [Drawing.Pen]::new([Drawing.ColorTranslator]::FromHtml('#55452D'),3)
  $gold = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#F5CC63'))
  $blush = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#EAA780'))
  $face = [Drawing.Drawing2D.GraphicsPath]::new()
  $face.AddBezier(11,62,10,45,20,38,30,36)
  $face.AddBezier(30,36,22,12,25,2,32,3)
  $face.AddBezier(32,3,38,3,44,26,45,34)
  $face.AddLine(45,34,51,34)
  $face.AddBezier(51,34,57,15,64,5,70,8)
  $face.AddBezier(70,8,76,11,68,29,63,38)
  $face.AddBezier(63,38,82,42,88,54,84,68)
  $face.AddBezier(84,68,80,88,54,91,35,86)
  $face.AddBezier(35,86,19,84,10,76,11,62)
  $face.CloseFigure()
  $g.FillPath($gold,$face)
  $g.DrawPath($ink,$face)
  $g.FillEllipse($ink.Brush,30,52,5,6)
  $g.FillEllipse($ink.Brush,58,52,5,6)
  $g.FillEllipse($blush,20,60,11,5)
  $g.FillEllipse($blush,63,60,11,5)
  $g.DrawBezier($ink,40,61,41,66,45,66,47,61)
  $g.DrawBezier($ink,47,61,49,65,52,65,54,61)
  $mem = [IO.MemoryStream]::new()
  $bmp.Save($mem,[Drawing.Imaging.ImageFormat]::Png)
  $images += [pscustomobject]@{Size=$size; Bytes=$mem.ToArray()}
  $g.Dispose(); $bmp.Dispose(); $face.Dispose(); $ink.Dispose(); $gold.Dispose(); $blush.Dispose(); $mem.Dispose()
}
$out = [IO.File]::Create((Join-Path $PSScriptRoot 'Usagi.ico'))
$writer = [IO.BinaryWriter]::new($out)
try {
  $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$images.Count)
  $offset = 6 + 16*$images.Count
  foreach ($entry in $images) {
    $writer.Write([byte]($entry.Size % 256)); $writer.Write([byte]($entry.Size % 256))
    $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]32)
    $writer.Write([uint32]$entry.Bytes.Length); $writer.Write([uint32]$offset)
    $offset += $entry.Bytes.Length
  }
  foreach ($entry in $images) { $writer.Write([byte[]]$entry.Bytes) }
} finally { $writer.Dispose(); $out.Dispose() }
