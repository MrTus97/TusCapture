# Đưa TusCapture lên Microsoft Store – từng bước

## 0. Một lần duy nhất: tài khoản nhà phát triển
1. Vào https://storedeveloper.microsoft.com, chọn **Individual** (cá nhân, miễn phí), đăng nhập bằng tài khoản Microsoft **cá nhân**.
2. Xác minh danh tính (giấy tờ tuỳ thân + ảnh selfie). Trước khi xác minh xong vẫn giữ tên và soạn bài nộp được, nhưng chưa phát hành được.

## 1. Giữ tên và lấy thông tin gói
1. Partner Center > **Apps and games** > **New product** > **MSIX or PWA app** > giữ tên **TusCapture**.
2. Vào **Product management > Product identity**, chép 3 giá trị vào [packaging/store.json](../packaging/store.json):
   - `Package/Identity/Name` → `IdentityName`
   - `Package/Identity/Publisher` → `Publisher` (dạng `CN=XXXXXXXX-XXXX-...`)
   - `Package/Properties/PublisherDisplayName` → `PublisherDisplayName`
3. `Version`: bản đầu `1.0.0.0`. Mỗi lần nộp bản mới tăng số (vd `1.0.1.0`). Số cuối luôn là 0.

## 2. Build gói
```powershell
powershell -ExecutionPolicy Bypass -File packaging\build.ps1
```
Kết quả: `build\out\TusCapture_<version>_x64.msix`. Lần đầu script tự tải ffmpeg (LGPL) và công cụ đóng gói của Microsoft vào `build\cache`.

Muốn cài thử trên máy trước khi nộp:
```powershell
powershell -ExecutionPolicy Bypass -File packaging\build.ps1 -Sign
# PowerShell "Run as Administrator", 1 lần:
Import-Certificate -FilePath build\out\TusCapture-dev.cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople
Add-AppxPackage build\out\TusCapture_1.0.0.0_x64.msix
```
(Bản `-Sign` chỉ để thử. Bản nộp Store **không** cần ký, Microsoft tự ký.)

Kiểm tra trên máy sạch (khuyên dùng **Windows Sandbox**):
- Mở app lần đầu: không lỗi, ảnh lưu vào `Ảnh\TusCapture`.
- Alt+A chụp, vẽ, Ctrl+S; Ctrl+Alt+R quay video, dừng, sửa video, xuất GIF.
- Quay video có bật **Micro** + **Âm thanh máy tính**: lần đầu Windows hỏi quyền micro → cho phép; thanh đo mức âm nhảy; video lưu ra có tiếng. App phải hiện trong Settings > Privacy & security > Microphone.
- Ctrl+Alt+T copy chữ (OCR); Alt+0 phóng to quanh con trỏ.
- Đổi ngôn ngữ trong Thiết lập, mở lại app.
- Gỡ app (Settings > Apps) → không để lại gì ngoài ảnh/video của người dùng.

## 3. Điền bài nộp (Submission)
| Mục | Điền gì |
|---|---|
| **Pricing and availability** | Free; thị trường: tất cả hoặc chọn; Visibility: Public |
| **Properties** | Category: **Productivity** (hoặc Utilities & tools). Privacy policy URL: link tới [privacy-policy.md](privacy-policy.md) sau khi đăng công khai (xem mục 4). Support contact: email hỗ trợ. Product declarations: không quảng cáo, không thu thập dữ liệu; System requirements: tick Microphone là **Optional** |
| **Age ratings** | Bảng hỏi IARC: không có nội dung bạo lực / mua bán / chia sẻ dữ liệu → thường ra 3+ / Everyone |
| **Packages** | Tải lên file `.msix` |
| **Store listings** | Thêm **Vietnamese** và **English (United States)**, dán nội dung từ [listing.md](listing.md), thêm ảnh chụp màn hình |
| **Submission options** | Xem mục 5 |

## 4. Chính sách quyền riêng tư (bắt buộc với app chụp màn hình)
Cần 1 đường link công khai. Cách đơn giản: tạo repo GitHub công khai (vd `TusCapture`) chỉ chứa file `privacy-policy.md`, điền email hỗ trợ vào chỗ `[ĐIỀN EMAIL HỖ TRỢ]`, rồi dùng link của file đó (hoặc bật GitHub Pages). Không cần công khai mã nguồn.

## 5. Ghi chú cho người duyệt (Submission options)
**Restricted capability `runFullTrust`** – lý do (dán vào ô giải thích):
> TusCapture is a Windows Forms desktop app packaged as MSIX. It needs runFullTrust to register system-wide hotkeys (RegisterHotKey), capture the screen (GDI / Desktop Duplication), draw an annotation overlay and mouse effects above other windows, zoom around the pointer with the Windows Magnification API, record computer audio and the microphone with WASAPI (only when the user turns it on), insert images into a running Microsoft Excel instance via COM when the user asks, and run the bundled FFmpeg (LGPL) executable for screen recording and video editing.

**Notes for certification**:
> No account or sign-in is needed. The app does not use the network.
>
> Default hotkeys (all can be changed or turned off in Settings):
> - Alt+A: capture the screen under the mouse and open it in the editor. Alt+S: copy the preview images. Alt+D: paste.
> - Ctrl+Alt+R: start screen recording (pick an area, then Start); press again to stop and save. While recording: Ctrl+F9 pause/resume, Ctrl+F10 stop and save, Ctrl+F11 cancel.
> - Ctrl+Alt+T: copy text from a screen area (Windows OCR, offline).
> - Alt+0: zoom around the pointer (Ctrl+Up/Down changes the level), press again to stop.
> - Draw on screen: Alt+3 pen (hold Shift = line, Ctrl = rectangle, Tab = ellipse, Ctrl+Shift = arrow), Alt+5 highlight, Alt+6 text, Alt+7 blur, Alt+8 numbers, Alt+2 select/move drawings, Alt+1 clear all drawings. Esc or the same hotkey stops drawing.
>
> Microphone: used only when the user ticks "Microphone" in the Record screen dialog (off by default); the audio goes into the saved video file. Screenshots and videos are saved to Pictures\TusCapture. The "Insert into Excel" workflow step requires Microsoft Excel to be open with a workbook. FFmpeg (LGPL-3.0) is bundled in the ffmpeg folder; see ThirdPartyNotices.txt (also in the app: Settings > About).

## 6. Sau khi nộp
- Thường duyệt trong 1–3 ngày làm việc. Bị từ chối thì báo cáo ghi rõ điều khoản; sửa, tăng `Version`, build lại, nộp lại.
- Cập nhật bản mới: sửa code → tăng `Version` trong store.json → build → Partner Center > **Update** submission > Packages > tải file mới.

## Những điều bạn tự quyết / tự kiểm tra
- **Quyền sở hữu mã nguồn**: nếu tool được làm trong công việc, xác nhận với công ty trước khi phát hành công khai.
- **Ảnh chụp màn hình cho trang Store**: không để lộ dữ liệu công ty / khách hàng.
- **Giấy phép ffmpeg**: build đã kèm LGPL + link mã nguồn trong ThirdPartyNotices.txt; nếu cần chắc chắn về pháp lý, nhờ người có chuyên môn xem lại.
