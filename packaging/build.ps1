# Build TusCapture:
#   1. Biên dịch src\*.cs thành TusCapture.exe (csc của .NET Framework 4.x có sẵn trong Windows, giống TusCapture.ps1)
#   2. Gom thư mục app: build\out\app  (exe + ffmpeg LGPL + .env.example + giấy phép)
#      + bản portable: build\out\TusCapture_<version>_portable.zip  (có .env cạnh exe => thiết lập / workflow / ảnh nằm trong thư mục app)
#   3. Đóng gói MSIX: build\out\TusCapture_<version>_x64.msix  -> nộp lên Microsoft Store (Store tự ký gói)
#
#   powershell -ExecutionPolicy Bypass -File packaging\build.ps1            # build + MSIX
#   powershell -ExecutionPolicy Bypass -File packaging\build.ps1 -Sign      # + ký bằng chứng chỉ tự tạo để cài thử trên máy
#   powershell -ExecutionPolicy Bypass -File packaging\build.ps1 -NoMsix    # chỉ build thư mục app
#
# Công cụ tự tải lần đầu vào build\cache (không cần cài Visual Studio / Windows SDK):
#   - ffmpeg bản LGPL (BtbN FFmpeg-Builds, win64-lgpl-shared)
#   - makeappx / makepri / signtool (gói NuGet Microsoft.Windows.SDK.BuildTools của Microsoft)
param(
    [switch]$NoMsix,
    [switch]$Sign,
    # Tải lại ffmpeg mới nhất của nhánh 8.1
    [switch]$UpdateFfmpeg
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$root = Split-Path $PSScriptRoot -Parent
$build = Join-Path $root 'build'
$cache = Join-Path $build 'cache'
$out = Join-Path $build 'out'
$obj = Join-Path $out 'obj'
$app = Join-Path $out 'app'

$FfmpegUrl = 'https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-n8.1-latest-win64-lgpl-shared-8.1.zip'
$SdkToolsVersion = '10.0.28000.2957'

function Step([string]$t) { Write-Host ''; Write-Host "== $t" -ForegroundColor Cyan }
function Run([string]$exe, [string[]]$argv, [switch]$Quiet) {
    # Bỏ các dòng liệt kê từng file của makeappx cho gọn; -Quiet: chỉ in khi lỗi (makepri in UTF-16 khó đọc)
    $o = @(& $exe @argv)
    if ($LASTEXITCODE -ne 0) { $o | ForEach-Object { Write-Host "  $_" }; throw "$([IO.Path]::GetFileName($exe)) lỗi (exit $LASTEXITCODE)" }
    if (-not $Quiet) { $o | Where-Object { $_ -notmatch '^\s*(Processing|Resource|Indexing|Using|Enumerating|Memory limit)\b' -and $_.Trim() -ne '' } | ForEach-Object { Write-Host "  $_" } }
}

# ---------- Cấu hình gói (store.json) ----------
$store = Get-Content (Join-Path $PSScriptRoot 'store.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$version = [Version]$store.Version
if ($version.Revision -ne 0) { throw "store.json: Version phải có dạng a.b.c.0 (Microsoft Store yêu cầu số cuối = 0)" }
Write-Host "TusCapture $version  ($($store.IdentityName), $($store.Publisher))"

New-Item -ItemType Directory -Force -Path $cache, $obj | Out-Null
if (Test-Path $app) { Remove-Item -Recurse -Force $app }
New-Item -ItemType Directory -Force -Path $app | Out-Null

# ---------- 1. Biên dịch ----------
Step 'Biên dịch TusCapture.exe'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "Không thấy $csc (.NET Framework 4.x)" }
$asmInfo = Join-Path $obj 'AssemblyInfo.cs'
$v = $version.ToString()
@"
using System.Reflection;
[assembly: AssemblyTitle("TusCapture")]
[assembly: AssemblyProduct("TusCapture")]
[assembly: AssemblyCompany("$($store.PublisherDisplayName)")]
[assembly: AssemblyCopyright("Copyright (c) $((Get-Date).Year) $($store.PublisherDisplayName)")]
[assembly: AssemblyVersion("$v")]
[assembly: AssemblyFileVersion("$v")]
[assembly: AssemblyInformationalVersion("$v")]
"@ | Set-Content -Path $asmInfo -Encoding UTF8
$sources = @(Get-ChildItem (Join-Path $root 'src') -Filter *.cs | Sort-Object Name | ForEach-Object { $_.FullName }) + $asmInfo
Run $csc (@('/nologo', '/target:winexe', '/optimize+', '/warnaserror+', '/platform:anycpu', '/codepage:65001',
    "/win32icon:$(Join-Path $root 'assets\TusCapture.ico')", "/win32manifest:$(Join-Path $PSScriptRoot 'app.manifest')",
    "/out:$(Join-Path $app 'TusCapture.exe')",
    '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:Microsoft.VisualBasic.dll', '/r:System.Core.dll', '/r:Microsoft.CSharp.dll') + $sources)
Write-Host "  $(Join-Path $app 'TusCapture.exe')"

# ---------- 2. ffmpeg LGPL ----------
Step 'ffmpeg (LGPL)'
$ffZip = Join-Path $cache 'ffmpeg-n8.1-lgpl-shared.zip'
$ffDir = Join-Path $cache 'ffmpeg-n8.1'
if ($UpdateFfmpeg -and (Test-Path $ffDir)) { Remove-Item -Recurse -Force $ffDir, $ffZip -ErrorAction SilentlyContinue }
$ffBin = Get-ChildItem $ffDir -Recurse -Filter ffmpeg.exe -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $ffBin) {
    if (-not (Test-Path $ffZip)) {
        Write-Host "  Tải $FfmpegUrl"
        Invoke-WebRequest -Uri $FfmpegUrl -OutFile $ffZip -UseBasicParsing
    }
    if (Test-Path $ffDir) { Remove-Item -Recurse -Force $ffDir }
    Expand-Archive -Path $ffZip -DestinationPath $ffDir
    $ffBin = Get-ChildItem $ffDir -Recurse -Filter ffmpeg.exe | Select-Object -First 1
}
$ffOut = Join-Path $app 'ffmpeg'
New-Item -ItemType Directory -Force -Path $ffOut | Out-Null
# Chỉ cần ffmpeg.exe + DLL của nó (không cần ffplay / ffprobe)
Copy-Item $ffBin.FullName $ffOut
Get-ChildItem $ffBin.DirectoryName -Filter *.dll | Copy-Item -Destination $ffOut
Copy-Item (Join-Path $PSScriptRoot 'licenses\LGPL-3.0.txt') (Join-Path $ffOut 'LICENSE-LGPL-3.0.txt')
Copy-Item (Join-Path $PSScriptRoot 'licenses\GPL-3.0.txt') (Join-Path $ffOut 'LICENSE-GPL-3.0.txt')
$ffVer = (& $ffBin.FullName -hide_banner -version | Select-Object -First 1)
if ($ffVer -notmatch '^ffmpeg version (\S+)') { throw "Không đọc được phiên bản ffmpeg: $ffVer" }
$ffVersion = $Matches[1]
$ffCommit = if ($ffVersion -match '-g([0-9a-f]{7,})') { $Matches[1] } else { $ffVersion }
# Bản build phải là LGPL: không được có libx264 / libx265 (GPL)
$ffConfig = (& $ffBin.FullName -hide_banner -buildconf | Out-String)
if ($ffConfig -match '--enable-gpl' -or $ffConfig -match '--enable-libx264') { throw 'Bản ffmpeg này là GPL, cần bản LGPL' }
Write-Host "  ffmpeg $ffVersion"

# ---------- Các file còn lại ----------
Step 'Gom thư mục app'
Copy-Item (Join-Path $root '.env.example') $app
# Thư mục "Assets" dùng chung với logo của gói MSIX (Windows không phân biệt hoa thường: assets = Assets)
New-Item -ItemType Directory -Force -Path (Join-Path $app 'Assets') | Out-Null
Copy-Item (Join-Path $root 'assets\TusCapture.ico') (Join-Path $app 'Assets')
$notices = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'ThirdPartyNotices.txt'))
$notices = $notices.Replace('{{FFMPEG_VERSION}}', $ffVersion).Replace('{{FFMPEG_COMMIT}}', $ffCommit)
[IO.File]::WriteAllText((Join-Path $app 'ThirdPartyNotices.txt'), $notices, (New-Object Text.UTF8Encoding $true))
$size = (Get-ChildItem $app -Recurse | Measure-Object Length -Sum).Sum / 1MB
Write-Host ("  {0}  ({1:N0} MB)" -f $app, $size)

# ---------- Bản portable (zip) ----------
# Có .env cạnh TusCapture.exe => app chạy portable: thiết lập (.env), workflows\, ảnh / video (screenshots\) đều nằm trong thư mục app,
# không ghi gì vào AppData / Pictures của máy. Giải nén ra là chạy, copy cả thư mục sang máy khác là mang theo thiết lập.
Step 'Bản portable (zip)'
$portRoot = Join-Path $obj 'portable'
$portDir = Join-Path $portRoot 'TusCapture'
if (Test-Path $portRoot) { Remove-Item -Recurse -Force $portRoot }
New-Item -ItemType Directory -Force -Path $portRoot | Out-Null
Copy-Item $app $portDir -Recurse
Copy-Item (Join-Path $root '.env.example') (Join-Path $portDir '.env')
$readme = @"
TusCapture $v - bản portable (không cần cài đặt)
================================================

CÁCH DÙNG
1. Giải nén cả thư mục TusCapture vào chỗ ghi được: Desktop, D:\Tools, USB...
   (đừng để trong C:\Program Files: app cần ghi thiết lập và ảnh vào chính thư mục này).
2. Chạy TusCapture.exe.
   - Lần đầu Windows có thể báo "Windows protected your PC" (app chưa ký số): bấm More info -> Run anyway.
   - File zip tải từ mạng / email: chuột phải file zip -> Properties -> tick Unblock -> OK, rồi mới giải nén.
3. Mọi thứ nằm trong thư mục này (copy cả thư mục sang máy khác là mang theo luôn):
   - .env          : thiết lập (sửa trong app: nút Thiết lập)
   - workflows\    : các lệnh chụp / dán (tự tạo lần đầu)
   - screenshots\  : ảnh chụp + video
   - ffmpeg\       : dùng để quay / sửa video (đã kèm sẵn)

PHÍM TẮT MẶC ĐỊNH (đổi trong Thiết lập > Phím tắt)
   Alt+A / Alt+S / Alt+D : chụp màn hình / sao chép / dán (workflow mặc định)
   Ctrl+Alt+R            : quay màn hình (bấm lại = dừng & lưu)
   Ctrl+F9 / F10 / F11   : khi đang quay: tạm dừng / dừng & lưu / huỷ
   Alt+3                 : vẽ lên màn hình (giữ Shift: thẳng, Ctrl: khung, Tab: elip, Ctrl+Shift: mũi tên)
   Alt+0                 : phóng to quanh con trỏ
   Ctrl+Alt+T            : copy chữ trong vùng màn hình (OCR)

YÊU CẦU: Windows 10 bản 2004 trở lên hoặc Windows 11 (64-bit).

------------------------------------------------
TusCapture $v - portable edition (no installation)

1. Unzip the whole TusCapture folder somewhere writable (Desktop, D:\Tools, a USB drive...), not C:\Program Files.
2. Run TusCapture.exe. If Windows shows "Windows protected your PC" (unsigned app): More info -> Run anyway.
   For a zip downloaded from the internet / email: right-click the zip -> Properties -> Unblock first.
3. Settings (.env), workflows\, screenshots\ (images + videos) all stay in this folder: copy the folder to take everything along.
Requires Windows 10 version 2004 or later, or Windows 11 (64-bit).
"@
[IO.File]::WriteAllText((Join-Path $portDir 'DOC-TRUOC - README.txt'), $readme.Replace("`r`n", "`n").Replace("`n", "`r`n"), (New-Object Text.UTF8Encoding $true))
$zip = Join-Path $out ("TusCapture_{0}_portable.zip" -f $v)
if (Test-Path $zip) { Remove-Item $zip -Force }
# Không dùng Compress-Archive: bản PowerShell 5.1 ghi đường dẫn bằng "\" (công cụ giải nén khác ngoài Explorer giải nén sai thư mục)
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$zs = [IO.File]::Open($zip, [IO.FileMode]::CreateNew)
$za = New-Object IO.Compression.ZipArchive($zs, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($f in Get-ChildItem $portDir -Recurse -File -Force) {
        $name = 'TusCapture/' + $f.FullName.Substring($portDir.Length + 1).Replace('\', '/')
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($za, $f.FullName, $name, [IO.Compression.CompressionLevel]::Optimal)
    }
} finally { $za.Dispose(); $zs.Dispose() }
Write-Host ("  {0}  ({1:N0} MB)" -f $zip, ((Get-Item $zip).Length / 1MB))

if ($NoMsix) { Write-Host ''; Write-Host 'Xong (không đóng gói MSIX).' -ForegroundColor Green; return }

# ---------- 3. MSIX ----------
Step 'Công cụ đóng gói (Microsoft.Windows.SDK.BuildTools)'
$sdkDir = Join-Path $cache "sdk-buildtools-$SdkToolsVersion"
$makeappx = Get-ChildItem $sdkDir -Recurse -Filter makeappx.exe -ErrorAction SilentlyContinue | Where-Object { $_.DirectoryName -match '\\x64$' } | Select-Object -First 1
if (-not $makeappx) {
    $nupkg = Join-Path $cache "sdk-buildtools-$SdkToolsVersion.zip"
    Write-Host "  Tải Microsoft.Windows.SDK.BuildTools $SdkToolsVersion"
    Invoke-WebRequest -Uri "https://www.nuget.org/api/v2/package/Microsoft.Windows.SDK.BuildTools/$SdkToolsVersion" -OutFile $nupkg -UseBasicParsing
    Expand-Archive -Path $nupkg -DestinationPath $sdkDir -Force
    Remove-Item $nupkg
    $makeappx = Get-ChildItem $sdkDir -Recurse -Filter makeappx.exe | Where-Object { $_.DirectoryName -match '\\x64$' } | Select-Object -First 1
}
$tools = $makeappx.DirectoryName
$makepri = Join-Path $tools 'makepri.exe'
$signtool = Join-Path $tools 'signtool.exe'
Write-Host "  $tools"

Step 'Đóng gói MSIX'
$msixDir = Join-Path $out 'msix'
if (Test-Path $msixDir) { Remove-Item -Recurse -Force $msixDir }
Copy-Item $app $msixDir -Recurse
Copy-Item (Join-Path $PSScriptRoot 'Assets\*') (Join-Path $msixDir 'Assets')
$manifest = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'AppxManifest.xml'))
foreach ($k in 'IdentityName', 'Publisher', 'PublisherDisplayName') {
    $manifest = $manifest.Replace("{{$k}}", [Security.SecurityElement]::Escape([string]$store.$k))
}
$manifest = $manifest.Replace('{{Version}}', $v)
[IO.File]::WriteAllText((Join-Path $msixDir 'AppxManifest.xml'), $manifest, (New-Object Text.UTF8Encoding $false))

# resources.pri: để Windows chọn đúng logo theo DPI / kích thước (scale-xxx, targetsize-xx). Chỉ đánh chỉ mục thư mục Assets.
$priRoot = Join-Path $obj 'pri'
if (Test-Path $priRoot) { Remove-Item -Recurse -Force $priRoot }
New-Item -ItemType Directory -Force -Path $priRoot | Out-Null
Copy-Item (Join-Path $PSScriptRoot 'Assets') (Join-Path $priRoot 'Assets') -Recurse
Copy-Item (Join-Path $msixDir 'AppxManifest.xml') $priRoot
$priConfig = Join-Path $obj 'priconfig.xml'
Run $makepri @('createconfig', '/cf', $priConfig, '/dq', 'en-US', '/pv', '10.0.0', '/o') -Quiet
# Bỏ phần <packaging> (tách resources.scale-xxx.pri cho gói bundle): gói đơn cần mọi logo trong 1 file resources.pri
[xml]$pc = Get-Content $priConfig -Raw
$pk = $pc.SelectSingleNode('//packaging')
if ($pk) { [void]$pk.ParentNode.RemoveChild($pk) }
$pc.Save($priConfig)
Run $makepri @('new', '/pr', $priRoot, '/cf', $priConfig, '/mn', (Join-Path $priRoot 'AppxManifest.xml'), '/of', (Join-Path $msixDir 'resources.pri'), '/o') -Quiet

$msix = Join-Path $out ("TusCapture_{0}_x64.msix" -f $v)
Run $makeappx.FullName @('pack', '/d', $msixDir, '/p', $msix, '/o')

if ($Sign) {
    Step 'Ký gói để cài thử (chứng chỉ tự tạo, KHÔNG dùng cho bản nộp Store)'
    $pfx = Join-Path $cache 'dev-signing.pfx'
    $pfxPass = 'TusCapture-dev'
    $cert = Get-ChildItem Cert:\CurrentUser\My | Where-Object { $_.Subject -eq $store.Publisher -and $_.HasPrivateKey } | Select-Object -First 1
    if (-not $cert) {
        $cert = New-SelfSignedCertificate -Type Custom -Subject $store.Publisher -KeyUsage DigitalSignature -FriendlyName 'TusCapture dev signing' `
            -CertStoreLocation Cert:\CurrentUser\My -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')
    }
    Export-PfxCertificate -Cert $cert -FilePath $pfx -Password (ConvertTo-SecureString $pfxPass -AsPlainText -Force) | Out-Null
    Export-Certificate -Cert $cert -FilePath (Join-Path $out 'TusCapture-dev.cer') | Out-Null
    Run $signtool @('sign', '/fd', 'SHA256', '/f', $pfx, '/p', $pfxPass, $msix)
    Write-Host '  Cài thử: (1 lần, PowerShell chạy Administrator) Import-Certificate -FilePath build\out\TusCapture-dev.cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople'
    Write-Host "           rồi: Add-AppxPackage '$msix'"
}

$mb = (Get-Item $msix).Length / 1MB
Write-Host ''
Write-Host ("Xong: {0}  ({1:N0} MB)" -f $msix, $mb) -ForegroundColor Green
if ($store.Publisher -eq 'CN=TusCapture Dev') { Write-Host 'Lưu ý: store.json đang dùng giá trị thử. Điền thông tin từ Partner Center trước khi build bản nộp Store.' -ForegroundColor Yellow }
