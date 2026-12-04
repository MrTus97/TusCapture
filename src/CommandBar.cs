using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace TusCapture {

    // 1 nút trên thanh lệnh. Run = bấm nút; Menu = có ▾ (Run + Menu => nút tách đôi: phần chính chạy, ▾ mở menu)
    public class CmdItem {
        public string Text = "", Glyph = "", Tip = "";
        public string HotkeyKey;            // key .env của phím tắt => hiện trong chú thích
        public string Hotkey = "";
        public Color Ink = Color.Empty;     // màu icon (Empty = màu thường)
        public Action Run;
        public Func<ContextMenuStrip> Menu; // tạo menu mỗi lần mở (theo workflow / ngôn ngữ hiện tại)
        public bool Right, Sep, IconOnly;
        public Rectangle Bounds { get; internal set; }
        internal bool Hidden;
        internal int ArrowX;                // nút tách đôi: phần ▾ bắt đầu từ x này
        internal Bitmap Icon;
        internal Color IconInk;
    }

    // Thanh lệnh kiểu Windows 11 (giống File Explorer / Paint): 1 hàng nút icon + chữ, nhóm trái / phải,
    // chật thì các nút bên trái dồn vào nút ⋯ (Xem thêm) cùng các lệnh phụ
    public class CommandBar : Control {
        public readonly List<CmdItem> Items = new List<CmdItem>();
        public Func<ContextMenuStrip> MoreMenu;
        readonly float dpi;
        readonly ToolTip tip = new ToolTip();
        readonly CmdItem more = new CmdItem();
        CmdItem hot, pressed, open;
        ContextMenuStrip openMenu;

        // Đóng menu đang mở (nếu có)
        public void CloseMenu() { if (openMenu != null) openMenu.Close(); }
        bool hotArrow, pressArrow;

        public static readonly Color Back = Color.FromArgb(249, 249, 249);

        public CommandBar(float dpi) {
            this.dpi = dpi;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Dock = DockStyle.Top;
            Height = D(48);
            Font = new Font("Segoe UI", 9.5f);
            BackColor = Back;
            tip.InitialDelay = 450;
            more.Glyph = "";
            more.IconOnly = true;
            more.Tip = Lang.T("Xem thêm", "See more");
            more.Menu = BuildMore;
        }

        int D(float v) { return (int)Math.Round(v * dpi); }

        public CmdItem Add(CmdItem it) { Items.Add(it); Invalidate(); return it; }

        public void Separator(bool right) { Items.Add(new CmdItem { Sep = true, Right = right }); }

        bool Split(CmdItem it) { return it.Run != null && it.Menu != null; }

        int Measure(Graphics g, CmdItem it) {
            if (it.Sep) return D(13);
            int w = D(10) + D(16);
            if (!it.IconOnly && it.Text != "") w += D(8) + TextRenderer.MeasureText(g, it.Text, Font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
            if (it.Menu != null && !it.IconOnly) w += (Split(it) ? D(14) : D(6)) + D(10);
            w += D(10);
            return it.IconOnly ? D(36) : w; // nút chỉ có icon (vd ⋯): không vẽ ▾
        }

        void LayoutItems(Graphics g) {
            int ih = D(36), y = (Height - ih) / 2, gap = D(2);
            int x = Width - D(8) - D(36);
            more.Bounds = new Rectangle(x, y, D(36), ih);
            x -= gap;
            foreach (CmdItem it in Items.Where(i => i.Right).Reverse()) {
                int w = Measure(g, it);
                x -= w;
                it.Bounds = new Rectangle(x, y, w, ih);
                it.Hidden = false;
                x -= gap;
            }
            int limit = x - D(8);
            x = D(8);
            bool full = false;
            foreach (CmdItem it in Items.Where(i => !i.Right)) {
                int w = Measure(g, it);
                // Hết chỗ => nút này và các nút sau vào ⋯ (vạch chia cuối cùng không vẽ)
                if (full || x + w > limit) { full = true; it.Hidden = true; continue; }
                it.Hidden = false;
                it.Bounds = new Rectangle(x, y, w, ih);
                x += w + gap;
            }
            foreach (CmdItem it in Items.Where(i => !i.Hidden && Split(i)))
                it.ArrowX = it.Bounds.Right - D(10) - D(10) - D(7);
        }

        IEnumerable<CmdItem> ShownItems() {
            foreach (CmdItem it in Items) if (!it.Hidden && !it.Sep) yield return it;
            yield return more;
        }

        CmdItem HitTest(Point p, out bool arrow) {
            arrow = false;
            foreach (CmdItem it in ShownItems()) {
                if (!it.Bounds.Contains(p)) continue;
                arrow = it.Menu != null && (!Split(it) || p.X >= it.ArrowX);
                return it;
            }
            return null;
        }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            LayoutItems(g);
            using (Pen p = new Pen(Fluent.Stroke)) g.DrawLine(p, 0, Height - 1, Width, Height - 1);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            List<CmdItem> shown = Items.Where(i => !i.Hidden).ToList();
            for (int i = 0; i < shown.Count; i++) {
                CmdItem it = shown[i];
                if (!it.Sep) { DrawItem(g, it); continue; }
                // Vạch chia chỉ vẽ khi có nút ở cả 2 bên trong cùng nhóm
                bool before = i > 0 && !shown[i - 1].Sep && shown[i - 1].Right == it.Right;
                bool after = i < shown.Count - 1 && !shown[i + 1].Sep && shown[i + 1].Right == it.Right;
                if (!before || !after) continue;
                int cx = it.Bounds.X + it.Bounds.Width / 2;
                using (Pen p = new Pen(Fluent.Stroke)) g.DrawLine(p, cx, Height / 2 - D(10), cx, Height / 2 + D(10));
            }
            DrawItem(g, more);
        }

        void DrawItem(Graphics g, CmdItem it) {
            Rectangle r = it.Bounds;
            bool isOpen = open == it;
            bool split = Split(it);
            if (hot == it || isOpen) {
                Rectangle hr = r;
                if (split && !isOpen) hr = hotArrow ? Rectangle.FromLTRB(it.ArrowX, r.Y, r.Right, r.Bottom) : Rectangle.FromLTRB(r.X, r.Y, it.ArrowX, r.Bottom);
                bool down = isOpen || (pressed == it && pressArrow == hotArrow);
                using (GraphicsPath p = Ui.Round(new Rectangle(hr.X, hr.Y, hr.Width - 1, hr.Height - 1), D(4)))
                using (SolidBrush b = new SolidBrush(down ? Fluent.Press : Fluent.Hover)) g.FillPath(b, p);
            }
            int px = D(16);
            Color ink = it.Ink == Color.Empty ? Ui.IconColor : it.Ink;
            if (it.Icon == null || it.IconInk != ink) {
                if (it.Icon != null) it.Icon.Dispose();
                it.Icon = Ui.Glyph(it.Glyph, ink, px);
                it.IconInk = ink;
            }
            int x = it.IconOnly ? r.X + (r.Width - px) / 2 : r.X + D(10);
            g.DrawImage(it.Icon, x, r.Y + (r.Height - px) / 2, px, px);
            x += px;
            if (!it.IconOnly && it.Text != "") {
                x += D(8);
                int tw = TextRenderer.MeasureText(g, it.Text, Font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
                TextRenderer.DrawText(g, it.Text, Font, new Rectangle(x, r.Y, tw + D(2), r.Height), Fluent.Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                x += tw;
            }
            if (it.Menu != null && !it.IconOnly) {
                if (split) {
                    using (Pen p = new Pen(Fluent.StrokeStrong)) g.DrawLine(p, it.ArrowX, r.Y + D(9), it.ArrowX, r.Bottom - D(9));
                    x = it.ArrowX + D(7);
                } else x += D(6);
                int cp = D(10);
                using (Bitmap c = Ui.Glyph("", Fluent.Sub, cp)) g.DrawImage(c, x, r.Y + (r.Height - cp) / 2, cp, cp);
            }
        }

        string TipOf(CmdItem it, bool arrow) {
            string name = it.IconOnly || it.Text == "" ? it.Tip : it.Text;
            string keys = it.Hotkey == "" ? "" : "  (" + it.Hotkey + ")";
            string more2 = it.IconOnly || it.Tip == "" || it.Tip == it.Text ? "" : "\n" + it.Tip;
            if (Split(it) && arrow) return Lang.T("Thêm lựa chọn", "More options");
            return name + keys + more2;
        }

        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);
            bool arrow;
            CmdItem h = HitTest(e.Location, out arrow);
            if (h == hot && arrow == hotArrow) return;
            hot = h;
            hotArrow = arrow;
            Cursor = h == null ? Cursors.Default : Cursors.Hand;
            string t = h == null ? "" : TipOf(h, arrow);
            if (tip.GetToolTip(this) != t) tip.SetToolTip(this, t);
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot = null; Invalidate(); }

        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            pressed = HitTest(e.Location, out pressArrow);
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e) {
            base.OnMouseUp(e);
            CmdItem p = pressed;
            pressed = null;
            Invalidate();
            if (e.Button != MouseButtons.Left || p == null) return;
            bool arrow;
            if (HitTest(e.Location, out arrow) != p || arrow != pressArrow) return;
            if (arrow) ShowMenu(p);
            else if (p.Run != null) p.Run();
        }

        public void ShowMenu(CmdItem it) {
            if (it.Menu == null) return;
            ContextMenuStrip m = it.Menu();
            if (m == null) return;
            open = it;
            openMenu = m;
            tip.Hide(this);
            Invalidate();
            m.Closed += delegate {
                if (open == it) open = null;
                if (openMenu == m) openMenu = null;
                Invalidate();
                if (!IsDisposed && IsHandleCreated) BeginInvoke((Action)m.Dispose); else m.Dispose();
            };
            Rectangle r = it.Bounds;
            // Nút sát mép phải => menu canh phải theo nút
            m.Show(this, new Point(r.Right > Width / 2 ? r.Right : r.X, r.Bottom + D(2)), r.Right > Width / 2 ? ToolStripDropDownDirection.BelowLeft : ToolStripDropDownDirection.BelowRight);
        }

        // Điểm trên màn hình ngay dưới 1 nút (để mở bảng nổi riêng, vd danh sách phím tắt)
        public Point BelowRight(CmdItem it) { return PointToScreen(new Point(it.Bounds.Right, it.Bounds.Bottom + D(2))); }

        // Nút ⋯: các nút bị ẩn vì chật (nút có menu => menu con) + lệnh phụ
        ContextMenuStrip BuildMore() {
            ContextMenuStrip m = MoreMenu != null ? MoreMenu() : Fluent.Menu(dpi);
            List<CmdItem> hidden = Items.Where(i => i.Hidden && !i.Sep).ToList();
            if (hidden.Count == 0) return m;
            int at = 0;
            foreach (CmdItem it in hidden) {
                CmdItem c = it;
                Color ink = c.Ink == Color.Empty ? Ui.IconColor : c.Ink;
                // Nút có menu => mục có menu con (lệnh chính của nút tách đôi cũng nằm trong menu con)
                ToolStripMenuItem mi = Fluent.Item(null, dpi, c.Text != "" ? c.Text : c.Tip, c.Glyph, ink, c.Hotkey, c.Menu == null ? c.Run : null);
                if (c.Menu != null) {
                    ContextMenuStrip sub = c.Menu();
                    ToolStripItem[] arr = new ToolStripItem[sub.Items.Count];
                    sub.Items.CopyTo(arr, 0);
                    Fluent.Style(mi.DropDown, dpi);
                    mi.DropDownItems.AddRange(arr);
                    sub.Dispose();
                }
                m.Items.Insert(at++, mi);
            }
            m.Items.Insert(at, new ToolStripSeparator());
            return m;
        }

        protected override void Dispose(bool disposing) {
            if (disposing) {
                tip.Dispose();
                foreach (CmdItem it in Items.Concat(new CmdItem[] { more })) if (it.Icon != null) it.Icon.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
