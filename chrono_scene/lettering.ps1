# Build the local instrument font sheet using installed Windows fonts.
Add-Type -AssemblyName System.Drawing
$canvas = [Drawing.Bitmap]::new(1024,1024)
$g = [Drawing.Graphics]::FromImage($canvas)
$g.TextRenderingHint = [Drawing.Text.TextRenderingHint]::AntiAliasGridFit
$brush = [Drawing.Brushes]::White
$teal = [Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(99,241,215))
$amber = [Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(255,195,106))
$mono = [Drawing.Font]::new('Consolas',26,[Drawing.FontStyle]::Bold,[Drawing.GraphicsUnit]::Pixel)
$cn = [Drawing.Font]::new('Microsoft YaHei UI',18,[Drawing.FontStyle]::Regular,[Drawing.GraphicsUnit]::Pixel)
$title = [Drawing.Font]::new('Microsoft YaHei UI',23,[Drawing.FontStyle]::Bold,[Drawing.GraphicsUnit]::Pixel)
$small = [Drawing.Font]::new('Microsoft YaHei UI',15,[Drawing.FontStyle]::Regular,[Drawing.GraphicsUnit]::Pixel)
$digits = '0123456789.-+/:'
for($i=0;$i -lt $digits.Length;$i++) { $g.DrawString([string]$digits[$i], $mono, $teal, [float]($i*32), 0.0) }
$labels = @('FLIGHTLAB    /    CHRONO','海岸试飞','跑道滑跑','抬头爬升','沿海巡航','对正进近','拉平接地','减速滑跑','着陆完成','暂停','飞行中止','空速  m/s','离地高度  m','升降率  m/s','迎角  °','坡度  °','升力  kN','轮组接触','自动驾驶','追尾视角','侧面视角','斜后视角','1×','2×','4×','空格  暂停 / 继续      C  视角      V  倍速      R  重飞      Esc  退出','起飞场','着陆场','轮组接地时下沉率  m/s','顺利停稳    R  再次试飞','沿海试飞    /    自动驾驶','用时','起飞场  A','着陆场  B')
for($i=0;$i -lt 24;$i++) {
    $face = if ($i -le 10) { $title } elseif ($i -in 25,26,27,31,32,33) { $small } else { $cn }
    $paint = if ($i -in 22,23,24) { $amber } elseif ($i -in 29,30) { $teal } else { $brush }
    $g.DrawString($labels[$i], $face, $paint, 0.0, [float](40+40*($i%24)))
}
# Long captions live on the right half of the sheet.
for($i=24;$i -lt $labels.Length;$i++) {
    $face = if ($i -in 25,26,27,31,32,33) { $small } else { $cn }
    $paint = if ($i -in 22,23,24) { $amber } elseif ($i -in 29,30) { $teal } else { $brush }
    $g.DrawString($labels[$i], $face, $paint, 510.0, [float](40+40*($i-24)))
}
$canvas.Save((Join-Path $PSScriptRoot 'instruments.png'),[Drawing.Imaging.ImageFormat]::Png)
$g.Dispose()
$canvas.Dispose()
foreach($font in $mono,$cn,$title,$small,$teal,$amber){$font.Dispose()}
