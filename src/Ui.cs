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

    public static class Ui {
        public static readonly Color IconColor = Color.FromArgb(50, 50, 56);
        public static readonly Color Accent = Color.FromArgb(0, 120, 212);
        static string iconFont;

        static string IconFont() {
            if (iconFont != null) return iconFont;
            iconFont = "";
            foreach (string n in new string[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" }) {
                using (Font f = new Font(n, 10)) if (f.Name == n) { iconFont = n; break; }
            }
            return iconFont;
        }

        public static Bitmap Glyph(string ch, Color c, int px) {
            Bitmap b = new Bitmap(px, px);
            if (IconFont() == "") return b;
            // Vẽ glyph thành path rồi canh giữa theo khung bao thật (font icon có line-height rất cao)
            using (Graphics g = Graphics.FromImage(b))
            using (FontFamily fam = new FontFamily(IconFont()))
            using (GraphicsPath path = new GraphicsPath())
            using (SolidBrush br = new SolidBrush(c)) {
                path.AddString(ch, fam, 0, px, Point.Empty, StringFormat.GenericTypographic);
                RectangleF r = path.GetBounds();
                float s = px * 0.82f / Math.Max(r.Width, r.Height);
                using (Matrix m = new Matrix()) {
                    m.Translate(px / 2f, px / 2f);
                    m.Scale(s, s);
                    m.Translate(-(r.X + r.Width / 2f), -(r.Y + r.Height / 2f));
                    path.Transform(m);
                }
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillPath(br, path);
            }
            return b;
        }

        public static Icon AppIcon(string glyph) { return Icon.FromHandle(Glyph(glyph, Accent, 32).GetHicon()); }

        // Tỉ lệ DPI màn hình (1 = 96 dpi), không cần tạo cửa sổ trước
        public static float Dpi() {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f;
        }

        public static GraphicsPath Round(Rectangle r, int rad) {
            GraphicsPath p = new GraphicsPath();
            // Bán kính 0 / khung quá nhỏ => AddArc báo lỗi "Parameter is not valid" => vẽ hình chữ nhật thường
            if (rad < 1 || r.Width < 2 || r.Height < 2) { p.AddRectangle(r); return p; }
            int d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }
    // Thanh công cụ phẳng, nút bo góc, nút đang chọn tô xanh
    public class BarRenderer : ToolStripProfessionalRenderer {
        public BarRenderer() { RoundedEdges = false; }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) {
            if (e.ToolStrip is ToolStripDropDown) { base.OnRenderToolStripBackground(e); return; }
            using (SolidBrush b = new SolidBrush(Color.FromArgb(249, 249, 251))) e.Graphics.FillRectangle(b, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) {
            if (e.ToolStrip is ToolStripDropDown) { base.OnRenderToolStripBorder(e); return; }
            using (Pen p = new Pen(Color.FromArgb(222, 222, 228))) {
                // Thanh dọc bên trái: kẻ mép phải; thanh ngang: kẻ mép dưới
                if (e.ToolStrip.Orientation == Orientation.Vertical) e.Graphics.DrawLine(p, e.ToolStrip.Width - 1, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height);
                else e.Graphics.DrawLine(p, 0, e.ToolStrip.Height - 1, e.ToolStrip.Width, e.ToolStrip.Height - 1);
            }
        }

        void ButtonBack(ToolStripItemRenderEventArgs e, bool on) {
            if (!on && !e.Item.Selected && !e.Item.Pressed) return;
            Color c = on ? Color.FromArgb(214, 234, 250) : e.Item.Pressed ? Color.FromArgb(218, 218, 224) : Color.FromArgb(234, 234, 239);
            Rectangle r = new Rectangle(1, 1, e.Item.Width - 3, e.Item.Height - 3);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = Ui.Round(r, 5)) {
                using (SolidBrush br = new SolidBrush(c)) e.Graphics.FillPath(br, path);
                if (on) using (Pen p = new Pen(Ui.Accent)) e.Graphics.DrawPath(p, path);
            }
        }

        protected override void OnRenderButtonBackground(ToolStripItemRenderEventArgs e) {
            ToolStripButton b = e.Item as ToolStripButton;
            ButtonBack(e, b != null && b.Checked);
        }

        protected override void OnRenderDropDownButtonBackground(ToolStripItemRenderEventArgs e) { ButtonBack(e, false); }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e) {
            if (e.ToolStrip is ToolStripDropDown) { base.OnRenderSeparator(e); return; }
            using (Pen p = new Pen(Color.FromArgb(212, 212, 218))) {
                if (e.Vertical) { int x = e.Item.Width / 2; e.Graphics.DrawLine(p, x, 6, x, e.Item.Height - 6); }
                else { int y = e.Item.Height / 2; e.Graphics.DrawLine(p, 6, y, e.Item.Width - 6, y); }
            }
        }

        // Thanh công cụ dọc bên trái: mỗi nút icon + chữ, cùng bề ngang, căn trái. Gọi sau khi đã thêm hết các nút.
        // Nút có Alignment = Right nằm dồn xuống dưới cùng.
        public static void MakeVertical(ToolStrip bar, float dpi) {
            bar.Dock = DockStyle.Left;
            bar.LayoutStyle = ToolStripLayoutStyle.VerticalStackWithOverflow;
            bar.AutoSize = false;
            bar.Padding = new Padding((int)(4 * dpi), (int)(6 * dpi), (int)(5 * dpi), (int)(6 * dpi));
            int w = 0;
            foreach (ToolStripItem it in bar.Items)
                if (!(it is ToolStripSeparator)) w = Math.Max(w, it.GetPreferredSize(Size.Empty).Width);
            // Cùng 1 bề ngang tối thiểu cho thanh vẽ ảnh và thanh sửa video => đổi qua lại không bị xê dịch
            w = Math.Max(w + (int)(12 * dpi), (int)(140 * dpi));
            int h = (int)(30 * dpi);
            foreach (ToolStripItem it in bar.Items) {
                if (it is ToolStripSeparator) { it.AutoSize = false; it.Size = new Size(w, (int)(9 * dpi)); continue; }
                it.AutoSize = false;
                it.Size = new Size(w, h);
                it.DisplayStyle = ToolStripItemDisplayStyle.ImageAndText;
                it.TextImageRelation = TextImageRelation.ImageBeforeText;
                it.ImageAlign = ContentAlignment.MiddleLeft;
                it.TextAlign = ContentAlignment.MiddleLeft;
                it.Margin = new Padding(0, 1, 0, 1);
            }
            bar.Width = w + bar.Padding.Horizontal + 1;
        }
    }
    // Thông báo nhỏ góc dưới bên phải, tự tắt, không cướp focus
    public class Toast : Form {
        static Toast current;
        readonly Timer life = new Timer();

        Toast(string title, string msg, bool ok) {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Color.White;
            Padding = new Padding(16, 12, 16, 12);
            Font = new Font("Segoe UI", 10);
            Width = 460;

            Label t = new Label();
            t.Text = (ok ? "✔  " : "✖  ") + title;
            t.Font = new Font("Segoe UI", 11.5f, FontStyle.Bold);
            t.ForeColor = ok ? Color.FromArgb(16, 124, 16) : Color.FromArgb(196, 43, 28);
            t.Dock = DockStyle.Top;
            t.Height = 30;
            Label m = new Label();
            m.Text = msg;
            m.Dock = DockStyle.Fill;
            m.ForeColor = Color.FromArgb(50, 50, 56);
            m.AutoEllipsis = true;
            Controls.Add(m);
            Controls.Add(t);
            Height = 30 + Padding.Vertical + TextRenderer.MeasureText(msg, Font, new Size(Width - Padding.Horizontal, 0), TextFormatFlags.WordBreak).Height + 6;

            foreach (Control c in new Control[] { this, t, m }) c.Click += delegate { Close(); };
            life.Interval = ok ? 4000 : 7000;
            life.Tick += delegate { Close(); };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override void OnPaint(PaintEventArgs e) {
            base.OnPaint(e);
            using (Pen p = new Pen(Color.FromArgb(200, 200, 208))) e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
            using (SolidBrush b = new SolidBrush(Ui.Accent)) e.Graphics.FillRectangle(b, 0, 0, 4, Height);
        }

        protected override void OnFormClosed(FormClosedEventArgs e) {
            life.Dispose();
            if (current == this) current = null;
            base.OnFormClosed(e);
        }

        public static void Show(Form owner, string title, string msg, bool ok) { ShowOn(Screen.FromControl(owner), title, msg, ok); }

        // Không có cửa sổ nào của tool đang hiện (phím tắt) => hiện ở màn hình có điểm p (vd con trỏ chuột)
        public static void ShowAt(Point p, string title, string msg, bool ok) { ShowOn(Screen.FromPoint(p), title, msg, ok); }

        static void ShowOn(Screen sc, string title, string msg, bool ok) {
            if (current != null) current.Close();
            current = new Toast(title, msg, ok);
            Rectangle wa = sc.WorkingArea;
            current.Location = new Point(wa.Right - current.Width - 16, wa.Bottom - current.Height - 16);
            current.Show();
            current.life.Start();
        }
    }

    // Khung đỏ nháy đúng vị trí vùng chụp / cửa sổ để xem trước
    public class RegionFlash : Form {
        readonly Timer life = new Timer();
        readonly string caption;

        public RegionFlash(Rectangle r, string caption) {
            this.caption = caption;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Color.Magenta;
            TransparencyKey = Color.Magenta;
            Font = new Font("Segoe UI", 11, FontStyle.Bold);
            Rectangle b = r;
            b.Inflate(4, 4);
            Bounds = b;
            life.Interval = 1800;
            life.Tick += delegate { Close(); };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override void OnPaint(PaintEventArgs e) {
            using (Pen p = new Pen(Color.Red, 4)) e.Graphics.DrawRectangle(p, 2, 2, Width - 5, Height - 5);
            Size sz = TextRenderer.MeasureText(caption, Font);
            e.Graphics.FillRectangle(Brushes.Red, 4, 4, sz.Width + 12, sz.Height + 6);
            TextRenderer.DrawText(e.Graphics, caption, Font, new Point(10, 7), Color.White);
        }

        protected override void OnShown(EventArgs e) { base.OnShown(e); life.Start(); }
        protected override void OnFormClosed(FormClosedEventArgs e) { life.Dispose(); base.OnFormClosed(e); }

        public static void Flash(Rectangle r, string caption) { new RegionFlash(r, caption).Show(); }
    }
    // Ô gán phím tắt: click vào rồi bấm tổ hợp phím. Backspace/Delete = xoá, Esc = trả lại phím cũ
    public class HotkeyBox : TextBox {
        public string Original = "";

        public HotkeyBox() {
            ReadOnly = true;
            ShortcutsEnabled = false;
            BackColor = Color.White;
            TextAlign = HorizontalAlignment.Center;
            Cursor = Cursors.Hand;
            TabStop = false; // không tự nhận focus khi mở hộp thoại (focus = tạm tắt phím tắt)
        }

        public static string Format(Keys k) {
            List<string> p = new List<string>();
            if ((k & Keys.Control) != 0) p.Add("Ctrl");
            if ((k & Keys.Alt) != 0) p.Add("Alt");
            if ((k & Keys.Shift) != 0) p.Add("Shift");
            Keys code = k & Keys.KeyCode;
            if (code >= Keys.D0 && code <= Keys.D9) p.Add(((int)(code - Keys.D0)).ToString());
            else p.Add(code.ToString());
            return string.Join("+", p.ToArray());
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys k) {
            Keys code = k & Keys.KeyCode;
            if (code == Keys.Tab) return base.ProcessCmdKey(ref msg, k);
            if (k == Keys.Escape) { Text = Original; return true; }
            if (k == Keys.Back || k == Keys.Delete) { Text = ""; return true; }
            if (code == Keys.ControlKey || code == Keys.Menu || code == Keys.ShiftKey || code == Keys.LWin || code == Keys.RWin) return true;
            Text = Format(k);
            return true;
        }

        protected override void OnEnter(EventArgs e) { base.OnEnter(e); BackColor = Color.FromArgb(225, 238, 252); SelectionStart = Text.Length; SelectionLength = 0; }
        protected override void OnLeave(EventArgs e) { base.OnLeave(e); BackColor = Color.White; }
    }
    // Mục điều hướng bên trái hộp thoại thiết lập
    public class NavItem : Control {
        public bool Selected;
        readonly string glyph;
        bool hover;

        public NavItem(string text, string glyph) {
            Text = text;
            this.glyph = glyph;
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
            Dock = DockStyle.Top;
            Font = new Font("Segoe UI", 10);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.Clear(Parent.BackColor);
            Rectangle r = new Rectangle(8, 3, Width - 16, Height - 6);
            if (Selected || hover) {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath p = Ui.Round(r, 6))
                using (SolidBrush b = new SolidBrush(Selected ? Color.FromArgb(222, 235, 251) : Color.FromArgb(236, 237, 242))) g.FillPath(b, p);
                if (Selected) using (SolidBrush b = new SolidBrush(Ui.Accent)) g.FillRectangle(b, r.X, r.Y + 8, 3, r.Height - 16);
            }
            int ip = (int)(Height * 0.45);
            using (Bitmap icon = Ui.Glyph(glyph, Selected ? Ui.Accent : Ui.IconColor, ip)) g.DrawImage(icon, r.X + 14, (Height - ip) / 2, ip, ip);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(r.X + 22 + ip, 0, Width - r.X - 26 - ip, Height),
                Selected ? Ui.Accent : Color.FromArgb(40, 40, 46), TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }
    // Thẻ nền trắng có viền
    public class Card : Panel {
        public Card() {
            BackColor = Color.White;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
        }

        protected override void OnPaint(PaintEventArgs e) {
            base.OnPaint(e);
            using (Pen p = new Pen(Color.FromArgb(222, 224, 230))) e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
        }
    }
}
