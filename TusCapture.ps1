param(
    [string]$EnvFile = (Join-Path $PSScriptRoot '.env'),
    # Chỉ biên dịch code C# để kiểm tra lỗi, không mở giao diện
    [switch]$CompileOnly
)

# Chạy TusCapture từ mã nguồn (không cần build .exe). Bản .exe / gói Store: xem packaging\build.ps1.
# Toàn bộ code nằm ở src\*.cs (UTF-8 có BOM để giữ tiếng Việt).
# Bản biên dịch được cache theo nội dung code => chỉ biên dịch lại khi có file .cs thay đổi.

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing

$sources = @(Get-ChildItem (Join-Path $PSScriptRoot 'src') -Filter *.cs | Sort-Object Name)
$sha = [System.Security.Cryptography.SHA1]::Create()
$hashInput = ($sources | ForEach-Object { $_.Name + ':' + [Convert]::ToBase64String($sha.ComputeHash([IO.File]::ReadAllBytes($_.FullName))) }) -join '|'
$hash = ([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($hashInput))) -replace '-', '').Substring(0, 12)
$cacheDir = Join-Path $env:LOCALAPPDATA 'TusCapture-dev'
$dll = Join-Path $cacheDir "TusCapture-$hash.dll"

if (-not (Test-Path $dll)) {
    New-Item -ItemType Directory -Force -Path $cacheDir | Out-Null
    Get-ChildItem $cacheDir -Filter 'TusCapture-*.dll' | Remove-Item -Force -ErrorAction SilentlyContinue
    Add-Type -Path $sources.FullName -OutputAssembly $dll -OutputType Library -ReferencedAssemblies `
        System.Windows.Forms, System.Drawing, Microsoft.VisualBasic, System.Core, Microsoft.CSharp
}
Add-Type -Path $dll
# Chạy lại nhiều lần trong cùng 1 cửa sổ PowerShell (vd: terminal VS Code) => các bản DLL cũ vẫn nằm trong tiến trình,
# gọi theo tên [TusCapture.Tool] sẽ ra bản nạp ĐẦU TIÊN (code cũ). Luôn lấy kiểu từ đúng DLL vừa nạp.
$asm = [Reflection.Assembly]::LoadFrom($dll)
$AppInfoType = $asm.GetType('TusCapture.AppInfo', $true)
$ToolType = $asm.GetType('TusCapture.Tool', $true)
$EditorType = $asm.GetType('TusCapture.Editor', $true)

if ($CompileOnly) { Write-Host 'Biên dịch OK'; return }

# Chạy từ mã nguồn = portable: .env, workflows\ nằm cạnh tool (chưa có .env => tạo từ .env.example)
$envPath = $AppInfoType::Init([string]$PSScriptRoot, [string]$EnvFile)

# Toạ độ tính theo pixel thật, không bị ảnh hưởng bởi DPI scaling (125%, 150%...)
$EditorType::SetProcessDPIAware() | Out-Null
[System.Windows.Forms.Application]::EnableVisualStyles()
$tool = [Activator]::CreateInstance($ToolType, [object[]]@([string]$envPath, [string]$AppInfoType::DataDir))
try {
    # Đổi ngôn ngữ => app thay cửa sổ chính, vòng chạy giữ nguyên
    $EditorType::RunApp($tool)
} finally {
    $tool.Dispose()
}
