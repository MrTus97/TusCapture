using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TusCapture {

    // Phóng to trực tiếp (kiểu LiveZoom của ZoomIt) bằng Magnification API của Windows: 1 cửa sổ Magnifier phủ vùng đang quay
    // (chưa quay: cả màn hình có chuột) hiện nội dung bên dưới phóng to quanh con trỏ.
    // Điểm ngay dưới con trỏ luôn là điểm thật => bấm / gõ / cuộn chuột vào app bên dưới như bình thường (cửa sổ click xuyên qua).
    // KHÔNG loại khỏi quay => video có hình phóng to (ddagrab và gdigrab đều ghi được).
    // Thanh quay / thanh vẽ / hiệu ứng chuột không bị phóng to (lọc khỏi Magnifier) và luôn nằm trên cửa sổ phóng to.
    public class LiveZoom : Form {
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] struct MAGTRANSFORM { [MarshalAs(UnmanagedType.ByValArray, SizeConst = 9)] public float[] v; }

        [DllImport("Magnification.dll")] static extern bool MagInitialize();
        [DllImport("Magnification.dll")] static extern bool MagSetWindowSource(IntPtr h, RECT r);
        [DllImport("Magnification.dll")] static extern bool MagSetWindowTransform(IntPtr h, ref MAGTRANSFORM t);
        [DllImport("Magnification.dll")] static extern bool MagSetWindowFilterList(IntPtr h, int mode, int count, IntPtr[] list);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowEx(int ex, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr p);
        [DllImport("user32.dll")] static extern bool InvalidateRect(IntPtr h, IntPtr r, bool erase);
        [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, int key, byte alpha, int flags);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] static extern bool GetWindowDisplayAffinity(IntPtr h, out uint a);
        [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr h, uint a);
        delegate bool EnumProc(IntPtr h, IntPtr p);
        [DllImport("user32.dll")] static extern bool EnumThreadWindows(uint tid, EnumProc f, IntPtr p);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string n);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int v, int size);

        public const float MinLevel = 1.5f, MaxLevel = 4f, Step = 0.5f, DefaultLevel = 2f;
        const int KeyLevelUp = 1, KeyLevelDown = 2;
        static readonly IntPtr Topmost = new IntPtr(-1);
        const uint NoMoveSizeActivate = 0x0013; // SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE
        static bool magTried, magOk;
        static LiveZoom active;

        readonly Rectangle area;
        readonly Timer timer = new Timer();
        readonly HotkeyHost keys = new HotkeyHost();
        readonly uint pid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        readonly HashSet<IntPtr> stuck = new HashSet<IntPtr>(); // cửa sổ hệ thống luôn nằm trên (Start, Alt+Tab...): không cố đè lên nữa
        IntPtr mag, blocker;
        IntPtr[] filter = new IntPtr[0];
        float target, shown = 1f;
        bool closing;
        int lastTick;

        // Mức phóng to vừa đổi (Ctrl+↑ / ↓) => lưu lại cho lần sau
        public event Action<float> LevelChanged;

        // Không tạo được cửa sổ Magnifier => tự đóng
        public bool Failed { get; private set; }

        public static LiveZoom Active { get { return active != null && !active.IsDisposed ? active : null; } }
        public static bool IsOn { get { return Active != null && !active.closing; } }
        public Rectangle Area { get { return area; } }
        public float Level { get { return target; } }

        // Máy có Magnification API không (Windows Server Core... thì không)
        public static bool Supported {
            get {
                if (!magTried) {
                    magTried = true;
                    try { magOk = MagInitialize(); } catch { magOk = false; }
                }
                return magOk;
            }
        }

        public static float Clamp(float v) {
            v = (float)(Math.Round(v / Step) * Step);
            return Math.Max(MinLevel, Math.Min(MaxLevel, v));
        }

        public static float ParseLevel(string s) {
            float v;
            return float.TryParse((s ?? "").Trim().TrimEnd('x', 'X'), NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? Clamp(v) : DefaultLevel;
        }

        public static string LevelText(float v) { return v.ToString("0.#", CultureInfo.InvariantCulture); }

        public LiveZoom(Rectangle area, float level) {
            this.area = area;
            target = Clamp(level);
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            Bounds = area;
            timer.Interval = 15;
            timer.Tick += delegate { Tick(); };
            keys.Pressed += delegate(object s, HotkeyEventArgs e) {
                if (e.Id == KeyLevelUp) ChangeLevel(Step);
                else if (e.Id == KeyLevelDown) ChangeLevel(-Step);
            };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams {
            get {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80000 | 0x20 | 0x08000000 | 0x80 | 0x8; // LAYERED | TRANSPARENT (click xuyên qua) | NOACTIVATE | TOOLWINDOW | TOPMOST
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e) {
            base.OnHandleCreated(e);
            active = this;
            SetLayeredWindowAttributes(Handle, 0, 0, 2); // LWA_ALPHA: ẩn tới khi có Magnifier (không chớp nền đen)
            Win.NotFullscreen(Handle); // phủ kín màn hình + luôn nằm trên: không để Windows ẩn taskbar
            // WS_CHILD | WS_VISIBLE
            if (Supported) mag = CreateWindowEx(0, "Magnifier", "TusCaptureZoom", 0x40000000 | 0x10000000, 0, 0, area.Width, area.Height, Handle, IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero);
            if (mag == IntPtr.Zero) { Failed = true; closing = true; BeginInvoke((Action)Close); return; }
            SetLayeredWindowAttributes(Handle, 0, 255, 2); // hiện đủ, chỉ cần LAYERED để click xuyên qua
            lastTick = Environment.TickCount;
            Tick();
            timer.Start();
        }

        // Ctrl+↑ / ↓: đổi mức phóng to (chỉ chiếm khi đang phóng to; gọi sau khi lớp vẽ đã nhả 2 phím này)
        public void RegisterKeys() {
            keys.UnregisterAll();
            if (closing) return;
            keys.Register(KeyLevelUp, 2, (uint)Keys.Up);
            keys.Register(KeyLevelDown, 2, (uint)Keys.Down);
        }

        protected override void OnHandleDestroyed(EventArgs e) {
            Win.AllowFullscreen(Handle);
            base.OnHandleDestroyed(e);
        }

        public void ChangeLevel(float d) {
            if (closing) return;
            float v = Clamp(target + d);
            if (v == target) return;
            target = v;
            if (LevelChanged != null) LevelChanged(v);
        }

        // Thôi phóng to: thu dần về 1x rồi đóng
        public void ZoomOut() {
            if (closing) return;
            closing = true;
            keys.UnregisterAll();
            target = 1f;
        }

        void Tick() {
            if (IsDisposed || mag == IntPtr.Zero) return;
            int now = Environment.TickCount, dt = Math.Max(1, Math.Min(100, now - lastTick));
            lastTick = now;
            // Phóng to / thu nhỏ mượt (~0,2 giây)
            float k = 1f - (float)Math.Exp(-dt / 55.0);
            shown += (target - shown) * k;
            if (Math.Abs(target - shown) < 0.004f) shown = target;
            if (closing && shown <= 1.004f) { timer.Stop(); BeginInvoke((Action)Close); return; }

            MAGTRANSFORM t = new MAGTRANSFORM();
            t.v = new float[] { shown, 0, 0, 0, shown, 0, 0, 0, 1 };
            MagSetWindowTransform(mag, ref t);
            // Điểm neo = con trỏ (ra ngoài vùng thì lấy điểm gần nhất trong vùng): điểm neo đứng yên, xung quanh phóng to ra
            Point c = Cursor.Position;
            int ax = Math.Max(area.Left, Math.Min(area.Right - 1, c.X)), ay = Math.Max(area.Top, Math.Min(area.Bottom - 1, c.Y));
            RECT s = new RECT();
            s.Left = (int)Math.Round(ax + (area.Left - ax) / shown);
            s.Top = (int)Math.Round(ay + (area.Top - ay) / shown);
            s.Right = s.Left + (int)Math.Ceiling(area.Width / shown);
            s.Bottom = s.Top + (int)Math.Ceiling(area.Height / shown);
            MagSetWindowSource(mag, s);
            InvalidateRect(mag, IntPtr.Zero, false);
            KeepOrder();
        }

        // Cửa sổ của app không phóng to (thanh quay, thanh vẽ, hiệu ứng chuột, chú thích...) => lọc khỏi Magnifier + để nằm trên
        static bool Overlay(IntPtr h) {
            Control c = Control.FromHandle(h);
            if (c == null) return true; // chú thích (tooltip)...
            if (c is CursorFx || c is RecordBar || c is RecBorder || c is AnnotHint || c is CountdownForm || c is Toast || c is RegionFlash) return true;
            // Chụp ảnh lúc đang phóng to: màn chọn vùng (ảnh tĩnh đã phóng to) nằm trên, không phóng to thêm lần nữa
            if (c is RegionPicker) return true;
            uint a;
            return GetWindowDisplayAffinity(h, out a) && a != 0;
        }

        List<IntPtr> Overlays() {
            List<IntPtr> l = new List<IntPtr>();
            EnumThreadWindows(GetCurrentThreadId(), delegate(IntPtr h, IntPtr p) {
                if (h != Handle && IsWindowVisible(h) && Overlay(h)) l.Add(h);
                return true;
            }, IntPtr.Zero);
            return l;
        }

        static bool Cloaked(IntPtr h) {
            int v;
            try { return DwmGetWindowAttribute(h, 14, out v, 4) == 0 && v != 0; } catch { return false; } // DWMWA_CLOAKED
        }

        // Thứ tự trên / dưới: cửa sổ phóng to nằm trên mọi thứ trong vùng (menu, taskbar, lớp vẽ...) để những thứ đó cũng được phóng to,
        // chỉ các cửa sổ "lớp phủ" của app (đã lọc khỏi Magnifier) nằm trên nó
        void KeepOrder() {
            List<IntPtr> over = Overlays();
            IntPtr[] list = new IntPtr[over.Count + 1];
            list[0] = Handle;
            over.CopyTo(list, 1);
            if (!list.SequenceEqual(filter)) {
                filter = list;
                MagSetWindowFilterList(mag, 0, list.Length, list); // MW_FILTERMODE_EXCLUDE
            }
            HashSet<IntPtr> above = new HashSet<IntPtr>();
            IntPtr raiseFor = IntPtr.Zero;
            for (IntPtr w = GetWindow(Handle, 3); w != IntPtr.Zero; w = GetWindow(w, 3)) { // GW_HWNDPREV
                above.Add(w);
                if (raiseFor != IntPtr.Zero || !IsWindowVisible(w) || over.Contains(w) || stuck.Contains(w)) continue;
                RECT r;
                if (!GetWindowRect(w, out r) || !area.IntersectsWith(Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom)) || Cloaked(w)) continue;
                uint p;
                GetWindowThreadProcessId(w, out p);
                // Đã đưa lên rồi mà cửa sổ (của app khác) vẫn nằm trên => cửa sổ hệ thống, bỏ qua
                if (w == blocker && p != pid) { stuck.Add(w); continue; }
                raiseFor = w;
            }
            blocker = raiseFor;
            if (raiseFor != IntPtr.Zero) {
                SetWindowPos(Handle, Topmost, 0, 0, 0, 0, NoMoveSizeActivate);
                foreach (IntPtr h in over) SetWindowPos(h, Topmost, 0, 0, 0, 0, NoMoveSizeActivate);
                return;
            }
            foreach (IntPtr h in over)
                if (!above.Contains(h)) SetWindowPos(h, Topmost, 0, 0, 0, 0, NoMoveSizeActivate);
        }

        // Tạm bỏ hình phóng to khỏi ảnh chụp màn hình (vd chụp nền cho vùng làm mờ: cần nội dung thật, chưa phóng to)
        public static void WhileHidden(Action a) {
            LiveZoom z = Active;
            if (z == null || !z.IsHandleCreated) { a(); return; }
            SetWindowDisplayAffinity(z.Handle, 0x11); // WDA_EXCLUDEFROMCAPTURE
            try { a(); } finally { SetWindowDisplayAffinity(z.Handle, 0); }
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnFormClosed(FormClosedEventArgs e) {
            timer.Stop();
            keys.Dispose();
            if (active == this) active = null;
            base.OnFormClosed(e);
        }

        protected override void Dispose(bool disposing) {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }
    }

    public partial class Tool {
        LiveZoom zoom;

        // Đổi trạng thái phóng to (bật / tắt) => thanh quay cập nhật nút, lớp vẽ trả / lấy lại Ctrl+↑↓
        public event Action ZoomChanged;

        public bool IsZooming { get { return zoom != null && !zoom.IsDisposed && LiveZoom.IsOn; } }

        public float ZoomLevel { get { return LiveZoom.ParseLevel(Env == null ? "" : Env.Get("LIVEZOOM_LEVEL", "")); } }

        // Phím tắt / nút trên thanh quay: bật / tắt phóng to. Đang quay => phóng to trong vùng quay; chưa quay => cả màn hình có chuột
        public void ToggleZoom() {
            Win.MaskMenuKey();
            if (IsZooming) { StopZoom(); return; }
            if (!LiveZoom.Supported) { Log(Lang.T("Máy này không hỗ trợ phóng to (Magnification API)", "Zoom is not supported on this PC (Magnification API)")); return; }
            if (zoom != null && !zoom.IsDisposed) { zoom.Close(); zoom = null; } // đang thu nhỏ dần của lần trước
            Rectangle area = IsRecording ? recArea : Screen.FromPoint(Cursor.Position).Bounds;
            LiveZoom z = new LiveZoom(area, ZoomLevel);
            z.LevelChanged += delegate(float v) { Safe(delegate { if (Env != null) Env.Set("LIVEZOOM_LEVEL", LiveZoom.LevelText(v)); }); };
            z.FormClosed += delegate { if (zoom == z) { zoom = null; OnZoomChanged(); } };
            zoom = z;
            string err = null;
            try { z.Show(); } catch (Exception ex) { err = ex.Message; }
            if (err != null || z.Failed) {
                zoom = null;
                if (err != null) try { z.Close(); } catch { }
                Log(Lang.T("Không phóng to được: ", "Could not zoom: ") + (err ?? Lang.T("không tạo được cửa sổ phóng to (Magnifier)", "could not create the magnifier window")));
                return;
            }
            OnZoomChanged();
        }

        public void StopZoom() {
            if (zoom == null || zoom.IsDisposed) return;
            zoom.ZoomOut();
            OnZoomChanged();
        }

        // Tắt ngay (không thu nhỏ dần): bắt đầu chọn vùng quay, quay xong...
        void CloseZoom() {
            if (zoom == null) return;
            LiveZoom z = zoom;
            zoom = null;
            try { z.Close(); } catch { }
            OnZoomChanged();
        }

        void OnZoomChanged() {
            if (annot != null) annot.ResetKeys();
            if (IsZooming) zoom.RegisterKeys();
            if (recBar != null && !recBar.IsDisposed) recBar.UpdateState();
            if (ZoomChanged != null) ZoomChanged();
        }
    }
}
