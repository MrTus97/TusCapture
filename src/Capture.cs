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

    // Màn hình phủ mờ để kéo chuột chọn vùng
    public class RegionPicker : Form {
        Point start;
        Rectangle sel;
        bool drag;
        public Rectangle Result = Rectangle.Empty;
        // Vùng lần trước (toạ độ màn hình): hiện sẵn, bấm Enter để dùng lại
        public Rectangle Initial = Rectangle.Empty;
        // Khoá tỉ lệ 16:9 (quay video): vùng kéo ra luôn đúng 16:9, cỡ chẵn (32 x 18 px mỗi bước)
        public bool Lock169;

        // Vùng lần trước dùng lại được không (đang khoá 16:9 thì phải đúng 16:9)
        bool InitialOk { get { return !Initial.IsEmpty && (!Lock169 || Initial.Width * 9 == Initial.Height * 16); } }

        public RegionPicker(string title) {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = SystemInformation.VirtualScreen;
            TopMost = true;
            ShowInTaskbar = false;
            BackColor = Color.Black;
            Opacity = 0.4;
            Cursor = Cursors.Cross;
            DoubleBuffered = true;
            Text = title;
        }

        protected override void OnShown(EventArgs e) { base.OnShown(e); Activate(); }

        protected override void OnKeyDown(KeyEventArgs e) {
            if (e.KeyCode == Keys.Escape) Close();
            else if (e.KeyCode == Keys.Enter && InitialOk && !drag) { Result = Initial; Close(); }
        }

        protected override void OnMouseDown(MouseEventArgs e) {
            if (e.Button == MouseButtons.Left) { drag = true; start = e.Location; sel = Rectangle.Empty; }
            else Close();
        }

        protected override void OnMouseMove(MouseEventArgs e) {
            if (!drag) return;
            if (Lock169) sel = Fit169(start, e.Location);
            else sel = Rectangle.FromLTRB(Math.Min(start.X, e.X), Math.Min(start.Y, e.Y), Math.Max(start.X, e.X), Math.Max(start.Y, e.Y));
            Invalidate();
        }

        // Vùng 16:9 từ điểm bắt đầu kéo về phía chuột, cỡ = bội của 32 x 18 (luôn chẵn, đúng 16:9), không ra ngoài màn hình
        Rectangle Fit169(Point a, Point b) {
            int dx = b.X - a.X, dy = b.Y - a.Y;
            int u = (int)Math.Round(Math.Max(Math.Abs(dx) / 32.0, Math.Abs(dy) / 18.0));
            int maxW = dx >= 0 ? ClientSize.Width - a.X : a.X, maxH = dy >= 0 ? ClientSize.Height - a.Y : a.Y;
            u = Math.Max(0, Math.Min(u, Math.Min(maxW / 32, maxH / 18)));
            int w = u * 32, h = u * 18;
            return new Rectangle(dx >= 0 ? a.X : a.X - w, dy >= 0 ? a.Y : a.Y - h, w, h);
        }

        protected override void OnMouseUp(MouseEventArgs e) {
            if (!drag) return;
            drag = false;
            if (sel.Width > 4 && sel.Height > 4) Result = new Rectangle(sel.X + Left, sel.Y + Top, sel.Width, sel.Height);
            Close();
        }

        protected override void OnPaint(PaintEventArgs e) {
            using (Font f = new Font("Segoe UI", 14))
                e.Graphics.DrawString(Text + Lang.T("  –  Kéo chuột để chọn vùng", "  –  Drag the mouse to select an area")
                    + (Lock169 ? Lang.T(" (khoá tỉ lệ 16:9)", " (locked to 16:9)") : "")
                    + (!InitialOk ? "" : Lang.T(", Enter = dùng lại vùng lần trước (khung nét đứt)", ", Enter = reuse the previous area (dashed frame)"))
                    + Lang.T(", Esc/chuột phải để huỷ", ", Esc/right-click to cancel"), f, Brushes.White, 20, 20);
            if (sel.Width <= 0 && InitialOk) {
                Rectangle r = new Rectangle(Initial.X - Left, Initial.Y - Top, Initial.Width, Initial.Height);
                using (Pen p = new Pen(Color.White, 2)) {
                    p.DashStyle = System.Drawing.Drawing2D.DashStyle.Dash;
                    e.Graphics.DrawRectangle(p, r);
                }
                using (Font f = new Font("Segoe UI", 11))
                    e.Graphics.DrawString(Lang.T("Vùng lần trước ", "Previous area ") + Initial.Width + " x " + Initial.Height + "  (Enter)", f, Brushes.White, r.X + 4, r.Y + 4);
            }
            if (sel.Width <= 0) return;
            e.Graphics.FillRectangle(Brushes.White, sel);
            using (Pen p = new Pen(Color.Red, 3)) e.Graphics.DrawRectangle(p, sel);
            using (Font f = new Font("Segoe UI", 11))
                e.Graphics.DrawString(sel.Width + " x " + sel.Height + (Lock169 ? "  (16:9)" : ""), f, Brushes.Red, sel.X + 4, sel.Y + 4);
        }
    }

    // Màn hình phủ mờ để bấm chọn 1 cửa sổ (quay video 1 cửa sổ): rê chuột => cửa sổ dưới chuột sáng lên, bấm = chọn
    public class WindowPicker : Form {
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT r, int size);
        [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")] static extern int DwmGetInt(IntPtr h, int attr, out int v, int size);

        class Pick { public IntPtr H; public Rectangle R; public string Title; }
        readonly List<Pick> wins = new List<Pick>(); // thứ tự trên => dưới như trên màn hình
        Pick hot;
        public Rectangle Result = Rectangle.Empty;
        public IntPtr ResultWindow = IntPtr.Zero;
        public string ResultTitle = "";

        public WindowPicker(string title) {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = SystemInformation.VirtualScreen;
            TopMost = true;
            ShowInTaskbar = false;
            BackColor = Color.Black;
            Opacity = 0.4;
            Cursor = Cursors.Hand;
            DoubleBuffered = true;
            Text = title;
            Collect();
        }

        // Các cửa sổ app đang hiện (trừ cửa sổ của tool, desktop, taskbar, menu / thanh công cụ nổi)
        void Collect() {
            uint me = (uint)Process.GetCurrentProcess().Id;
            StringBuilder sb = new StringBuilder(512);
            EnumWindows(delegate(IntPtr h, IntPtr l) {
                if (!IsWindowVisible(h) || IsIconic(h)) return true;
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                if (pid == me) return true;
                int cloaked;
                if (DwmGetInt(h, 14, out cloaked, 4) == 0 && cloaked != 0) return true; // DWMWA_CLOAKED: app UWP chạy nền, cửa sổ ở desktop ảo khác
                int ex = GetWindowLong(h, -20);
                if ((ex & 0x80) != 0 && (ex & 0x40000) == 0) return true; // TOOLWINDOW (không phải APPWINDOW)
                sb.Length = 0;
                GetClassName(h, sb, sb.Capacity);
                string cls = sb.ToString();
                if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") return true;
                RECT r;
                if (DwmGetWindowAttribute(h, 9, out r, Marshal.SizeOf(typeof(RECT))) != 0 && !GetWindowRect(h, out r)) return true; // bỏ viền trong suốt
                Rectangle rc = Rectangle.FromLTRB(r.L, r.T, r.R, r.B);
                if (rc.Width < 40 || rc.Height < 40) return true;
                sb.Length = 0;
                GetWindowText(h, sb, sb.Capacity);
                wins.Add(new Pick { H = h, R = rc, Title = sb.ToString() });
                return true;
            }, IntPtr.Zero);
        }

        Pick At(Point screen) { return wins.FirstOrDefault(w => w.R.Contains(screen)); }

        protected override void OnShown(EventArgs e) { base.OnShown(e); Activate(); hot = At(Cursor.Position); Invalidate(); }

        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Escape) Close(); }

        protected override void OnMouseMove(MouseEventArgs e) {
            Pick p = At(PointToScreen(e.Location));
            if (p != hot) { hot = p; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e) {
            if (e.Button != MouseButtons.Left) { Close(); return; }
            Pick p = At(PointToScreen(e.Location));
            if (p == null) return;
            // Cửa sổ lấn ra ngoài màn hình => chỉ quay phần nằm trên màn hình chứa nó
            Result = Rectangle.Intersect(p.R, Screen.FromRectangle(p.R).Bounds);
            ResultWindow = p.H;
            ResultTitle = p.Title;
            Close();
        }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            using (Font f = new Font("Segoe UI", 14))
                g.DrawString(Text + Lang.T("  –  Bấm vào cửa sổ cần quay, Esc/chuột phải để huỷ", "  –  Click the window to record, Esc/right-click to cancel"), f, Brushes.White, 20, 20);
            if (hot == null) return;
            Rectangle r = new Rectangle(hot.R.X - Left, hot.R.Y - Top, hot.R.Width, hot.R.Height);
            g.FillRectangle(Brushes.White, r);
            using (Pen p = new Pen(Color.Red, 3)) g.DrawRectangle(p, r);
            string t = (hot.Title == "" ? "" : hot.Title + "  –  ") + hot.R.Width + " x " + hot.R.Height;
            using (Font f = new Font("Segoe UI", 11))
                TextRenderer.DrawText(g, t, f, new Rectangle(r.X + 6, r.Y + 6, Math.Max(10, r.Width - 12), 24), Color.Red, TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }
}
