$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing
$bitmap = [Drawing.Bitmap]::new(256,256)
$g = [Drawing.Graphics]::FromImage($bitmap)
$g.SmoothingMode = "AntiAlias"
$g.TextRenderingHint = "AntiAliasGridFit"
$path = [Drawing.Drawing2D.GraphicsPath]::new()
$path.AddArc(4,4,108,108,180,90)
$path.AddArc(144,4,108,108,270,90)
$path.AddArc(144,144,108,108,0,90)
$path.AddArc(4,144,108,108,90,90)
$path.CloseFigure()
$grad = [Drawing.Drawing2D.LinearGradientBrush]::new([Drawing.Point]::new(80,0),[Drawing.Point]::new(145,255),[Drawing.ColorTranslator]::FromHtml("#1BBCAB"),[Drawing.ColorTranslator]::FromHtml("#006659"))
$g.FillPath($grad,$path)
$pen = [Drawing.Pen]::new([Drawing.Color]::White, 11)
$pen.LineJoin = "Round"
$pen.StartCap = "Round"
$pen.EndCap = "Round"
foreach($corner in @(@(83,43,43,43,43,83),@(173,43,213,43,213,83),@(43,173,43,213,83,213),@(173,213,213,213,213,173))){
  $g.DrawLines($pen,[Drawing.Point[]]@([Drawing.Point]::new($corner[0],$corner[1]),[Drawing.Point]::new($corner[2],$corner[3]),[Drawing.Point]::new($corner[4],$corner[5])))
}
$format=[Drawing.StringFormat]::new()
$format.Alignment="Center"
$format.LineAlignment="Center"
$font=[Drawing.Font]::new("Microsoft YaHei UI",135,[Drawing.FontStyle]::Bold,[Drawing.GraphicsUnit]::Pixel)
$g.DrawString("译",$font,[Drawing.Brushes]::White,[Drawing.RectangleF]::new(0,0,256,247),$format)
$png=[IO.MemoryStream]::new()
$bitmap.Save($png,[Drawing.Imaging.ImageFormat]::Png)
$out=[IO.BinaryWriter]::new([IO.File]::Create((Join-Path $PSScriptRoot "..\src\app.ico")))
$out.Write([byte[]](0,0,1,0,1,0,0,0,0,0,1,0,32,0))
$out.Write([int]$png.Length)
$out.Write([int]22)
$out.Write($png.ToArray())
$out.Dispose()
$png.Dispose()
$g.Dispose()
$bitmap.Dispose()
