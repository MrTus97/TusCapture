using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TusCapture {

    // Hiệu ứng chuột lúc quay video: vòng sáng đi theo con trỏ + hiệu ứng khi click trái / phải.
    // Là 1 cửa sổ trong suốt nhỏ bám theo chuột (chỉ to bằng vòng sáng + các hiệu ứng đang chạy), click xuyên qua,
    // KHÔNG loại khỏi quay => có trong video. Nút chuột đọc bằng GetAsyncKeyState mỗi ~15 ms, không cài hook bàn phím / chuột.
    public class CursorFx : Form {
        public class Options {
            public bool Highlight, Clicks;
            public Color HiColor, LeftColor, RightColor;
            public int HiSize, HiOpacity, ClickSize;
            public string LeftFx = "ripple", RightFx = "ripple"; // ripple = vòng sóng lan ra, dot = chấm tròn, none = tắt
        }

        class Ripple { public Point At; public bool Right; public int Start; }

        [StructLayout(LayoutKind.Sequential)]
        struct BITMAPINFOHEADER {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }
        [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int W, H; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLENDFUNCTION { public byte Op, Flags, Alpha, Format; }

        [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dstDc, ref POINT dst, ref SIZE size, IntPtr srcDc, ref POINT src, int key, ref BLENDFUNCTION blend, int flags);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);

        const int Duration = 450; // ms, thời gian 1 hiệu ứng click
        static CursorFx active;

        readonly Options o;
        readonly List<Ripple> ripples = new List<Ripple>();
        readonly Timer timer = new Timer();
        bool lDown, rDown, hidden, hadRipples;
        int ticks;
        Point last = new Point(int.MinValue, int.MinValue);
        IntPtr dib, memDc, oldBmp;
        Bitmap surface;
        int dibW, dibH;

        public CursorFx(Options options) {
            o = options;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            Bounds = new Rectangle(Cursor.Position, new Size(1, 1));
            timer.Interval = 15;
            timer.Tick += delegate { Tick(); };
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
            // Bỏ trạng thái "vừa bấm" còn sót lại (vd cú bấm nút Bắt đầu quay) để không hiện hiệu ứng thừa lúc mới quay
            GetAsyncKeyState(1);
            GetAsyncKeyState(2);
            Tick();
            timer.Start();
        }

        protected override void OnFormClosed(FormClosedEventArgs e) {
            timer.Stop();
            if (active == this) active = null;
            base.OnFormClosed(e);
        }

        // Tạm ẩn hiệu ứng trong lúc chạy a (vd chụp màn hình làm nền cho vùng mờ: không để vòng sáng lọt vào)
        public static void WhileHidden(Action a) {
            CursorFx f = active;
            if (f == null || f.IsDisposed || !f.IsHandleCreated) { a(); return; }
            f.hidden = true;
            f.Render(Cursor.Position, Environment.TickCount);
            try { a(); } finally {
                f.hidden = false;
                f.last = new Point(int.MinValue, int.MinValue);
                f.Tick();
            }
        }

        // Nút đang nhấn, hoặc vừa nhấn rồi nhả giữa 2 lần đọc (cú click rất nhanh)
        static bool Pressed(int vk, out bool down) {
            short s = GetAsyncKeyState(vk);
            down = (s & 0x8000) != 0;
            return down || (s & 1) != 0;
        }

        void Tick() {
            if (IsDisposed) return;
            Point p = Cursor.Position;
            int now = Environment.TickCount;
            if (o.Clicks) {
                // Đổi nút chuột trái / phải trong Windows => GetAsyncKeyState vẫn theo nút vật lý
                bool swap = SystemInformation.MouseButtonsSwapped, l, r;
                bool lp = Pressed(swap ? 2 : 1, out l), rp = Pressed(swap ? 1 : 2, out r);
                if (lp && !lDown && o.LeftFx != "none") ripples.Add(new Ripple { At = p, Right = false, Start = now });
                if (rp && !rDown && o.RightFx != "none") ripples.Add(new Ripple { At = p, Right = true, Start = now });
                lDown = l;
                rDown = r;
            }
            ripples.RemoveAll(x => now - x.Start > Duration);
            // Thỉnh thoảng đưa lại lên trên cùng (app khác bật TopMost sau sẽ che mất)
            if (++ticks % 60 == 0) SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0013);
            if (hidden) return;
            if (p == last && ripples.Count == 0 && !hadRipples) return; // không có gì thay đổi
            last = p;
            hadRipples = ripples.Count > 0;
            Render(p, now);
        }

        static Rectangle Circle(Point c, int r) { return new Rectangle(c.X - r, c.Y - r, r * 2, r * 2); }

        void Render(Point p, int now) {
            if (!IsHandleCreated) return;
            Rectangle box = Rectangle.Empty;
            if (!hidden) {
                if (o.Highlight) box = Circle(p, o.HiSize / 2 + 2);
                foreach (Ripple r in ripples) {
                    Rectangle c = Circle(r.At, o.ClickSize / 2 + 6);
                    box = box.IsEmpty ? c : Rectangle.Union(box, c);
                }
            }
            if (box.IsEmpty) box = new Rectangle(p, new Size(1, 1));
            if (!EnsureDib(box.Width, box.Height)) return;
            using (Graphics g = Graphics.FromImage(surface)) {
                g.Clear(Color.Transparent);
                if (!hidden) {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TranslateTransform(-box.X, -box.Y);
                    if (o.Highlight) {
                        int a = Math.Max(0, Math.Min(255, o.HiOpacity * 255 / 100)), hr = o.HiSize / 2;
                        using (SolidBrush b = new SolidBrush(Color.FromArgb(a, o.HiColor))) g.FillEllipse(b, Circle(p, hr));
                    }
                    float R = o.ClickSize / 2f;
                    foreach (Ripple r in ripples) {
                        float t = Math.Max(0f, Math.Min(1f, (now - r.Start) / (float)Duration));
                        Color c = r.Right ? o.RightColor : o.LeftColor;
                        if ((r.Right ? o.RightFx : o.LeftFx) == "dot") {
                            float rad = R * (0.35f + 0.25f * t);
                            using (SolidBrush b = new SolidBrush(Color.FromArgb((int)(210 * (1 - t)), c)))
                                g.FillEllipse(b, r.At.X - rad, r.At.Y - rad, rad * 2, rad * 2);
                        } else {
                            float e = 1 - (1 - t) * (1 - t); // nở nhanh rồi chậm dần
                            float rad = R * (0.2f + 0.8f * e);
                            using (Pen pen = new Pen(Color.FromArgb((int)(255 * (1 - t)), c), Math.Max(2f, R / 8f) * (1 - 0.5f * t)))
                                g.DrawEllipse(pen, r.At.X - rad, r.At.Y - rad, rad * 2, rad * 2);
                        }
                    }
                }
            }
            IntPtr screen = GetDC(IntPtr.Zero);
            POINT dst = new POINT { X = box.X, Y = box.Y }, src = new POINT();
            SIZE size = new SIZE { W = box.Width, H = box.Height };
            BLENDFUNCTION blend = new BLENDFUNCTION { Op = 0, Flags = 0, Alpha = 255, Format = 1 }; // AC_SRC_OVER, AC_SRC_ALPHA
            UpdateLayeredWindow(Handle, screen, ref dst, ref size, memDc, ref src, 0, ref blend, 2); // ULW_ALPHA
            ReleaseDC(IntPtr.Zero, screen);
        }

        // Bộ đệm vẽ (DIB 32 bit) đủ lớn cho w x h; chỉ tạo lại khi cần to hơn
        bool EnsureDib(int w, int h) {
            if (surface != null && w <= dibW && h <= dibH) return true;
            FreeDib();
            int nw = Math.Max(w, dibW), nh = Math.Max(h, dibH);
            BITMAPINFOHEADER bi = new BITMAPINFOHEADER();
            bi.biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER));
            bi.biWidth = nw;
            bi.biHeight = -nh;
            bi.biPlanes = 1;
            bi.biBitCount = 32;
            IntPtr screen = GetDC(IntPtr.Zero), bits;
            dib = CreateDIBSection(screen, ref bi, 0, out bits, IntPtr.Zero, 0);
            memDc = CreateCompatibleDC(screen);
            ReleaseDC(IntPtr.Zero, screen);
            if (dib == IntPtr.Zero) { FreeDib(); return false; }
            oldBmp = SelectObject(memDc, dib);
            surface = new Bitmap(nw, nh, nw * 4, PixelFormat.Format32bppPArgb, bits);
            dibW = nw;
            dibH = nh;
            return true;
        }

        void FreeDib() {
            if (surface != null) { surface.Dispose(); surface = null; }
            if (memDc != IntPtr.Zero) { SelectObject(memDc, oldBmp); DeleteDC(memDc); memDc = IntPtr.Zero; }
            if (dib != IntPtr.Zero) { DeleteObject(dib); dib = IntPtr.Zero; }
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnPaint(PaintEventArgs e) { }

        protected override void Dispose(bool disposing) {
            if (disposing) timer.Dispose();
            FreeDib();
            base.Dispose(disposing);
        }
    }
}
