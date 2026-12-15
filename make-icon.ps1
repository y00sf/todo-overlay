# Draws the app icon (blue circle + white check) and saves it as todo.ico with several sizes.
Add-Type -AssemblyName System.Drawing
$sizes = 16, 20, 24, 32, 48, 64, 128, 256

$pngs = foreach ($s in $sizes) {
    $bmp = New-Object Drawing.Bitmap $s, $s
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'

    $pad = [float]([Math]::Max(0.5, $s * 0.04))
    $blue = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 0x5B, 0x9B, 0xF8))
    $g.FillEllipse($blue, $pad, $pad, [float]($s - 2 * $pad), [float]($s - 2 * $pad))

    $pen = New-Object Drawing.Pen ([Drawing.Color]::White), ([float]([Math]::Max(1.6, $s * 0.1)))
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
    $pts = [Drawing.PointF[]]@(
        (New-Object Drawing.PointF ([float]($s * 0.29)), ([float]($s * 0.52))),
        (New-Object Drawing.PointF ([float]($s * 0.44)), ([float]($s * 0.67))),
        (New-Object Drawing.PointF ([float]($s * 0.72)), ([float]($s * 0.37)))
    )
    $g.DrawLines($pen, $pts)

    $ms = New-Object IO.MemoryStream
    $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
    $pen.Dispose(); $blue.Dispose(); $g.Dispose(); $bmp.Dispose()
    , $ms.ToArray()
}

# ICO file: header, one directory entry per size, then the PNG data.
$out = New-Object IO.MemoryStream
$w = New-Object IO.BinaryWriter $out
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $len = $pngs[$i].Length
    $b = if ($s -ge 256) { 0 } else { $s }
    $w.Write([byte]$b); $w.Write([byte]$b); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$len); $w.Write([uint32]$offset)
    $offset += $len
}
foreach ($p in $pngs) { $w.Write([byte[]]$p) }
$w.Flush()
[IO.File]::WriteAllBytes("$PSScriptRoot\todo.ico", $out.ToArray())
Write-Host "Saved $PSScriptRoot\todo.ico"
