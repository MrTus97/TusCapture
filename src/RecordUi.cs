using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace TusCapture {

    // Nút chỉ có icon (font Segoe), nền bo góc khi rê chuột
    public class GlyphButton : Control {
        string glyph = "";
        Color glyphColor = Color.White;
        public Color HoverBack = Color.FromArgb(64, 64, 72), DownBack = Color.FromArgb(84, 84, 94);
        // Có màu => nút tròn tô sẵn nền (vd nút Phát của trình sửa video)
        public Color FillBack = Color.Empty;
        public float IconScale = 0.5f;
        Bitmap cache;
        bool hover, down, check;

        // Đang bật (vd đang phóng to): nền màu nhấn
        public bool Checked { get { return check; } set { if (check != value) { check = value; Invalidate(); } } }

        // Có chữ (vd thanh quay video): icon + tên + phím tắt (chữ nhỏ, mờ) xếp ngang; không có => chỉ icon ở giữa
        public string Label = "", KeyText = "";
        public Font LabelFont, KeyFont;
        public Color LabelColor = Color.White;
        const TextFormatFlags TextFlags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

        int IconPx(int h) { return Math.Max(8, (int)(h * IconScale)); }

        // Bề rộng vừa đủ cho icon + chữ ở chiều cao h
        public int PreferredWidth(int h) {
            if (Label == "" && KeyText == "") return h;
            int pad = h / 4, gap = h / 6, w = pad + IconPx(h);
            if (Label != "") w += gap + TextRenderer.MeasureText(Label, LabelFont ?? Font, Size.Empty, TextFlags).Width;
            if (KeyText != "") w += gap + TextRenderer.MeasureText(KeyText, KeyFont ?? Font, Size.Empty, TextFlags).Width;
            return w + pad;
        }

        public GlyphButton() {
            DoubleBuffered = true;
            SetStyle(ControlStyles.Selectable, false);
            Cursor = Cursors.Hand;
        }

        public string Glyph { get { return glyph; } set { glyph = value; Reset(); } }
        public Color GlyphColor { get { return glyphColor; } set { glyphColor = value; Reset(); } }

        void Reset() {
            if (cache != null) { cache.Dispose(); cache = null; }
            Invalidate();
        }

        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Reset(); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Reset(); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = down = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); down = e.Button == MouseButtons.Left; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); down = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : BackColor);
            if (FillBack != Color.Empty) {
                Color c = !Enabled ? Color.FromArgb(90, 90, 96) : down ? Mix(FillBack, Color.Black, 0.12f) : hover ? Mix(FillBack, Color.White, 0.3f) : FillBack;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (SolidBrush b = new SolidBrush(c)) g.FillEllipse(b, 1, 1, Width - 3, Height - 3);
            } else if (((hover || down) && Enabled) || check) {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Color c = check ? (down ? Mix(Ui.Accent, Color.Black, 0.15f) : hover ? Mix(Ui.Accent, Color.White, 0.15f) : Ui.Accent) : down ? DownBack : HoverBack;
                using (GraphicsPath p = Ui.Round(new Rectangle(1, 1, Width - 3, Height - 3), Math.Max(2, Height / 6)))
                using (SolidBrush b = new SolidBrush(c)) g.FillPath(b, p);
            }
            int px = Math.Max(8, (int)(Math.Min(Width, Height) * IconScale));
            if (cache == null || cache.Width != px) {
                if (cache != null) cache.Dispose();
                cache = Ui.Glyph(glyph, Enabled ? glyphColor : Color.FromArgb(150, 150, 156), px);
            }
            if (Label == "" && KeyText == "") { g.DrawImage(cache, (Width - px) / 2, (Height - px) / 2, px, px); return; }
            int x = Height / 4, gap = Height / 6;
            g.DrawImage(cache, x, (Height - px) / 2, px, px);
            x += px + gap;
            if (Label != "") {
                Font lf = LabelFont ?? Font;
                int lw = TextRenderer.MeasureText(Label, lf, Size.Empty, TextFlags).Width;
                TextRenderer.DrawText(g, Label, lf, new Rectangle(x, 0, lw + 2, Height), Enabled ? LabelColor : Color.FromArgb(150, 150, 156), TextFlags);
                x += lw + gap;
            }
            if (KeyText != "")
                TextRenderer.DrawText(g, KeyText, KeyFont ?? Font, new Rectangle(x, 0, Math.Max(1, Width - x), Height),
                    check ? Color.FromArgb(222, 236, 255) : Color.FromArgb(168, 168, 178), TextFlags);
        }

        static Color Mix(Color a, Color b, float k) {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * k), (int)(a.G + (b.G - a.G) * k), (int)(a.B + (b.B - a.B) * k));
        }

        protected override void Dispose(bool disposing) {
            if (disposing && cache != null) cache.Dispose();
            base.Dispose(disposing);
        }
    }

    // Ô lựa chọn lớn: icon + tiêu đề + mô tả, ô đang chọn viền xanh
    public class ChoiceTile : Control {
        public string Glyph, Title, Sub;
        public bool Selected;
        bool hover;

        public ChoiceTile() {
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable, false);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.Clear(Parent.BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float k = Height / 100f;
            Rectangle r = new Rectangle(1, 1, Width - 3, Height - 3);
            Color back = Selected ? Color.FromArgb(232, 242, 253) : hover ? Color.FromArgb(244, 245, 248) : Color.White;
            Color line = Selected ? Ui.Accent : Color.FromArgb(214, 216, 222);
            using (GraphicsPath p = Ui.Round(r, (int)(8 * k)))
            using (SolidBrush b = new SolidBrush(back))
            using (Pen pen = new Pen(line, Selected ? 2 : 1)) {
                g.FillPath(b, p);
                g.DrawPath(pen, p);
            }
            int ip = (int)(28 * k), pad = (int)(12 * k);
            using (Bitmap icon = Ui.Glyph(Glyph, Selected ? Ui.Accent : Ui.IconColor, ip)) g.DrawImage(icon, pad, pad, ip, ip);
            using (Font bold = new Font(Font, FontStyle.Bold))
                TextRenderer.DrawText(g, Title, bold, new Rectangle(pad, pad + ip + (int)(6 * k), Width - pad * 2, (int)(22 * k)),
                    Selected ? Ui.Accent : Color.FromArgb(32, 32, 36), TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            using (Font small = new Font(Font.FontFamily, Font.Size - 1))
                TextRenderer.DrawText(g, Sub, small, new Rectangle(pad, pad + ip + (int)(28 * k), Width - pad * 2, Height - pad - ip - (int)(30 * k)),
                    Color.FromArgb(100, 104, 112), TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak);
        }
    }

    // Thanh đo mức âm (xanh lá -> vàng -> đỏ theo độ to, thang dB), lên nhanh xuống từ từ
    public class LevelMeter : Control {
        float shown;
        public bool Failed;

        public LevelMeter() {
            DoubleBuffered = true;
            SetStyle(ControlStyles.Selectable, false);
        }

        // peak: mức lớn nhất 0..1 từ lần đo trước
        public void Push(float peak) {
            float db = peak <= 0.000001f ? -60f : (float)(20 * Math.Log10(peak));
            float v = Math.Max(0f, Math.Min(1f, (db + 60f) / 60f));
            float next = v > shown ? v : Math.Max(v, shown - 0.05f);
            if (Math.Abs(next - shown) < 0.002f) return;
            shown = next;
            Invalidate();
        }

        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); shown = 0; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int r = Math.Max(2, Height / 2);
            using (GraphicsPath p = Ui.Round(new Rectangle(0, 0, Width - 1, Height - 1), r))
            using (SolidBrush b = new SolidBrush(Failed ? Color.FromArgb(250, 210, 210) : Color.FromArgb(226, 228, 234))) g.FillPath(b, p);
            if (!Enabled || Failed) return;
            int w = (int)Math.Round((Width - 1) * shown);
            if (w < Height) return;
            Color c = shown > 0.93f ? Color.FromArgb(229, 57, 53) : shown > 0.78f ? Color.FromArgb(251, 170, 0) : Color.FromArgb(46, 170, 80);
            using (GraphicsPath p = Ui.Round(new Rectangle(0, 0, w, Height - 1), r))
            using (SolidBrush b = new SolidBrush(c)) g.FillPath(b, p);
        }
    }

    // Sơ đồ các màn hình đúng vị trí thật, bấm để chọn màn hình
    public class ScreenMap : Control {
        public readonly Screen[] Screens = Tool.OrderedScreens();
        public int Selected;
        public event Action Changed;
        Rectangle[] rects = new Rectangle[0];
        int hover = -1;

        public ScreenMap() {
            DoubleBuffered = true;
            SetStyle(ControlStyles.Selectable, false);
        }

        void Layout2() {
            Rectangle all = Screens.Aggregate(Rectangle.Empty, (a, s) => a.IsEmpty ? s.Bounds : Rectangle.Union(a, s.Bounds));
            float s2 = Math.Min((Width - 8f) / all.Width, (Height - 8f) / all.Height);
            float ox = (Width - all.Width * s2) / 2, oy = (Height - all.Height * s2) / 2;
            rects = Screens.Select(sc => Rectangle.FromLTRB(
                (int)(ox + (sc.Bounds.Left - all.Left) * s2) + 3, (int)(oy + (sc.Bounds.Top - all.Top) * s2) + 3,
                (int)(ox + (sc.Bounds.Right - all.Left) * s2) - 3, (int)(oy + (sc.Bounds.Bottom - all.Top) * s2) - 3)).ToArray();
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Invalidate(); }

        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);
            int h = Array.FindIndex(rects, r => r.Contains(e.Location));
            Cursor = h >= 0 && Enabled ? Cursors.Hand : Cursors.Default;
            if (h != hover) { hover = h; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; Invalidate(); }

        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e);
            int h = Array.FindIndex(rects, r => r.Contains(e.Location));
            if (h < 0 || !Enabled) return;
            Selected = h;
            Invalidate();
            if (Changed != null) Changed();
        }

        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.Clear(Parent.BackColor);
            Layout2();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (Font big = new Font("Segoe UI Semibold", Math.Max(9, Height / 7f), GraphicsUnit.Pixel))
            using (Font small = new Font("Segoe UI", Math.Max(8, Height / 11f), GraphicsUnit.Pixel)) {
                for (int i = 0; i < rects.Length; i++) {
                    Rectangle r = rects[i];
                    bool sel = i == Selected && Enabled;
                    Color back = !Enabled ? Color.FromArgb(240, 240, 242) : sel ? Color.FromArgb(232, 242, 253) : i == hover ? Color.FromArgb(244, 245, 248) : Color.White;
                    Color line = !Enabled ? Color.FromArgb(220, 220, 224) : sel ? Ui.Accent : Color.FromArgb(190, 192, 200);
                    using (GraphicsPath p = Ui.Round(r, 5))
                    using (SolidBrush b = new SolidBrush(back))
                    using (Pen pen = new Pen(line, sel ? 2.5f : 1.2f)) {
                        g.FillPath(b, p);
                        g.DrawPath(pen, p);
                    }
                    Color ink = !Enabled ? Color.FromArgb(170, 170, 176) : sel ? Ui.Accent : Color.FromArgb(60, 60, 66);
                    Screen sc = Screens[i];
                    string sub = sc.Bounds.Width + " × " + sc.Bounds.Height + (sc.Primary ? Lang.T("\n(màn hình chính)", "\n(primary)") : "");
                    int bh = (int)big.GetHeight(g);
                    TextRenderer.DrawText(g, Lang.T("Màn hình ", "Screen ") + (i + 1), big, new Rectangle(r.X, r.Y + r.Height / 2 - bh, r.Width, bh + 2), ink,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                    TextRenderer.DrawText(g, sub, small, new Rectangle(r.X, r.Y + r.Height / 2 + 2, r.Width, r.Height / 2 - 2), ink,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak);
                }
            }
        }
    }

    // Trước khi quay: chọn vùng tự chọn / toàn màn hình / trừ taskbar + màn hình nào
    public class RecordOptionsForm : Form {
        readonly Tool tool;
        readonly ChoiceTile[] tiles = new ChoiceTile[4];
        readonly RecMode[] modes = { RecMode.Region, RecMode.Window, RecMode.Screen, RecMode.WorkArea };
        readonly ScreenMap map = new ScreenMap();
        readonly Label screenLabel = new Label();
        readonly CheckBox mouse = new CheckBox(), highlight = new CheckBox(), clicks = new CheckBox(), ratio = new CheckBox();
        // Âm thanh: máy tính (loopback) / micro, đo mức âm ngay lúc mở hộp này (thử micro trước khi quay)
        readonly CheckBox sysAudio = new CheckBox(), micAudio = new CheckBox(), denoise = new CheckBox();
        readonly ComboBox micBox = new ComboBox();
        readonly LevelMeter sysMeter = new LevelMeter(), micMeter = new LevelMeter();
        readonly Timer meterTimer = new Timer();
        readonly ToolTip audioTips = new ToolTip();
        List<AudioCapture.Device> mics = new List<AudioCapture.Device>();
        AudioCapture sysMon, micMon;
        string micMonId;
        readonly Button go = new Button(), cancel = new Button();
        RecMode mode;
        bool started;

        public RecordOptionsForm(Tool tool) {
            this.tool = tool;
            float dpi;
            dpi = Ui.Dpi(); // không tạo handle sớm (OnHandleCreated cần dpi)
            Func<int, int> D = v => (int)Math.Round(v * dpi);
            Text = Lang.T("Quay màn hình", "Record screen");
            Icon = Ui.AppIcon("");
            Font = new Font("Segoe UI", 9.75f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            BackColor = Color.White;
            StartPosition = FormStartPosition.Manual;
            ClientSize = new Size(D(640), D(518));
            Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            Location = new Point(wa.X + (wa.Width - Width) / 2, wa.Y + (wa.Height - Height) / 2);

            int pad = D(18), w = ClientSize.Width - pad * 2;
            Controls.Add(Head(Lang.T("Quay vùng nào?", "What to record?"), pad, D(14), w));
            string[][] t = {
                new string[] { "", Lang.T("Vùng tự chọn", "Custom region"), Lang.T("Kéo chuột chọn 1 vùng trên màn hình", "Drag to select an area of the screen") },
                new string[] { "\uE7C4", Lang.T("Cửa sổ", "Window"), Lang.T("Bấm chọn 1 cửa sổ đang mở", "Click an open window") },
                new string[] { "", Lang.T("Toàn màn hình", "Full screen"), Lang.T("Cả màn hình, gồm cả taskbar", "The whole screen, including the taskbar") },
                new string[] { "", Lang.T("Trừ taskbar", "Without taskbar"), Lang.T("Cả màn hình, không quay thanh taskbar", "The whole screen, except the taskbar") },
            };
            int tw = (w - D(10) * 3) / 4;
            for (int i = 0; i < 4; i++) {
                int k = i;
                ChoiceTile c = new ChoiceTile();
                c.Glyph = t[i][0]; c.Title = t[i][1]; c.Sub = t[i][2];
                c.Bounds = new Rectangle(pad + i * (tw + D(10)), D(44), tw, D(104));
                c.MouseDown += delegate { SetMode(modes[k]); };
                tiles[i] = c;
                Controls.Add(c);
            }

            screenLabel.Bounds = new Rectangle(pad, D(162), w - D(170), D(24));
            screenLabel.Font = new Font(Font, FontStyle.Bold);
            screenLabel.UseMnemonic = false;
            Controls.Add(screenLabel);
            map.Bounds = new Rectangle(pad, D(188), w, D(130));
            Screen[] all = map.Screens;
            int no;
            map.Selected = int.TryParse(tool.Env.Get("REC_SCREEN", ""), out no) && no >= 1 && no <= all.Length
                ? no - 1 : Math.Max(0, Array.FindIndex(all, s => s.DeviceName == Screen.FromPoint(Cursor.Position).DeviceName));
            map.Changed += delegate {
                Screen sc = all[map.Selected];
                Rectangle r = mode == RecMode.Screen ? sc.Bounds : sc.WorkingArea;
                RegionFlash.Flash(r, Lang.T("Màn hình ", "Screen ") + (map.Selected + 1) + (mode == RecMode.WorkArea ? Lang.T(" (trừ taskbar)", " (without taskbar)") : ""));
            };
            Controls.Add(map);

            mouse.Text = Lang.T("Quay cả con trỏ chuột", "Record the mouse pointer");
            mouse.AutoSize = true;
            mouse.Location = new Point(pad, D(330));
            mouse.Checked = tool.Env.Bool("REC_MOUSE", true);
            Controls.Add(mouse);
            // Vòng sáng quanh chuột + hiệu ứng click (màu, kiểu, cỡ chỉnh ở Thiết lập > Quay video)
            ToolTip tips = new ToolTip();
            highlight.Text = Lang.T("Tô sáng chuột", "Highlight the pointer");
            highlight.AutoSize = true;
            highlight.Location = new Point(mouse.Left + mouse.PreferredSize.Width + D(22), D(330));
            highlight.Checked = tool.RecHighlight;
            tips.SetToolTip(highlight, Lang.T("Vòng màu vàng nhạt đi theo con trỏ trong video. Đổi màu / cỡ ở Thiết lập > Quay video",
                "A light-yellow circle follows the pointer in the video. Change color / size in Settings > Screen recording"));
            Controls.Add(highlight);
            clicks.Text = Lang.T("Hiệu ứng click", "Click effects");
            clicks.AutoSize = true;
            clicks.Location = new Point(highlight.Left + highlight.PreferredSize.Width + D(22), D(330));
            clicks.Checked = tool.RecClicks;
            tips.SetToolTip(clicks, Lang.T("Vòng sóng khi click: trái màu xanh, phải màu đỏ. Đổi kiểu / màu ở Thiết lập > Quay video",
                "A ripple when you click: blue for left, red for right. Change style / color in Settings > Screen recording"));
            Controls.Add(clicks);
            // Khoá 16:9 (chỉ cho Vùng tự chọn): vùng kéo ra luôn đúng 16:9, vd 1280 x 720
            ratio.Text = Lang.T("Khoá tỉ lệ 16:9", "Lock to 16:9");
            ratio.AutoSize = true;
            ratio.Location = new Point(pad + w - ratio.PreferredSize.Width, D(162));
            ratio.Checked = tool.RecLock169;
            tips.SetToolTip(ratio, Lang.T("Vùng kéo chọn luôn đúng tỉ lệ 16:9 (vd 1280 x 720), hợp để đăng YouTube / trình chiếu",
                "The selected area is always exactly 16:9 (e.g. 1280 x 720), good for YouTube / presentations"));
            Controls.Add(ratio);
            FormClosed += delegate { tips.Dispose(); };

            BuildAudio(pad, D);

            Label info = new Label();
            info.Bounds = new Rectangle(pad, D(430), w, D(36));
            info.ForeColor = Color.FromArgb(100, 104, 112);
            info.UseMnemonic = false;
            info.Text = tool.RecFps + Lang.T(" khung hình/giây", " fps")
                + (tool.RecCountdown > 0 ? Lang.F(" · đếm ngược {0} giây", " · {0}-second countdown", tool.RecCountdown) : "")
                + " · " + tool.RecKeysHint()
                + Lang.T(" · video lưu cùng chỗ với ảnh chụp", " · videos are saved with your screenshots");
            Controls.Add(info);

            go.Text = Lang.T("Bắt đầu quay", "Start recording");
            go.Image = Ui.Glyph("", Color.FromArgb(220, 38, 38), D(16));
            go.TextImageRelation = TextImageRelation.ImageBeforeText;
            go.Size = new Size(D(150), D(36));
            go.Location = new Point(ClientSize.Width - pad - D(150) - D(8) - D(90), D(470));
            go.Font = new Font(Font, FontStyle.Bold);
            go.Click += delegate { StartNow(); };
            cancel.Text = Lang.T("Huỷ", "Cancel");
            cancel.Size = new Size(D(90), D(36));
            cancel.Location = new Point(ClientSize.Width - pad - D(90), D(470));
            cancel.Click += delegate { Close(); };
            Controls.Add(go);
            Controls.Add(cancel);
            AcceptButton = go;
            CancelButton = cancel;

            SetMode(Tool.ParseMode(tool.Env.Get("REC_MODE", "workarea")));
        }

        // Hàng Âm thanh: [x] Âm thanh máy tính [mức]   [x] Micro [chọn micro] [mức]
        //                                                [x] Lọc tạp âm micro
        void BuildAudio(int pad, Func<int, int> D) {
            RecAudio pref = tool.RecAudioPrefs;
            int y = D(366);
            Controls.AddRange(new Control[] { sysAudio, sysMeter, micAudio, micBox, micMeter, denoise }); // gắn trước: PreferredSize đo theo font của hộp
            sysAudio.Text = Lang.T("Âm thanh máy tính", "Computer audio");
            sysAudio.AutoSize = true;
            sysAudio.Location = new Point(pad, y);
            sysAudio.Checked = pref.System;
            audioTips.SetToolTip(sysAudio, Lang.T("Ghi tiếng phát ra loa / tai nghe (video, nhạc, cuộc gọi...)", "Record what plays on your speakers / headphones (videos, music, calls...)"));
            sysMeter.Bounds = new Rectangle(sysAudio.Left + sysAudio.PreferredSize.Width + D(4), y + D(6), D(48), D(8));
            micAudio.Text = Lang.T("Micro", "Microphone");
            micAudio.AutoSize = true;
            micAudio.Location = new Point(sysMeter.Right + D(22), y);
            micAudio.Checked = pref.Mic;
            audioTips.SetToolTip(micAudio, Lang.T("Ghi giọng nói qua micro. Thanh bên cạnh nhảy khi có tiếng = micro đang nhận", "Record your voice. The bar next to it moves when you speak = the microphone works"));
            string defId;
            mics = AudioCapture.Mics(out defId);
            AudioCapture.Device def = mics.FirstOrDefault(m => m.Id == defId);
            micBox.DropDownStyle = ComboBoxStyle.DropDownList;
            micBox.Items.Add(Lang.T("Mặc định của Windows", "Windows default") + (def != null && def.Name != "" ? " (" + def.Name + ")" : ""));
            foreach (AudioCapture.Device m in mics) micBox.Items.Add(m.Name == "" ? m.Id : m.Name);
            int sel = mics.FindIndex(m => m.Id == pref.MicId);
            micBox.SelectedIndex = pref.MicId == "" || sel < 0 ? 0 : sel + 1;
            micBox.Bounds = new Rectangle(micAudio.Left + micAudio.PreferredSize.Width + D(2), y - D(3), D(200), D(24));
            micBox.DropDownWidth = D(320);
            micMeter.Bounds = new Rectangle(micBox.Right + D(8), y + D(6), D(48), D(8));
            denoise.Text = Lang.T("Lọc tạp âm micro", "Reduce microphone noise");
            denoise.AutoSize = true;
            denoise.Location = new Point(micAudio.Left, y + D(30));
            denoise.Checked = pref.Denoise;
            audioTips.SetToolTip(denoise, Lang.T("Giảm tiếng ồn nền (quạt, tiếng xì) và tiếng ù tần số thấp của micro khi lưu video",
                "Reduce background noise (fans, hiss) and low rumble from the microphone when the video is saved"));
            sysAudio.CheckedChanged += delegate { UpdateMonitors(); };
            micAudio.CheckedChanged += delegate { UpdateMonitors(); };
            micBox.SelectedIndexChanged += delegate { UpdateMonitors(); };
            meterTimer.Interval = 50;
            meterTimer.Tick += delegate {
                Meter(sysMon, sysMeter, sysAudio);
                Meter(micMon, micMeter, micAudio);
            };
            Shown += delegate { UpdateMonitors(); meterTimer.Start(); };
            FormClosed += delegate {
                meterTimer.Stop();
                meterTimer.Dispose();
                audioTips.Dispose();
                StopMonitor(sysMon);
                StopMonitor(micMon);
                sysMon = micMon = null;
            };
        }

        string MicId() { return micBox.SelectedIndex <= 0 || micBox.SelectedIndex > mics.Count ? "" : mics[micBox.SelectedIndex - 1].Id; }

        // Dừng đo ở luồng nền (đóng thiết bị có thể mất 1 chút)
        static void StopMonitor(AudioCapture c) {
            if (c == null) return;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate { try { c.Dispose(); } catch { } });
        }

        // Đo mức âm của nguồn đang chọn (để thử: nói vào micro / bật nhạc => thanh nhảy)
        void UpdateMonitors() {
            if (IsDisposed) return;
            if (!sysAudio.Checked && sysMon != null) { StopMonitor(sysMon); sysMon = null; }
            if (sysAudio.Checked && sysMon == null) { sysMon = new AudioCapture(true, null); sysMon.StartAsync(null); }
            string id = MicId();
            if (micMon != null && (!micAudio.Checked || micMonId != id)) { StopMonitor(micMon); micMon = null; }
            if (micAudio.Checked && micMon == null) { micMon = new AudioCapture(false, id); micMon.StartAsync(null); micMonId = id; }
            micBox.Enabled = denoise.Enabled = micAudio.Checked;
            sysMeter.Enabled = sysAudio.Checked;
            micMeter.Enabled = micAudio.Checked;
        }

        void Meter(AudioCapture c, LevelMeter m, CheckBox owner) {
            if (c == null) return;
            bool failed = c.Error != null;
            if (failed != m.Failed) {
                m.Failed = failed;
                m.Invalidate();
                audioTips.SetToolTip(m, failed ? Lang.T("Không mở được: ", "Could not open: ") + c.Error : "");
            }
            if (!failed) m.Push(c.TakePeak());
        }

        Label Head(string text, int x, int y, int w) {
            Label l = new Label();
            l.Text = text;
            l.Font = new Font("Segoe UI Semibold", 11.5f);
            l.Bounds = new Rectangle(x, y, w, (int)(26 * Font.Height / 17f));
            l.UseMnemonic = false;
            return l;
        }

        void SetMode(RecMode m) {
            mode = m;
            for (int i = 0; i < tiles.Length; i++) { tiles[i].Selected = modes[i] == m; tiles[i].Invalidate(); }
            bool full = m == RecMode.Screen || m == RecMode.WorkArea;
            ratio.Visible = m == RecMode.Region;
            // Có ô Khoá 16:9 thì chừa chỗ bên phải, không thì dòng chữ dùng hết bề ngang
            screenLabel.Width = ratio.Visible ? ratio.Left - screenLabel.Left - 8 : ClientSize.Width - screenLabel.Left * 2;
            map.Enabled = full;
            screenLabel.ForeColor = full ? Color.FromArgb(32, 32, 36) : Color.FromArgb(160, 160, 166);
            screenLabel.Text = full
                ? (map.Screens.Length > 1 ? Lang.T("Màn hình nào?  (bấm để chọn)", "Which screen?  (click to select)") : Lang.T("Màn hình", "Screen"))
                : m == RecMode.Window ? Lang.T("Màn hình  –  không cần chọn, bấm Bắt đầu quay rồi bấm vào cửa sổ cần quay",
                    "Screen  –  not needed: click Start recording, then click the window to record")
                : Lang.T("Màn hình  –  không cần chọn, bấm Bắt đầu quay rồi kéo chọn vùng",
                    "Screen  –  not needed: click Start recording, then drag to select");
            go.Focus();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys k) {
            if (k == Keys.D1 || k == Keys.NumPad1) { SetMode(RecMode.Region); return true; }
            if (k == Keys.D2 || k == Keys.NumPad2) { SetMode(RecMode.Window); return true; }
            if (k == Keys.D3 || k == Keys.NumPad3) { SetMode(RecMode.Screen); return true; }
            if (k == Keys.D4 || k == Keys.NumPad4) { SetMode(RecMode.WorkArea); return true; }
            return base.ProcessCmdKey(ref msg, k);
        }

        public void StartNow() {
            if (started) return;
            started = true;
            RecMode m = mode;
            int scr = map.Selected + 1;
            bool mo = mouse.Checked, hi = highlight.Checked, cl = clicks.Checked, lk = ratio.Checked;
            RecAudio a = new RecAudio();
            a.System = sysAudio.Checked;
            a.Mic = micAudio.Checked;
            a.Denoise = denoise.Checked;
            a.MicId = MicId();
            Close();
            tool.Safe(delegate { tool.BeginRecord(m, scr, mo, hi, cl, lk, a); });
        }
    }

    // Số đếm ngược to ở giữa vùng quay
    public class CountdownForm : Form {
        readonly Timer timer = new Timer();
        readonly Action done;
        int n;

        public CountdownForm(Rectangle area, int seconds, Action done) {
            this.done = done;
            n = seconds;
            float dpi;
            dpi = Ui.Dpi(); // không tạo handle sớm (OnHandleCreated cần dpi)
            int size = (int)(150 * dpi);
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Color.FromArgb(28, 28, 34);
            Opacity = 0.88;
            Bounds = new Rectangle(area.X + (area.Width - size) / 2, area.Y + (area.Height - size) / 2, size, size);
            using (GraphicsPath p = new GraphicsPath()) {
                p.AddEllipse(0, 0, size, size);
                Region = new Region(p);
            }
            timer.Interval = 1000;
            timer.Tick += delegate {
                n--;
                if (n > 0) { Invalidate(); return; }
                timer.Stop();
                Close();
                done();
            };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams {
            get {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 | 0x80 | 0x20; // NOACTIVATE | TOOLWINDOW | TRANSPARENT (click xuyên qua)
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Win.ExcludeFromCapture(Handle); }
        protected override void OnShown(EventArgs e) { base.OnShown(e); timer.Start(); }

        public void Cancel() { timer.Stop(); Close(); }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using (Font f = new Font("Segoe UI Semibold", Height * 0.42f, GraphicsUnit.Pixel))
            using (Font s = new Font("Segoe UI", Height * 0.09f, GraphicsUnit.Pixel))
            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center }) {
                g.DrawString(n.ToString(), f, Brushes.White, new RectangleF(0, -Height * 0.06f, Width, Height), sf);
                using (SolidBrush b = new SolidBrush(Color.FromArgb(200, 200, 206)))
                    g.DrawString(Lang.T("chuẩn bị quay", "get ready"), s, b, new RectangleF(0, Height * 0.62f, Width, Height * 0.2f), sf);
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e) { timer.Dispose(); base.OnFormClosed(e); }
    }

    // Thanh nhỏ khi đang quay: chấm đỏ + thời gian + Phóng to / Tạm dừng / Dừng & lưu / Huỷ, mỗi nút ghi luôn phím tắt
    // (nhìn là biết bấm phím gì). Không bị quay vào video, kéo nền thanh để di chuyển
    public class RecordBar : Form {
        readonly Tool tool;
        readonly GlyphButton zoom = new GlyphButton(), pause = new GlyphButton(), stop = new GlyphButton(), cancel = new GlyphButton();
        readonly Font labelFont = new Font("Segoe UI Semibold", 9.5f), keyFont = new Font("Segoe UI", 8.5f);
        readonly ToolTip tip = new ToolTip();
        readonly Timer timer = new Timer();
        readonly float dpi;
        readonly Rectangle area;
        readonly bool region;
        readonly int timeW;
        bool blink, dragging, placed, asking;
        Point dragFrom;

        public RecordBar(Tool tool, Rectangle area, bool region) {
            this.tool = tool;
            this.area = area;
            this.region = region;
            dpi = Ui.Dpi(); // không tạo handle sớm (OnHandleCreated cần dpi)
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Color.FromArgb(30, 30, 36);
            Font = new Font("Segoe UI Semibold", 11f);
            // Vẽ lại mỗi 0,5 giây (chấm đỏ nhấp nháy, thời gian) => phải vẽ qua bộ đệm, không thì cả thanh chớp nền liên tục
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            foreach (GlyphButton gb in Buttons) {
                gb.IconScale = 0.46f;
                gb.LabelFont = labelFont;
                gb.KeyFont = keyFont;
                Controls.Add(gb);
            }
            stop.Glyph = "";
            stop.GlyphColor = Color.FromArgb(255, 92, 92);
            cancel.Glyph = "";
            cancel.GlyphColor = Color.FromArgb(200, 200, 206);
            zoom.Glyph = "\uE71E";
            zoom.Click += delegate { tool.Safe(tool.ToggleZoom); };
            pause.Click += delegate { tool.Safe(tool.TogglePause); };
            stop.Click += delegate { tool.Safe(tool.StopRecord); };
            cancel.Click += delegate { tool.Safe(AskCancel); };
            timeW = TextRenderer.MeasureText("00:00:00", Font).Width;
            UpdateState();

            timer.Interval = 500;
            timer.Tick += delegate {
                blink = !blink;
                // Đang lưu: chữ "Đang lưu video..." đứng yên => không cần vẽ lại
                if (!tool.IsRecSaving) Invalidate(new Rectangle(0, 0, zoom.Left, Height));
                tool.Safe(tool.RecTick);
            };
        }

        GlyphButton[] Buttons { get { return new GlyphButton[] { zoom, pause, stop, cancel }; } }

        int D(int v) { return (int)Math.Round(v * dpi); }

        string Key(string k) { return tool.Env == null ? "" : tool.Env.Get(k, ""); }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams {
            get {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 | 0x80; // NOACTIVATE (bấm nút không lấy focus của app đang quay) | TOOLWINDOW
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e) {
            base.OnHandleCreated(e);
            Win.ExcludeFromCapture(Handle);
            SetShape();
        }

        void SetShape() {
            using (GraphicsPath p = Ui.Round(new Rectangle(0, 0, Width, Height), D(10))) Region = new Region(p);
        }

        protected override void OnShown(EventArgs e) { base.OnShown(e); timer.Start(); }

        // Phím Huỷ / nút Huỷ: hỏi lại trước khi bỏ video (mặc định = Không, lỡ bấm Enter cũng không mất video)
        public void AskCancel() {
            if (asking || tool.IsRecSaving || !tool.IsRecording) return;
            asking = true;
            try {
                if (MessageBox.Show(this, Lang.T("Huỷ video đang quay (không lưu)?", "Discard the current recording (not saved)?"), Lang.T("Quay màn hình", "Record screen"),
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                    tool.CancelRecord();
            } finally { asking = false; }
        }

        public void UpdateState() {
            bool saving = tool.IsRecSaving, paused = tool.IsRecPaused;
            foreach (GlyphButton gb in Buttons) gb.Visible = !saving;
            zoom.Checked = tool.IsZooming;
            zoom.Label = Lang.T("Phóng to", "Zoom");
            zoom.KeyText = Key("LIVEZOOM_HOTKEY");
            pause.Glyph = paused ? "" : "";
            pause.GlyphColor = paused ? Color.FromArgb(255, 92, 92) : Color.White;
            pause.Label = paused ? Lang.T("Quay tiếp", "Resume") : Lang.T("Tạm dừng", "Pause");
            pause.KeyText = Key("REC_PAUSE_HOTKEY");
            stop.Label = Lang.T("Dừng & lưu", "Stop & save");
            stop.KeyText = Key("REC_STOP_HOTKEY") != "" ? Key("REC_STOP_HOTKEY") : tool.RecHotkey;
            cancel.Label = Lang.T("Huỷ", "Cancel");
            cancel.KeyText = Key("REC_CANCEL_HOTKEY");
            tip.SetToolTip(zoom, Lang.T("Phóng to quanh con trỏ (có trong video). Đang phóng to: Ctrl+↑ / ↓ đổi mức, vẫn bấm / gõ bình thường",
                "Zoom in around the pointer (shows in the video). While zoomed: Ctrl+Up / Down changes the level, click / type as usual"));
            tip.SetToolTip(pause, paused ? Lang.T("Quay tiếp", "Resume") : Lang.T("Tạm dừng (bấm lại phím đó để quay tiếp)", "Pause (press the same key again to resume)"));
            tip.SetToolTip(stop, Lang.T("Dừng và lưu video", "Stop and save the video") + (tool.RecHotkey == "" || tool.RecHotkey == stop.KeyText ? "" : Lang.F(" (hoặc {0})", " (or {0})", tool.RecHotkey)));
            tip.SetToolTip(cancel, Lang.T("Huỷ, không lưu (có hỏi lại)", "Cancel without saving (asks first)"));
            Relayout(saving);
            foreach (GlyphButton gb in Buttons) gb.Invalidate();
            Invalidate();
        }

        // Xếp nút theo chữ đang hiện (Tạm dừng / Quay tiếp...); lần đầu: đặt thanh ngay dưới / trên vùng quay (vùng tự chọn)
        // hoặc giữa mép trên màn hình (toàn màn hình)
        void Relayout(bool saving) {
            int h = D(44), b = D(34), y = (h - b) / 2;
            int x = D(34) + (saving ? TextRenderer.MeasureText(Lang.T("Đang lưu video...", "Saving video..."), Font).Width : timeW) + D(12);
            if (!saving)
                foreach (GlyphButton gb in Buttons) {
                    int w = gb.PreferredWidth(b);
                    gb.Bounds = new Rectangle(x, y, w, b);
                    x += w + D(4);
                }
            Size = new Size(x + D(6), h);
            Rectangle wa = Screen.FromRectangle(area).WorkingArea;
            if (!placed) {
                placed = true;
                int bx = area.X + (area.Width - Width) / 2, by;
                if (region) {
                    by = area.Bottom + D(10);
                    if (by + Height > wa.Bottom) by = area.Top - Height - D(10);
                    if (by < wa.Top) by = area.Top + D(10);
                } else by = wa.Top + D(8);
                Location = new Point(bx, by);
            }
            Location = new Point(Math.Max(wa.Left, Math.Min(wa.Right - Width, Left)), Math.Max(wa.Top, Math.Min(wa.Bottom - Height, Top)));
            if (IsHandleCreated) SetShape();
        }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.Clear(BackColor); // AllPaintingInWmPaint: tự tô nền
            g.SmoothingMode = SmoothingMode.AntiAlias;
            bool saving = tool.IsRecSaving, paused = tool.IsRecPaused;
            int r = D(12), cy = Height / 2;
            Color dot = saving ? Color.FromArgb(120, 170, 255) : paused ? Color.FromArgb(240, 180, 40) : blink ? Color.FromArgb(232, 40, 40) : Color.FromArgb(120, 30, 30);
            using (SolidBrush b = new SolidBrush(dot)) g.FillEllipse(b, D(14), cy - r / 2, r, r);
            string t = saving ? Lang.T("Đang lưu video...", "Saving video...") : FormatTime(tool.RecElapsed);
            TextRenderer.DrawText(g, t, Font, new Rectangle(D(34), 0, (saving ? Width : zoom.Left) - D(36), Height), paused ? Color.FromArgb(240, 180, 40) : Color.White,
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        static string FormatTime(TimeSpan t) {
            return (t.TotalHours >= 1 ? ((int)t.TotalHours) + ":" : "") + t.Minutes.ToString("00") + ":" + t.Seconds.ToString("00");
        }

        // Kéo nền thanh để di chuyển
        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            dragging = true;
            dragFrom = e.Location;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);
            Cursor = Cursors.SizeAll;
            if (dragging) Location = new Point(Left + e.X - dragFrom.X, Top + e.Y - dragFrom.Y);
        }

        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); dragging = false; Capture = false; }

        protected override void OnFormClosed(FormClosedEventArgs e) {
            timer.Dispose();
            tip.Dispose();
            labelFont.Dispose();
            keyFont.Dispose();
            base.OnFormClosed(e);
        }
    }

    // Viền đỏ quanh vùng đang quay (nằm ngoài vùng nên không vào video), click xuyên qua được
    public class RecBorder : Form {
        public RecBorder(Rectangle area) {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Color.Magenta;
            TransparencyKey = Color.Magenta;
            Rectangle b = area;
            b.Inflate(3, 3);
            Bounds = b;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams {
            get {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 | 0x80 | 0x20 | 0x80000; // NOACTIVATE | TOOLWINDOW | TRANSPARENT | LAYERED
                return cp;
            }
        }

        // Quay vùng phủ kín cả màn hình => viền cũng phủ kín: không để Windows coi là app toàn màn hình (taskbar bị che)
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Win.ExcludeFromCapture(Handle); Win.NotFullscreen(Handle); }
        protected override void OnHandleDestroyed(EventArgs e) { Win.AllowFullscreen(Handle); base.OnHandleDestroyed(e); }

        protected override void OnPaint(PaintEventArgs e) {
            using (Pen p = new Pen(Color.FromArgb(232, 40, 40), 2)) e.Graphics.DrawRectangle(p, 1, 1, Width - 3, Height - 3);
        }
    }
}
