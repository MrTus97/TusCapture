# TusCapture

[![Microsoft Store](https://img.shields.io/badge/Microsoft%20Store-TusCapture-0078D4?logo=microsoftstore&logoColor=white)](https://apps.microsoft.com/detail/9N21T4QQ2DF0)
[![Windows 10/11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D6)](#yêu-cầu)
[![License: MIT](https://img.shields.io/badge/license-MIT-green)](LICENSE)

**Bấm một phím để chụp màn hình, vẽ chú thích, rồi chèn thẳng ảnh evidence NEW / OLD vào đúng cột Excel.**

**Cần quay video? Thêm tiếng máy tính, micro, hiệu ứng chuột, phóng to quanh con trỏ; quay xong cắt, tua nhanh, xuất GIF ngay trong app.**

*A Windows tool for testers and documentation writers: capture the screen with a hotkey, annotate, and insert NEW / OLD evidence screenshots into the right Excel columns with your own hotkey workflows. Also records the screen with sound, copies text from the screen (OCR) and edits videos. Vietnamese and English UI.*

![TusCapture: chụp màn hình rồi vẽ khung, đánh số, mũi tên, làm mờ thông tin](docs/images/annotate.gif)

## Tính năng

- **Chụp bằng phím tắt:** màn hình đang có chuột, cả màn hình, mọi màn hình, một vùng cố định hoặc cửa sổ đang ở phía trước. Ảnh tự đặt tên theo tiền tố, ví dụ `NEW_20261204093015.png`, `OLD_20261204092840.png`.
- **Workflow tự soạn:** mỗi lệnh là một phím tắt kèm nhiều bước ghép từ các chức năng có sẵn: chụp, mở ảnh để vẽ, sao chép, dán, chèn ảnh vào Excel, mở cửa sổ theo tiêu đề, gõ phím, chờ, quay video, copy chữ (OCR)... Ví dụ: Alt+A chụp NEW, Alt+S chụp OLD, Alt+D chèn cả hai vào cột C và D của dòng đang chọn trong Excel.
- **Chèn ảnh vào Excel:** ảnh được đặt vào đúng cột, cùng dòng với ô đang chọn trong file Excel đang mở. Không phải dán tay, không phải kéo ảnh cho thẳng hàng.
- **Vẽ chú thích lên ảnh:** khung, mũi tên, chữ, tô sáng, làm mờ thông tin nhạy cảm, đánh số 1, 2, 3... Hình vẽ lưu riêng nên mở lại vẫn sửa được, ảnh gốc giữ nguyên. Ctrl+S gộp thành một ảnh mới.
- **Vẽ trực tiếp lên màn hình:** đè lên mọi cửa sổ, dùng khi trình bày hoặc khi đang quay video. Hình vẽ có trong cả video lẫn ảnh chụp.
- **Copy chữ trên màn hình (OCR):** bấm Ctrl+Alt+T, kéo chọn vùng là chữ vào clipboard. Dùng OCR có sẵn của Windows, chạy offline.
- **Quay màn hình ra MP4:** chọn vùng, một cửa sổ, cả màn hình hoặc trừ taskbar; đếm ngược, tạm dừng / quay tiếp. Ghi được âm thanh máy tính và micro (có lọc tạp âm), vòng sáng theo con trỏ, hiệu ứng khi click, phóng to quanh con trỏ (Alt+0).
- **Sửa video nhanh:** kéo chọn đoạn trên timeline để cắt bỏ hoặc tua nhanh 2x–16x, nối nhiều video có chuyển cảnh, chụp một khung hình, xuất GIF. Video gốc luôn được giữ nguyên.
- **Dải ảnh thu nhỏ:** xem lại mọi ảnh và video đã chụp, lọc theo ngày / ảnh / video / ảnh đã vẽ, tìm theo tên, xoá vào Thùng rác. Kéo thả ảnh hoặc video vào cửa sổ app để mở.
- **Tiếng Việt và tiếng Anh:** theo ngôn ngữ của Windows hoặc chọn trong Thiết lập.
- **Riêng tư:** không cần tài khoản, không quảng cáo, không dùng mạng. Ảnh, video, cấu hình đều nằm trên máy bạn.

![Workflow tự soạn: chụp NEW / OLD rồi chèn vào Excel bằng một phím](docs/images/excel.gif)

![Sửa video: kéo chọn đoạn trên timeline để cắt bỏ hoặc tua nhanh](docs/images/video-editor.gif)

## Tải về và sử dụng

### Yêu cầu

Windows 10 bản 2004 trở lên hoặc Windows 11, 64-bit. Không cần cài thêm gì: app dùng .NET Framework 4.x có sẵn trong Windows, ffmpeg (để quay và sửa video) đã đi kèm. Tính năng chèn ảnh vào Excel cần Microsoft Excel.

### 1. Cài đặt

**Microsoft Store (khuyên dùng):** [TusCapture trên Microsoft Store](https://apps.microsoft.com/detail/9N21T4QQ2DF0). Store tự cập nhật bản mới, gỡ cài đặt sạch sẽ.

> Bản 1.0.0 đang chờ Microsoft duyệt, link trên sẽ dùng được ngay khi app lên Store.

**Bản portable (zip):** tải ở trang [Releases](https://github.com/MrTus97/TusCapture/releases), hoặc [tự build](#tự-build-từ-mã-nguồn).

1. **Chuột phải file zip → Properties → tích “Unblock” → OK**, rồi mới giải nén.
2. Giải nén cả thư mục `TusCapture` ra chỗ ghi được, ví dụ `D:\Tools\TusCapture`. Đừng đặt trong `C:\Program Files`: bản portable lưu thiết lập và ảnh ngay trong thư mục này.
3. Chạy `TusCapture.exe`.

> **Windows hiện “Windows protected your PC”?** File trong zip chưa có chữ ký số, nên Windows cảnh báo với mọi file tải từ mạng về. Bấm **More info → Run anyway**. Bản cài từ Microsoft Store được Microsoft ký nên không có cảnh báo này.

### 2. Dùng

Phím tắt mặc định (đổi hoặc tắt từng phím trong **Thiết lập → Phím tắt**):

| Phím | Kết quả |
| --- | --- |
| **Alt+A** | Chụp màn hình đang có chuột và mở ảnh để vẽ (workflow mặc định) |
| **Alt+S** | Sao chép các ảnh đang xem vào clipboard (kèm hình vẽ) |
| **Alt+D** | Dán ảnh vào ứng dụng đang mở |
| **Ctrl+Alt+T** | Kéo chọn vùng màn hình, chữ trong vùng vào clipboard (OCR) |
| **Ctrl+Alt+R** | Quay màn hình: chọn vùng rồi bắt đầu; bấm lại để dừng và lưu |
| **Ctrl+F9 / F10 / F11** | Khi đang quay: tạm dừng / dừng và lưu / huỷ |
| **Alt+0** | Phóng to quanh con trỏ (Ctrl+↑ / ↓ đổi mức), bấm lại để thôi |
| **Alt+3** | Vẽ lên màn hình bằng bút. Giữ Shift = đường thẳng, Ctrl = khung, Tab = elip, Ctrl+Shift = mũi tên |
| **Alt+5 / 6 / 7 / 8** | Vẽ lên màn hình: tô sáng / chữ / làm mờ / đánh số |
| **Alt+2 / Alt+1** | Chọn, kéo hình đã vẽ / xoá hết hình vẽ trên màn hình |
| **Esc** | Thôi vẽ (hình vẫn giữ trên màn hình) |

Trong cửa sổ sửa ảnh: chọn công cụ ở cột bên trái rồi kéo chuột lên ảnh; **Delete** xoá hình đang chọn, **Ctrl+Z** hoàn tác, **Ctrl+S** lưu ảnh gộp `<tên ảnh>_edited.png`, **Ctrl+C** sao chép ảnh kèm hình vẽ.

### Workflow: chụp evidence và chèn vào Excel

Workflow là bộ lệnh của riêng bạn, mỗi lệnh = tên + phím tắt + các bước chạy lần lượt. Mở **Workflow → Soạn workflow** để thêm lệnh, chọn bước từ danh sách, chỉnh tham số, bấm **Chạy thử**, rồi **Lưu**. Có thể tạo nhiều workflow (ví dụ mỗi dự án một bộ) và chuyển qua lại bằng nút **Workflow** trên thanh lệnh.

![Cửa sổ soạn workflow](docs/images/workflow.png)

Ví dụ workflow cho tester làm file evidence:

| Lệnh | Phím | Các bước |
| --- | --- | --- |
| Chụp NEW | Alt+A | Chụp màn hình có chuột, tiền tố `NEW` → Hiện tool + mở ảnh vừa chụp → Chọn công cụ Khung |
| Chụp OLD | Alt+S | Chụp màn hình có chuột, tiền tố `OLD` → Hiện tool + mở ảnh vừa chụp |
| Chèn NEW + OLD vào Excel | Alt+D | Sao chép ảnh đang preview → Mở cửa sổ `Evidence_*` → Chèn ảnh `NEW_*` vào cột C → Chèn ảnh `OLD_*` vào cột D |

Cách dùng: chụp màn hình bản mới (Alt+A) và bản cũ (Alt+S), vẽ khung / đánh số chỗ cần chú ý, chọn một ô ở dòng test case trong Excel, bấm Alt+D. Hai ảnh (kèm hình vẽ) được chèn vào cột C và D của đúng dòng đó.

Mỗi workflow là một file chữ `workflows\<tên>.wf`, sửa tay được và chia sẻ được bằng nút **Xuất / Nhập**:

```ini
name=Test evidence

[Chèn NEW + OLD vào Excel]
hotkey=Alt+D
step=copy
step=window | title=Evidence_*
step=excel | prefix=NEW | col=C
step=excel | prefix=OLD | col=D
```

Các bước có sẵn:

| Nhóm | Bước |
| --- | --- |
| Chụp ảnh | Chụp màn hình (vùng chụp, tiền tố tên file, copy vào clipboard), Copy chữ (OCR) trong ảnh vừa chụp |
| Tool | Hiện tool + mở ảnh vừa chụp, Thu nhỏ tool, Chọn công cụ vẽ |
| Sao chép / dán | Sao chép ảnh đang preview, Dán ảnh (Ctrl+V), Chèn ảnh vào Excel |
| Cửa sổ / bàn phím | Mở cửa sổ theo tiêu đề (`*` = chuỗi bất kỳ), Mở chương trình / file, Gõ phím |
| Khác | Chờ, Bắt đầu / dừng quay video, Chạy lệnh khác |

Một lệnh cũng có thể tự chạy sau khi bạn bấm **Sao chép** trên ảnh, thay vì chờ phím tắt.

### Quay và sửa video

Bấm **Ctrl+Alt+R** (hoặc nút **Quay màn hình**), chọn quay gì, bật / tắt âm thanh máy tính, micro, vòng sáng theo con trỏ, hiệu ứng click rồi bấm **Bắt đầu quay**. Thanh quay nhỏ có nút tạm dừng / quay tiếp, dừng và lưu, huỷ, phóng to; thanh này không xuất hiện trong video. Trong lúc quay vẫn vẽ lên màn hình được bằng các phím Alt+3, Alt+5...

![Hộp Quay màn hình](docs/images/record.png)

Quay xong, video mở trong trình sửa video ngay trong app:

- Kéo chuột trên timeline để chọn một đoạn, bấm **Cắt bỏ đoạn** (Delete) hoặc **Tăng tốc** (S) 2x / 4x / 8x / 16x. Bật **Xem bản đã sửa** để xem trước kết quả.
- **Lưu video** ra file mới, **Xuất GIF**, **Chụp khung hình** thành ảnh, **Nối video** nhiều file với chuyển cảnh nối liền hoặc mờ dần.
- Lưu nhanh: phần không đổi được copy nguyên, không mã hoá lại, nên video 8 phút lưu trong vài giây và giữ nguyên chất lượng.

### Thiết lập

Mọi thiết lập nằm trong **Thiết lập** (biểu tượng bánh răng): ngôn ngữ, thư mục ảnh, phím tắt, số khung hình / giây, đếm ngược, âm thanh và micro, mức phóng to, màu và cỡ của hiệu ứng chuột, màu / độ dày nét vẽ... Đổi là áp dụng ngay.

![Thiết lập: quay màn hình](docs/images/settings.png)

### Lưu ý

- **Quyền riêng tư:** TusCapture không dùng mạng, không gửi dữ liệu đi đâu. Micro chỉ được dùng khi bạn bật **Micro** trong hộp Quay màn hình (mặc định tắt). Xem [chính sách quyền riêng tư](store/privacy-policy.md).
- **OCR tiếng Việt:** Windows chưa có gói OCR tiếng Việt, nên chữ tiếng Việt đọc ra sẽ không dấu. Tiếng Anh, tiếng Nhật... đọc bình thường nếu Windows đã cài gói ngôn ngữ đó.
- **Phím tắt trùng với app khác** (ví dụ Alt+D là chọn thanh địa chỉ của trình duyệt): đổi hoặc tắt phím đó trong Thiết lập, hoặc đổi phím trong workflow.
- **Phần mềm diệt virus của công ty** có thể cảnh báo vì app đăng ký phím tắt toàn hệ thống, chụp màn hình và gửi phím Ctrl+V. Khi đó cần bộ phận IT cho phép.
- **Nơi lưu dữ liệu:**

  | Bản | Thiết lập (`.env`) và workflow | Ảnh, video |
  | --- | --- | --- |
  | Microsoft Store | `%LOCALAPPDATA%\Packages\PhanThanhTu.TusCapture_k6vqx8nqwp9dg\LocalState` | `Ảnh\TusCapture` (`Pictures\TusCapture`) |
  | Portable | Cạnh `TusCapture.exe` | `screenshots\` cạnh `TusCapture.exe` |

  Đổi thư mục ảnh trong Thiết lập. Hình vẽ của mỗi ảnh lưu ở thư mục ẩn `.shapes` cạnh ảnh.
- **Gỡ bỏ:** bản Store gỡ trong **Settings → Apps**, thiết lập bị xoá theo, ảnh và video được giữ lại. Bản portable: thoát app rồi xoá thư mục.

## Tự build từ mã nguồn

Phần này dành cho người muốn sửa hoặc thêm chức năng.

### Cần gì

Chỉ cần Windows 10/11. Không cần Visual Studio hay Windows SDK: code C# được biên dịch bằng `csc.exe` của .NET Framework 4.x có sẵn trong Windows. Lần build đầu, script tự tải ffmpeg (bản LGPL) và công cụ đóng gói MSIX của Microsoft vào `build\cache`.

### Chạy từ mã nguồn

```powershell
git clone https://github.com/MrTus97/TusCapture.git
cd TusCapture
.\TusCapture.bat                                     # hoặc: powershell -Sta -File .\TusCapture.ps1
powershell -Sta -File .\TusCapture.ps1 -CompileOnly  # chỉ kiểm tra biên dịch
```

- Code được biên dịch lúc chạy và cache theo nội dung, chỉ biên dịch lại khi file `.cs` thay đổi.
- Chạy từ mã nguồn là chế độ portable: `.env`, `workflows\`, `screenshots\` nằm cạnh tool. Chưa có `.env` thì tool tạo từ `.env.example`.
- Chưa có ffmpeg thì tool đề nghị cài bằng winget, hoặc chọn `ffmpeg.exe` có sẵn trên máy.

### Build `.exe`, bản portable và gói Microsoft Store

```powershell
powershell -ExecutionPolicy Bypass -File packaging\build.ps1          # exe + portable zip + MSIX
powershell -ExecutionPolicy Bypass -File packaging\build.ps1 -NoMsix  # chỉ exe + portable zip
powershell -ExecutionPolicy Bypass -File packaging\build.ps1 -Sign    # + ký thử để cài MSIX trên máy
```

Kết quả trong `build\out\`:

- `app\`: `TusCapture.exe`, ffmpeg LGPL, `.env.example`, giấy phép.
- `TusCapture_<version>_portable.zip`: bản portable (có `.env` cạnh exe).
- `TusCapture_<version>_x64.msix`: gói nộp Microsoft Store (Store tự ký gói).

Thông tin gói (tên, publisher, phiên bản) nằm trong `packaging\store.json`. Logo các cỡ được tạo từ `assets\tus-logo.svg` bằng `packaging\make-assets.ps1`.

### Cấu trúc thư mục

```text
TusCapture/
├── src/                        Mã nguồn C# (UTF-8 có BOM)
├── assets/                     Logo (SVG) và icon của app
├── packaging/
│   ├── build.ps1               Build exe, portable zip, gói MSIX
│   ├── make-assets.ps1         Tạo logo các cỡ cho gói MSIX
│   ├── AppxManifest.xml        Manifest gói MSIX ({{...}} lấy từ store.json)
│   ├── app.manifest            Manifest nhúng vào exe (quyền, DPI, Windows 10/11)
│   ├── store.json              Thông tin gói từ Partner Center + phiên bản
│   ├── Assets/                 Logo cho gói MSIX
│   └── licenses/, ThirdPartyNotices.txt   Giấy phép ffmpeg (LGPL)
├── store/                      Nội dung trang Store, chính sách quyền riêng tư, ảnh Store, hướng dẫn nộp
├── docs/images/                Ảnh và GIF minh hoạ cho README
├── .env.example                Thiết lập mặc định (có chú thích từng mục)
└── TusCapture.ps1 / .bat       Chạy từ mã nguồn
```

### Kiến trúc code

App là WinForms (.NET Framework 4.x, C# 5), không dùng thư viện ngoài. Các tính năng hệ thống gọi thẳng API của Windows: `RegisterHotKey` cho phím tắt, GDI để chụp màn hình, WASAPI để thu âm, `Windows.Media.Ocr` (WinRT, gọi qua reflection) để đọc chữ, Magnification API để phóng to, COM để chèn ảnh vào Excel. ffmpeg chạy như một chương trình riêng để quay, lưu và xuất video. Mỗi lúc chỉ chạy một bản: mở bản thứ hai sẽ đưa cửa sổ đang chạy lên trước.

| File | Nhiệm vụ |
| --- | --- |
| `Program.cs`, `App.cs` | Khởi động, chạy một bản, chọn thư mục dữ liệu (Store / portable), ghi `crash.log` |
| `Tool.cs`, `Config.cs` | Trạng thái chung, đọc / ghi `.env`, phím tắt, chụp ảnh, sao chép / dán, chèn Excel |
| `Workflow.cs`, `WorkflowForm.cs` | Mô hình workflow (`.wf`), danh mục bước, chạy từng bước; cửa sổ soạn workflow |
| `Editor.cs`, `ShapeStore.cs`, `ShapeFx.cs` | Cửa sổ chính và trình sửa ảnh: hình vẽ, lưu hình vẽ riêng (`.shapes`), làm mờ |
| `FileStrip.cs` | Dải ảnh / video thu nhỏ, lọc, tìm |
| `CommandBar.cs`, `Fluent.cs`, `Ui.cs` | Thanh lệnh, menu, màu sắc kiểu Windows 11, icon, DPI |
| `Capture.cs` | Màn hình chọn vùng, chọn cửa sổ |
| `Annotate.cs` | Vẽ trực tiếp lên màn hình (lớp phủ trong suốt + thanh công cụ) |
| `Recorder.cs`, `RecordUi.cs` | Quay màn hình bằng ffmpeg, hộp Quay màn hình, thanh quay, đếm ngược |
| `Audio.cs` | Thu âm máy tính (loopback) và micro bằng WASAPI |
| `CursorFx.cs`, `LiveZoom.cs` | Vòng sáng theo con trỏ, hiệu ứng click; phóng to quanh con trỏ |
| `VideoEditor.cs`, `SmartCut.cs`, `VideoMerge.cs` | Trình sửa video (timeline, cắt, tua nhanh, GIF); lưu nhanh không mã hoá lại; nối video |
| `Ffmpeg.cs` | Tìm ffmpeg, chọn bộ mã hoá H.264, chạy lệnh, đọc thông tin video |
| `Ocr.cs` | Đọc chữ trong ảnh bằng Windows OCR |
| `SettingsForm.cs` | Cửa sổ Thiết lập |
| `Lang.cs` | Giao diện tiếng Việt / tiếng Anh: `Lang.T("tiếng Việt", "English")` |
| `Win32.cs` | Khai báo các hàm Windows mà app dùng |

### Thêm bước workflow mới

Ví dụ thêm bước "Mở URL" vào danh sách bước của workflow. Mọi việc nằm trong `src/Workflow.cs`:

**1.** Khai báo bước trong `WfCatalog` (danh sách `types`), gồm id, nhóm, tên, icon, mô tả và các tham số:

```csharp
T("url", Lang.T("Cửa sổ / bàn phím", "Window / keyboard"), Lang.T("Mở URL", "Open URL"), "", 
    Lang.T("Mở địa chỉ web bằng trình duyệt mặc định.", "Opens a web address in the default browser."),
    P("url", "URL", WfParamKind.Text, "https://", 260, "")),
```

**2.** Thêm mô tả ngắn hiện trong danh sách bước (`WfCatalog.Describe`) và kiểm tra tham số (`WfCatalog.Validate`):

```csharp
case "url": return Lang.T("Mở ", "Open ") + s.Get("url");
// trong Validate:
case "url": if (!s.Get("url").StartsWith("http")) return Lang.T("URL phải bắt đầu bằng http", "URL must start with http"); break;
```

**3.** Chạy bước trong `Tool.ExecStep`. Giá trị trả về là số ms chờ trước bước tiếp theo:

```csharp
case "url":
    Process.Start(s.Get("url"));
    Log(Lang.T("Đã mở ", "Opened ") + s.Get("url"));
    return 500;
```

Bước mới tự xuất hiện trong cửa sổ soạn workflow, lưu được vào file `.wf` dạng `step=url | url=https://...`. Chữ hiện cho người dùng luôn viết bằng `Lang.T("tiếng Việt", "English")`.

### Phát hành bản mới

1. Tăng `Version` trong `packaging\store.json` (dạng `a.b.c.0`, số cuối luôn là 0).
2. Build: `powershell -ExecutionPolicy Bypass -File packaging\build.ps1`.
3. **Microsoft Store:** Partner Center → TusCapture → **Update** submission → **Packages** → tải file `.msix` mới → Submit. Hướng dẫn chi tiết và nội dung trang Store: [store/SUBMIT.md](store/SUBMIT.md), [store/listing.md](store/listing.md).
4. **Portable:** tạo release mới trên GitHub, đính kèm `TusCapture_<version>_portable.zip`.

## Đóng góp

Mọi đóng góp đều được hoan nghênh: báo lỗi hoặc đề xuất tính năng ở [Issues](https://github.com/MrTus97/TusCapture/issues), gửi code ở [Pull requests](https://github.com/MrTus97/TusCapture/pulls). Khi báo lỗi, vui lòng ghi phiên bản Windows, các bước để gặp lỗi và đính kèm nội dung tab **Nhật ký** trong Thiết lập (hoặc file `crash.log` trong thư mục dữ liệu nếu app bị đóng đột ngột). Nhớ xoá nội dung nhạy cảm trước khi gửi.

Code bạn đóng góp sẽ được phát hành theo cùng giấy phép của dự án.

## Giấy phép

TusCapture là phần mềm mã nguồn mở, phát hành theo giấy phép **[MIT](LICENSE)**.

Bạn được tự do dùng, sao chép, sửa đổi, chia sẻ lại TusCapture cho bất kỳ mục đích nào, miễn là giữ lại thông báo bản quyền và nội dung giấy phép trong file [LICENSE](LICENSE). Phần mềm được cung cấp “nguyên trạng”, không kèm bất kỳ bảo đảm nào.

TusCapture dùng [FFmpeg](https://ffmpeg.org) bản LGPL, chạy như một chương trình riêng, không chỉnh sửa. FFmpeg có giấy phép riêng (LGPL-3.0), xem [packaging/ThirdPartyNotices.txt](packaging/ThirdPartyNotices.txt). TusCapture không liên kết với Microsoft. “Microsoft Excel” và “Windows” là thương hiệu của Microsoft Corporation.
