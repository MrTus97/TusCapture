using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace TusCapture {

    public partial class Tool : IDisposable {
        public readonly string EnvPath, BaseDir;
        public Env Env;
        public string SnapDir = "screenshots", EditSuffix = "_edited";
        public bool BeepOn = true, CopyClipboard;
        // Bước "Hiện tool + mở ảnh vừa chụp" chỉ mở tối đa bấy nhiêu ảnh mới nhất
        public int PreviewMax = 2;
        public readonly List<string> Lines = new List<string>();

        public event Action<string> Logged;
        public event Action ConfigChanged, ToggleRequested, CopyAllRequested, HideRequested;
        // (tiêu đề, nội dung, thành công?) - hiện lại tool kèm thông báo
        public event Action<string, string, bool> ShowRequested;
        // { phím, tên chức năng, "lỗi" nếu không đăng ký được, key (REC_HOTKEY... hoặc WF:<tên lệnh>) }
        public readonly List<string[]> Hotkeys = new List<string[]>();
        public event Action<List<string>> Captured;

        readonly HotkeyHost hk = new HotkeyHost();
        readonly Dictionary<int, Action> actions = new Dictionary<int, Action>();
        int nextId;

        public Tool(string envPath, string baseDir) {
            EnvPath = envPath;
            BaseDir = baseDir;
            historyTimer.Tick += delegate { Safe(PushHistory); };
            wfTimer.Tick += delegate { Safe(WfTick); };
            hk.Pressed += delegate(object s, HotkeyEventArgs e) {
                Action a;
                if (actions.TryGetValue(e.Id, out a)) Safe(a);
            };
        }

        public void Start() {
            LoadEnv();
            // Chờ app hiện xong rồi mới dò ffmpeg ở luồng nền => lần quay đầu tiên không phải chờ ffmpeg khởi động
            After(5000, WarmUpRecorder);
        }

        public void Log(string s) {
            string line = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + s;
            Lines.Add(line);
            if (Lines.Count > 2000) Lines.RemoveAt(0);
            if (Logged != null) Logged(line);
        }

        public void Safe(Action a) {
            try { a(); } catch (Exception ex) { Log(Lang.T("LỖI: ", "ERROR: ") + ex.Message); }
        }

        // ---------- Cấu hình ----------

        public void LoadEnv() {
            try { Env = new Env(EnvPath, BaseDir); }
            catch (Exception ex) { Log(Lang.F("Không đọc được {0}: {1}", "Could not read {0}: {1}", EnvPath, ex.Message)); return; }

            // Chạy portable / từ mã nguồn: ảnh cạnh tool; bản cài (Store): Pictures\TusCapture
            SnapDir = Env.Get("SNAP_DIR", AppInfo.Portable ? "screenshots" : AppInfo.DefaultSnapDir());
            EditSuffix = Env.Get("EDIT_SUFFIX", "_edited");
            BeepOn = Env.Bool("BEEP", true);
            CopyClipboard = Env.Bool("COPY_TO_CLIPBOARD", false);
            int max;
            PreviewMax = int.TryParse(Env.Get("PREVIEW_MAX", ""), out max) && max > 0 ? max : 2;
            // Chức năng quay video thêm sau: .env cũ chưa có phím => gán mặc định (xoá trống trong Thiết lập = tắt)
            if (!Env.Has("REC_HOTKEY")) Env.Set("REC_HOTKEY", "Ctrl+Alt+R");

            LoadWorkflows();
            Log(Lang.F("Đã đọc {0}  ({1} workflow, đang dùng: {2})", Workflows.Count == 1 ? "Loaded {0}  ({1} workflow, active: {2})" : "Loaded {0}  ({1} workflows, active: {2})",
                EnvPath, Workflows.Count, ActiveWorkflow == null ? Lang.T("không", "none") : ActiveWorkflow.Name));
            RegisterHotkeys();
            if (ConfigChanged != null) ConfigChanged();
        }

        // ---------- Phím tắt ----------

        // Lỗi đăng ký của từng phím ("" = OK), theo key (REC_HOTKEY... / WF:<tên lệnh>)
        public readonly Dictionary<string, string> HotkeyStatus = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public class HotkeyDef {
            public string Key, Label, Hotkey = "";
            public WfCmd Cmd;        // khác null => lệnh của workflow đang dùng
            public Action Run;
            public bool RecOnly;     // chỉ chiếm phím trong lúc đang quay video (tạm dừng / dừng / huỷ)
        }

        // Phím tắt chung của hệ thống (không phụ thuộc workflow): quay video, vẽ lên màn hình, ẩn / hiện tool
        public List<HotkeyDef> SystemHotkeyDefs() {
            List<HotkeyDef> l = new List<HotkeyDef>();
            Action<string, string, Action> add = (k, lb, a) => {
                HotkeyDef d = new HotkeyDef();
                d.Key = k; d.Label = lb; d.Run = a; d.Hotkey = Env == null ? "" : Env.Get(k, "");
                l.Add(d);
            };
            add("REC_HOTKEY", Lang.T("Quay màn hình (bấm lần nữa để dừng & lưu)", "Record screen (press again to stop & save)"), ToggleRecord);
            // Chỉ chiếm phím trong lúc quay (RegisterRecKeys), quay xong trả lại cho app khác; hiện trên thanh quay
            add("REC_PAUSE_HOTKEY", Lang.T("Đang quay: tạm dừng / quay tiếp", "While recording: pause / resume"), TogglePause);
            l[l.Count - 1].RecOnly = true;
            add("REC_STOP_HOTKEY", Lang.T("Đang quay: dừng & lưu video", "While recording: stop & save"), StopRecord);
            l[l.Count - 1].RecOnly = true;
            add("REC_CANCEL_HOTKEY", Lang.T("Đang quay: huỷ, không lưu (có hỏi lại)", "While recording: cancel without saving (asks first)"), AskCancelRecord);
            l[l.Count - 1].RecOnly = true;
            add("OCR_HOTKEY", Lang.T("Copy chữ trong 1 vùng màn hình (OCR)", "Copy text from a screen area (OCR)"), OcrRegion);
            add("LIVEZOOM_HOTKEY", Lang.T("Phóng to quanh con trỏ, có trong video (Ctrl+↑ / ↓: đổi mức)", "Zoom in around the pointer, shows in videos (Ctrl+Up / Down: level)"), ToggleZoom);
            // Vẽ lên màn hình (có quay video hay không): bấm lại phím / Esc = thôi vẽ, hình vẫn giữ trên màn hình
            add("DRAW_PEN_HOTKEY", Lang.T("Vẽ lên màn hình bằng bút (giữ Shift: thẳng · Ctrl: khung · Tab: elip · Ctrl+Shift: mũi tên; bấm lại / Esc: thôi vẽ)",
                "Draw on screen with the pen (hold Shift: line · Ctrl: rectangle · Tab: ellipse · Ctrl+Shift: arrow; press again / Esc: stop)"), delegate { Annot.Toggle(AnnotMode.Pen); });
            add("DRAW_ARROW_HOTKEY", Lang.T("Vẽ mũi tên (hoặc bút + giữ Ctrl+Shift)", "Draw arrows (or the pen + hold Ctrl+Shift)"), delegate { Annot.Toggle(AnnotMode.Arrow); });
            add("DRAW_RECT_HOTKEY", Lang.T("Vẽ khung chữ nhật (hoặc bút + giữ Ctrl)", "Draw rectangles (or the pen + hold Ctrl)"), delegate { Annot.Toggle(AnnotMode.Rect); });
            add("DRAW_HIGHLIGHT_HOTKEY", Lang.T("Tô sáng (highlight) trên màn hình", "Highlight on screen"), delegate { Annot.Toggle(AnnotMode.Highlight); });
            add("DRAW_TEXT_HOTKEY", Lang.T("Ghi chữ lên màn hình", "Type text on screen"), delegate { Annot.Toggle(AnnotMode.Text); });
            add("DRAW_BLUR_HOTKEY", Lang.T("Làm mờ vùng trên màn hình", "Blur an area on screen"), delegate { Annot.Toggle(AnnotMode.Blur); });
            add("DRAW_NUMBER_HOTKEY", Lang.T("Đặt số tự tăng lên màn hình", "Place auto-numbers on screen"), delegate { Annot.Toggle(AnnotMode.Number); });
            add("DRAW_MOVE_HOTKEY", Lang.T("Chọn / kéo di chuyển hình đã vẽ (Delete: xoá hình)", "Select / move drawings (Delete: remove drawing)"), delegate { Annot.Toggle(AnnotMode.Move); });
            add("DRAW_CLEAR_HOTKEY", Lang.T("Xoá hết hình đã vẽ trên màn hình", "Clear all drawings on screen"), delegate { Annot.Clear(); });
            add("TOGGLE_HOTKEY", Lang.T("Phóng to / thu nhỏ cửa sổ tool", "Show / minimize the app window"), delegate { if (ToggleRequested != null) ToggleRequested(); });
            return l;
        }

        // Lệnh của workflow đang dùng (lên đầu) + phím chung của hệ thống
        public List<HotkeyDef> HotkeyDefs() {
            List<HotkeyDef> l = new List<HotkeyDef>();
            WfDoc doc = ActiveWorkflow;
            if (doc != null) {
                foreach (WfCmd c in doc.Commands) {
                    WfCmd cc = c;
                    HotkeyDef d = new HotkeyDef();
                    d.Key = "WF:" + c.Name;
                    d.Label = c.Name;
                    d.Hotkey = c.Hotkey;
                    d.Cmd = c;
                    // Nhả Alt của phím tắt không bật menu / KeyTips của ứng dụng đang mở (Excel...)
                    d.Run = delegate { Win.MaskMenuKey(); RunCommand(doc, cc); };
                    l.Add(d);
                }
            }
            l.AddRange(SystemHotkeyDefs());
            return l;
        }

        void AddHotkey(HotkeyDef d, bool quiet) {
            string text = (d.Hotkey ?? "").Trim();
            if (text == "") return;
            uint mod, vk;
            string err = "";
            if (!Util.TryHotkey(text, out mod, out vk)) err = Lang.T("phím tắt KHÔNG hợp lệ", "INVALID hotkey");
            else if (d.RecOnly) { } // chỉ đăng ký lúc đang quay (RegisterRecKeys); ở đây chỉ ghi vào danh sách phím
            else {
                int id = ++nextId;
                if (hk.Register(id, mod, vk)) actions[id] = d.Run;
                else err = Lang.T("KHÔNG đăng ký được (phím đã bị ứng dụng khác / chức năng khác dùng)", "could NOT be registered (key already used by another app / function)");
            }
            HotkeyStatus[d.Key] = err;
            // Cột 3 chỉ là dấu hiệu lỗi (nơi đọc chỉ so với ""), không hiện ra => giữ nguyên "lỗi" ở mọi ngôn ngữ
            Hotkeys.Add(new string[] { text, d.Label, err == "" ? "" : "lỗi", d.Key });
            if (!quiet) Log("  " + string.Format("{0,-18} {1}", text, d.Label) + (err == "" ? "" : "   <- " + err));
        }

        public void RegisterHotkeys(bool quiet = false) {
            hk.UnregisterAll();
            actions.Clear();
            Hotkeys.Clear();
            HotkeyStatus.Clear();
            if (hotkeysSuspended) return;
            if (!quiet) Log(Lang.T("Phím tắt:", "Hotkeys:"));
            foreach (HotkeyDef d in HotkeyDefs()) AddHotkey(d, quiet);
        }

        // Tạm tắt phím tắt toàn hệ thống khi đang gán phím mới (để bấm Alt+A... không chạy nhầm lệnh)
        bool hotkeysSuspended;
        public void SuspendHotkeys() {
            if (hotkeysSuspended) return;
            hotkeysSuspended = true;
            hk.UnregisterAll();
            actions.Clear();
        }

        public void ResumeHotkeys() {
            if (!hotkeysSuspended) return;
            hotkeysSuspended = false;
            if (Env != null) RegisterHotkeys(true);
        }

        // ---------- Sao chép ảnh preview / dán / chèn Excel ----------

        readonly List<Bitmap> slots = new List<Bitmap>();
        readonly List<string> slotNames = new List<string>();
        readonly Timer historyTimer = new Timer();
        int historyIdx = -1;

        public void SetSlots(List<Bitmap> imgs, List<string> names) {
            foreach (Bitmap b in slots) b.Dispose();
            slots.Clear();
            slots.AddRange(imgs);
            slotNames.Clear();
            slotNames.AddRange(names);
            Log(Lang.F("Đã sao chép {0} ảnh:  {1}", slots.Count == 1 ? "Copied {0} image:  {1}" : "Copied {0} images:  {1}",
                slots.Count, string.Join("   |   ", slotNames.Select((n, i) => (i + 1) + ". " + n).ToArray())));
            // Đẩy lần lượt vào lịch sử clipboard của Windows (Win+V), ảnh 1 nằm trên cùng và là clipboard hiện tại
            historyIdx = slots.Count - 1;
            historyTimer.Interval = 400;
            PushHistory();
            if (historyIdx >= 0) historyTimer.Start();
        }

        void PushHistory() {
            if (historyIdx < 0 || historyIdx >= slots.Count) { historyTimer.Stop(); return; }
            Util.ToClipboard(slots[historyIdx]);
            historyIdx--;
            if (historyIdx < 0) historyTimer.Stop();
        }

        // Ảnh đã sao chép có tên bắt đầu bằng tiền tố (trống = ảnh đầu tiên); -1 = không có
        int SlotByPrefix(string prefix) {
            if (slots.Count == 0) return -1;
            prefix = (prefix ?? "").Trim();
            if (prefix == "") return 0;
            return slotNames.FindIndex(x => x.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        }

        string SlotText(string prefix) { return (prefix ?? "").Trim() == "" ? Lang.T("ảnh đầu tiên", "the first image") : Lang.F("ảnh {0}_*", "image {0}_*", prefix.Trim()); }

        public void PasteSlot(string prefix) {
            int idx = SlotByPrefix(prefix);
            if (idx < 0) { Log(Lang.F("Chưa có {0} để dán (cần bước \"Sao chép ảnh đang preview\" trước)", "Nothing to paste: {0} has not been copied yet (needs the \"Copy preview images\" step first)", SlotText(prefix))); return; }
            historyTimer.Stop();
            historyIdx = -1;
            Win.WaitModifiersUp(3000);
            Util.ToClipboard(slots[idx]);
            Win.SendCtrlV();
            Log(Lang.F("Đã dán {0}", "Pasted {0}", slotNames[idx]));
        }

        // Chèn ảnh vào <cột><dòng ô đang chọn> của Excel đang mở
        public void ExcelInsert(string prefix, string col) {
            col = (col ?? "").Trim().ToUpperInvariant();
            if (!Regex.IsMatch(col, "^[A-Z]{1,3}$")) { Log(Lang.F("Cột Excel không hợp lệ: \"{0}\"", "Invalid Excel column: \"{0}\"", col)); return; }
            int idx = SlotByPrefix(prefix);
            if (idx < 0) { Log(Lang.F("Chưa có {0} để chèn vào Excel (cần bước \"Sao chép ảnh đang preview\" trước)", "Nothing to insert into Excel: {0} has not been copied yet (needs the \"Copy preview images\" step first)", SlotText(prefix))); return; }
            object xl;
            try { xl = Marshal.GetActiveObject("Excel.Application"); }
            catch { Log(Lang.T("Không thấy Excel đang mở", "Excel is not open")); return; }
            ExcelInsertInto(xl, slots[idx], col, slotNames[idx]);
        }

        public void ExcelInsertInto(object excel, Bitmap img, string col, string name) {
            dynamic xl = excel;
            try {
                dynamic ws = xl.ActiveSheet;
                int row = (int)xl.ActiveCell.Row;
                string dir = AppInfo.TempDir;
                Directory.CreateDirectory(dir);
                string f = Path.Combine(dir, "paste_" + col + ".png");
                img.Save(f, ImageFormat.Png);
                dynamic cell = ws.Range(col + row);
                // LinkToFile = msoFalse, SaveWithDocument = msoTrue, kích thước gốc (-1)
                ws.Shapes.AddPicture(f, 0, -1, (double)cell.Left, (double)cell.Top, -1, -1);
                Log(Lang.F("Đã chèn {0} vào Excel ô {1}", "Inserted {0} into Excel cell {1}", name, col + row));
            } catch (Exception ex) {
                // Excel từ chối khi đang sửa ô (đang gõ / F2) hoặc có hộp thoại mở
                Log(Lang.T("Không chèn được vào Excel (đang sửa ô hoặc có hộp thoại đang mở?): ", "Could not insert into Excel (editing a cell or a dialog is open?): ") + ex.Message);
            }
        }

        // ---------- Chụp ----------

        // Thư mục ảnh: ảnh chụp + video lưu thẳng vào đây (SNAP_DIR cũ có {date}\{name}... => lấy phần trước token đầu tiên)
        public string SnapRoot() {
            List<string> parts = new List<string>();
            foreach (string p in SnapDir.Split('\\', '/')) {
                if (p.Contains("{")) break;
                parts.Add(p);
            }
            string root = parts.Count == 0 ? "." : string.Join("\\", parts.ToArray());
            if (root == "") root = "\\";
            return Path.GetFullPath(Path.IsPathRooted(root) ? root : Path.Combine(BaseDir, root));
        }

        // area: mouse (màn hình có chuột, trừ taskbar) / screen (cả taskbar) / all (mọi màn hình) / region (rect) / window (cửa sổ phía trước).
        // Lưu <thư mục ảnh>\<prefix>_<yyyyMMddHHmmss>.png; trả về đường dẫn, null nếu không chụp được
        // copy = bước Chụp bật "Copy vào clipboard" (hoặc thiết lập chung COPY_TO_CLIPBOARD) => ảnh vào clipboard luôn
        public string Capture(string area, string rectText, string prefix, bool copy) {
            Rectangle rect;
            switch ((area ?? "").ToLowerInvariant()) {
                case "screen": rect = Screen.FromPoint(Cursor.Position).Bounds; break;
                case "all": rect = SystemInformation.VirtualScreen; break;
                case "window":
                    rect = Win.ForegroundRect();
                    if (rect.Width <= 0 || rect.Height <= 0) { Log(Lang.T("Không lấy được cửa sổ phía trước để chụp", "Could not get the foreground window to capture")); return null; }
                    break;
                case "region":
                    if (!Util.TryRect(rectText, out rect)) { Log(Lang.F("Vùng chụp \"{0}\" không hợp lệ (x,y,rộng,cao)", "Invalid capture area \"{0}\" (x,y,width,height)", rectText)); return null; }
                    if (!Util.OnScreen(rect)) { Log(Lang.F("Vùng chụp {0} nằm ngoài màn hình. Màn hình hiện có: {1}", "Capture area {0} is off-screen. Available screens: {1}", Util.RectText(rect), Util.Screens())); return null; }
                    break;
                default: rect = Screen.FromPoint(Cursor.Position).WorkingArea; break; // WorkingArea = màn hình trừ taskbar
            }
            string dir = SnapRoot();
            Directory.CreateDirectory(dir);
            string pre = new string((prefix ?? "").Trim().Where(c => !Path.GetInvalidFileNameChars().Contains(c)).ToArray());
            string file = Util.Unique(Path.Combine(dir, (pre == "" ? "" : pre + "_") + DateTime.Now.ToString("yyyyMMddHHmmss") + ".png"));
            using (Bitmap bmp = new Bitmap(rect.Width, rect.Height))
            using (Graphics g = Graphics.FromImage(bmp)) {
                g.CopyFromScreen(rect.Location, Point.Empty, rect.Size);
                bmp.Save(file, ImageFormat.Png);
            }
            Log(Lang.F("Đã chụp {0}", "Captured {0}", file));
            if (copy || CopyClipboard) CopyShot(file);
            if (BeepOn) { try { Console.Beep(1500, 60); } catch { } }
            if (Captured != null) Captured(new List<string> { file });
            return file;
        }

        // Ảnh vừa chụp => clipboard (PNG + ảnh, dán được vào Excel / Word / Teams) + bộ nhớ dán của tool, để bước Dán /
        // Chèn Excel dùng được mà không cần mở preview. 1 lệnh chụp nhiều ảnh => ảnh 1, 2... theo thứ tự chụp (như Sao chép)
        void CopyShot(string file) {
            wfCopied.Add(file);
            try {
                List<Bitmap> imgs = new List<Bitmap>();
                foreach (string f in wfCopied)
                    using (MemoryStream ms = new MemoryStream(File.ReadAllBytes(f)))
                    using (Image i = Image.FromStream(ms)) imgs.Add(new Bitmap(i));
                SetSlots(imgs, wfCopied.Select(Path.GetFileName).ToList());
            } catch (Exception ex) {
                Log(Lang.T("Không copy được ảnh vào clipboard (clipboard đang bị app khác giữ?): ", "Could not copy the image to the clipboard (is another app holding it?): ") + ex.Message);
            }
        }

        public void Dispose() {
            CloseZoom();
            DisposeRecorder();
            DisposeAnnot();
            historyTimer.Dispose();
            wfTimer.Dispose();
            hk.Dispose();
        }
    }
}
