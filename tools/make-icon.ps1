# Regenerates src/Houston/Assets/Houston.ico: two screens fed by one transmitter.
Add-Type -AssemblyName System.Drawing

function New-IconPng([int] $size) {
    $bitmap = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bitmap)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $s = $size / 32.0

    $screen = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 34, 52, 74))
    $border = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 96, 205, 255)), ([Math]::Max(1.0, 2 * $s))
    $signal = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 255, 140, 66)), ([Math]::Max(1.2, 2.4 * $s))
    $signal.StartCap = 'Round'
    $signal.EndCap = 'Round'
    $dot = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 255, 140, 66))

    # two screens side by side at the bottom
    $left = New-Object System.Drawing.RectangleF (2 * $s), (17 * $s), (12.5 * $s), (11 * $s)
    $right = New-Object System.Drawing.RectangleF (17.5 * $s), (17 * $s), (12.5 * $s), (11 * $s)
    foreach ($r in $left, $right) {
        $g.FillRectangle($screen, $r)
        $g.DrawRectangle($border, $r.X, $r.Y, $r.Width, $r.Height)
    }

    # the transmitter above them, sending to both
    $cx = 16 * $s
    $cy = 9 * $s
    $radius = 2.2 * $s
    $g.FillEllipse($dot, $cx - $radius, $cy - $radius, 2 * $radius, 2 * $radius)
    foreach ($r in (5.5 * $s), (9 * $s)) {
        $g.DrawArc($signal, $cx - $r, $cy - $r, 2 * $r, 2 * $r, 200, 140)
    }

    $g.Dispose()
    $stream = New-Object System.IO.MemoryStream
    $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
    return , $stream.ToArray()
}

$sizes = 16, 20, 24, 32, 48, 64, 256
$images = $sizes | ForEach-Object { , (New-IconPng $_) }

$target = Join-Path $PSScriptRoot '..\src\Houston\Assets\Houston.ico'
New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null

$out = New-Object System.IO.MemoryStream
$writer = New-Object System.IO.BinaryWriter $out
$writer.Write([uint16] 0); $writer.Write([uint16] 1); $writer.Write([uint16] $sizes.Count)

$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dimension = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $writer.Write([byte] $dimension); $writer.Write([byte] $dimension)
    $writer.Write([byte] 0); $writer.Write([byte] 0)
    $writer.Write([uint16] 1); $writer.Write([uint16] 32)
    $writer.Write([uint32] $images[$i].Length); $writer.Write([uint32] $offset)
    $offset += $images[$i].Length
}
foreach ($image in $images) { $writer.Write([byte[]] $image) }

[System.IO.File]::WriteAllBytes($target, $out.ToArray())
Write-Host "Wrote $target ($($out.Length) bytes)"
