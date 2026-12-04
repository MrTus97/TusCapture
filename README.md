# TusCapture

Chụp màn hình, vẽ chú thích, quay / sửa video và dán ảnh vào Excel bằng workflow tự soạn. Ứng dụng Windows (WinForms, .NET Framework 4.x), giao diện tiếng Việt / tiếng Anh.

## Chạy từ mã nguồn
```powershell
.\TusCapture.bat                                  # hoặc: powershell -Sta -File .\TusCapture.ps1
powershell -Sta -File .\TusCapture.ps1 -CompileOnly  # chỉ kiểm tra biên dịch
```
- Code ở `src\*.cs` (C# 5, UTF-8 **có BOM**), được biên dịch lúc chạy và cache theo nội dung.
- Chạy từ mã nguồn = chế độ portable: `.env`, `workflows\`, `screenshots\` nằm cạnh tool. Chưa có `.env` thì tạo từ `.env.example`.
- Chữ trên giao diện: `Lang.T("tiếng Việt", "English")` (xem `src\Lang.cs`).

## Build .exe và gói Microsoft Store
```powershell
powershell -ExecutionPolicy Bypass -File packaging\build.ps1        # build\out\app + build\out\TusCapture_<ver>_x64.msix
powershell -ExecutionPolicy Bypass -File packaging\build.ps1 -Sign  # + ký thử để cài trên máy
```
- Thông tin gói: `packaging\store.json` (lấy từ Partner Center).
- Icon / logo: `packaging\make-assets.ps1` tạo từ `assets\tus-logo.svg`.
- Bản cài từ Store lưu cấu hình trong thư mục dữ liệu của gói, ảnh vào `Pictures\TusCapture`, dùng ffmpeg LGPL kèm theo.
- Hướng dẫn nộp Store: [store/SUBMIT.md](store/SUBMIT.md). Nội dung trang Store: [store/listing.md](store/listing.md). Chính sách quyền riêng tư: [store/privacy-policy.md](store/privacy-policy.md).
