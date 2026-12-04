# Tạo icon cho TusCapture từ logo assets\tus-logo.svg (vẽ bằng Microsoft Edge chạy ẩn):
#   - assets\TusCapture.ico        : icon của TusCapture.exe / cửa sổ chính (16 -> 256 px)
#   - packaging\Assets\*.png       : logo cho gói MSIX / Microsoft Store (nhiều kích cỡ, scale-xxx / targetsize-xx)
# Icon = ô vuông bo góc màu thương hiệu + logo màu trắng (logo tím đậm để trần trên taskbar tối sẽ không nhìn thấy).
# Chỉ cần chạy lại khi đổi logo / màu. Kết quả được commit vào git, build không cần chạy script này.
param(
    [string]$Brand = '#251097'
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = Split-Path $PSScriptRoot -Parent
$svgFile = Join-Path $root 'assets\tus-logo.svg'
$outDir = Join-Path $PSScriptRoot 'Assets'
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('TusCapture-assets-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $outDir, $tmp | Out-Null

$edge = @("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe", "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $edge) { throw 'Không tìm thấy Microsoft Edge (msedge.exe) để vẽ logo' }

# Logo gốc: lấy viewBox + nội dung bên trong thẻ <svg>, đổi màu tô thành trắng
$svg = [IO.File]::ReadAllText($svgFile)
$viewBox = [regex]::Match($svg, 'viewBox="([^"]+)"').Groups[1].Value
$inner = [regex]::Match($svg, '(?s)<svg[^>]*>(.*)</svg>').Groups[1].Value
$innerWhite = [regex]::Replace($inner, 'fill="#[0-9A-Fa-f]{6}" mask=', 'fill="#FFFFFF" mask=')
$vb = $viewBox -split '\s+' | ForEach-Object { [double]::Parse($_, [Globalization.CultureInfo]::InvariantCulture) }
$aspect = $vb[2] / $vb[3]   # rộng / cao của logo

function F([double]$v) { $v.ToString('0.###', [Globalization.CultureInfo]::InvariantCulture) }

# Icon (ô bo góc + logo) kích thước s, đặt tại (x, y) trên khung w x h
function IconSvg([double]$x, [double]$y, [double]$s) {
    $pad = $s * 0.03; $tile = $s - 2 * $pad; $rx = $tile * 0.22
    $lh = $tile * 0.66; $lw = $lh * $aspect
    $lx = $x + ($s - $lw) / 2; $ly = $y + ($s - $lh) / 2
    "<rect x='$(F ($x + $pad))' y='$(F ($y + $pad))' width='$(F $tile)' height='$(F $tile)' rx='$(F $rx)' fill='$Brand'/>" +
    "<svg x='$(F $lx)' y='$(F $ly)' width='$(F $lw)' height='$(F $lh)' viewBox='$viewBox'>$innerWhite</svg>"
}

# Vẽ 1 file PNG w x h, icon chiếm tỉ lệ ratio của cạnh ngắn, nằm giữa
function Render([string]$file, [int]$w, [int]$h, [double]$ratio) {
    $s = [Math]::Min($w, $h) * $ratio
    $body = IconSvg (($w - $s) / 2) (($h - $s) / 2) $s
    $html = "<!doctype html><html><head><style>html,body{margin:0;padding:0;background:transparent;overflow:hidden}svg{display:block}</style></head><body>" +
        "<svg xmlns='http://www.w3.org/2000/svg' width='$w' height='$h' viewBox='0 0 $w $h'>$body</svg></body></html>"
    $page = Join-Path $tmp 'page.html'
    [IO.File]::WriteAllText($page, $html)
    $shot = Join-Path $tmp 'shot.png'
    if (Test-Path $shot) { Remove-Item $shot }
    $edgeArgs = @('--headless=new', '--disable-gpu', '--hide-scrollbars', '--force-device-scale-factor=1',
        '--default-background-color=00000000', "--window-size=$w,$h", "--screenshot=$shot", ('file:///' + $page.Replace('\', '/')))
    $p = Start-Process -FilePath $edge -ArgumentList $edgeArgs -Wait -PassThru -WindowStyle Hidden
    if (-not (Test-Path $shot)) { throw "Edge không vẽ được $file" }
    # Cửa sổ headless có thể lớn hơn yêu cầu => cắt đúng w x h
    $img = [Drawing.Image]::FromFile($shot)
    try {
        $bmp = New-Object Drawing.Bitmap $w, $h, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $g = [Drawing.Graphics]::FromImage($bmp)
        $g.DrawImage($img, (New-Object Drawing.Rectangle 0, 0, $w, $h), (New-Object Drawing.Rectangle 0, 0, $w, $h), [Drawing.GraphicsUnit]::Pixel)
        $g.Dispose()
        $bmp.Save($file, [Drawing.Imaging.ImageFormat]::Png)
        $bmp.Dispose()
    } finally { $img.Dispose() }
    Write-Host ('  ' + (Split-Path $file -Leaf) + "  ${w}x${h}")
}

Write-Host 'Logo cho gói MSIX:'
$scales = @{ 100 = 1.0; 125 = 1.25; 150 = 1.5; 200 = 2.0; 400 = 4.0 }
foreach ($sc in $scales.Keys | Sort-Object) {
    $k = $scales[$sc]
    Render (Join-Path $outDir "Square44x44Logo.scale-$sc.png") ([int][Math]::Round(44 * $k)) ([int][Math]::Round(44 * $k)) 1.0
    Render (Join-Path $outDir "StoreLogo.scale-$sc.png") ([int][Math]::Round(50 * $k)) ([int][Math]::Round(50 * $k)) 1.0
    Render (Join-Path $outDir "Square150x150Logo.scale-$sc.png") ([int][Math]::Round(150 * $k)) ([int][Math]::Round(150 * $k)) 0.62
    Render (Join-Path $outDir "SmallTile.scale-$sc.png") ([int][Math]::Round(71 * $k)) ([int][Math]::Round(71 * $k)) 0.7
    Render (Join-Path $outDir "LargeTile.scale-$sc.png") ([int][Math]::Round(310 * $k)) ([int][Math]::Round(310 * $k)) 0.55
    Render (Join-Path $outDir "Wide310x150Logo.scale-$sc.png") ([int][Math]::Round(310 * $k)) ([int][Math]::Round(150 * $k)) 0.62
}
# Taskbar / menu Start / Explorer dùng targetsize; "unplated" = không có nền màu phía sau
foreach ($t in 16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 256) {
    Render (Join-Path $outDir "Square44x44Logo.targetsize-$t.png") $t $t 1.0
    Copy-Item (Join-Path $outDir "Square44x44Logo.targetsize-$t.png") (Join-Path $outDir "Square44x44Logo.targetsize-${t}_altform-unplated.png") -Force
    Copy-Item (Join-Path $outDir "Square44x44Logo.targetsize-$t.png") (Join-Path $outDir "Square44x44Logo.targetsize-${t}_altform-lightunplated.png") -Force
}

Write-Host 'Icon cho TusCapture.exe:'
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pngs = @()
foreach ($s in $sizes) {
    $f = Join-Path $tmp "ico-$s.png"
    Render $f $s $s 1.0
    $pngs += , [IO.File]::ReadAllBytes($f)
}
# File .ico chứa các ảnh PNG (Windows Vista trở lên đọc được)
$ico = Join-Path $root 'assets\TusCapture.ico'
$ms = New-Object IO.MemoryStream
$bw = New-Object IO.BinaryWriter $ms
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]
    $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s }))); $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$pngs[$i].Length); $bw.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($b in $pngs) { $bw.Write($b) }
$bw.Flush()
[IO.File]::WriteAllBytes($ico, $ms.ToArray())
Write-Host "  $ico"
Remove-Item -Recurse -Force $tmp
Write-Host 'Xong.'
