# Рисует картинку для последней страницы установщика: свой рисунок, чужих изображений в нём нет
param([string]$To = $PSScriptRoot)
Add-Type -AssemblyName System.Drawing
function New-Brush($hex) { New-Object Drawing.SolidBrush ([Drawing.ColorTranslator]::FromHtml($hex)) }
$W = 984; $H = 1884
$big = New-Object Drawing.Bitmap $W, $H
$g = [Drawing.Graphics]::FromImage($big)
$g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAlias'
$sky = New-Object Drawing.Drawing2D.LinearGradientBrush (New-Object Drawing.Point 0, 0), (New-Object Drawing.Point 0, $H), ([Drawing.ColorTranslator]::FromHtml('#1FA595')), ([Drawing.ColorTranslator]::FromHtml('#2B2A6B'))
$g.FillRectangle($sky, 0, 0, $W, $H)
$rnd = New-Object Random 11
foreach ($cloud in @(120, 170, 1.0), @(660, 300, 0.8), @(90, 1330, 0.8), @(700, 1420, 1.0)) {
    $c = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(34, 255, 255, 255))
    $x, $y, $k = $cloud
    $path = New-Object Drawing.Drawing2D.GraphicsPath; $path.FillMode = 'Winding'
    $path.AddEllipse([single]$x, [single]$y, [single](130 * $k), [single](90 * $k)); $path.AddEllipse([single]($x + 70 * $k), [single]($y - 40 * $k), [single](150 * $k), [single](130 * $k)); $path.AddEllipse([single]($x + 160 * $k), [single]$y, [single](120 * $k), [single](90 * $k))
    $g.FillPath($c, $path)
}
$cx = $W / 2; $cy = 790; $R = 235
# Светлая грань, тёмная грань, крыша
$paints = @('#E4573D', '#A93A2C', '#F58A6B'), @('#F2B63C', '#B67F22', '#FFD673'), @('#3E86C6', '#275C91', '#7DB7E8'), @('#E9E2CF', '#B5AB92', '#FFFBEF'), @('#6E5A9E', '#4A3B73', '#9C88CC'), @('#E98A35', '#AE5E1D', '#FFB56B'), @('#43B79B', '#2A7F6B', '#86E0CA')
$heights = 190, 110, 150, 85, 170, 120, 165, 95, 135, 205, 100, 155, 90, 180, 115, 145
$n = $heights.Count
for ($i = 0; $i -lt $n; $i++) {
    $state = $g.Save()
    $g.TranslateTransform($cx, $cy); $g.RotateTransform(360 / $n * $i)
    $light, $dark, $roof = $paints[$i % $paints.Count]
    $h2 = $heights[$i]; $w2 = 34 + ($i * 7) % 12; $base = -$R + 14; $top = $base - $h2
    $g.FillRectangle((New-Brush $light), -$w2, $top, $w2 * 1.2, $h2)
    $g.FillRectangle((New-Brush $dark), $w2 * 0.2, $top, $w2 * 0.8, $h2)
    if ($i % 4 -eq 0) { $g.FillRectangle((New-Brush '#F4F1E6'), -3, $top - 72, 6, 66) }
    $points = if ($i % 3 -eq 0) { @((-$w2), $top), @(0, ($top - 46)), @($w2, $top) } else { @((-$w2), $top), @((-$w2 * 0.45), ($top - 18)), @(($w2 * 0.75), ($top - 18)), @($w2, $top) }
    $g.FillPolygon((New-Brush $roof), [Drawing.PointF[]]($points | ForEach-Object { New-Object Drawing.PointF $_[0], $_[1] }))
    for ($y = $top + 16; $y -lt $base - 26; $y += 27) {
        foreach ($x in -0.72, -0.28, 0.42) { $g.FillRectangle((New-Brush $(if ($rnd.Next(3)) { '#FFEFA8' } else { '#24476B' })), $w2 * $x, $y, 11, 14) }
    }
    $g.Restore($state)
}
$g.FillEllipse((New-Brush '#2E7D3E'), $cx - $R, $cy - $R, 2 * $R, 2 * $R)
$g.FillEllipse((New-Brush '#3F9A4C'), $cx - $R + 16, $cy - $R + 16, 2 * $R - 32, 2 * $R - 32)
$road = New-Object Drawing.Pen ([Drawing.ColorTranslator]::FromHtml('#4B5563')), 30
$line = New-Object Drawing.Pen ([Drawing.ColorTranslator]::FromHtml('#F2D25C')), 4; $line.DashPattern = [single[]](5, 4)
foreach ($pen in $road, $line) {
    $g.DrawEllipse($pen, $cx - 125, $cy - 125, 250, 250)
    foreach ($a in 0, 90, 180, 270) { $q = $a * [Math]::PI / 180; $g.DrawLine($pen, [single]($cx + 125 * [Math]::Cos($q)), [single]($cy + 125 * [Math]::Sin($q)), [single]($cx + 219 * [Math]::Cos($q)), [single]($cy + 219 * [Math]::Sin($q))) }
}
for ($i = 0; $i -lt 40; $i++) {
    $q = ($i * 9 + $rnd.Next(5)) * [Math]::PI / 180
    if (($i * 9) % 90 -lt 12 -or ($i * 9) % 90 -gt 78) { continue }
    $d = 165 + $rnd.Next(38); $z = 13 + $rnd.Next(8); $x = $cx + $d * [Math]::Cos($q); $y = $cy + $d * [Math]::Sin($q)
    $g.FillEllipse((New-Brush '#1F6B33'), [single]($x - $z), [single]($y - $z), 2 * $z, 2 * $z); $g.FillEllipse((New-Brush '#66BF5B'), [single]($x - $z * 0.8), [single]($y - $z * 0.9), [single]($z * 1.2), [single]($z * 1.2))
}
$icon = [Drawing.Image]::FromFile((Join-Path $PSScriptRoot 'icon-174.png'))
$g.InterpolationMode = 'HighQualityBicubic'; $g.DrawImage($icon, [single]($cx - 112), [single]($cy - 112), 224, 224); $icon.Dispose()
$middle = New-Object Drawing.StringFormat; $middle.Alignment = 'Center'
$g.DrawString('SCS', (New-Object Drawing.Font 'Segoe UI', 130, ([Drawing.FontStyle]::Bold), ([Drawing.GraphicsUnit]::Pixel)), (New-Brush '#FFFFFF'), $cx, 1500, $middle)
$g.DrawString('Mod Manager', (New-Object Drawing.Font 'Segoe UI Semibold', 92, ([Drawing.FontStyle]::Regular), ([Drawing.GraphicsUnit]::Pixel)), (New-Brush '#DDE9F5'), $cx, 1650, $middle)
$g.Dispose()
foreach ($k in 1, 1.5, 2, 3) {
    $small = New-Object Drawing.Bitmap ([int](164 * $k)), ([int](314 * $k))
    $g = [Drawing.Graphics]::FromImage($small); $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'
    $g.DrawImage($big, -1, -1, $small.Width + 2, $small.Height + 2); $g.Dispose()
    $small.Save((Join-Path $To "side-$($small.Width).png")); $small.Dispose()
}
$big.Dispose()