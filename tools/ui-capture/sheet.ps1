# Tiles a burst directory into one filmstrip image: sheet.ps1 <dir> [columns] [scale] ["x,y,w,h" crop in px]
param([string]$Dir, [int]$Columns = 4, [double]$Scale = .3, [string]$Crop)
$Box = if ($Crop) { [int[]]($Crop -split ",") } else { $null }
Add-Type -AssemblyName System.Drawing
$files = Get-ChildItem "$Dir\f[0-9]*.png" | Sort-Object Name
$first = [System.Drawing.Image]::FromFile($files[0].FullName)
$src = if ($Box) { New-Object System.Drawing.Rectangle $Box[0], $Box[1], $Box[2], $Box[3] } else { New-Object System.Drawing.Rectangle 0, 0, $first.Width, $first.Height }
$first.Dispose()
$w = [int]($src.Width * $Scale); $h = [int]($src.Height * $Scale)
$rows = [math]::Ceiling($files.Count / $Columns)
$sheet = New-Object System.Drawing.Bitmap ($w * $Columns), (($h + 18) * $rows)
$g = [System.Drawing.Graphics]::FromImage($sheet)
$g.Clear([System.Drawing.Color]::Black)
$g.InterpolationMode = 'HighQualityBicubic'
$font = New-Object System.Drawing.Font 'Consolas', 10
$i = 0
foreach ($f in $files) {
    $img = [System.Drawing.Image]::FromFile($f.FullName)
    $x = ($i % $Columns) * $w; $y = [math]::Floor($i / $Columns) * ($h + 18)
    $g.DrawImage($img, (New-Object System.Drawing.Rectangle $x, ($y + 18), $w, $h), $src, 'Pixel')
    $g.DrawString($f.BaseName, $font, [System.Drawing.Brushes]::White, $x + 2, $y + 2)
    $img.Dispose(); $i++
}
$sheet.Save("$Dir\filmstrip.png")
"$Dir\filmstrip.png"
