# Draws src/FileCaddie.App/Resources/FileCaddie.ico. Only needed when the icon design changes.
Add-Type -AssemblyName System.Drawing

$images = foreach ($size in 16, 20, 24, 32, 48, 64, 256) {
    $bitmap = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bitmap)
    $g.SmoothingMode = 'AntiAlias'
    $g.ScaleTransform($size / 64, $size / 64)

    $tile = New-Object System.Drawing.Drawing2D.GraphicsPath
    $tile.AddArc(2, 2, 24, 24, 180, 90); $tile.AddArc(38, 2, 24, 24, 270, 90)
    $tile.AddArc(38, 38, 24, 24, 0, 90); $tile.AddArc(2, 38, 24, 24, 90, 90)
    $tile.CloseFigure()
    $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(22, 120, 80))), $tile)

    $handle = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), 5
    $g.DrawArc($handle, 20, 12, 24, 32, 180, 180)
    $basket = [System.Drawing.Point[]]@(
        (New-Object System.Drawing.Point 11, 28), (New-Object System.Drawing.Point 53, 28),
        (New-Object System.Drawing.Point 47, 51), (New-Object System.Drawing.Point 17, 51))
    $g.FillPolygon([System.Drawing.Brushes]::White, $basket)
    $g.Dispose()

    $stream = New-Object System.IO.MemoryStream
    $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    [pscustomobject]@{ Size = $size; Bytes = $stream.ToArray() }
}

$path = Join-Path $PSScriptRoot '..\src\FileCaddie.App\Resources\FileCaddie.ico'
$writer = New-Object System.IO.BinaryWriter ([System.IO.File]::Create([System.IO.Path]::GetFullPath($path)))
$writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$images.Count)
$offset = 6 + 16 * $images.Count
foreach ($image in $images) {
    $edge = [byte]($image.Size % 256)
    $writer.Write($edge); $writer.Write($edge); $writer.Write([uint16]0)
    $writer.Write([uint16]1); $writer.Write([uint16]32)
    $writer.Write([uint32]$image.Bytes.Length); $writer.Write([uint32]$offset)
    $offset += $image.Bytes.Length
}
foreach ($image in $images) { $writer.Write([byte[]]$image.Bytes) }
$writer.Close()
