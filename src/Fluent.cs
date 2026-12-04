using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TusCapture {

    // Màu / tiện ích giao diện kiểu Windows 11 (sáng) cho thanh lệnh, menu, hộp Thiết lập
    public static class Fluent {
        public static readonly Color Page = Color.FromArgb(243, 243, 243);
        public static readonly Color Card = Color.FromArgb(251, 251, 251);
        public static readonly Color Stroke = Color.FromArgb(229, 229, 229);
        public static readonly Color StrokeStrong = Color.FromArgb(200, 200, 200);
        public static readonly Color Text = Color.FromArgb(26, 26, 26);
        public static readonly Color Sub = Color.FromArgb(96, 96, 96);
        public static readonly Color Disabled = Color.FromArgb(160, 160, 160);
        public static readonly Color Hover = Color.FromArgb(237, 237, 237);
        public static readonly Color Press = Color.FromArgb(229, 229, 229);
        public static readonly Color AccentHover = Color.FromArgb(25, 117, 197);
        public static readonly Color AccentPress = Color.FromArgb(0, 95, 170);
        public static readonly Color Error = Color.FromArgb(196, 43, 28);
        public static readonly Color Ok = Color.FromArgb(15, 123, 15);
        public static readonly Color Warn = Color.FromArgb(157, 93, 0);

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);

        // Windows 11: bo góc nhỏ cho cửa sổ nổi (menu xổ); Windows 10 bỏ qua
        public static void RoundCorners(IntPtr h) {
            try { int v = 3; DwmSetWindowAttribute(h, 33, ref v, 4); } catch { } // DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_ROUNDSMALL
        }

        public static ContextMenuStrip Menu(float dpi) {
            ContextMenuStrip m = new ContextMenuStrip();
            Style(m, dpi);
            return m;
        }

        public static void Style(ToolStripDropDown m, float dpi) {
            m.Renderer = new FluentMenuRenderer();
            m.Font = new Font("Segoe UI", 9.5f);
            m.Padding = new Padding(2, (int)(4 * dpi), 2, (int)(4 * dpi));
            if (m is ToolStripDropDownMenu) ((ToolStripDropDownMenu)m).ImageScalingSize = new Size((int)(16 * dpi), (int)(16 * dpi));
            m.HandleCreated += delegate { RoundCorners(m.Handle); };
        }

        // Mục menu: icon (font Segoe) + chữ + phím tắt bên phải
        public static ToolStripMenuItem Item(ToolStrip menu, float dpi, string text, string glyph, Color ink, string keys, Action click) {
            // "&" trong menu là ký tự gạch chân phím tắt => nhân đôi để hiện đúng (vd "Màu & nét")
            ToolStripMenuItem it = new ToolStripMenuItem((text ?? "").Replace("&", "&&"), string.IsNullOrEmpty(glyph) ? null : Ui.Glyph(glyph, ink, (int)(16 * dpi)));
            it.Padding = new Padding(0, (int)(3 * dpi), 0, (int)(3 * dpi));
            if (!string.IsNullOrEmpty(keys)) it.ShortcutKeyDisplayString = keys;
            if (click != null) it.Click += delegate { click(); };
            if (menu != null) menu.Items.Add(it);
            return it;
        }

        // Dòng tiêu đề nhỏ (không bấm được) trong menu
        public static void Header(ToolStrip menu, string text) {
            ToolStripLabel l = new ToolStripLabel((text ?? "").Replace("&", "&&"));
            l.ForeColor = Sub;
            l.Font = new Font("Segoe UI Semibold", 8.5f);
            l.Margin = new Padding(8, 4, 0, 2);
            menu.Items.Add(l);
        }

        public static Color Mix(Color a, Color b, float k) {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * k), (int)(a.G + (b.G - a.G) * k), (int)(a.B + (b.B - a.B) * k));
        }
    }

    class FluentMenuColors : ProfessionalColorTable {
        public override Color ToolStripDropDownBackground { get { return Color.White; } }
        public override Color ImageMarginGradientBegin { get { return Color.White; } }
        public override Color ImageMarginGradientMiddle { get { return Color.White; } }
        public override Color ImageMarginGradientEnd { get { return Color.White; } }
        public override Color MenuBorder { get { return Fluent.StrokeStrong; } }
        public override Color MenuItemBorder { get { return Color.Transparent; } }
        public override Color MenuItemSelected { get { return Fluent.Hover; } }
        public override Color SeparatorDark { get { return Fluent.Stroke; } }
        public override Color SeparatorLight { get { return Color.White; } }
        public override Color CheckBackground { get { return Color.White; } }
        public override Color CheckSelectedBackground { get { return Fluent.Hover; } }
        public override Color CheckPressedBackground { get { return Fluent.Press; } }
    }

    // Menu phẳng: nền trắng, mục đang chọn tô xám nhạt bo góc, dấu tích màu nhấn
    public class FluentMenuRenderer : ToolStripProfessionalRenderer {
        public FluentMenuRenderer() : base(new FluentMenuColors()) { RoundedEdges = false; }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e) {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            Rectangle r = new Rectangle(3, 1, e.Item.Width - 6, e.Item.Height - 2);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = Ui.Round(r, 4))
            using (SolidBrush b = new SolidBrush(e.Item.Pressed ? Fluent.Press : Fluent.Hover)) e.Graphics.FillPath(b, p);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) {
            Rectangle r = e.ImageRectangle;
            int px = Math.Max(10, Math.Min(r.Width, r.Height));
            using (Bitmap b = Ui.Glyph("", Ui.Accent, px)) e.Graphics.DrawImage(b, r.X + (r.Width - px) / 2, r.Y + (r.Height - px) / 2, px, px);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) {
            if (e.Item is ToolStripMenuItem) e.TextColor = e.Item.Enabled ? (e.TextFormat.HasFlag(TextFormatFlags.Right) ? Fluent.Sub : Fluent.Text) : Fluent.Disabled;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) {
            e.ArrowColor = Fluent.Sub;
            base.OnRenderArrow(e);
        }
    }

    // Nút kiểu Windows 11: nền trắng viền xám (thường) hoặc nền màu nhấn chữ trắng (Accent), bo góc 4
    public class FluentButton : Control {
        public bool Accent;
        public string Glyph = "";
        public bool Chevron;            // ▾ bên phải (mở menu / chọn)
        protected readonly float dpi;
        protected bool hover, down;
        Bitmap icon;
        Color iconColor;

        public FluentButton(float dpi) {
            this.dpi = dpi;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Font = new Font("Segoe UI", 9.5f);
            Cursor = Cursors.Hand;
            Height = D(32);
            TabStop = true;
        }

        protected int D(float v) { return (int)Math.Round(v * dpi); }

        public int PreferredWidth() {
            int w = D(12);
            if (Glyph != "") w += D(16) + (Text == "" ? 0 : D(8));
            if (Text != "") w += TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
            if (Chevron) w += D(8) + D(12);
            return Math.Max(D(Text == "" ? 32 : 72), w + D(12));
        }

        public void FitWidth() { Width = PreferredWidth(); }

        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = down = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { down = true; Invalidate(); } }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); down = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override bool IsInputKey(Keys k) { return k == Keys.Space || k == Keys.Enter || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e) {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { e.Handled = true; OnClick(EventArgs.Empty); }
        }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            Color back, line, fore;
            if (!Enabled) { back = Color.FromArgb(245, 245, 245); line = Fluent.Stroke; fore = Fluent.Disabled; }
            else if (Accent) { back = down ? Fluent.AccentPress : hover ? Fluent.AccentHover : Ui.Accent; line = back; fore = Color.White; }
            else { back = down ? Color.FromArgb(245, 245, 245) : hover ? Color.FromArgb(249, 249, 249) : Color.White; line = Fluent.Stroke; fore = down ? Fluent.Sub : Fluent.Text; }
            using (GraphicsPath p = Ui.Round(r, D(4))) {
                using (SolidBrush b = new SolidBrush(back)) g.FillPath(b, p);
                using (Pen pen = new Pen(line)) g.DrawPath(pen, p);
            }
            // Viền dưới đậm hơn 1 chút (giống nút Windows 11)
            if (Enabled && !Accent) using (Pen pen = new Pen(Color.FromArgb(210, 210, 210))) g.DrawLine(pen, D(4), Height - 1, Width - D(5), Height - 1);
            if (Focused && ShowFocusCues) using (Pen pen = new Pen(Fluent.Text, 1.5f)) using (GraphicsPath p = Ui.Round(new Rectangle(1, 1, Width - 3, Height - 3), D(4))) g.DrawPath(pen, p);

            int cw = 0;
            if (Glyph != "") cw += D(16) + (Text == "" ? 0 : D(8));
            Size ts = Text == "" ? Size.Empty : TextRenderer.MeasureText(g, Text, Font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            cw += ts.Width;
            int x = Chevron ? D(12) : (Width - cw) / 2;
            if (Glyph != "") {
                int px = D(16);
                if (icon == null || iconColor != fore) {
                    if (icon != null) icon.Dispose();
                    icon = Ui.Glyph(Glyph, fore == Fluent.Text ? Ui.IconColor : fore, px);
                    iconColor = fore;
                }
                g.DrawImage(icon, x, (Height - px) / 2, px, px);
                x += px + (Text == "" ? 0 : D(8));
            }
            if (Text != "") {
                int tw = Chevron ? Math.Max(0, Width - x - D(30)) : ts.Width + 2;
                TextRenderer.DrawText(g, Text, Font, new Rectangle(x, 0, tw, Height), fore,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
            if (Chevron) {
                int px = D(10);
                using (Bitmap c = Ui.Glyph("", Enabled ? Fluent.Sub : Fluent.Disabled, px)) g.DrawImage(c, Width - D(12) - px, (Height - px) / 2, px, px);
            }
        }

        protected override void Dispose(bool disposing) {
            if (disposing && icon != null) icon.Dispose();
            base.Dispose(disposing);
        }
    }

    // Ô chọn 1 trong nhiều giá trị (giống ComboBox Windows 11): nút có ▾, bấm mở menu có dấu tích
    public class FluentCombo : FluentButton {
        public readonly List<string[]> Choices = new List<string[]>();   // { giá trị, nhãn }
        public event Action Changed;
        int index = -1;

        public FluentCombo(float dpi) : base(dpi) { Chevron = true; }

        public int SelectedIndex {
            get { return index; }
            set { index = value; Text = index >= 0 && index < Choices.Count ? Choices[index][1] : ""; }
        }

        public string Value {
            get { return index >= 0 && index < Choices.Count ? Choices[index][0] : ""; }
            set { SelectedIndex = Math.Max(0, Choices.FindIndex(c => string.Equals(c[0], value ?? "", StringComparison.OrdinalIgnoreCase))); }
        }

        public void Add(string value, string label) { Choices.Add(new string[] { value, label }); }

        public int WidestWidth() {
            int w = 0;
            foreach (string[] c in Choices) w = Math.Max(w, TextRenderer.MeasureText(c[1], Font, Size.Empty, TextFormatFlags.NoPadding).Width);
            return w + D(12) + D(8) + D(12) + D(12) + D(8);
        }

        protected override void OnClick(EventArgs e) {
            base.OnClick(e);
            ContextMenuStrip m = Fluent.Menu(dpi);
            for (int i = 0; i < Choices.Count; i++) {
                int k = i;
                ToolStripMenuItem it = Fluent.Item(m, dpi, Choices[i][1], null, Color.Empty, null, delegate {
                    if (k == index) return;
                    SelectedIndex = k;
                    if (Changed != null) Changed();
                });
                it.Checked = i == index;
            }
            m.MinimumSize = new Size(Width, 0);
            m.Closed += delegate { if (!IsDisposed && IsHandleCreated) BeginInvoke((Action)m.Dispose); else m.Dispose(); };
            m.Show(this, new Point(0, Height + D(2)));
        }
    }

    // Ô nhập chữ kiểu Windows 11: viền mảnh bo góc, gạch dưới màu nhấn khi đang gõ
    public class FluentTextBox : Panel {
        public readonly TextBox Box = new TextBox();
        protected readonly float dpi;

        public FluentTextBox(float dpi, int width) {
            this.dpi = dpi;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Color.White;
            Box.BorderStyle = BorderStyle.None;
            Box.Font = new Font("Segoe UI", 9.75f);
            Box.BackColor = Color.White;
            Box.ForeColor = Fluent.Text;
            Padding = new Padding(D(10), D(7), D(10), D(6));
            Box.Dock = DockStyle.Fill;
            Controls.Add(Box);
            Size = new Size(D(width), Box.PreferredHeight + Padding.Vertical);
            Box.GotFocus += delegate { Invalidate(); };
            Box.LostFocus += delegate { Invalidate(); };
            Cursor = Cursors.IBeam;
            MouseDown += delegate { Box.Focus(); };
        }

        protected int D(float v) { return (int)Math.Round(v * dpi); }

        public string Content { get { return Box.Text; } set { Box.Text = value ?? ""; } }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Fluent.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath p = Ui.Round(r, D(4))) {
                using (SolidBrush b = new SolidBrush(Color.White)) g.FillPath(b, p);
                using (Pen pen = new Pen(Fluent.Stroke)) g.DrawPath(pen, p);
            }
            g.SmoothingMode = SmoothingMode.None;
            bool f = ContainsFocus; // cả khi ô bên trong là control khác (vd ô gán phím tắt)
            using (Pen pen = new Pen(f ? Ui.Accent : Color.FromArgb(134, 134, 134), f ? Math.Max(2, D(2)) : 1))
                g.DrawLine(pen, D(3), Height - (f ? D(1) : 1), Width - D(4), Height - (f ? D(1) : 1));
        }
    }

    // Ô số có nút − / + ; Changed khi giá trị đổi (gõ xong rời ô / Enter, hoặc bấm nút)
    public class FluentNumber : FluentTextBox {
        public int Min, Max, Step = 1;
        public event Action Changed;
        int value;

        public FluentNumber(float dpi, int width, int min, int max, int step, int v) : base(dpi, width) {
            Min = min; Max = max; Step = Math.Max(1, step);
            value = Clamp(v);
            Box.Text = value.ToString();
            Padding = new Padding(D(10), D(7), D(4), D(6));
            GlyphButton up = Spin("", Lang.T("Tăng", "Increase"), 1), down = Spin("", Lang.T("Giảm", "Decrease"), -1);
            Controls.Add(down);
            Controls.Add(up);                // thêm sau cùng => nằm sát mép phải: [số  −  +]
            Controls.SetChildIndex(Box, 0); // ô chữ chiếm phần còn lại (Fill dock sau cùng)
            Box.KeyPress += delegate(object s, KeyPressEventArgs e) { if (!char.IsDigit(e.KeyChar) && !char.IsControl(e.KeyChar) && e.KeyChar != '-') e.Handled = true; };
            Box.KeyDown += delegate(object s, KeyEventArgs e) {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Commit(); }
                else if (e.KeyCode == Keys.Up) { e.Handled = true; Bump(1); }
                else if (e.KeyCode == Keys.Down) { e.Handled = true; Bump(-1); }
            };
            Box.Leave += delegate { Commit(); };
            Box.MouseWheel += delegate(object s, MouseEventArgs e) { if (Box.Focused) Bump(Math.Sign(e.Delta)); };
        }

        GlyphButton Spin(string glyph, string tip, int dir) {
            GlyphButton b = new GlyphButton();
            b.Glyph = glyph;
            b.GlyphColor = Fluent.Sub;
            b.HoverBack = Fluent.Hover;
            b.DownBack = Fluent.Press;
            b.IconScale = 0.42f;
            b.Dock = DockStyle.Right;
            b.Width = D(24);
            b.Click += delegate { Bump(dir); };
            new ToolTip().SetToolTip(b, tip);
            return b;
        }

        int Clamp(int v) { return Math.Max(Min, Math.Min(Max, v)); }

        public int Value {
            get { return value; }
            set { this.value = Clamp(value); Box.Text = this.value.ToString(); }
        }

        void Bump(int dir) { Set(Clamp(value + dir * Step)); }

        void Commit() {
            int v;
            if (!int.TryParse(Box.Text.Trim(), out v)) v = value;
            Set(Clamp(v));
        }

        void Set(int v) {
            bool changed = v != value;
            value = v;
            if (Box.Text != v.ToString()) Box.Text = v.ToString();
            if (changed && Changed != null) Changed();
        }
    }

    // Công tắc bật / tắt kiểu Windows 11, chữ "Bật" / "Tắt" bên trái
    public class ToggleSwitch : Control {
        bool on, hover, down;
        readonly float dpi;
        public event Action Toggled;

        public ToggleSwitch(float dpi) {
            this.dpi = dpi;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Font = new Font("Segoe UI", 9.5f);
            Cursor = Cursors.Hand;
            TabStop = true;
            Size = new Size(D(40) + D(10) + Math.Max(TextRenderer.MeasureText(Lang.T("Bật", "On"), Font).Width, TextRenderer.MeasureText(Lang.T("Tắt", "Off"), Font).Width), D(32));
        }

        int D(float v) { return (int)Math.Round(v * dpi); }

        public bool Checked { get { return on; } set { on = value; Invalidate(); } }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = down = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { down = true; Invalidate(); } }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); down = false; Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnClick(EventArgs e) {
            base.OnClick(e);
            if (!Enabled) return;
            on = !on;
            Invalidate();
            if (Toggled != null) Toggled();
        }

        protected override bool IsInputKey(Keys k) { return k == Keys.Space || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e) {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space) { e.Handled = true; OnClick(EventArgs.Empty); }
        }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : BackColor);
            string t = on ? Lang.T("Bật", "On") : Lang.T("Tắt", "Off");
            int sw = D(40), sh = D(20);
            Rectangle track = new Rectangle(Width - sw - 1, (Height - sh) / 2, sw, sh);
            TextRenderer.DrawText(g, t, Font, new Rectangle(0, 0, track.X - D(10), Height), Enabled ? Fluent.Text : Fluent.Disabled,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPrefix);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = Ui.Round(track, sh / 2)) {
                if (on) using (SolidBrush b = new SolidBrush(!Enabled ? Fluent.Disabled : down ? Fluent.AccentPress : hover ? Fluent.AccentHover : Ui.Accent)) g.FillPath(b, p);
                else {
                    using (SolidBrush b = new SolidBrush(hover && Enabled ? Color.FromArgb(240, 240, 240) : Color.White)) g.FillPath(b, p);
                    using (Pen pen = new Pen(Enabled ? Color.FromArgb(134, 134, 134) : Fluent.Disabled)) g.DrawPath(pen, p);
                }
            }
            float k = (hover || down) && Enabled ? 14 * dpi : 12 * dpi;
            if (down && Enabled) k = 14 * dpi;
            float cy = track.Y + sh / 2f, cx = on ? track.Right - sh / 2f : track.X + sh / 2f;
            using (SolidBrush b = new SolidBrush(on ? Color.White : Enabled ? Color.FromArgb(93, 93, 93) : Fluent.Disabled))
                g.FillEllipse(b, cx - k / 2, cy - k / 2, k, k);
            if (Focused && ShowFocusCues) using (Pen pen = new Pen(Fluent.Text, 1.5f)) using (GraphicsPath p = Ui.Round(Rectangle.Inflate(track, D(3), D(3)), sh / 2 + D(3))) g.DrawPath(pen, p);
        }
    }

    // 1 dòng thiết lập kiểu Windows 11: icon + tiêu đề + mô tả bên trái, điều khiển bên phải (Actions),
    // dòng lỗi màu đỏ dưới mô tả; Below = nội dung rộng hết thẻ nằm bên dưới (danh sách...)
    public class SettingCard : Panel {
        public string Glyph = "", Title = "", Desc = "", Error = "";
        public Color DescColor = Fluent.Sub;
        public readonly FlowLayoutPanel Actions = new FlowLayoutPanel();
        public Control Below;
        readonly float dpi;
        readonly Font titleFont = new Font("Segoe UI", 10f), descFont = new Font("Segoe UI", 9f);
        Bitmap icon;
        int textX, textW, headH;
        bool actionsBelow;

        public SettingCard(float dpi) {
            this.dpi = dpi;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Fluent.Card;
            Actions.AutoSize = true;
            Actions.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Actions.WrapContents = false;
            Actions.BackColor = Fluent.Card;
            Actions.Margin = Padding.Empty;
            Actions.Padding = Padding.Empty;
            Controls.Add(Actions);
        }

        int D(float v) { return (int)Math.Round(v * dpi); }

        // Thêm điều khiển vào bên phải (theo thứ tự trái -> phải)
        public T Add<T>(T c) where T : Control {
            c.Margin = new Padding(D(6), 0, 0, 0);
            Actions.Controls.Add(c);
            return c;
        }

        static readonly TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;

        // Xếp lại theo bề ngang w, trả về chiều cao thẻ
        public int LayoutFor(int w) {
            int pad = D(16);
            textX = pad + (Glyph != "" ? D(20) + D(16) : 0);
            Size act = Actions.Controls.Count == 0 ? Size.Empty : Actions.PreferredSize;
            int avail = w - textX - pad - (act.Width > 0 ? act.Width + D(24) : 0);
            actionsBelow = act.Width > 0 && avail < D(220);
            textW = Math.Max(D(80), actionsBelow ? w - textX - pad : avail);
            int th = TextRenderer.MeasureText(Title, titleFont, new Size(textW, 0), Wrap).Height;
            int dh = Desc == "" ? 0 : TextRenderer.MeasureText(Desc, descFont, new Size(textW, 0), Wrap).Height + D(1);
            int eh = Error == "" ? 0 : TextRenderer.MeasureText(Error, descFont, new Size(textW, 0), Wrap).Height + D(4);
            int textH = th + dh + eh;
            int top = D(13);
            headH = Math.Max(D(68), top * 2 + textH);
            if (!actionsBelow) headH = Math.Max(headH, act.Height + D(24));
            int h = headH;
            if (actionsBelow) {
                Actions.Location = new Point(textX, h - D(6));
                h += act.Height + D(10);
            } else Actions.Location = new Point(w - pad - act.Width, (headH - act.Height) / 2);
            if (Below != null) {
                if (Below.Parent != this) Controls.Add(Below);
                Below.SetBounds(textX, h - D(4), w - textX - pad, Below.Height);
                h += Below.Height + D(12);
            }
            Size = new Size(w, h);
            Invalidate();
            return h;
        }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Fluent.Page);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = Ui.Round(new Rectangle(0, 0, Width - 1, Height - 1), D(5))) {
                using (SolidBrush b = new SolidBrush(Fluent.Card)) g.FillPath(b, p);
                using (Pen pen = new Pen(Fluent.Stroke)) g.DrawPath(pen, p);
            }
            int pad = D(16);
            if (Glyph != "") {
                int px = D(20);
                if (icon == null) icon = Ui.Glyph(Glyph, Ui.IconColor, px);
                g.DrawImage(icon, pad, (headH - px) / 2, px, px);
            }
            int th = TextRenderer.MeasureText(Title, titleFont, new Size(textW, 0), Wrap).Height;
            int dh = Desc == "" ? 0 : TextRenderer.MeasureText(Desc, descFont, new Size(textW, 0), Wrap).Height + D(1);
            int eh = Error == "" ? 0 : TextRenderer.MeasureText(Error, descFont, new Size(textW, 0), Wrap).Height + D(4);
            int y = (headH - (th + dh + eh)) / 2;
            TextRenderer.DrawText(g, Title, titleFont, new Rectangle(textX, y, textW, th), Fluent.Text, Wrap);
            y += th;
            if (Desc != "") { TextRenderer.DrawText(g, Desc, descFont, new Rectangle(textX, y + D(1), textW, dh), DescColor, Wrap); y += dh; }
            if (Error != "") TextRenderer.DrawText(g, "✖  " + Error, descFont, new Rectangle(textX, y + D(4), textW, eh), Fluent.Error, Wrap);
        }

        protected override void Dispose(bool disposing) {
            if (disposing) {
                if (icon != null) icon.Dispose();
                titleFont.Dispose();
                descFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
