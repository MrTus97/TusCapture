using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TusCapture {

    // Xử lý ảnh cho hình vẽ: làm mờ vùng, chụp màn hình làm nền cho vùng mờ trên màn hình
    public static class ImageFx {
        const int Down = 8; // thu nhỏ 8 lần rồi làm mờ thêm => chữ bên dưới không đọc được

        // Ảnh đã làm mờ của vùng r (toạ độ trong src). clip = phần của r nằm trong ảnh (ảnh trả về có đúng kích thước clip)
        public static Bitmap Blur(Image src, Rectangle r, out Rectangle clip) {
            clip = Rectangle.Intersect(r, new Rectangle(0, 0, src.Width, src.Height));
            if (clip.Width < 1 || clip.Height < 1) return null;
            int sw = Math.Max(1, (clip.Width + Down - 1) / Down), sh = Math.Max(1, (clip.Height + Down - 1) / Down);
            using (Bitmap small = new Bitmap(sw, sh, PixelFormat.Format32bppArgb))
            using (ImageAttributes ia = new ImageAttributes()) {
                ia.SetWrapMode(WrapMode.TileFlipXY); // mép vùng không bị nhạt dần
                using (Graphics g = Graphics.FromImage(small)) {
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(src, new Rectangle(0, 0, sw, sh), clip.X, clip.Y, clip.Width, clip.Height, GraphicsUnit.Pixel, ia);
                }
                BoxBlur(small);
                BoxBlur(small);
                Bitmap b = new Bitmap(clip.Width, clip.Height, PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(b)) {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(small, new Rectangle(0, 0, clip.Width, clip.Height), 0, 0, sw, sh, GraphicsUnit.Pixel, ia);
                }
                return b;
            }
        }

        // Làm mờ 3x3 (ngang rồi dọc) trên ảnh nhỏ
        static void BoxBlur(Bitmap b) {
            int w = b.Width, h = b.Height;
            if (w < 2 && h < 2) return;
            BitmapData d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try {
                int[] px = new int[w * h], tmp = new int[w * h];
                Marshal.Copy(d.Scan0, px, 0, px.Length);
                Pass(px, tmp, w, h, true);
                Pass(tmp, px, w, h, false);
                Marshal.Copy(px, 0, d.Scan0, px.Length);
            } finally { b.UnlockBits(d); }
        }

        static void Pass(int[] src, int[] dst, int w, int h, bool horiz) {
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++) {
                    int a = 0, r = 0, g = 0, bl = 0, n = 0;
                    for (int k = -1; k <= 1; k++) {
                        int xx = horiz ? x + k : x, yy = horiz ? y : y + k;
                        if (xx < 0 || yy < 0 || xx >= w || yy >= h) continue;
                        int c = src[yy * w + xx];
                        a += (c >> 24) & 255; r += (c >> 16) & 255; g += (c >> 8) & 255; bl += c & 255; n++;
                    }
                    dst[y * w + x] = ((a / n) << 24) | ((r / n) << 16) | ((g / n) << 8) | (bl / n);
                }
        }

        [DllImport("dwmapi.dll")] static extern int DwmFlush();

        // Chờ Windows vẽ xong lên màn hình (vd vừa ẩn khung chọn của hình) rồi mới chụp
        public static void FlushScreen() {
            try { DwmFlush(); DwmFlush(); } catch { }
        }

        // Chụp vùng r của màn hình (toạ độ màn hình ảo). Cửa sổ ExcludeFromCapture (thanh công cụ...) không có trong ảnh
        public static Bitmap CaptureScreen(Rectangle r) {
            Bitmap b = new Bitmap(Math.Max(1, r.Width), Math.Max(1, r.Height), PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(b)) {
                try { g.CopyFromScreen(r.Location, Point.Empty, r.Size); } catch { }
            }
            return b;
        }

        // Cắt vùng r (toạ độ màn hình) từ ảnh src đặt tại at; cropAt = toạ độ màn hình của ảnh cắt ra. null = không giao nhau
        public static Bitmap Crop(Image src, Point at, Rectangle r, out Point cropAt) {
            Rectangle s = Rectangle.Intersect(new Rectangle(r.X - at.X, r.Y - at.Y, r.Width, r.Height), new Rectangle(0, 0, src.Width, src.Height));
            cropAt = new Point(s.X + at.X, s.Y + at.Y);
            if (s.Width < 1 || s.Height < 1) return null;
            Bitmap b = new Bitmap(s.Width, s.Height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(b)) {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.DrawImage(src, new Rectangle(0, 0, s.Width, s.Height), s, GraphicsUnit.Pixel);
            }
            return b;
        }
    }

    // Ô nhập chữ ngay tại chỗ bấm, dùng chung cho vẽ lên ảnh và vẽ lên màn hình:
    // Enter = xong, Shift+Enter = xuống dòng, Esc = huỷ, bấm ra chỗ khác = xong
    public class TextPrompt : Form {
        readonly TextBox box = new TextBox();
        readonly Action<string> done;
        readonly bool exclude;
        bool finished;

        TextPrompt(Point at, Font font, Color color, string text, bool excludeFromCapture, Action<string> done) {
            this.done = done;
            exclude = excludeFromCapture;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            BackColor = Ui.Accent; // viền 1px quanh ô nhập
            Padding = new Padding(1);
            box.BorderStyle = BorderStyle.None;
            box.Multiline = true;
            box.WordWrap = false;
            box.AcceptsReturn = false;
            box.Font = font;
            box.ForeColor = color;
            // Chữ màu sáng (trắng, vàng...) => nền tối để còn đọc được khi gõ
            box.BackColor = color.GetBrightness() > 0.7f ? Color.FromArgb(45, 45, 50) : Color.White;
            box.Text = text ?? "";
            box.Dock = DockStyle.Fill;
            Controls.Add(box);
            box.TextChanged += delegate { Fit(); };
            Location = new Point(at.X - 3, at.Y - 2);
            Fit();
        }

        // Mở ô nhập; done(chữ) khi xong, done(null) khi huỷ / để trống
        public static void Open(Point at, Font font, Color color, string text, bool excludeFromCapture, Action<string> done) {
            new TextPrompt(at, font, color, text, excludeFromCapture, done).Show();
        }

        // Ô nhập nở theo chữ đang gõ (không tràn ra ngoài màn hình)
        void Fit() {
            string[] lines = box.Text.Split('\n');
            int w = box.Font.Height * 2;
            foreach (string l in lines) w = Math.Max(w, TextRenderer.MeasureText(l.TrimEnd('\r') + "WW", box.Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPrefix).Width);
            int h = lines.Length * box.Font.Height + 6;
            Rectangle wa = Screen.FromPoint(Location).WorkingArea;
            ClientSize = new Size(Math.Min(w + 2, Math.Max(40, wa.Right - Left)), Math.Min(h + 2, Math.Max(20, wa.Bottom - Top)));
        }

        protected override void OnHandleCreated(EventArgs e) {
            base.OnHandleCreated(e);
            if (exclude) Win.ExcludeFromCapture(Handle);
        }

        protected override void OnShown(EventArgs e) {
            base.OnShown(e);
            Win.ForceForeground(Handle);
            Activate();
            box.Focus();
            box.SelectionStart = box.TextLength;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys k) {
            if (k == Keys.Enter) { Finish(true); return true; }
            if (k == (Keys.Shift | Keys.Enter)) { box.SelectedText = "\r\n"; return true; }
            if (k == Keys.Escape) { Finish(false); return true; }
            return base.ProcessCmdKey(ref msg, k);
        }

        // Bấm ra chỗ khác => lấy chữ đã gõ
        protected override void OnDeactivate(EventArgs e) {
            base.OnDeactivate(e);
            if (!finished) BeginInvoke((Action)delegate { Finish(true); });
        }

        void Finish(bool ok) {
            if (finished) return;
            finished = true;
            string t = ok ? box.Text.TrimEnd('\r', '\n') : null;
            if (t != null && t.Trim().Length == 0) t = null;
            Close();
            done(t);
        }

        // Font do người gọi tạo riêng cho ô nhập => ô nhập đóng thì giải phóng
        protected override void Dispose(bool disposing) {
            Font f = box.Font;
            base.Dispose(disposing);
            if (disposing && f != null) f.Dispose();
        }
    }
}
