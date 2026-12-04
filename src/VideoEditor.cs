using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace TusCapture {

    // Windows Media Player nhúng (ActiveX), điều khiển qua dynamic => không cần file interop
    public class WmpHost : AxHost {
        public WmpHost() : base("6bf52a52-394a-11d3-b153-00c04f79faa6") { }
        public object Ocx { get { return GetOcx(); } }
    }

    // 1 đoạn đã đánh dấu trên video: Speed = 0 => cắt bỏ, 2 / 4 / 8 / 16 => tua nhanh
    public class VMark {
        public double A, B, Speed;
        public VMark Clone() { return (VMark)MemberwiseClone(); }
    }

    // Màu vùng sửa video: nền tối (giống khung xem ảnh và các phần mềm dựng phim)
    public static class VTheme {
        public static readonly Color View = Color.FromArgb(45, 45, 48);      // nền khung video (= nền khung ảnh)
        public static readonly Color Panel = Color.FromArgb(32, 32, 36);     // thanh phát / timeline
        public static readonly Color Ruler = Color.FromArgb(40, 40, 45);     // thước thời gian
        public static readonly Color Track = Color.FromArgb(22, 22, 25);     // nền dải ảnh thu nhỏ
        public static readonly Color Gap = Color.FromArgb(20, 20, 23);       // dải kéo đổi chiều cao timeline
        public static readonly Color Line = Color.FromArgb(58, 58, 64);
        public static readonly Color Text = Color.FromArgb(232, 232, 236);
        public static readonly Color Dim = Color.FromArgb(150, 150, 160);
        public static readonly Color Hover = Color.FromArgb(56, 56, 63);
        public static readonly Color Down = Color.FromArgb(72, 72, 80);
        public static readonly Color Head = Color.FromArgb(64, 156, 255);    // đầu phát
        public static readonly Color Pop = Color.FromArgb(38, 38, 43);       // nền bảng nổi (phím tắt, nút zoom)
    }

    // Thanh thời gian: thước + ảnh thu nhỏ + đoạn cắt / tua nhanh + đoạn đang chọn + đầu phát + thanh cuộn khi phóng to
    public class Timeline : Control {
        public VideoEditor Ed;
        public double Duration = 1, ViewStart, ViewSpan = 1, Playhead, Fps = 15;
        public double SelA = -1, SelB = -1;
        public List<VMark> Marks = new List<VMark>();
        public List<Image> Thumbs = new List<Image>();
        public double ThumbStep = 1;
        public Action ViewChanged;   // vùng đang xem đổi (phóng to / cuộn) => cập nhật thanh trượt zoom
        readonly float dpi;
        enum Drag { None, Pending, Range, EdgeA, EdgeB, Scrub, Pan }
        Drag drag;
        int downX, panGrab;
        double downT, hoverT = -1;
        bool hoverScroll;

        public static readonly Color CutColor = Color.FromArgb(232, 64, 64);
        public static readonly Color SpeedColor = Color.FromArgb(140, 110, 255);
        public static readonly Color SelColor = Color.FromArgb(255, 196, 40);

        public Timeline(float dpi) {
            this.dpi = dpi;
            SetStyle(ControlStyles.Selectable | ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            TabStop = true;
            BackColor = VTheme.Panel;
            Font = new Font("Segoe UI", 8.5f);
        }

        public bool HasSel { get { return SelA >= 0 && SelB > SelA + 0.0005; } }
        int D(float v) { return (int)Math.Round(v * dpi); }
        int Pad { get { return D(14); } }
        int RulerH { get { return D(24); } }
        int ScrollH { get { return D(12); } }
        int TrackTop { get { return RulerH + D(6); } }
        int TrackBottom { get { return Height - ScrollH; } }
        int Usable { get { return Math.Max(1, Width - 2 * Pad); } }
        bool Zoomed { get { return ViewSpan < Duration - 1e-6; } }

        public float X(double t) { return Pad + (float)((t - ViewStart) / ViewSpan * Usable); }
        public double T(int x) { return Math.Max(0, Math.Min(Duration, ViewStart + (x - Pad) / (double)Usable * ViewSpan)); }

        void Changed() {
            Invalidate();
            if (ViewChanged != null) ViewChanged();
        }

        public void Fit() { ViewStart = 0; ViewSpan = Math.Max(0.05, Duration); Changed(); }

        // Vùng xem ngắn nhất khi phóng to: khoảng 20 khung hình, ít nhất 0.5 giây
        public double MinSpan { get { return Math.Min(Duration, Math.Max(0.5, 20.0 / Math.Max(1, Fps))); } }

        // Phóng to / thu nhỏ quanh thời điểm at
        public void Zoom(double factor, double at) { SetSpan(ViewSpan * factor, at); }

        // Đổi độ dài vùng xem, thời điểm at giữ nguyên chỗ trên màn hình
        public void SetSpan(double span, double at) {
            span = Math.Max(MinSpan, Math.Min(Duration, span));
            double rel = (at - ViewStart) / ViewSpan;
            ViewSpan = span;
            ViewStart = at - rel * span;
            ClampView();
            Changed();
        }

        // Điểm giữ nguyên khi phóng to bằng nút / phím: đầu phát nếu đang thấy, không thì giữa vùng xem
        public double ZoomCenter { get { return Playhead >= ViewStart && Playhead <= ViewStart + ViewSpan ? Playhead : ViewStart + ViewSpan / 2; } }

        // Mức phóng to 0 (cả video) .. 1 (gần nhất), theo thang log => kéo thanh trượt đều tay
        public double ZoomLevel {
            get {
                double max = Math.Log(Math.Max(1.0001, Duration / Math.Max(0.001, MinSpan)));
                return Math.Max(0, Math.Min(1, Math.Log(Math.Max(1, Duration / ViewSpan)) / max));
            }
        }

        public void SetZoomLevel(double z) {
            z = Math.Max(0, Math.Min(1, z));
            SetSpan(Duration * Math.Pow(Math.Max(0.001, MinSpan) / Math.Max(0.001, Duration), z), ZoomCenter);
        }

        void ClampView() {
            if (ViewSpan >= Duration) { ViewStart = 0; ViewSpan = Math.Max(0.05, Duration); return; }
            ViewStart = Math.Max(0, Math.Min(Duration - ViewSpan, ViewStart));
        }

        public void EnsureVisible(double t) {
            if (t < ViewStart) ViewStart = t - ViewSpan * 0.1;
            else if (t > ViewStart + ViewSpan) ViewStart = t - ViewSpan * 0.9;
            else return;
            ClampView();
            if (ViewChanged != null) ViewChanged();
        }

        // "01:23.45" (frac) / "01:23"; trên 1 giờ: "1:01:23"
        public static string Fmt(double t, bool frac) {
            long cs = (long)Math.Floor(Math.Max(0, t) * 100 + 0.0001);
            long sec = cs / 100, m = sec / 60, h = m / 60;
            string r = (h > 0 ? h + ":" + (m % 60).ToString("00") : m.ToString("00")) + ":" + (sec % 60).ToString("00");
            return frac ? r + "." + (cs % 100).ToString("00") : r;
        }

        // Độ dài ngắn gọn: "3.2s" / "1:05"
        public static string Dur(double s) {
            if (s < 60) return s.ToString(s < 10 ? "0.0" : "0", CultureInfo.InvariantCulture) + "s";
            return Fmt(s, false).TrimStart('0').TrimStart(':');
        }

        double TickStep() {
            double[] steps = { 0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1800, 3600 };
            double pxPerSec = Usable / ViewSpan;
            foreach (double s in steps) if (s * pxPerSec >= 84 * dpi) return s;
            return 7200;
        }

        Rectangle ScrollTrack() { return new Rectangle(Pad, TrackBottom + (ScrollH - D(6)) / 2 + D(1), Usable, D(6)); }

        Rectangle ScrollThumb() {
            Rectangle tr = ScrollTrack();
            int w = Math.Max(D(28), (int)(ViewSpan / Math.Max(0.001, Duration) * tr.Width));
            int x = tr.X + (int)(ViewStart / Math.Max(0.001, Duration) * tr.Width);
            x = Math.Max(tr.X, Math.Min(tr.Right - w, x));
            return new Rectangle(x, tr.Y, Math.Min(w, tr.Width), tr.Height);
        }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            int top = TrackTop, sh = TrackBottom - top;

            // Thước thời gian
            using (SolidBrush b = new SolidBrush(VTheme.Ruler)) g.FillRectangle(b, 0, 0, Width, RulerH);
            using (Pen p = new Pen(VTheme.Line)) g.DrawLine(p, 0, RulerH - 1, Width, RulerH - 1);
            double step = TickStep();
            using (Pen major = new Pen(Color.FromArgb(118, 118, 128)))
            using (Pen minor = new Pen(Color.FromArgb(78, 78, 86))) {
                for (double t = Math.Floor(ViewStart / step) * step; t <= ViewStart + ViewSpan + step; t += step) {
                    float x = X(t);
                    if (x >= Pad - 0.5f && x <= Pad + Usable + 0.5f) {
                        g.DrawLine(major, x, RulerH - D(9), x, RulerH - 1);
                        string lb = Fmt(t, step < 1);
                        if (x + D(3) + TextRenderer.MeasureText(lb, Font).Width <= Width) // nhãn cuối không bị cắt ở mép phải
                            TextRenderer.DrawText(g, lb, Font, new Point((int)x + D(3), D(3)), VTheme.Dim, TextFormatFlags.NoPrefix);
                    }
                    float xm = X(t + step / 2);
                    if (xm >= Pad && xm <= Pad + Usable) g.DrawLine(minor, xm, RulerH - D(5), xm, RulerH - 1);
                }
            }
            if (sh < 4) { DrawPlayhead(g, top); return; }
            Rectangle strip = new Rectangle(Pad, top, Usable, sh);

            // Ảnh thu nhỏ
            using (SolidBrush b = new SolidBrush(VTheme.Track)) g.FillRectangle(b, strip);
            g.SetClip(strip);
            if (Thumbs.Count > 0 && Thumbs[0] != null) {
                Image t0 = Thumbs[0];
                int tw = Math.Max(8, t0.Width * sh / Math.Max(1, t0.Height));
                g.InterpolationMode = InterpolationMode.Bilinear;
                int xEnd = (int)Math.Min(X(Duration), strip.Right);
                for (int x = (int)Math.Max(strip.Left, X(0)); x < xEnd; x += tw) {
                    int i = Math.Max(0, Math.Min(Thumbs.Count - 1, (int)Math.Round(T(x) / ThumbStep)));
                    if (Thumbs[i] != null) g.DrawImage(Thumbs[i], new Rectangle(x, top, tw, sh));
                }
                using (Pen p = new Pen(Color.FromArgb(90, 0, 0, 0))) for (int x = (int)Math.Max(strip.Left, X(0)) + tw; x < xEnd; x += tw) g.DrawLine(p, x, top, x, top + sh);
            }

            // Đoạn đã đánh dấu
            foreach (VMark m in Marks) {
                float x1 = X(m.A), x2 = Math.Max(X(m.A) + 2, X(m.B));
                if (x2 < strip.Left || x1 > strip.Right) continue;
                RectangleF r = RectangleF.FromLTRB(x1, top, x2, top + sh);
                Color c = m.Speed == 0 ? CutColor : SpeedColor;
                if (m.Speed == 0) {
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(165, 18, 18, 22))) g.FillRectangle(b, r);
                    using (HatchBrush hb = new HatchBrush(HatchStyle.WideUpwardDiagonal, Color.FromArgb(150, c), Color.Transparent)) g.FillRectangle(hb, r);
                } else {
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(105, c))) g.FillRectangle(b, r);
                }
                using (Pen p = new Pen(c, 2)) {
                    g.DrawLine(p, r.Left, top, r.Left, top + sh);
                    g.DrawLine(p, r.Right, top, r.Right, top + sh);
                }
                double len = m.B - m.A;
                DrawTag(g, r, top, m.Speed == 0
                    ? new string[] { Lang.T("Cắt bỏ ", "Cut ") + Dur(len), Lang.T("Cắt", "Cut"), "✕" }
                    : new string[] { Lang.T("Tua ", "Speed ") + Ffmpeg.F(m.Speed) + "x: " + Dur(len) + " → " + Dur(len / m.Speed), Ffmpeg.F(m.Speed) + "x" }, c);
            }

            // Đoạn đang chọn
            if (HasSel) {
                RectangleF r = RectangleF.FromLTRB(X(SelA), top, X(SelB), top + sh);
                using (SolidBrush b = new SolidBrush(Color.FromArgb(60, SelColor))) g.FillRectangle(b, r);
                using (Pen p = new Pen(SelColor, 2)) g.DrawRectangle(p, r.X, r.Y + 1, r.Width, r.Height - 2);
                float hw = 6 * dpi, hh = sh * 0.45f;
                using (SolidBrush b = new SolidBrush(SelColor)) {
                    g.FillRectangle(b, r.Left - hw / 2, top + (sh - hh) / 2, hw, hh);
                    g.FillRectangle(b, r.Right - hw / 2, top + (sh - hh) / 2, hw, hh);
                }
            }
            g.ResetClip();
            using (Pen p = new Pen(VTheme.Line)) g.DrawRectangle(p, strip.X - 1, strip.Y - 1, strip.Width + 1, strip.Height + 1);

            // Thanh cuộn (chỉ khi đang phóng to timeline)
            if (Zoomed) {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle tr = ScrollTrack(), th = ScrollThumb();
                using (GraphicsPath p = Ui.Round(tr, tr.Height / 2))
                using (SolidBrush b = new SolidBrush(Color.FromArgb(46, 46, 52))) g.FillPath(b, p);
                Color tc = drag == Drag.Pan ? Color.FromArgb(178, 178, 188) : hoverScroll ? Color.FromArgb(146, 146, 156) : Color.FromArgb(108, 108, 118);
                using (GraphicsPath p = Ui.Round(th, th.Height / 2))
                using (SolidBrush b = new SolidBrush(tc)) g.FillPath(b, p);
                g.SmoothingMode = SmoothingMode.None;
            }

            // Rê chuột trên dải ảnh: vạch mờ + nhãn thời điểm trên thước
            if (hoverT >= 0 && drag == Drag.None && Enabled && !hoverScroll) {
                float hx = X(hoverT);
                using (Pen p = new Pen(Color.FromArgb(110, 255, 255, 255))) g.DrawLine(p, hx, top, hx, top + sh);
                string s = Fmt(hoverT, true);
                Size sz = TextRenderer.MeasureText(s, Font, Size.Empty, TextFormatFlags.NoPadding);
                Rectangle r = new Rectangle((int)hx - sz.Width / 2 - D(5), D(3), sz.Width + D(10), RulerH - D(7));
                r.X = Math.Max(0, Math.Min(Width - r.Width, r.X));
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath p = Ui.Round(r, D(3)))
                using (SolidBrush b = new SolidBrush(Color.FromArgb(78, 78, 88))) g.FillPath(b, p);
                g.SmoothingMode = SmoothingMode.None;
                TextRenderer.DrawText(g, s, Font, r, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            }

            DrawPlayhead(g, top + sh);
        }

        // Đầu phát: mũi tên trên thước + vạch xuyên dải ảnh
        void DrawPlayhead(Graphics g, int bottom) {
            float px = X(Playhead);
            if (px < Pad - 1 || px > Pad + Usable + 1) return;
            using (Pen p = new Pen(VTheme.Head, Math.Max(1.5f, 1.5f * dpi))) g.DrawLine(p, px, RulerH - D(4), px, bottom);
            float w = 6 * dpi, y1 = 3 * dpi, y2 = RulerH - 9 * dpi;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush b = new SolidBrush(VTheme.Head))
                g.FillPolygon(b, new PointF[] { new PointF(px - w, y1), new PointF(px + w, y1), new PointF(px + w, y2), new PointF(px, y2 + 5 * dpi), new PointF(px - w, y2) });
            g.SmoothingMode = SmoothingMode.None;
        }

        // Nhãn trên đoạn: thử từ chữ dài đến ngắn, vừa chỗ thì vẽ
        void DrawTag(Graphics g, RectangleF r, int top, string[] texts, Color c) {
            float v1 = Math.Max(r.Left, Pad), v2 = Math.Min(r.Right, Pad + Usable);
            foreach (string text in texts) {
                Size sz = TextRenderer.MeasureText(text, Font);
                if (v2 - v1 < sz.Width + 10) continue;
                int x = (int)((v1 + v2 - sz.Width) / 2), y = top + (int)(4 * dpi);
                using (SolidBrush b = new SolidBrush(Color.FromArgb(215, 24, 24, 28))) g.FillRectangle(b, x - 4, y - 1, sz.Width + 8, sz.Height + 2);
                using (SolidBrush b = new SolidBrush(c)) g.FillRectangle(b, x - 4, y - 1, 3, sz.Height + 2);
                TextRenderer.DrawText(g, text, Font, new Point(x + 1, y), Color.White, TextFormatFlags.NoPrefix);
                return;
            }
        }

        // Hút vào mép các đoạn đã đánh dấu / đầu / cuối video khi kéo gần (không hút vào đầu phát vì đầu phát chạy theo chuột)
        double Snap(double t, int x) {
            float tol = 6 * dpi;
            List<double> pts = new List<double> { 0, Duration };
            foreach (VMark m in Marks) { pts.Add(m.A); pts.Add(m.B); }
            double best = t;
            foreach (double p in pts) {
                float d = Math.Abs(X(p) - x);
                if (d < tol) { tol = d; best = p; }
            }
            return best;
        }

        bool NearEdge(int x, double edge) { return Math.Abs(x - X(edge)) <= 6 * dpi; }

        bool InScroll(int y) { return Zoomed && y >= TrackBottom; }

        // Ctrl + bấm tại x: chọn đoạn từ vị trí đang xem (đầu phát) tới chỗ bấm. Bấm phía sau => vị trí đang xem là đầu đoạn,
        // bấm phía trước => là cuối đoạn. Đầu phát đứng yên => Ctrl + bấm tiếp để chỉnh lại đầu bên kia
        public void SelectFromPlayhead(int x) {
            if (Ed == null || Duration <= 0) return;
            double t = Snap(T(x), x);
            // Bấm ngay trên đầu phát => đoạn dài 0 (không thấy được) => bỏ chọn
            if (Math.Abs(X(t) - X(Playhead)) < 3 * dpi) { SelA = SelB = -1; }
            else {
                SelA = Math.Min(Playhead, t);
                SelB = Math.Max(Playhead, t);
            }
            Ed.OnSelectionChanged();
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e);
            Focus();
            if (Ed == null || Duration <= 0) return;
            if (e.Button == MouseButtons.Right) { Ed.TimelineMenu(T(e.X), e.Location); return; }
            if (e.Button != MouseButtons.Left) return;
            if (InScroll(e.Y)) {
                // Bấm ngoài thanh cuộn: nhảy vùng xem tới đó rồi kéo tiếp
                Rectangle th = ScrollThumb();
                if (e.X < th.Left || e.X > th.Right) {
                    ViewStart = (e.X - Pad) / (double)Usable * Duration - ViewSpan / 2;
                    ClampView();
                    th = ScrollThumb();
                }
                panGrab = e.X - th.Left;
                drag = Drag.Pan;
                Changed();
            }
            else if ((ModifierKeys & Keys.Control) != 0) { SelectFromPlayhead(e.X); return; }
            else if (HasSel && e.Y >= RulerH && NearEdge(e.X, SelA)) drag = Drag.EdgeA;
            else if (HasSel && e.Y >= RulerH && NearEdge(e.X, SelB)) drag = Drag.EdgeB;
            else if (e.Y < RulerH) { drag = Drag.Scrub; Ed.SeekTo(T(e.X)); }
            else { drag = Drag.Pending; downX = e.X; downT = Snap(T(e.X), e.X); }
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);
            if (Ed == null) return;
            hoverT = T(e.X);
            hoverScroll = drag == Drag.None && InScroll(e.Y);
            bool edge = HasSel && e.Y >= RulerH && !hoverScroll && (NearEdge(e.X, SelA) || NearEdge(e.X, SelB));
            Cursor = drag == Drag.EdgeA || drag == Drag.EdgeB || (drag == Drag.None && edge) ? Cursors.SizeWE : Cursors.Default;
            double t = Snap(T(e.X), e.X);
            switch (drag) {
                case Drag.Pan:
                    ViewStart = (e.X - panGrab - Pad) / (double)Usable * Duration;
                    ClampView();
                    Changed();
                    break;
                case Drag.EdgeA:
                    SelA = t;
                    if (SelA > SelB) { SelA = SelB; SelB = t; drag = Drag.EdgeB; }
                    Ed.SeekTo(t);
                    Ed.OnSelectionChanged();
                    break;
                case Drag.EdgeB:
                    SelB = t;
                    if (SelB < SelA) { SelB = SelA; SelA = t; drag = Drag.EdgeA; }
                    Ed.SeekTo(t);
                    Ed.OnSelectionChanged();
                    break;
                case Drag.Scrub:
                    Ed.SeekTo(T(e.X));
                    break;
                case Drag.Pending:
                case Drag.Range:
                    if (drag == Drag.Pending && Math.Abs(e.X - downX) < 4 * dpi) break;
                    drag = Drag.Range;
                    SelA = Math.Min(downT, t);
                    SelB = Math.Max(downT, t);
                    Ed.SeekTo(t);
                    Ed.OnSelectionChanged();
                    break;
            }
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e) {
            base.OnMouseUp(e);
            if (drag == Drag.Pending && Ed != null) Ed.SeekTo(T(e.X)); // bấm 1 cái = đưa đầu phát tới đó
            drag = Drag.None;
            Capture = false;
            Invalidate();
        }

        // Bấm đúp vào đoạn đã đánh dấu => chọn đúng đoạn đó
        protected override void OnMouseDoubleClick(MouseEventArgs e) {
            base.OnMouseDoubleClick(e);
            if (Ed == null || InScroll(e.Y) || (ModifierKeys & Keys.Control) != 0) return; // Ctrl + bấm nhanh 2 lần vẫn là chọn đoạn tới vị trí đang xem
            VMark m = Ed.MarkAt(T(e.X));
            if (m == null) return;
            SelA = m.A;
            SelB = m.B;
            Ed.OnSelectionChanged();
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hoverT = -1; hoverScroll = false; Invalidate(); }

        // Ctrl + lăn chuột: phóng to / thu nhỏ; lăn chuột: cuộn khi đang phóng to
        protected override void OnMouseWheel(MouseEventArgs e) {
            base.OnMouseWheel(e);
            if ((ModifierKeys & Keys.Control) != 0) Zoom(e.Delta > 0 ? 0.75 : 1.33, T(e.X));
            else if (Zoomed) { ViewStart -= Math.Sign(e.Delta) * ViewSpan * 0.15; ClampView(); Changed(); }
        }
    }

    // Nút phẳng trên nền tối: icon (font Segoe) hoặc ký tự chữ + nhãn. Toggle = công tắc bật / tắt
    public class DarkButton : Control {
        public string Glyph = "", Mark = "", Label = "";
        public bool Toggle, Compact;   // Compact: chỉ hiện icon (thanh phát chật)
        bool on, hover, down;
        readonly float dpi;
        readonly Font markFont = new Font("Segoe UI Semibold", 11f);
        Bitmap icon;
        Color iconColor;

        public DarkButton(float dpi) {
            this.dpi = dpi;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            Cursor = Cursors.Hand;
            ForeColor = VTheme.Text;
            Font = new Font("Segoe UI", 9f);
        }

        public bool Checked { get { return on; } set { on = value; Invalidate(); } }

        int D(float v) { return (int)Math.Round(v * dpi); }
        bool ShowLabel { get { return Label != "" && (Toggle || !Compact); } }

        public int PreferredWidth() {
            int w = D(10);
            if (Toggle) w += D(30) + D(8);
            else if (!string.IsNullOrEmpty(Glyph)) w += D(16) + (ShowLabel ? D(7) : 0);
            else if (Mark != "") w += TextRenderer.MeasureText(Mark, markFont, Size.Empty, TextFormatFlags.NoPadding).Width + (ShowLabel ? D(7) : 0);
            if (ShowLabel) w += TextRenderer.MeasureText(Label, Font, Size.Empty, TextFormatFlags.NoPadding).Width;
            return w + D(10);
        }

        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = down = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); down = e.Button == MouseButtons.Left; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); down = false; Invalidate(); }

        protected override void OnClick(EventArgs e) {
            if (Toggle) Checked = !Checked;
            base.OnClick(e);
        }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if ((hover || down) && Enabled)
                using (GraphicsPath p = Ui.Round(new Rectangle(0, 0, Width - 1, Height - 1), D(4)))
                using (SolidBrush b = new SolidBrush(down ? VTheme.Down : VTheme.Hover)) g.FillPath(b, p);
            Color fg = Enabled ? ForeColor : Color.FromArgb(105, 105, 114);
            int x = D(10);
            if (Toggle) {
                Rectangle sw = new Rectangle(x, (Height - D(16)) / 2, D(30), D(16));
                Color track = !Enabled ? Color.FromArgb(70, 70, 76) : on ? Ui.Accent : Color.FromArgb(84, 84, 94);
                using (GraphicsPath p = Ui.Round(sw, sw.Height / 2))
                using (SolidBrush b = new SolidBrush(track)) g.FillPath(b, p);
                int k = D(12), ky = sw.Y + (sw.Height - k) / 2, kx = on ? sw.Right - k - D(2) : sw.X + D(2);
                using (SolidBrush b = new SolidBrush(Enabled ? Color.White : Color.FromArgb(150, 150, 156))) g.FillEllipse(b, kx, ky, k, k);
                x = sw.Right + D(8);
            } else if (!string.IsNullOrEmpty(Glyph)) {
                int px = D(16);
                if (icon == null || iconColor != fg) {
                    if (icon != null) icon.Dispose();
                    icon = Ui.Glyph(Glyph, fg, px);
                    iconColor = fg;
                }
                g.DrawImage(icon, x, (Height - px) / 2, px, px);
                x += px + D(7);
            } else if (Mark != "") {
                Size ms = TextRenderer.MeasureText(Mark, markFont, Size.Empty, TextFormatFlags.NoPadding);
                TextRenderer.DrawText(g, Mark, markFont, new Rectangle(x, 0, ms.Width, Height - D(2)), fg,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                x += ms.Width + D(7);
            }
            if (ShowLabel)
                TextRenderer.DrawText(g, Label, Font, new Rectangle(x, 0, Math.Max(0, Width - x - D(4)), Height), fg,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        protected override void Dispose(bool disposing) {
            if (disposing && icon != null) icon.Dispose();
            base.Dispose(disposing);
        }
    }

    // Thanh trượt phóng to / thu nhỏ timeline (0 = cả video, 1 = gần nhất)
    public class ZoomSlider : Control {
        public double Value;
        public Action<double> Changed;
        readonly float dpi;
        bool drag, hover;

        public ZoomSlider(float dpi) {
            this.dpi = dpi;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            Cursor = Cursors.Hand;
        }

        int D(float v) { return (int)Math.Round(v * dpi); }
        int Pad { get { return D(7); } }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int y = Height / 2, w = Math.Max(1, Width - 2 * Pad);
            float kx = Pad + (float)(Math.Max(0, Math.Min(1, Value)) * w);
            Rectangle track = new Rectangle(Pad, y - D(2), w, D(4));
            using (GraphicsPath p = Ui.Round(track, track.Height / 2))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(70, 70, 78))) g.FillPath(b, p);
            if (kx - Pad >= 2)
                using (GraphicsPath p = Ui.Round(new Rectangle(Pad, track.Y, (int)(kx - Pad), track.Height), track.Height / 2))
                using (SolidBrush b = new SolidBrush(Enabled ? Color.FromArgb(150, 150, 160) : Color.FromArgb(96, 96, 104))) g.FillPath(b, p);
            float r = 6 * dpi;
            using (SolidBrush b = new SolidBrush(!Enabled ? Color.FromArgb(120, 120, 128) : hover || drag ? Color.White : Color.FromArgb(214, 214, 220)))
                g.FillEllipse(b, kx - r, y - r, 2 * r, 2 * r);
        }

        void SetFrom(int x) {
            Value = Math.Max(0, Math.Min(1, (x - Pad) / (double)Math.Max(1, Width - 2 * Pad)));
            Invalidate();
            if (Changed != null) Changed(Value);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            drag = true;
            Capture = true;
            SetFrom(e.X);
        }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (drag) SetFrom(e.X); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); drag = false; Capture = false; Invalidate(); }
    }

    // Nút phóng to nổi ở góc dưới khung video: [−] [68%] [+] | [vừa khung]
    public class ZoomPill : Control {
        public string Percent = "100%";
        public bool IsFit = true;
        public Action<int> Pick;   // 0: thu nhỏ, 1: chọn mức phóng to, 2: phóng to, 3: vừa khung
        readonly float dpi;
        readonly Bitmap minus, plus, fit, fitOn;
        int hover = -1, down = -1;

        public ZoomPill(float dpi) {
            this.dpi = dpi;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            Font = new Font("Segoe UI Semibold", 9f);
            BackColor = VTheme.Pop;
            Cursor = Cursors.Hand;
            int px = D(15);
            minus = Ui.Glyph("", VTheme.Text, px);
            plus = Ui.Glyph("", VTheme.Text, px);
            fit = Ui.Glyph("", VTheme.Text, px);
            fitOn = Ui.Glyph("", VTheme.Head, px);
            int[] s = Segs();
            Size = new Size(s[0] + s[1] + s[2] + s[3], D(32));
        }

        int D(float v) { return (int)Math.Round(v * dpi); }
        int[] Segs() { return new int[] { D(32), D(58), D(32), D(36) }; }

        Rectangle SegRect(int i) {
            int[] s = Segs();
            int x = 0;
            for (int k = 0; k < i; k++) x += s[k];
            return new Rectangle(x, 0, s[i], Height);
        }

        int SegAt(Point p) {
            for (int i = 0; i < 4; i++) if (SegRect(i).Contains(p)) return i;
            return -1;
        }

        protected override void OnResize(EventArgs e) {
            base.OnResize(e);
            Region old = Region;
            using (GraphicsPath p = Ui.Round(new Rectangle(0, 0, Width, Height), D(8))) Region = new Region(p);
            if (old != null) old.Dispose();
        }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (hover >= 0) {
                Rectangle r = SegRect(hover);
                r.Inflate(-D(3), -D(3));
                using (GraphicsPath p = Ui.Round(r, D(5)))
                using (SolidBrush b = new SolidBrush(down == hover ? VTheme.Down : VTheme.Hover)) g.FillPath(b, p);
            }
            Bitmap[] icons = { minus, null, plus, IsFit ? fitOn : fit };
            for (int i = 0; i < 4; i++) {
                Rectangle r = SegRect(i);
                if (icons[i] != null) g.DrawImage(icons[i], r.X + (r.Width - icons[i].Width) / 2, r.Y + (r.Height - icons[i].Height) / 2);
            }
            TextRenderer.DrawText(g, Percent, Font, SegRect(1), VTheme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            int sx = SegRect(3).X;
            using (Pen p = new Pen(VTheme.Line)) {
                g.DrawLine(p, sx, D(8), sx, Height - D(8));
                using (GraphicsPath path = Ui.Round(new Rectangle(0, 0, Width - 1, Height - 1), D(8))) g.DrawPath(p, path);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);
            int h = SegAt(e.Location);
            if (h != hover) { hover = h; Invalidate(); }
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = down = -1; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { down = SegAt(e.Location); Invalidate(); } }
        protected override void OnMouseUp(MouseEventArgs e) {
            base.OnMouseUp(e);
            int d = down;
            down = -1;
            Invalidate();
            if (d >= 0 && d == SegAt(e.Location) && Pick != null) Pick(d);
        }

        protected override void Dispose(bool disposing) {
            if (disposing) foreach (Bitmap b in new Bitmap[] { minus, plus, fit, fitOn }) b.Dispose();
            base.Dispose(disposing);
        }
    }

    // Bảng phím tắt của trình sửa video (nền tối, nhiều cột). Mỗi dòng {phím, mô tả}; phím null = tiêu đề nhóm
    public class ShortcutSheet : Control {
        readonly List<string[]>[] cols;
        readonly float dpi;
        readonly Font titleFont = new Font("Segoe UI Semibold", 11f), headFont = new Font("Segoe UI Semibold", 8f),
            keyFont = new Font("Segoe UI Semibold", 8.5f), textFont = new Font("Segoe UI", 9f);
        readonly int[] keyW, colW;

        public ShortcutSheet(float dpi, List<string[]>[] cols) {
            this.dpi = dpi;
            this.cols = cols;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            BackColor = VTheme.Pop;
            keyW = new int[cols.Length];
            colW = new int[cols.Length];
            int h = 0, w = 0;
            for (int c = 0; c < cols.Length; c++) {
                int kw = 0, dw = 0, ch = 0;
                foreach (string[] r in cols[c]) {
                    if (r[0] == null) { ch += HeadH; continue; }
                    kw = Math.Max(kw, KeysWidth(r[0]));
                    dw = Math.Max(dw, TextRenderer.MeasureText(r[1], textFont).Width);
                    ch += RowH;
                }
                keyW[c] = kw;
                colW[c] = kw + D(12) + dw;
                w += colW[c];
                h = Math.Max(h, ch);
            }
            Size = new Size(D(20) + w + D(40) * (cols.Length - 1) + D(20), D(48) + h + D(14));
        }

        int D(float v) { return (int)Math.Round(v * dpi); }
        int RowH { get { return D(26); } }
        int HeadH { get { return D(30); } }

        static string[] Parts(string k) { return k.Split(new string[] { " / " }, StringSplitOptions.None); }

        int ChipW(string s) { return TextRenderer.MeasureText(s, keyFont, Size.Empty, TextFormatFlags.NoPadding).Width + D(14); }

        int KeysWidth(string k) {
            string[] p = Parts(k);
            int w = 0;
            for (int i = 0; i < p.Length; i++) w += ChipW(p[i]) + (i > 0 ? D(16) : 0);
            return w;
        }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            using (Pen p = new Pen(VTheme.Line)) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
            TextRenderer.DrawText(g, Lang.T("Phím tắt sửa video", "Video editor shortcuts"), titleFont, new Point(D(18), D(14)), VTheme.Text, TextFormatFlags.NoPrefix);
            int x = D(20);
            for (int c = 0; c < cols.Length; c++) {
                int y = D(44);
                foreach (string[] r in cols[c]) {
                    if (r[0] == null) {
                        TextRenderer.DrawText(g, r[1].ToUpper(), headFont, new Point(x, y + D(10)), Color.FromArgb(110, 170, 255), TextFormatFlags.NoPrefix);
                        y += HeadH;
                        continue;
                    }
                    DrawKeys(g, r[0], x, y + (RowH - D(20)) / 2);
                    TextRenderer.DrawText(g, r[1], textFont, new Rectangle(x + keyW[c] + D(12), y, colW[c], RowH), Color.FromArgb(206, 206, 214),
                        TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                    y += RowH;
                }
                x += colW[c] + D(40);
            }
        }

        void DrawKeys(Graphics g, string k, int x, int y) {
            string[] parts = Parts(k);
            int ch = D(20);
            for (int i = 0; i < parts.Length; i++) {
                if (i > 0) {
                    TextRenderer.DrawText(g, "/", textFont, new Rectangle(x, y, D(16), ch), VTheme.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                    x += D(16);
                }
                int w = ChipW(parts[i]);
                Rectangle r = new Rectangle(x, y, w, ch);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath p = Ui.Round(r, D(4))) {
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(58, 58, 66))) g.FillPath(b, p);
                    using (Pen pen = new Pen(Color.FromArgb(80, 80, 90))) g.DrawPath(pen, p);
                }
                g.SmoothingMode = SmoothingMode.None;
                TextRenderer.DrawText(g, parts[i], keyFont, r, VTheme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                x += w;
            }
        }
    }

    // Nền / viền tối cho bảng nổi (ToolStripDropDown chứa bảng phím tắt)
    public class DarkDropRenderer : ToolStripRenderer {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) {
            using (SolidBrush b = new SolidBrush(VTheme.Pop)) e.Graphics.FillRectangle(b, e.AffectedBounds);
        }
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) {
            using (Pen p = new Pen(VTheme.Line)) e.Graphics.DrawRectangle(p, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }
    }

    // Thanh trạng thái phẳng, kẻ mép trên
    public class FlatStatusRenderer : ToolStripProfessionalRenderer {
        public FlatStatusRenderer() { RoundedEdges = false; }
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) {
            using (SolidBrush b = new SolidBrush(Color.FromArgb(249, 249, 251))) e.Graphics.FillRectangle(b, e.AffectedBounds);
        }
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) {
            using (Pen p = new Pen(Color.FromArgb(222, 222, 228))) e.Graphics.DrawLine(p, 0, 0, e.ToolStrip.Width, 0);
        }
    }

    // Cửa sổ sửa video: xem lại, cắt bỏ / tua nhanh nhiều đoạn, chụp khung hình, lưu MP4 / GIF mới (video gốc giữ nguyên)
    public class VideoEditor : Form, IMessageFilter {
        [DllImport("user32.dll")] static extern bool IsChild(IntPtr parent, IntPtr child);
        [DllImport("user32.dll")] static extern bool EnableWindow(IntPtr hWnd, bool enable);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point pt);

        // Cửa sổ video lớn nhất khi phóng to (mỗi chiều): lớn quá thì Windows Media Player nặng / không hiện hình
        const int MaxVideoPx = 8192;

        static readonly List<VideoEditor> all = new List<VideoEditor>();

        // Mở video trong cửa sổ sửa (đã mở rồi thì đưa cửa sổ đó lên). Trả về null nếu chưa có ffmpeg
        public static VideoEditor Open(Tool tool, string path) {
            VideoEditor v = all.FirstOrDefault(x => string.Equals(x.file, path, StringComparison.OrdinalIgnoreCase));
            if (v != null) { Win.BringToFront(v); return v; }
            VideoEditor made = null;
            tool.WithFfmpeg(delegate(string exe) {
                made = new VideoEditor(tool, exe);
                made.Show();
                made.LoadVideo(path);
            });
            return made;
        }

        // Có cửa sổ sửa video nào còn đoạn đã đánh dấu chưa lưu / đang lưu dở không (hỏi trước khi thoát tool)
        public static bool AnyUnsaved() { return all.Any(v => !v.IsDisposed && (v.dirty || v.busy)); }

        // Nhúng vào khung preview của cửa sổ chính (không mở cửa sổ riêng)
        public static VideoEditor CreateEmbedded(Tool tool, string exe) {
            VideoEditor v = new VideoEditor(tool, exe);
            v.TopLevel = false;
            v.FormBorderStyle = FormBorderStyle.None;
            v.ShowInTaskbar = false;
            v.MinimumSize = Size.Empty;
            v.Dock = DockStyle.Fill;
            v.embedded = true;
            return v;
        }

        public string FilePath { get { return file; } }
        public bool Dirty { get { return dirty; } }
        public bool Busy { get { return busy; } }
        public void PausePlayback() { if (playing) Pause(); }
        public void TogglePlayback() { Safe(TogglePlay); }

        // Bỏ video đang mở (vd: sắp xoá file video) => Windows Media Player nhả file
        public void Unload() {
            if (busy) return;
            if (playing) Pause();
            try { if (HasPlayer) ocx.close(); } catch { }
            file = "";
            statusPath = null;
            info = new Ffmpeg.Info();
            marks = new List<VMark>();
            undo.Clear();
            dirty = false;
            tl.Marks = marks;
            tl.SelA = tl.SelB = -1;
            tl.Playhead = 0;
            ClearThumbs();
            vzoom = 0;
            LayoutVideo();
            LayoutTransport();
            UpdateAll();
        }

        bool embedded, shut;

        readonly Tool tool;
        readonly string exe;
        readonly float dpi;
        string file = "";
        Ffmpeg.Info info = new Ffmpeg.Info();

        readonly Panel screen = new Panel();
        WmpHost wmp;
        dynamic ocx;
        PictureBox still;
        FfJob stillJob;
        readonly Timeline tl;
        readonly ToolStrip bar = new ToolStrip();
        readonly Panel transport = new Panel(), footer = new Panel();
        readonly Splitter splitter = new Splitter();
        readonly StatusStrip status = new StatusStrip();
        readonly ToolStripStatusLabel statusText = new ToolStripStatusLabel(), infoLabel = new ToolStripStatusLabel(), cancelLink = new ToolStripStatusLabel();
        readonly ToolStripProgressBar progress = new ToolStripProgressBar();
        readonly GlyphButton playBtn = new GlyphButton(), prevBtn = new GlyphButton(), nextBtn = new GlyphButton(), startBtn = new GlyphButton(), endBtn = new GlyphButton();
        // Tiếng khi phát: chỉ bật lúc đang phát ở tốc độ thường (tua từng khung / kéo timeline / đoạn tua nhanh => im lặng)
        readonly GlyphButton soundBtn = new GlyphButton();
        bool soundOn = true, lastMute = true;
        readonly GlyphButton tlOut = new GlyphButton(), tlIn = new GlyphButton(), tlFit = new GlyphButton();
        readonly ToolTip tips = new ToolTip();
        readonly Font timeFont = new Font("Segoe UI Semibold", 13f), timeSmall = new Font("Segoe UI", 10f);
        DarkButton inBtn, outBtn, previewEdits, keysBtn;
        ZoomSlider tlSlider;
        ZoomPill pill;
        int timeW;
        ToolStripDropDownButton speedBtn;

        // Phóng to khung video (chỉ để xem, video không đổi): 0 = vừa khung, > 0 = tỉ lệ so với điểm ảnh gốc (1 = 100%)
        double vzoom;
        PointF vcenter;            // điểm của video (toạ độ điểm ảnh gốc) nằm giữa khung xem khi đang phóng to
        PointF vPanFrom;
        Point vDown;
        bool vPressed, vDragging, vSkipUp, clickWasPlaying;
        double clickPlayhead;
        DateTime clickTime;
        readonly Timer poll = new Timer();
        readonly Stack<List<VMark>> undo = new Stack<List<VMark>>();
        List<VMark> marks = new List<VMark>();
        bool playing, primed = true, dirty, busy, cancelReq, stepMode, noStep;
        double primeAt, seekTarget = -1, rate = 1, lastSpeed = 4;
        DateTime primeSince;
        int primeRetry;
        FfJob job, thumbJob;
        SmartCut smart;    // đang lưu nhanh (cắt thông minh)
        string thumbDir, statusPath;

        int D(int v) { return (int)Math.Round(v * dpi); }

        VideoEditor(Tool tool, string exe) {
            this.tool = tool;
            this.exe = exe;
            dpi = Ui.Dpi(); // không tạo handle sớm (OnHandleCreated cần dpi)
            Text = Lang.T("Sửa video", "Edit video");
            Icon = Ui.AppIcon("");
            Font = new Font("Segoe UI", 9.5f);
            KeyPreview = true;
            BackColor = Color.FromArgb(243, 244, 247);
            StartPosition = FormStartPosition.Manual;
            Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            Bounds = new Rectangle(wa.X + wa.Width / 12, wa.Y + wa.Height / 16, wa.Width * 10 / 12, wa.Height * 14 / 16);
            MinimumSize = new Size(D(900), D(600));

            tl = new Timeline(dpi);
            tl.Ed = this;
            tl.Dock = DockStyle.Fill;

            BuildBar();
            Panel bottom = BuildBottom();
            BuildStatus();
            BuildViewer();

            // Dải kéo đổi chiều cao timeline (giữa khung video và thanh phát)
            splitter.Dock = DockStyle.Bottom;
            splitter.Height = D(5);
            splitter.BackColor = VTheme.Gap;
            splitter.MinSize = D(170);
            splitter.MinExtra = D(140);
            splitter.Paint += delegate(object s, PaintEventArgs e) {
                using (Pen p = new Pen(VTheme.Line, Math.Max(1, D(1)))) {
                    int cx = splitter.Width / 2, cy = splitter.Height / 2;
                    e.Graphics.DrawLine(p, cx - D(18), cy, cx + D(18), cy);
                }
            };

            // Thứ tự dock: thêm Fill trước, các thanh sau
            Controls.Add(screen);
            Controls.Add(splitter);
            Controls.Add(bottom);
            Controls.Add(bar);
            Controls.Add(status);

            poll.Interval = 40;
            poll.Tick += delegate { Safe(Poll); };
            all.Add(this);
        }

        // ---------- Dựng giao diện ----------

        ToolStripButton Btn(string text, string glyph, Color c, string tip, Action a) {
            ToolStripButton b = new ToolStripButton(text, Ui.Glyph(glyph, c, bar.ImageScalingSize.Width));
            b.ToolTipText = tip;
            b.Padding = new Padding(3, 1, 3, 1);
            b.TextImageRelation = TextImageRelation.ImageBeforeText;
            b.Click += delegate { Safe(a); };
            bar.Items.Add(b);
            return b;
        }

        void BuildBar() {
            int px = D(18);
            bar.Dock = DockStyle.Top;
            bar.GripStyle = ToolStripGripStyle.Hidden;
            bar.Padding = new Padding(D(6), D(3), D(6), D(3));
            bar.ImageScalingSize = new Size(px, px);
            bar.Renderer = new BarRenderer();
            Color ink = Ui.IconColor, blue = Ui.Accent;
            Btn(Lang.T("Mở video", "Open video"), "", ink, Lang.T("Mở video khác (Ctrl+O)", "Open another video (Ctrl+O)"), OpenOther);
            Btn(Lang.T("Nối video", "Join videos"), "", ink, Lang.T("Nối thêm video khác vào sau video này (có chuyển cảnh), lưu thành video mới",
                "Append other videos after this one (with transitions), saved as a new video"), MergeVideos);
            bar.Items.Add(new ToolStripSeparator());
            Btn(Lang.T("Cắt bỏ đoạn", "Cut segment"), "", Timeline.CutColor, Lang.T("Cắt bỏ đoạn đang chọn (Delete)", "Cut the selected segment (Delete)"), delegate { Mark(0); });
            speedBtn = new ToolStripDropDownButton(Lang.T("Tăng tốc", "Speed up"), Ui.Glyph("", Timeline.SpeedColor, px));
            speedBtn.Padding = new Padding(3, 1, 3, 1);
            foreach (int s in new int[] { 2, 4, 8, 16 }) {
                int sp = s;
                ToolStripMenuItem it = new ToolStripMenuItem(Lang.F("Tua nhanh {0}x", "Speed up {0}x", s));
                it.Click += delegate { Safe(delegate { lastSpeed = sp; Mark(sp); UpdateSpeedTip(); }); };
                speedBtn.DropDownItems.Add(it);
            }
            bar.Items.Add(speedBtn);
            UpdateSpeedTip();
            Btn(Lang.T("Bỏ đánh dấu", "Unmark"), "", ink, Lang.T("Trả đoạn đang chọn về bình thường (R)", "Return the selected segment to normal (R)"), Unmark);
            Btn(Lang.T("Hoàn tác", "Undo"), "", ink, Lang.T("Hoàn tác (Ctrl+Z)", "Undo (Ctrl+Z)"), Undo);
            bar.Items.Add(new ToolStripSeparator());
            Btn(Lang.T("Chụp khung hình", "Capture frame"), "", ink, Lang.T("Lưu khung hình đang xem thành ảnh PNG + copy vào clipboard (P)", "Save the current frame as a PNG image + copy it to the clipboard (P)"), SnapFrame);
            bar.Items.Add(new ToolStripSeparator());
            Btn(Lang.T("Lưu video", "Save video"), "", blue, Lang.F("Lưu thành file <tên>{0}.mp4, video gốc giữ nguyên (Ctrl+S)", "Save as <name>{0}.mp4, the original video is kept (Ctrl+S)", Suffix()), SaveMp4);
            Btn(Lang.T("Xuất GIF", "Export GIF"), "", ink, Lang.T("Xuất ảnh động GIF theo các đoạn đã sửa (G)", "Export an animated GIF with your edits (G)"), SaveGif);
            ToolStripButton f = Btn(Lang.T("Thư mục", "Folder"), "", Color.FromArgb(202, 138, 4), Lang.T("Mở thư mục chứa video", "Open the folder containing the video"), delegate {
                if (file != "") Process.Start("explorer.exe", "/select,\"" + file + "\"");
            });
            f.Alignment = ToolStripItemAlignment.Right;
            // Thanh công cụ dọc bên trái (giống thanh vẽ ảnh) => video + timeline được cao hơn
            BarRenderer.MakeVertical(bar, dpi);
        }

        void UpdateSpeedTip() { speedBtn.ToolTipText = Lang.F("Tua nhanh đoạn đang chọn (phím S = {0}x)", "Speed up the selected segment (S key = {0}x)", lastSpeed); }

        GlyphButton Transport(GlyphButton b, string glyph, string tip, int size, Action a) {
            b.Glyph = glyph;
            b.GlyphColor = VTheme.Text;
            b.HoverBack = VTheme.Hover;
            b.DownBack = VTheme.Down;
            b.IconScale = 0.44f;
            b.Size = new Size(size, size);
            b.Click += delegate { Safe(a); };
            tips.SetToolTip(b, tip);
            return b;
        }

        DarkButton Chip(string glyph, string mark, string label, string tip, Action a) {
            DarkButton b = new DarkButton(dpi);
            b.Glyph = glyph;
            b.Mark = mark ?? "";
            b.Label = label;
            b.Click += delegate { Safe(a); };
            tips.SetToolTip(b, tip);
            return b;
        }

        Panel BuildBottom() {
            Panel bottom = new Panel();
            bottom.Dock = DockStyle.Bottom;
            bottom.Height = D(216);
            bottom.BackColor = VTheme.Panel;

            // Thanh phát (kiểu phần mềm dựng phim): giờ bên trái, nút phát ở giữa, đầu / cuối đoạn + xem bản đã sửa bên phải
            transport.Dock = DockStyle.Top;
            transport.Height = D(50);
            transport.BackColor = VTheme.Panel;
            transport.Controls.Add(Transport(startBtn, "", Lang.T("Về đầu video (Home)", "Go to start (Home)"), D(34), delegate { if (playing) Pause(); SeekTo(0); }));
            transport.Controls.Add(Transport(prevBtn, "", Lang.T("Lùi 1 khung hình (←)\nShift+← lùi 1 giây, Ctrl+← lùi 5 giây", "Back 1 frame (←)\nShift+← back 1 second, Ctrl+← back 5 seconds"), D(34), delegate { StepFrames(-1); }));
            transport.Controls.Add(Transport(playBtn, "", Lang.T("Phát / dừng (Space, hoặc bấm vào video)", "Play / pause (Space, or click the video)"), D(40), TogglePlay));
            playBtn.FillBack = Color.FromArgb(238, 238, 242);
            playBtn.GlyphColor = Color.FromArgb(28, 28, 32);
            playBtn.IconScale = 0.4f;
            transport.Controls.Add(Transport(nextBtn, "", Lang.T("Tới 1 khung hình (→)\nShift+→ tới 1 giây, Ctrl+→ tới 5 giây", "Forward 1 frame (→)\nShift+→ forward 1 second, Ctrl+→ forward 5 seconds"), D(34), delegate { StepFrames(1); }));
            transport.Controls.Add(Transport(endBtn, "", Lang.T("Tới cuối video (End)", "Go to end (End)"), D(34), delegate { if (playing) Pause(); SeekTo(info.Duration); }));
            transport.Controls.Add(Transport(soundBtn, "", Lang.T("Bật / tắt tiếng khi phát", "Sound on / off while playing"), D(34), ToggleSound));
            inBtn = Chip(null, "{", Lang.T("Đầu đoạn", "Mark in"), Lang.T("Đặt đầu đoạn chọn tại vị trí đang xem (I)", "Set the selection start at the current position (I)"), SetIn);
            outBtn = Chip(null, "}", Lang.T("Cuối đoạn", "Mark out"), Lang.T("Đặt cuối đoạn chọn tại vị trí đang xem (O)", "Set the selection end at the current position (O)"), SetOut);
            previewEdits = Chip(null, null, Lang.T("Xem bản đã sửa", "Preview edits"),
                Lang.T("Bật: khi phát sẽ nhảy qua đoạn đã cắt, tua nhanh đoạn tăng tốc (giống video sau khi lưu)",
                    "On: playback skips cut segments and fast-forwards sped-up ones (like the saved video)"), delegate { });
            previewEdits.Toggle = true;
            previewEdits.Checked = true;
            transport.Controls.Add(inBtn);
            transport.Controls.Add(outBtn);
            transport.Controls.Add(previewEdits);
            transport.Paint += PaintTransport;
            transport.Resize += delegate { LayoutTransport(); };

            // Dưới timeline: đoạn đang chọn / gợi ý bên trái; phím tắt + phóng to timeline bên phải
            footer.Dock = DockStyle.Bottom;
            footer.Height = D(38);
            footer.BackColor = VTheme.Panel;
            keysBtn = Chip("", null, Lang.T("Phím tắt", "Shortcuts"), Lang.T("Xem tất cả phím tắt (F1)", "Show all shortcuts (F1)"), ShowShortcuts);
            footer.Controls.Add(keysBtn);
            footer.Controls.Add(Transport(tlOut, "", Lang.T("Thu nhỏ timeline (phím -)", "Zoom out the timeline (- key)"), D(28), delegate { tl.Zoom(1.33, tl.ZoomCenter); }));
            tlSlider = new ZoomSlider(dpi);
            tlSlider.Changed = delegate(double v) { tl.SetZoomLevel(v); };
            tips.SetToolTip(tlSlider, Lang.T("Phóng to / thu nhỏ timeline (phím = / -, hoặc Ctrl + lăn chuột trên timeline)", "Zoom the timeline (= / - keys, or Ctrl + mouse wheel on the timeline)"));
            footer.Controls.Add(tlSlider);
            footer.Controls.Add(Transport(tlIn, "", Lang.T("Phóng to timeline (phím =)", "Zoom in the timeline (= key)"), D(28), delegate { tl.Zoom(0.75, tl.ZoomCenter); }));
            footer.Controls.Add(Transport(tlFit, "", Lang.T("Xem toàn bộ timeline (phím \\)", "Show the whole timeline (\\ key)"), D(28), delegate { tl.Fit(); }));
            foreach (GlyphButton b in new GlyphButton[] { tlOut, tlIn, tlFit }) b.IconScale = 0.5f;
            footer.Paint += PaintFooter;
            footer.Resize += delegate { LayoutFooter(); };
            tl.ViewChanged = delegate { tlSlider.Value = tl.ZoomLevel; tlSlider.Invalidate(); };

            bottom.Controls.Add(tl);
            bottom.Controls.Add(footer);
            bottom.Controls.Add(transport);
            return bottom;
        }

        // Giờ "00:12.40 / 01:05.00": thời điểm đang xem chữ to, tổng thời lượng chữ nhỏ, cùng đường chân chữ
        void PaintTransport(object s, PaintEventArgs e) {
            Graphics g = e.Graphics;
            TextFormatFlags f = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            string cur = Timeline.Fmt(tl.Playhead, true), tot = " / " + Timeline.Fmt(Math.Max(0, info.Duration), true);
            Size a = TextRenderer.MeasureText(g, cur, timeFont, Size.Empty, f);
            int x = D(16), y = (transport.Height - a.Height) / 2;
            TextRenderer.DrawText(g, cur, timeFont, new Point(x, y), file == "" ? VTheme.Dim : VTheme.Text, f);
            int by = y + (int)Math.Round(Ascent(timeFont, g) - Ascent(timeSmall, g));
            TextRenderer.DrawText(g, tot, timeSmall, new Point(x + a.Width, by), VTheme.Dim, f);
        }

        static float Ascent(Font font, Graphics g) {
            FontFamily ff = font.FontFamily;
            return ff.GetCellAscent(font.Style) * font.SizeInPoints / ff.GetEmHeight(font.Style) * g.DpiY / 72f;
        }

        // Nhóm nút phát nằm giữa thanh; chật thì nút đầu / cuối đoạn chỉ còn icon, nhóm nút phát dịch sang phải giờ
        void LayoutTransport() {
            if (inBtn == null) return;
            int h = transport.Height, gap = D(4);
            string tot = Timeline.Fmt(Math.Max(0, info.Duration), true);
            timeW = TextRenderer.MeasureText(tot, timeFont, Size.Empty, TextFormatFlags.NoPadding).Width
                + TextRenderer.MeasureText(" / " + tot, timeSmall, Size.Empty, TextFormatFlags.NoPadding).Width;
            GlyphButton[] mid = { startBtn, prevBtn, playBtn, nextBtn, endBtn, soundBtn };
            int midW = mid.Sum(b => b.Width) + gap * (mid.Length - 1);
            int timeRight = D(16) + timeW + D(16), bh = D(32), x = 0;
            foreach (bool compact in new bool[] { false, true }) {
                inBtn.Compact = outBtn.Compact = compact;
                x = transport.Width - D(10) - previewEdits.PreferredWidth() - D(14) - outBtn.PreferredWidth() - D(2) - inBtn.PreferredWidth();
                if (Math.Max(timeRight, (transport.Width - midW) / 2) + midW + D(16) <= x) break;
            }
            inBtn.Bounds = new Rectangle(x, (h - bh) / 2, inBtn.PreferredWidth(), bh);
            outBtn.Bounds = new Rectangle(inBtn.Right + D(2), (h - bh) / 2, outBtn.PreferredWidth(), bh);
            previewEdits.Bounds = new Rectangle(outBtn.Right + D(14), (h - bh) / 2, previewEdits.PreferredWidth(), bh);
            int left = Math.Max(timeRight, (transport.Width - midW) / 2);
            foreach (GlyphButton b in mid) {
                b.Location = new Point(left, (h - b.Height) / 2);
                left += b.Width + gap;
            }
            transport.Invalidate();
        }

        void PaintFooter(object s, PaintEventArgs e) {
            Graphics g = e.Graphics;
            using (Pen p = new Pen(VTheme.Line)) {
                g.DrawLine(p, 0, 0, footer.Width, 0);
                int sx = tlOut.Left - D(8);
                g.DrawLine(p, sx, D(10), sx, footer.Height - D(10));
            }
            int x = D(16), right = keysBtn.Left - D(10);
            if (right <= x) return;
            TextFormatFlags f = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
            if (tl.HasSel) {
                int d = D(9);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (SolidBrush b = new SolidBrush(Timeline.SelColor)) g.FillEllipse(b, x, (footer.Height - d) / 2, d, d);
                g.SmoothingMode = SmoothingMode.None;
                x += d + D(8);
                string t = Lang.T("Đoạn chọn   ", "Selection   ") + Timeline.Fmt(tl.SelA, true) + "  →  " + Timeline.Fmt(tl.SelB, true) + "   ·   " + Timeline.Dur(tl.SelB - tl.SelA);
                TextRenderer.DrawText(g, t, Font, new Rectangle(x, 0, right - x, footer.Height), Color.FromArgb(255, 212, 92), f);
            } else if (file != "" && info.Duration > 0) {
                TextRenderer.DrawText(g, Lang.T("Kéo chuột trên timeline để chọn đoạn  ·  Ctrl + bấm: chọn từ vị trí đang xem tới chỗ bấm  ·  chuột phải: thêm lựa chọn",
                    "Drag on the timeline to select a segment  ·  Ctrl + click: select from the current position to the click  ·  right-click: more options"),
                    Font, new Rectangle(x, 0, right - x, footer.Height), VTheme.Dim, f);
            }
        }

        void LayoutFooter() {
            if (keysBtn == null) return;
            int h = footer.Height, bs = D(28), x = footer.Width - D(10);
            x -= bs;
            tlFit.Location = new Point(x, (h - bs) / 2);
            x -= bs + D(2);
            tlIn.Location = new Point(x, (h - bs) / 2);
            x -= D(104);
            tlSlider.Bounds = new Rectangle(x, (h - D(20)) / 2, D(104), D(20));
            x -= bs;
            tlOut.Location = new Point(x, (h - bs) / 2);
            int kw = keysBtn.PreferredWidth();
            x -= D(16) + kw;
            keysBtn.Bounds = new Rectangle(x, (h - bs) / 2, kw, bs);
            footer.Invalidate();
        }

        void BuildStatus() {
            status.Renderer = new FlatStatusRenderer();
            status.SizingGrip = false;
            statusText.Spring = true;
            statusText.TextAlign = ContentAlignment.MiddleLeft;
            statusText.Click += delegate {
                if (statusPath != null && File.Exists(statusPath)) Process.Start("explorer.exe", "/select,\"" + statusPath + "\"");
            };
            progress.Visible = false;
            progress.Width = D(220);
            progress.Maximum = 100;
            cancelLink.Text = Lang.T("Huỷ", "Cancel");
            cancelLink.IsLink = true;
            cancelLink.Visible = false;
            cancelLink.Click += delegate { CancelJob(); };
            infoLabel.ForeColor = Color.FromArgb(96, 96, 104);
            status.Items.Add(statusText);
            status.Items.Add(progress);
            status.Items.Add(cancelLink);
            status.Items.Add(infoLabel);
        }

        // Bảng phím tắt (nút Phím tắt / F1), hiện ngay trên nút
        void ShowShortcuts() {
            Func<string, string, string[]> H = (vi, en) => new string[] { null, Lang.T(vi, en) };
            Func<string, string, string, string[]> R = (k, vi, en) => new string[] { k, Lang.T(vi, en) };
            List<string[]> c1 = new List<string[]> {
                H("Phát", "Playback"),
                R("Space", "Phát / dừng (hoặc bấm vào video)", "Play / pause (or click the video)"),
                R("← / →", "Lùi / tới 1 khung hình", "Back / forward 1 frame"),
                R("Shift+← / Shift+→", "Lùi / tới 1 giây", "Back / forward 1 second"),
                R("Ctrl+← / Ctrl+→", "Lùi / tới 5 giây", "Back / forward 5 seconds"),
                R("Home / End", "Về đầu / cuối video", "Go to the start / end"),
                H("Chọn đoạn & sửa", "Select & edit"),
                R(Lang.T("Kéo trên timeline", "Drag on timeline"), "Chọn đoạn", "Select a segment"),
                R(Lang.T("Ctrl+bấm", "Ctrl+click"), "Chọn từ vị trí đang xem tới chỗ bấm", "Select from the current position to the click"),
                R("I / O", "Đầu / cuối đoạn tại vị trí đang xem", "Segment start / end at the current position"),
                R("Delete", "Cắt bỏ đoạn đang chọn", "Cut the selected segment"),
                R("S", "Tua nhanh đoạn đang chọn", "Speed up the selected segment"),
                R("R", "Bỏ cắt / tua nhanh đoạn đang chọn", "Unmark the selected segment"),
                R("Esc", "Bỏ chọn", "Deselect"),
                R("Ctrl+Z", "Hoàn tác", "Undo"),
                R(Lang.T("Bấm đúp", "Double-click"), "Chọn đúng đoạn đã cắt / tua nhanh", "Select a cut / sped-up segment"),
                R(Lang.T("Chuột phải", "Right-click"), "Thêm lựa chọn trên timeline", "More options on the timeline"),
            };
            List<string[]> c2 = new List<string[]> {
                H("Phóng to để xem (video không đổi)", "Zoom to see details (view only)"),
                R(Lang.T("Lăn chuột", "Mouse wheel"), "Phóng to / thu nhỏ video tại con trỏ", "Zoom the video at the pointer"),
                R(Lang.T("Kéo video", "Drag video"), "Di chuyển khi đang phóng to", "Move around while zoomed in"),
                R("Ctrl+= / Ctrl+-", "Phóng to / thu nhỏ video", "Zoom the video in / out"),
                R("Ctrl+0", "Video vừa khung", "Fit the video to the window"),
                R("Ctrl+1", "Video 100% (đúng kích thước)", "Video at 100% (actual size)"),
                R(Lang.T("Bấm đúp video", "Double-click video"), "Về vừa khung", "Back to fit"),
                R("= / -", "Phóng to / thu nhỏ timeline", "Zoom the timeline in / out"),
                R("\\", "Xem toàn bộ timeline", "Show the whole timeline"),
                R(Lang.T("Ctrl+lăn chuột", "Ctrl+wheel"), "Phóng to timeline (trên timeline)", "Zoom the timeline (over the timeline)"),
                H("File", "File"),
                R("Ctrl+S", "Lưu video mới (giữ video gốc)", "Save a new video (original kept)"),
                R("G", "Xuất GIF", "Export GIF"),
                R("P", "Chụp khung hình đang xem", "Capture the current frame"),
                R("Ctrl+O", "Mở video khác", "Open another video"),
                R("F1", "Bảng phím tắt này", "This shortcut list"),
            };
            ShortcutSheet sheet = new ShortcutSheet(dpi, new List<string[]>[] { c1, c2 });
            ToolStripControlHost host = new ToolStripControlHost(sheet);
            host.AutoSize = false;
            host.Margin = Padding.Empty;
            host.Padding = Padding.Empty;
            host.Size = sheet.Size;
            ToolStripDropDown dd = new ToolStripDropDown();
            dd.Padding = Padding.Empty;
            dd.Renderer = new DarkDropRenderer();
            dd.Items.Add(host);
            dd.Closed += delegate { BeginInvoke(new Action(dd.Dispose)); };
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            Point p = keysBtn.PointToScreen(new Point(keysBtn.Width - sheet.Width, -sheet.Height - D(8)));
            p.X = Math.Max(wa.Left, Math.Min(p.X, wa.Right - sheet.Width));
            p.Y = Math.Max(wa.Top, Math.Min(p.Y, wa.Bottom - sheet.Height));
            dd.Show(p);
        }

        // ---------- Khung xem video: phóng to / thu nhỏ để xem rõ (chỉ khi xem, video không đổi) ----------

        void BuildViewer() {
            screen.Dock = DockStyle.Fill;
            screen.BackColor = VTheme.View;
            screen.Resize += delegate { LayoutVideo(); };
            screen.MouseDown += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) Safe(delegate { ViewerDown(e.Location, e.Clicks); }); };
            screen.MouseMove += delegate(object s, MouseEventArgs e) { ViewerMove(e.Location); };
            screen.MouseUp += delegate(object s, MouseEventArgs e) { Safe(delegate { ViewerUp(e.Button, e.Location); }); };
            pill = new ZoomPill(dpi);
            pill.Visible = false;
            pill.Pick = delegate(int seg) { Safe(delegate { PillPick(seg); }); };
            tips.SetToolTip(pill, Lang.T("Phóng to để xem rõ (chỉ khi xem, video không đổi)\nLăn chuột trên video hoặc Ctrl+= / Ctrl+- / Ctrl+0 / Ctrl+1; kéo video để di chuyển",
                "Zoom in to see details (view only, the video is not changed)\nMouse wheel on the video or Ctrl+= / Ctrl+- / Ctrl+0 / Ctrl+1; drag the video to move around"));
            screen.Controls.Add(pill);
        }

        Control ViewTarget { get { return wmp != null ? (Control)wmp : still; } }
        bool CanZoom { get { return file != "" && info.Width > 0 && info.Height > 0 && ViewTarget != null; } }

        double FitScale() {
            if (!CanZoom) return 1;
            return Math.Max(0.01, Math.Min(screen.ClientSize.Width / (double)info.Width, screen.ClientSize.Height / (double)info.Height));
        }

        double ViewScale() { return vzoom > 0 ? vzoom : FitScale(); }

        // Tối đa 8 lần, và cửa sổ video không quá MaxVideoPx mỗi chiều
        double MaxZoom() { return Math.Max(FitScale(), Math.Min(8.0, MaxVideoPx / (double)Math.Max(1, Math.Max(info.Width, info.Height)))); }

        // Đặt cửa sổ video đúng tỉ lệ: vừa khung => nằm giữa; phóng to => cửa sổ lớn hơn khung xem, dời theo chỗ đang xem
        // (phần thừa bị khung cắt đi) => phóng to cả khi đang phát
        void LayoutVideo() {
            Control v = ViewTarget;
            if (v == null) return;
            Size c = screen.ClientSize;
            Rectangle r;
            if (!CanZoom || c.Width < 2 || c.Height < 2) r = new Rectangle(Point.Empty, c);
            else {
                double s = ViewScale(), w = info.Width * s, h = info.Height * s;
                double x = vzoom > 0 ? c.Width / 2.0 - vcenter.X * s : (c.Width - w) / 2;
                double y = vzoom > 0 ? c.Height / 2.0 - vcenter.Y * s : (c.Height - h) / 2;
                // Video lớn hơn khung: không để lộ nền ở mép; nhỏ hơn khung: nằm giữa
                x = w <= c.Width ? (c.Width - w) / 2 : Math.Min(0, Math.Max(c.Width - w, x));
                y = h <= c.Height ? (c.Height - h) / 2 : Math.Min(0, Math.Max(c.Height - h, y));
                vcenter = new PointF((float)((c.Width / 2.0 - x) / s), (float)((c.Height / 2.0 - y) / s));
                r = new Rectangle((int)Math.Round(x), (int)Math.Round(y), (int)Math.Round(w), (int)Math.Round(h));
            }
            if (v.Bounds != r) {
                v.Bounds = r;
                // Đang dừng: cửa sổ video lớn hơn màn hình thì WMP vẽ lại khung cũ sai chỗ (dính góc trái, bị co lại)
                // => tua lại đúng chỗ đang xem để WMP vẽ khung hình mới (Poll gộp nhiều lần đổi thành 1 lần tua)
                if (HasPlayer && !playing && primed && file != "" && info.Duration > 0 && seekTarget < 0) seekTarget = tl.Playhead;
            }
            UpdatePill();
        }

        void UpdatePill() {
            if (pill == null) return;
            pill.Percent = Math.Round(ViewScale() * 100) + "%";
            pill.IsFit = vzoom <= 0;
            Size c = screen.ClientSize;
            pill.Location = new Point(c.Width - pill.Width - D(14), c.Height - pill.Height - D(14));
            pill.Invalidate();
            UpdatePillVisible();
        }

        // Nút zoom chỉ hiện khi rê chuột trên khung video hoặc đang phóng to (xem bình thường thì không che video)
        void UpdatePillVisible() {
            if (pill == null) return;
            bool want = CanZoom && (vzoom > 0 || OverViewer());
            if (pill.Visible == want) return;
            pill.Visible = want;
            if (want) pill.BringToFront();
        }

        // Con trỏ chuột đang nằm trên khung xem video (không bị cửa sổ / menu khác che)
        bool OverViewer() {
            if (!screen.IsHandleCreated || !screen.Visible) return false;
            Point p = Cursor.Position;
            if (!screen.RectangleToScreen(screen.ClientRectangle).Contains(p)) return false;
            IntPtr h = WindowFromPoint(p);
            return h == screen.Handle || IsChild(screen.Handle, h);
        }

        // Phóng to / thu nhỏ, điểm dưới con trỏ (m: toạ độ trong khung xem) đứng yên
        void ZoomVideoAt(Point m, double factor) {
            if (!CanZoom) return;
            double fit = FitScale(), old = ViewScale();
            Rectangle r = ViewTarget.Bounds;
            double px = (m.X - r.X) / old, py = (m.Y - r.Y) / old;
            double ns = Math.Min(MaxZoom(), old * factor);
            if (factor < 1) {
                if (old <= fit * 1.001) return;
                if (ns <= fit * 1.001) { FitVideo(); return; }
            } else if (ns <= old * 1.0001) return;
            if (Math.Abs(ns - fit) <= fit * 0.001) { FitVideo(); return; }
            vzoom = ns;
            Size c = screen.ClientSize;
            vcenter = new PointF((float)(px - (m.X - c.Width / 2.0) / ns), (float)(py - (m.Y - c.Height / 2.0) / ns));
            LayoutVideo();
        }

        void ZoomVideoStep(double factor) {
            Size c = screen.ClientSize;
            ZoomVideoAt(new Point(c.Width / 2, c.Height / 2), factor);
        }

        void FitVideo() {
            vzoom = 0;
            LayoutVideo();
        }

        // Mức cố định (1 = 100%: 1 điểm ảnh video = 1 điểm ảnh màn hình), giữ nguyên chỗ đang ở giữa khung
        void SetVideoZoom(double z) {
            if (!CanZoom) return;
            if (vzoom <= 0) vcenter = new PointF(info.Width / 2f, info.Height / 2f);
            vzoom = Math.Max(0.05, Math.Min(MaxZoom(), z));
            LayoutVideo();
        }

        void PillPick(int seg) {
            if (seg == 0) ZoomVideoStep(0.8);
            else if (seg == 2) ZoomVideoStep(1.25);
            else if (seg == 3) FitVideo();
            else ZoomMenu(pill, Point.Empty, false);
        }

        void ZoomMenu(Control at, Point p, bool withFrame) {
            ContextMenuStrip m = new ContextMenuStrip();
            ToolStripMenuItem fit = new ToolStripMenuItem(Lang.T("Vừa khung", "Fit to window") + "\tCtrl+0");
            fit.Checked = vzoom <= 0;
            fit.Click += delegate { FitVideo(); };
            m.Items.Add(fit);
            double max = MaxZoom();
            foreach (int pc in new int[] { 50, 100, 150, 200, 300, 400 }) {
                double z = pc / 100.0;
                if (z > max + 1e-6) continue;
                ToolStripMenuItem it = new ToolStripMenuItem(pc + "%" + (pc == 100 ? "\tCtrl+1" : ""));
                it.Checked = vzoom > 0 && Math.Abs(vzoom - z) < 0.005;
                it.Click += delegate { SetVideoZoom(z); };
                m.Items.Add(it);
            }
            if (withFrame) {
                m.Items.Add(new ToolStripSeparator());
                m.Items.Add(Lang.T("Chụp khung hình đang xem", "Capture this frame") + "\tP", null, delegate { Safe(SnapFrame); });
                m.Show(at, p);
            } else m.Show(at, p, ToolStripDropDownDirection.AboveRight);
        }

        // Chuột trên khung xem: bấm (thả ra mà không kéo) = phát / dừng; kéo = di chuyển khi đang phóng to;
        // bấm đúp = về vừa khung (trạng thái phát giữ như trước lần bấm đầu)
        void ViewerDown(Point p, int clicks) {
            tl.Focus(); // phím tắt (Space, Ctrl+0...) đi vào trình sửa video
            screen.Capture = true;
            if (clicks >= 2 && (DateTime.Now - clickTime).TotalMilliseconds <= SystemInformation.DoubleClickTime + 150) {
                if (playing != clickWasPlaying) {
                    if (clickWasPlaying) Play();
                    else { Pause(); SeekTo(clickPlayhead); }
                }
                if (vzoom > 0) FitVideo();
                vSkipUp = true;
                vPressed = false;
                return;
            }
            vPressed = true;
            vDragging = false;
            vDown = p;
            vPanFrom = vcenter;
        }

        void ViewerMove(Point p) {
            Cursor want = vzoom > 0 ? Cursors.SizeAll : Cursors.Default;
            if (screen.Cursor != want) screen.Cursor = want;
            if (!vPressed || vzoom <= 0) return;
            if (!vDragging && Math.Abs(p.X - vDown.X) + Math.Abs(p.Y - vDown.Y) < D(5)) return;
            vDragging = true;
            double s = ViewScale();
            vcenter = new PointF((float)(vPanFrom.X - (p.X - vDown.X) / s), (float)(vPanFrom.Y - (p.Y - vDown.Y) / s));
            LayoutVideo();
        }

        void ViewerUp(MouseButtons button, Point p) {
            screen.Capture = false;
            if (button == MouseButtons.Right) { if (CanZoom) ZoomMenu(screen, p, true); return; }
            if (button != MouseButtons.Left) return;
            if (vSkipUp) { vSkipUp = false; return; }
            if (!vPressed) return;
            vPressed = false;
            if (vDragging) { vDragging = false; return; }
            if (busy) return;
            clickWasPlaying = playing;
            clickPlayhead = tl.Playhead;
            clickTime = DateTime.Now;
            TogglePlay();
        }

        // Vô hiệu cửa sổ video => chuột (bấm / kéo / lăn / con trỏ) đi thẳng vào khung xem, WMP không giành focus bàn phím
        static void NoInput(Control c) {
            try { if (c != null && c.IsHandleCreated) EnableWindow(c.Handle, false); } catch { }
        }

        protected override void OnLoad(EventArgs e) {
            base.OnLoad(e);
            InitPlayer();
            Application.AddMessageFilter(this);
            poll.Start();
        }

        // Phát video bằng Windows Media Player; máy không có WMP => chỉ xem từng khung hình (lấy bằng ffmpeg)
        void InitPlayer() {
            try {
                wmp = new WmpHost();
                ((ISupportInitialize)wmp).BeginInit();
                wmp.Bounds = screen.ClientRectangle; // vị trí / cỡ đặt bởi LayoutVideo (vừa khung hoặc phóng to)
                screen.Controls.Add(wmp);
                ((ISupportInitialize)wmp).EndInit();
                wmp.CreateControl();
                object o = wmp.Ocx;
                if (o == null) throw new Exception(Lang.T("không tạo được control", "could not create the control"));
                ocx = o;
                ocx.uiMode = "none";
                ocx.stretchToFit = true;
                ocx.enableContextMenu = false;
                ocx.settings.autoStart = false;
                ocx.settings.mute = true;
                NoInput(wmp);
            } catch (Exception ex) {
                tool.Log(Lang.F("Không dùng được Windows Media Player ({0}): trình sửa video chỉ xem được từng khung hình",
                    "Windows Media Player is not available ({0}): the video editor can only show single frames", ex.Message));
                if (wmp != null) { try { screen.Controls.Remove(wmp); wmp.Dispose(); } catch { } }
                wmp = null;
                ocx = null;
                still = new PictureBox();
                still.Bounds = screen.ClientRectangle;
                still.SizeMode = PictureBoxSizeMode.StretchImage; // khung luôn đúng tỉ lệ video (LayoutVideo)
                still.BackColor = Color.Black;
                screen.Controls.Add(still);
                still.CreateControl();
                NoInput(still);
            }
            LayoutVideo();
        }

        bool HasPlayer { get { return wmp != null; } }

        // ---------- Mở video ----------

        public void LoadVideo(string path) {
            if (busy) return;
            if (playing) Pause();
            seekTarget = -1;
            primeRetry = 0;
            file = path;
            statusPath = null;
            info = Ffmpeg.Probe(exe, path);
            UpdateSoundBtn();
            marks = new List<VMark>();
            undo.Clear();
            dirty = false;
            tl.Marks = marks;
            tl.SelA = tl.SelB = -1;
            tl.Playhead = 0;
            ClearThumbs();
            vzoom = 0;
            LayoutVideo();
            LayoutTransport();
            if (info.Duration <= 0) {
                tl.Duration = 1;
                tl.Fit();
                UpdateAll();
                Status(Lang.T("Không đọc được video (file hỏng hoặc đang quay dở?): ", "Could not read the video (file damaged or still recording?): ") + path, true);
                return;
            }
            if (info.Fps <= 0 || info.Fps > 240) info.Fps = 15;
            tl.Duration = info.Duration;
            tl.Fps = info.Fps;
            tl.Fit();
            StartThumbs();
            if (HasPlayer) {
                try { ocx.URL = path; Prime(0); } catch (Exception ex) { Status(Lang.T("Windows Media Player không mở được video: ", "Windows Media Player could not open the video: ") + ex.Message, true); }
            } else ShowStill(0);
            UpdateAll();
            Status(Lang.T("Kéo chuột trên timeline để chọn đoạn thừa rồi bấm Cắt bỏ đoạn (Delete) hoặc Tăng tốc (S). Video gốc luôn được giữ nguyên.",
                "Drag on the timeline to select unwanted parts, then click Cut segment (Delete) or Speed up (S). The original video is always kept."), false);
            tl.Focus();
        }

        void OpenOther() {
            if (busy) return;
            if (dirty && MessageBox.Show(this, Lang.T("Các đoạn đã đánh dấu chưa được lưu. Mở video khác và bỏ thay đổi?",
                    "The marked segments have not been saved. Open another video and discard the changes?"), Lang.T("Sửa video", "Edit video"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            using (OpenFileDialog d = new OpenFileDialog()) {
                d.Filter = "Video|*.mp4;*.mkv;*.mov;*.avi;*.wmv;*.webm|" + Lang.T("Tất cả", "All files") + "|*.*";
                if (file != "") d.InitialDirectory = Path.GetDirectoryName(file);
                if (d.ShowDialog(this) != DialogResult.OK) return;
                VideoEditor other = all.FirstOrDefault(x => x != this && string.Equals(x.file, d.FileName, StringComparison.OrdinalIgnoreCase));
                if (other != null) { Win.BringToFront(other); return; }
                LoadVideo(d.FileName);
            }
        }

        // Nối thêm video: chọn video + kiểu chuyển cảnh => lưu thành <tên>_merged.mp4 (mã hoá lại), xong mở luôn video đó để sửa tiếp
        void MergeVideos() {
            if (busy || !Ready()) return;
            if (dirty && MessageBox.Show(this, Lang.T("Video đang mở có thay đổi chưa lưu. Video nối sẽ dùng bản gốc (chưa sửa). Tiếp tục?",
                    "The open video has unsaved changes. The joined video will use the original (unedited) file. Continue?"), Lang.T("Nối video", "Join videos"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            List<string> fs;
            string tr;
            using (MergeForm m = new MergeForm(file)) {
                if (m.ShowDialog(this) != DialogResult.OK || m.Files.Count < 2) return;
                fs = new List<string>(m.Files);
                tr = m.Transition;
            }
            if (playing) Pause();
            string first = fs[0];
            string target = Util.Unique(Path.Combine(Path.GetDirectoryName(first), Path.GetFileNameWithoutExtension(first) + "_merged.mp4"));
            string tmp = Path.Combine(Path.GetDirectoryName(target), Path.GetFileNameWithoutExtension(target) + ".saving.mp4");
            SetBusy(true, Lang.T("Đang đọc các video...", "Reading the videos..."));
            double total;
            string err;
            string args = VideoMerge.Args(exe, fs, tr, out total, out err);
            if (args == null) { SetBusy(false, null); Status(Lang.T("Không nối được video: ", "Could not join the videos: ") + err, true); return; }
            string title = Lang.F("Đang nối {0} video", "Joining {0} videos", fs.Count);
            RunFf(title, args + " -y " + Ffmpeg.Q(tmp), total, 0, 100, delegate(int code, string log) {
                bool cancelled = cancelReq;
                SetBusy(false, null);
                if (cancelled) { TryDelete(tmp); Status(Lang.T("Đã huỷ nối video", "Joining cancelled"), false); return; }
                if (code != 0 || !File.Exists(tmp)) {
                    TryDelete(tmp);
                    Status(Lang.T("Nối video không thành công: ", "Joining the videos failed: ") + Ffmpeg.LastLine(log), true);
                    tool.Log(Lang.F("LỖI nối video {0}: {1}", "ERROR joining videos {0}: {1}", target, Ffmpeg.LastLine(log)));
                    return;
                }
                if (!Commit(tmp, target)) return;
                tool.Log(Lang.F("Đã nối {0} video: {1} ({2})", "Joined {0} videos: {1} ({2})", fs.Count, target, Timeline.Fmt(total, true)));
                tool.NotifyMediaSaved(target);
                Toast.Show(this, Lang.T("Đã nối video", "Videos joined"), Path.GetFileName(target) + " · " + Timeline.Fmt(total, false), true);
                LoadVideo(target);
            });
        }

        // ---------- Ảnh thu nhỏ trên timeline (chỉ giải mã khung hình gốc => nhanh) ----------

        void StartThumbs() {
            double step = Math.Max(1, info.Duration / 90);
            int h = D(64);
            thumbDir = Path.Combine(AppInfo.TempDir, "thumbs_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(thumbDir);
            string dir = thumbDir, forFile = file;
            string args = "-hide_banner -loglevel error -skip_frame nokey -i " + Ffmpeg.Q(file)
                + " -vf \"fps=" + (1 / step).ToString("0.######", CultureInfo.InvariantCulture) + ",scale=-2:" + h + "\" -q:v 5 -y "
                + Ffmpeg.Q(Path.Combine(dir, "t_%05d.jpg"));
            thumbJob = FfJob.Start(exe, args, null, delegate(int code, string log) {
                thumbJob = null;
                if (IsDisposed || forFile != file) { TryDeleteDir(dir); return; }
                List<Image> imgs = new List<Image>();
                try {
                    foreach (string f in Directory.GetFiles(dir, "t_*.jpg").OrderBy(x => x, StringComparer.Ordinal)) imgs.Add(LoadBitmap(f));
                } catch { }
                tl.Thumbs = imgs;
                tl.ThumbStep = step;
                tl.Invalidate();
                TryDeleteDir(dir);
            });
        }

        void ClearThumbs() {
            if (thumbJob != null) { thumbJob.Cancel(); thumbJob = null; }
            foreach (Image i in tl.Thumbs) if (i != null) i.Dispose();
            tl.Thumbs = new List<Image>();
        }

        static Bitmap LoadBitmap(string f) {
            using (MemoryStream ms = new MemoryStream(File.ReadAllBytes(f)))
            using (Image tmp = Image.FromStream(ms)) return new Bitmap(tmp);
        }

        static void TryDelete(string f) { try { if (File.Exists(f)) File.Delete(f); } catch { } }
        static void TryDeleteDir(string d) { try { if (Directory.Exists(d)) Directory.Delete(d, true); } catch { } }

        // ---------- Phát / tua ----------

        int Fps() { return Math.Max(1, Math.Min(60, (int)Math.Round(info.Fps <= 0 ? 15 : info.Fps))); }

        double FrameRate() { return info.Fps > 0 ? info.Fps : 15; }

        // Khung xa nhất xem được khi đứng hình: tua vào đúng khung cuối cùng của file thì WMP chạm hết video
        // và tự dừng (màn hình đen) => dừng ở khung áp chót (chỉ thiếu đúng 1 khung cuối)
        int LastFrame() { return Math.Max(0, (int)Math.Ceiling(info.Duration * FrameRate() - 1e-6) - 2); }

        // Số thứ tự khung hình đang hiện ở thời điểm t (khung có thời điểm bắt đầu <= t)
        int FrameIndex(double t) {
            return Math.Max(0, Math.Min(LastFrame(), (int)Math.Floor(t * FrameRate() + 1e-6)));
        }

        // Thời điểm đặt đầu phát để hiện khung idx (lệch 1ms vào trong khung cho chắc, vẫn hiện tròn số giây)
        double FrameTime(int idx) { return idx / FrameRate() + 0.001; }

        // WMP chỉ hiện hình sau khi đã phát => phát rồi dừng ngay, sau đó hiện đúng khung tại t (Poll làm tiếp)
        void Prime(double t) {
            primeAt = t;
            primed = false;
            stepMode = false;
            primeSince = DateTime.Now;
            // Phát từ trước t một chút: sát cuối video mà phát ngay tại t thì hết video trước khi kịp dừng
            try { ocx.controls.currentPosition = Math.Max(0, Math.Min(t, info.Duration - 0.6)); } catch { }
            ocx.controls.play();
        }

        // WMP đang dừng: chỉ gán currentPosition thì vị trí đổi nhưng hình KHÔNG đổi (lỗi tua mà khung hình đứng yên).
        // Lần đầu sau khi dừng: gán vị trí + step(1) => WMP hiện đúng khung hình tại t và vào chế độ xem từng khung;
        // trong chế độ đó chỉ cần gán currentPosition là hình cập nhật ngay. Phát lại (play) => thoát chế độ này.
        void ShowFrame(double t) {
            t = Math.Max(0, Math.Min(t, FrameTime(LastFrame())));
            try { ocx.controls.currentPosition = t; } catch { return; }
            if (stepMode) return;
            if (!noStep) {
                try { ocx.controls.step(1); stepMode = true; return; } catch { noStep = true; }
            }
            Prime(t); // WMP không hỗ trợ step: phát rồi dừng ngay để hiện hình (lệch vài khung)
        }

        double CurrentPos() {
            try { return (double)ocx.controls.currentPosition; } catch { return tl.Playhead; }
        }

        void SetRate(double r) {
            if (r == rate || !HasPlayer) return;
            try { ocx.settings.rate = r; } catch { }
            rate = r;
        }

        public VMark MarkAt(double t) { return marks.FirstOrDefault(m => t >= m.A && t < m.B); }

        void Poll() {
            UpdatePillVisible();
            if (file == "" || info.Duration <= 0) return;
            if (!HasPlayer) {
                if (seekTarget >= 0 && stillJob == null) { double t = seekTarget; seekTarget = -1; ShowStill(t); }
                return;
            }
            int st;
            try { st = (int)ocx.playState; } catch { return; }
            if (!primed) {
                if (st == 3) {
                    ocx.controls.pause();
                    primed = true;
                    if (noStep) ocx.controls.currentPosition = primeAt;
                    else ShowFrame(primeAt); // dừng thường lệch vài khung => hiện lại đúng khung tại primeAt
                } else if ((st == 1 || st == 8 || st == 10) && (DateTime.Now - primeSince).TotalMilliseconds > 500 && primeRetry < 5) {
                    primeRetry++; // WMP bỏ qua lệnh phát (vd đúng lúc vừa hết video) => thử lại
                    Prime(primeAt);
                }
                return;
            }
            if (!playing && (st == 1 || st == 10) && primeRetry < 5) {
                // WMP tự dừng hẳn khi đang đứng hình (màn hình đen) => hiện lại khung hình
                primeRetry++;
                double t = seekTarget >= 0 ? seekTarget : tl.Playhead;
                seekTarget = -1;
                Prime(t);
                return;
            }
            if (seekTarget >= 0) {
                double t = Math.Min(seekTarget, Math.Max(0, info.Duration - 0.5 / Fps()));
                seekTarget = -1;
                if (!playing) { ShowFrame(t); return; }
                try { ocx.controls.currentPosition = t; } catch { }
            }
            if (!playing) return;
            if (st == 1 || st == 8 || st == 10) {
                // Hết video: giữ khung hình cuối
                playing = false;
                SyncMute();
                SetRate(1);
                Prime(Math.Max(0, info.Duration - 1.0 / Fps()));
                tl.Playhead = info.Duration;
                UpdatePlayState();
                tl.Invalidate();
                UpdateTime();
                return;
            }
            double pos = CurrentPos();
            if (previewEdits.Checked) {
                VMark m = MarkAt(pos);
                if (m != null && m.Speed == 0) {
                    if (m.B >= info.Duration - 0.05) { Pause(); SeekTo(m.A); return; } // cắt tới hết video => dừng ở đầu đoạn cắt
                    ocx.controls.currentPosition = m.B + 0.001;
                    pos = m.B;
                    m = MarkAt(pos);
                }
                SetRate(m != null && m.Speed > 0 ? m.Speed : 1);
            } else SetRate(1);
            SyncMute();
            // Sắp hết video: tự dừng ở khung xem được cuối cùng (để WMP chạm hết video thì màn hình đen 1 thoáng)
            if (pos >= LastFrame() / FrameRate()) { Pause(); SeekTo(info.Duration); return; }
            tl.Playhead = pos;
            tl.EnsureVisible(pos);
            tl.Invalidate();
            UpdateTime();
        }

        void TogglePlay() { if (playing) Pause(); else Play(); }

        void ToggleSound() {
            soundOn = !soundOn;
            UpdateSoundBtn();
            SyncMute();
        }

        void UpdateSoundBtn() {
            soundBtn.Enabled = info.HasAudio;
            soundBtn.Glyph = info.HasAudio && soundOn ? "\uE767" : "\uE74F";
            tips.SetToolTip(soundBtn, !info.HasAudio ? Lang.T("Video này không có tiếng", "This video has no audio")
                : soundOn ? Lang.T("Đang bật tiếng khi phát (bấm để tắt)", "Sound is on while playing (click to mute)") : Lang.T("Đang tắt tiếng (bấm để bật)", "Sound is muted (click to unmute)"));
        }

        // WMP chỉ phát tiếng khi đang phát thật ở tốc độ 1x (đoạn tua nhanh: video lưu ra cũng im lặng)
        void SyncMute() {
            if (ocx == null) return;
            bool mute = !(playing && soundOn && info.HasAudio && rate == 1);
            if (mute == lastMute) return;
            lastMute = mute;
            try { ocx.settings.mute = mute; } catch { }
        }

        void Play() {
            if (busy || file == "" || info.Duration <= 0) return;
            if (!HasPlayer) { Status(Lang.T("Máy không có Windows Media Player nên không phát được, chỉ xem từng khung hình (← →)",
                "Windows Media Player is not available, so playback is off; you can only step through frames (← →)"), true); return; }
            if (!primed) return;
            double t = tl.Playhead;
            if (t >= LastFrame() / FrameRate()) t = 0; // đang ở cuối => phát lại từ đầu
            if (previewEdits.Checked) {
                VMark m = MarkAt(t);
                if (m != null && m.Speed == 0) t = m.B >= info.Duration - 0.05 ? 0 : m.B;
            }
            seekTarget = -1;
            ocx.controls.currentPosition = t;
            ocx.controls.play();
            stepMode = false;
            playing = true;
            SyncMute();
            UpdatePlayState();
        }

        void Pause() {
            if (!playing) return;
            playing = false;
            SyncMute();
            try { ocx.controls.pause(); } catch { }
            SetRate(1);
            stepMode = false;
            tl.Playhead = Math.Min(info.Duration, CurrentPos());
            // Lúc dừng WMP thường hiện khung đi trước vị trí báo về 1-2 khung => hiện lại đúng khung tại đầu phát
            // (để Chụp khung hình / Đầu đoạn / Cuối đoạn khớp với hình đang thấy)
            seekTarget = tl.Playhead;
            UpdatePlayState();
            tl.Invalidate();
            UpdateTime();
        }

        // Đưa đầu phát tới t (timeline gọi liên tục khi kéo => gộp lại, Poll mới tua thật)
        public void SeekTo(double t) {
            if (info.Duration <= 0) return;
            t = Math.Max(0, Math.Min(info.Duration, t));
            tl.Playhead = t;
            seekTarget = t;
            primeRetry = 0;
            tl.EnsureVisible(t);
            tl.Invalidate();
            UpdateTime();
        }

        void Step(double sec) {
            if (playing) Pause();
            SeekTo(tl.Playhead + sec);
        }

        // Tới / lùi n khung hình, bám đúng lưới khung hình của video
        void StepFrames(int n) {
            if (playing) Pause();
            if (info.Duration <= 0) return;
            int idx = FrameIndex(tl.Playhead) + n;
            SeekTo(FrameTime(Math.Max(0, Math.Min(idx, FrameIndex(info.Duration)))));
        }

        // Không có WMP: lấy đúng khung hình t bằng ffmpeg
        void ShowStill(double t) {
            if (still == null || file == "") return;
            if (stillJob != null) { seekTarget = t; return; }
            string dir = AppInfo.TempDir;
            Directory.CreateDirectory(dir);
            string png = Path.Combine(dir, "still_" + GetHashCode() + ".png");
            double seek = Math.Max(0, (FrameIndex(t) - 0.5) / FrameRate()); // khung chứa t (giống Chụp khung hình)
            stillJob = FfJob.Start(exe, "-hide_banner -loglevel error -ss " + Ffmpeg.F(seek) + " -i " + Ffmpeg.Q(file) + " -frames:v 1 -y " + Ffmpeg.Q(png), null,
                delegate(int code, string log) {
                    stillJob = null;
                    if (IsDisposed || code != 0 || !File.Exists(png)) return;
                    Image old = still.Image;
                    try { still.Image = LoadBitmap(png); } catch { }
                    if (old != null) old.Dispose();
                    TryDelete(png);
                });
        }

        // ---------- Chọn đoạn / đánh dấu ----------

        void SetIn() {
            double t = tl.Playhead;
            tl.SelA = t;
            if (tl.SelB <= t) tl.SelB = info.Duration;
            OnSelectionChanged();
            tl.Invalidate();
        }

        void SetOut() {
            double t = tl.Playhead;
            tl.SelB = t;
            if (tl.SelA < 0 || tl.SelA >= t) tl.SelA = 0;
            OnSelectionChanged();
            tl.Invalidate();
        }

        void ClearSel() {
            tl.SelA = tl.SelB = -1;
            OnSelectionChanged();
            tl.Invalidate();
        }

        void PushUndo() {
            undo.Push(marks.Select(m => m.Clone()).ToList());
        }

        void Undo() {
            if (busy) return;
            if (undo.Count == 0) { Status(Lang.T("Không còn gì để hoàn tác", "Nothing to undo"), false); return; }
            marks = undo.Pop();
            tl.Marks = marks;
            dirty = true;
            Changed(Lang.T("Đã hoàn tác", "Undone"));
        }

        bool NeedSel() {
            if (tl.HasSel) return true;
            Status(Lang.T("Chưa chọn đoạn nào: kéo chuột trên timeline, hoặc bấm I (đầu đoạn) / O (cuối đoạn) tại vị trí đang xem",
                "No segment selected: drag on the timeline, or press I (start) / O (end) at the current position"), true);
            return false;
        }

        // speed = 0: cắt bỏ; > 1: tua nhanh. Đoạn mới đè lên phần trùng của đoạn cũ
        void Mark(double speed) {
            if (busy || !NeedSel()) return;
            double a = Math.Max(0, tl.SelA), b = Math.Min(info.Duration, tl.SelB);
            if (b - a < 0.01) { Status(Lang.T("Đoạn chọn quá ngắn", "The selected segment is too short"), true); return; }
            PushUndo();
            Apply(a, b, speed);
            ClearSel();
            dirty = true;
            if (speed == 0 && tl.Playhead >= a && tl.Playhead < b) SeekTo(b);
            Changed(speed == 0 ? Lang.F("Đã cắt bỏ {0} ({1} → {2})", "Cut {0} ({1} → {2})", Timeline.Dur(b - a), Timeline.Fmt(a, true), Timeline.Fmt(b, true))
                : Lang.F("Đã tua nhanh {0}x đoạn {1} → {2}: {3} còn {4}", "Sped up {1} → {2} by {0}x: {3} becomes {4}",
                    Ffmpeg.F(speed), Timeline.Fmt(a, true), Timeline.Fmt(b, true), Timeline.Dur(b - a), Timeline.Dur((b - a) / speed)));
        }

        void Unmark() {
            if (busy || !NeedSel()) return;
            double a = Math.Max(0, tl.SelA), b = Math.Min(info.Duration, tl.SelB);
            if (!marks.Any(m => m.B > a && m.A < b)) { Status(Lang.T("Đoạn đang chọn chưa bị cắt / tua nhanh", "The selected segment is not cut or sped up"), false); return; }
            PushUndo();
            Apply(a, b, 1);
            ClearSel();
            dirty = true;
            Changed(Lang.T("Đã bỏ đánh dấu đoạn ", "Unmarked segment ") + Timeline.Fmt(a, true) + " → " + Timeline.Fmt(b, true));
        }

        void Apply(double a, double b, double speed) {
            List<VMark> res = new List<VMark>();
            foreach (VMark m in marks) {
                if (m.B <= a || m.A >= b) { res.Add(m); continue; }
                if (m.A < a) res.Add(new VMark { A = m.A, B = a, Speed = m.Speed });
                if (m.B > b) res.Add(new VMark { A = b, B = m.B, Speed = m.Speed });
            }
            if (speed != 1) res.Add(new VMark { A = a, B = b, Speed = speed });
            res = res.Where(m => m.B - m.A > 0.001).OrderBy(m => m.A).ToList();
            // Gộp các đoạn liền nhau cùng loại
            List<VMark> merged = new List<VMark>();
            foreach (VMark m in res) {
                VMark last = merged.Count > 0 ? merged[merged.Count - 1] : null;
                if (last != null && last.Speed == m.Speed && m.A <= last.B + 0.001) last.B = Math.Max(last.B, m.B);
                else merged.Add(m.Clone());
            }
            marks = merged;
            tl.Marks = marks;
        }

        // Các đoạn giữ lại để xuất (Speed 1 = bình thường)
        List<VMark> Pieces() {
            List<VMark> p = new List<VMark>();
            double t = 0;
            foreach (VMark m in marks.OrderBy(x => x.A)) {
                if (m.A > t) p.Add(new VMark { A = t, B = m.A, Speed = 1 });
                if (m.Speed > 0) p.Add(m.Clone());
                t = Math.Max(t, m.B);
            }
            if (info.Duration > t) p.Add(new VMark { A = t, B = info.Duration, Speed = 1 });
            return p.Where(x => x.B - x.A >= 0.02).ToList();
        }

        double ResultDuration() { return Pieces().Sum(x => (x.B - x.A) / x.Speed); }

        public void OnSelectionChanged() { UpdateSel(); }

        void Changed(string msg) {
            UpdateAll();
            if (msg != null) Status(msg, false);
        }

        public void TimelineMenu(double t, Point p) {
            if (busy) return;
            ContextMenuStrip m = new ContextMenuStrip();
            if (tl.HasSel) {
                m.Items.Add(Lang.T("Cắt bỏ đoạn đang chọn\tDelete", "Cut selected segment\tDelete"), null, delegate { Safe(delegate { Mark(0); }); });
                ToolStripMenuItem sp = new ToolStripMenuItem(Lang.T("Tua nhanh đoạn đang chọn", "Speed up selected segment"));
                foreach (int s in new int[] { 2, 4, 8, 16 }) {
                    int v = s;
                    sp.DropDownItems.Add(s + "x", null, delegate { Safe(delegate { lastSpeed = v; Mark(v); UpdateSpeedTip(); }); });
                }
                m.Items.Add(sp);
                m.Items.Add(Lang.T("Bỏ đánh dấu đoạn đang chọn\tR", "Unmark selected segment\tR"), null, delegate { Safe(Unmark); });
                m.Items.Add(new ToolStripSeparator());
            }
            VMark mk = MarkAt(t);
            if (mk != null) {
                VMark k = mk;
                m.Items.Add(k.Speed == 0 ? Lang.T("Chọn đoạn cắt này", "Select this cut segment") : Lang.T("Chọn đoạn tua nhanh này", "Select this sped-up segment"), null, delegate {
                    tl.SelA = k.A; tl.SelB = k.B; OnSelectionChanged(); tl.Invalidate();
                });
                m.Items.Add(k.Speed == 0 ? Lang.T("Bỏ cắt đoạn này (giữ lại)", "Remove cut from this segment (keep it)") : Lang.T("Bỏ tua nhanh đoạn này", "Remove speed-up from this segment"), null, delegate {
                    Safe(delegate { PushUndo(); marks.Remove(k); tl.Marks = marks; dirty = true; Changed(Lang.T("Đã bỏ đánh dấu đoạn ", "Unmarked segment ") + Timeline.Fmt(k.A, true) + " → " + Timeline.Fmt(k.B, true)); });
                });
                ToolStripMenuItem to = new ToolStripMenuItem(Lang.T("Đổi thành", "Change to"));
                foreach (int s in new int[] { 0, 2, 4, 8, 16 }) {
                    int v = s;
                    if (v == k.Speed) continue;
                    to.DropDownItems.Add(v == 0 ? Lang.T("Cắt bỏ", "Cut") : Lang.F("Tua nhanh {0}x", "Speed up {0}x", v), null, delegate {
                        Safe(delegate { PushUndo(); k.Speed = v; Apply(k.A, k.B, v); dirty = true; Changed(null); });
                    });
                }
                m.Items.Add(to);
                m.Items.Add(new ToolStripSeparator());
            }
            m.Items.Add(Lang.T("Đặt đầu đoạn chọn tại đây", "Set selection start here"), null, delegate { SeekTo(t); SetIn(); });
            m.Items.Add(Lang.T("Đặt cuối đoạn chọn tại đây", "Set selection end here"), null, delegate { SeekTo(t); SetOut(); });
            if (tl.HasSel) m.Items.Add(Lang.T("Bỏ chọn\tEsc", "Deselect\tEsc"), null, delegate { ClearSel(); });
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(Lang.T("Xem toàn bộ timeline\t\\", "Show whole timeline\t\\"), null, delegate { tl.Fit(); });
            m.Show(tl, p);
        }

        // ---------- Hiển thị ----------

        void Status(string text, bool error) {
            statusPath = null;
            statusText.IsLink = false;
            statusText.Text = text;
            statusText.ForeColor = error ? Color.FromArgb(196, 43, 28) : Color.FromArgb(50, 50, 56);
        }

        void StatusFile(string text, string path) {
            Status(text + Lang.T("   (bấm để mở thư mục)", "   (click to open the folder)"), false);
            statusPath = path;
            statusText.IsLink = true;
        }

        void UpdateAll() {
            UpdateTime();
            UpdateSel();
            UpdatePlayState();
            string name = file == "" ? Lang.T("Sửa video", "Edit video") : Path.GetFileName(file) + Lang.T(" – Sửa video", " – Edit video");
            Text = (dirty ? "● " : "") + name;
            if (info.Duration > 0) {
                string s = info.Width + "×" + info.Height + " · " + Fps() + Lang.T(" khung hình/giây · Gốc ", " fps · Original ") + Timeline.Fmt(info.Duration, true);
                if (marks.Count > 0) s += Lang.T("  →  Sau khi sửa ", "  →  Edited ") + Timeline.Fmt(ResultDuration(), true);
                infoLabel.Text = s;
            } else infoLabel.Text = "";
            tl.Invalidate();
        }

        // Giờ vẽ trên thanh phát (PaintTransport): chỉ vẽ lại vùng giờ
        void UpdateTime() {
            if (timeW <= 0) transport.Invalidate();
            else transport.Invalidate(new Rectangle(0, 0, D(16) + timeW + D(12), transport.Height));
        }

        // Đoạn đang chọn hiện ở chân timeline (PaintFooter)
        void UpdateSel() { footer.Invalidate(); }

        void UpdatePlayState() {
            playBtn.Glyph = playing ? "" : "";
        }

        // ---------- Xuất file ----------

        string Suffix() { return string.IsNullOrEmpty(tool.EditSuffix) ? "_edited" : tool.EditSuffix; }

        // <tên>_edited.mp4 cạnh video gốc; đang sửa chính file _edited => thêm số (_edited_2...)
        string OutputPath(string ext) {
            string dir = Path.GetDirectoryName(file), n = Path.GetFileNameWithoutExtension(file), suf = Suffix();
            if (n.EndsWith(suf, StringComparison.OrdinalIgnoreCase)) return Util.Unique(Path.Combine(dir, n + ext));
            return Path.Combine(dir, n + suf + ext);
        }

        // [0:v] -> các đoạn giữ lại (đã đổi tốc độ) -> nối thành [cat]
        static string EditFilter(List<VMark> ps) {
            StringBuilder f = new StringBuilder();
            for (int i = 0; i < ps.Count; i++) {
                VMark p = ps[i];
                f.Append("[0:v]trim=start=" + Ffmpeg.F(p.A) + ":end=" + Ffmpeg.F(p.B)
                    + ",setpts=" + (p.Speed == 1 ? "PTS-STARTPTS" : "(PTS-STARTPTS)/" + Ffmpeg.F(p.Speed)) + "[p" + i + "];");
            }
            for (int i = 0; i < ps.Count; i++) f.Append("[p" + i + "]");
            f.Append("concat=n=" + ps.Count + ":v=1:a=0[cat]");
            return f.ToString();
        }

        bool Ready() {
            if (file == "" || info.Duration <= 0) { Status(Lang.T("Chưa mở video", "No video open"), true); return false; }
            return true;
        }

        void SetBusy(bool on, string text) {
            if (on && playing) Pause();
            busy = on;
            cancelReq = false;
            bar.Enabled = !on;
            transport.Enabled = !on;
            tl.Enabled = !on;
            progress.Value = 0;
            progress.Visible = on;
            cancelLink.Visible = on;
            if (text != null) Status(text, false);
        }

        void CancelJob() {
            cancelReq = true;
            if (job != null) job.Cancel();
            if (smart != null) smart.Cancel();
        }

        void RunFf(string title, string args, double total, int from, int span, Action<int, string> done) {
            job = FfJob.Start(exe, args, delegate(double sec) {
                if (!busy) return;
                int v = from + (int)(span * Math.Min(1, sec / Math.Max(0.01, total)));
                progress.Value = Math.Max(0, Math.Min(100, v));
                statusText.Text = title + "...  " + progress.Value + "%";
            }, delegate(int code, string log) {
                job = null;
                done(code, log);
            });
        }

        // Ghi file tạm xong mới đổi tên => huỷ / lỗi giữa chừng không làm hỏng file cũ
        bool Commit(string tmp, string target) {
            try {
                if (File.Exists(target)) File.Delete(target);
                File.Move(tmp, target);
                return true;
            } catch (Exception ex) {
                TryDelete(tmp);
                Status(Lang.F("Không ghi được {0} (file đang mở ở chỗ khác?): {1}", "Could not write {0} (is the file open elsewhere?): {1}", target, ex.Message), true);
                return false;
            }
        }

        void SaveMp4() {
            if (busy || !Ready()) return;
            if (marks.Count == 0) { Status(Lang.T("Chưa có thay đổi: kéo chọn đoạn trên timeline rồi bấm Cắt bỏ đoạn / Tăng tốc",
                "No changes yet: select a segment on the timeline, then click Cut segment / Speed up"), true); return; }
            List<VMark> ps = Pieces();
            if (ps.Count == 0) { Status(Lang.T("Đã cắt bỏ toàn bộ video, không còn gì để lưu", "The whole video has been cut, nothing left to save"), true); return; }
            string target = OutputPath(".mp4");
            string tmp = Path.Combine(Path.GetDirectoryName(target), Path.GetFileNameWithoutExtension(target) + ".saving.mp4");
            double total = ps.Sum(p => (p.B - p.A) / p.Speed);
            string fastTitle = Lang.T("Đang lưu video (lưu nhanh)", "Saving video (fast save)");
            SetBusy(true, fastTitle + "...");
            // Lưu nhanh (cắt thông minh: copy nguyên phần không đổi, chỉ mã hoá lại chỗ cắt + đoạn tua nhanh) trước;
            // video không hợp / lỗi giữa chừng => mã hoá lại toàn bộ như cũ. Phần mã hoá lại dùng đúng thiết lập lúc quay (khớp thông số)
            smart = SmartCut.Start(exe, file, info.Codec, ps, Fps(), Ffmpeg.H264Args(exe, true) + " -g " + Fps(), info.HasAudio, tmp, delegate(double v) {
                if (!busy) return;
                progress.Value = Math.Max(0, Math.Min(100, (int)(v * 100)));
                statusText.Text = fastTitle + "...  " + progress.Value + "%";
            }, delegate(SmartCut.Result r, string note) {
                smart = null;
                if (r == SmartCut.Result.Cancelled || cancelReq) {
                    SetBusy(false, null);
                    TryDelete(tmp);
                    Status(Lang.T("Đã huỷ lưu video", "Video saving cancelled"), false);
                    return;
                }
                if (r == SmartCut.Result.Ok) {
                    tool.Log(Lang.F("Lưu nhanh: {0}", "Fast save: {0}", note));
                    SavedMp4(target, tmp, total, true);
                    return;
                }
                tool.Log(Lang.F("Không lưu nhanh được ({0}) => mã hoá lại toàn bộ video", "Fast save not possible ({0}) => re-encoding the whole video", note));
                SaveMp4Full(ps, target, tmp, total);
            });
        }

        // Cách cũ: giải mã + mã hoá lại toàn bộ (mọi loại video đều được, chậm hơn nhiều)
        void SaveMp4Full(List<VMark> ps, string target, string tmp, double total) {
            string args = "-hide_banner -loglevel error -nostats -progress pipe:1 -i " + Ffmpeg.Q(file)
                + " -filter_complex \"" + EditFilter(ps) + ";[cat]fps=" + Fps() + "[out]"
                + (info.HasAudio ? ";" + SmartCut.EditAudioFilter(ps, "[0:a]") + "\" -map \"[out]\" -map \"[acat]\" -c:a aac -b:a 192k" : "\" -map \"[out]\" -an")
                + " " + Ffmpeg.H264Args(exe, false) + " -movflags +faststart -y " + Ffmpeg.Q(tmp);
            SetBusy(true, Lang.T("Đang lưu video...", "Saving video..."));
            RunFf(Lang.T("Đang lưu video", "Saving video"), args, total, 0, 100, delegate(int code, string log) {
                bool cancelled = cancelReq;
                SetBusy(false, null);
                if (cancelled) { TryDelete(tmp); Status(Lang.T("Đã huỷ lưu video", "Video saving cancelled"), false); return; }
                if (code != 0 || !File.Exists(tmp)) {
                    TryDelete(tmp);
                    Status(Lang.T("Lưu video không thành công: ", "Saving the video failed: ") + Ffmpeg.LastLine(log), true);
                    tool.Log(Lang.F("LỖI lưu video {0}: {1}", "ERROR saving video {0}: {1}", target, Ffmpeg.LastLine(log)));
                    return;
                }
                SavedMp4(target, tmp, total, false);
            });
        }

        void SavedMp4(string target, string tmp, double total, bool fast) {
            SetBusy(false, null);
            if (!Commit(tmp, target)) return;
            dirty = false;
            UpdateAll();
            string how = fast ? Lang.T("lưu nhanh, phần không cắt giữ nguyên chất lượng gốc", "fast save, uncut parts keep their original quality")
                : Lang.T("mã hoá lại toàn bộ", "fully re-encoded");
            tool.Log(Lang.F("Đã lưu video đã sửa: {0} ({1}, {2})", "Saved edited video: {0} ({1}, {2})", target, Timeline.Fmt(total, true), how));
            StatusFile(Lang.F("Đã lưu {0} – dài {1} ({2})", "Saved {0} – length {1} ({2})", Path.GetFileName(target), Timeline.Fmt(total, true), how), target);
            Toast.Show(this, Lang.T("Đã lưu video", "Video saved"),
                Lang.F("{0} · dài {1} · video gốc giữ nguyên", "{0} · length {1} · original video kept", Path.GetFileName(target), Timeline.Fmt(total, false)), true);
            tool.NotifyMediaSaved(target);
        }

        void SaveGif() {
            if (busy || !Ready()) return;
            List<VMark> ps = Pieces();
            if (ps.Count == 0) { Status(Lang.T("Đã cắt bỏ toàn bộ video, không còn gì để xuất", "The whole video has been cut, nothing left to export"), true); return; }
            string dir = Path.GetDirectoryName(file);
            string target = marks.Count == 0 ? Path.Combine(dir, Path.GetFileNameWithoutExtension(file) + ".gif") : OutputPath(".gif");
            string tmp = Path.Combine(dir, Path.GetFileNameWithoutExtension(target) + ".saving.gif");
            string tdir = AppInfo.TempDir;
            Directory.CreateDirectory(tdir);
            string pal = Path.Combine(tdir, "palette_" + Guid.NewGuid().ToString("N") + ".png");
            int gw = tool.GifWidth;
            if (gw <= 0 || (info.Width > 0 && gw > info.Width)) gw = info.Width;
            string pre = EditFilter(ps) + ";[cat]fps=" + tool.GifFps + (gw > 0 ? ",scale=" + gw + ":-1:flags=lanczos" : "");
            double total = ps.Sum(p => (p.B - p.A) / p.Speed);
            string head = "-hide_banner -loglevel error -nostats -progress pipe:1 -i " + Ffmpeg.Q(file);
            // Bước 1: tạo bảng màu chung; bước 2: dùng bảng màu đó để ra GIF đẹp, nhẹ
            string a1 = head + " -filter_complex \"" + pre + ",palettegen=stats_mode=diff[out]\" -map \"[out]\" -frames:v 1 -y " + Ffmpeg.Q(pal);
            string a2 = head + " -i " + Ffmpeg.Q(pal) + " -filter_complex \"" + pre + "[x];[x][1:v]paletteuse=dither=bayer:bayer_scale=4:diff_mode=rectangle[out]\""
                + " -map \"[out]\" -loop 0 -y " + Ffmpeg.Q(tmp);
            SetBusy(true, Lang.T("Đang xuất GIF (bước 1/2: tạo bảng màu)...", "Exporting GIF (step 1/2: building palette)..."));
            RunFf(Lang.T("Đang xuất GIF (bước 1/2: tạo bảng màu)", "Exporting GIF (step 1/2: building palette)"), a1, total, 0, 30, delegate(int c1, string l1) {
                if (cancelReq || c1 != 0 || !File.Exists(pal)) {
                    bool cancelled = cancelReq;
                    SetBusy(false, null);
                    TryDelete(pal);
                    Status(cancelled ? Lang.T("Đã huỷ xuất GIF", "GIF export cancelled") : Lang.T("Xuất GIF không thành công: ", "GIF export failed: ") + Ffmpeg.LastLine(l1), !cancelled);
                    return;
                }
                RunFf(Lang.T("Đang xuất GIF (bước 2/2)", "Exporting GIF (step 2/2)"), a2, total, 30, 70, delegate(int c2, string l2) {
                    bool cancelled = cancelReq;
                    SetBusy(false, null);
                    TryDelete(pal);
                    if (cancelled) { TryDelete(tmp); Status(Lang.T("Đã huỷ xuất GIF", "GIF export cancelled"), false); return; }
                    if (c2 != 0 || !File.Exists(tmp)) { TryDelete(tmp); Status(Lang.T("Xuất GIF không thành công: ", "GIF export failed: ") + Ffmpeg.LastLine(l2), true); return; }
                    if (!Commit(tmp, target)) return;
                    long kb = new FileInfo(target).Length / 1024;
                    string size = kb >= 1024 ? (kb / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB" : kb + " KB";
                    tool.Log(Lang.F("Đã xuất GIF: {0} ({1})", "Exported GIF: {0} ({1})", target, size));
                    StatusFile(Lang.T("Đã xuất ", "Exported ") + Path.GetFileName(target) + " – " + size, target);
                    Toast.Show(this, Lang.T("Đã xuất GIF", "GIF exported"), Path.GetFileName(target) + " · " + size, true);
                    tool.NotifyMediaSaved(target);
                });
            });
        }

        static string FrameStamp(double t) {
            long ms = (long)Math.Round(t * 1000);
            return (ms / 60000).ToString("00") + "m" + (ms / 1000 % 60).ToString("00") + "s" + (ms % 1000).ToString("000");
        }

        // Khung hình đang xem -> <tên video>_01m23s400.png cạnh video + copy vào clipboard + hiện ở danh sách ảnh của tool
        void SnapFrame() {
            if (busy || !Ready()) return;
            if (playing) Pause();
            // Đúng khung đang hiện: WMP hiện khung chứa đầu phát, còn ffmpeg -ss lấy khung đầu tiên TỪ thời điểm đó
            // => tua tới giữa khung trước đó để ffmpeg ra đúng khung idx
            int idx = FrameIndex(tl.Playhead);
            double t = idx / FrameRate();
            string png = Util.Unique(Path.Combine(Path.GetDirectoryName(file), Path.GetFileNameWithoutExtension(file) + "_" + FrameStamp(t) + ".png"));
            string args = "-hide_banner -loglevel error -ss " + Ffmpeg.F(Math.Max(0, (idx - 0.5) / FrameRate())) + " -i " + Ffmpeg.Q(file) + " -frames:v 1 -y " + Ffmpeg.Q(png);
            // Dự phòng khi t nằm sau khung hình cuối (độ dài file dài hơn khung cuối 1 chút => cách trên không ra ảnh):
            // giải mã 1 giây trước t, ghi đè liên tục => còn lại khung hình cuối cùng trước t (đúng khung đang xem)
            double from = Math.Max(0, t - 1);
            string fallback = "-hide_banner -loglevel error -ss " + Ffmpeg.F(from) + " -i " + Ffmpeg.Q(file) + " -t " + Ffmpeg.F(t - from + 0.001)
                + " -update 1 -y " + Ffmpeg.Q(png);
            SetBusy(true, Lang.T("Đang chụp khung hình...", "Capturing frame..."));
            RunFf(Lang.T("Đang chụp khung hình", "Capturing frame"), args, 1, 0, 100, delegate(int code, string log) {
                if (code == 0 && !File.Exists(png)) {
                    RunFf(Lang.T("Đang chụp khung hình", "Capturing frame"), fallback, 1, 0, 100, delegate(int c2, string l2) { FrameDone(t, png, c2, l2); });
                    return;
                }
                FrameDone(t, png, code, log);
            });
        }

        void FrameDone(double t, string png, int code, string log) {
            SetBusy(false, null);
            if (code != 0 || !File.Exists(png)) { Status(Lang.T("Không chụp được khung hình: ", "Could not capture the frame: ") + Ffmpeg.LastLine(log), true); return; }
            bool copied = false;
            try { using (Bitmap b = LoadBitmap(png)) { Util.ToClipboard(b); copied = true; } } catch { }
            tool.Log(Lang.F("Đã chụp khung hình {0} của {1}: {2}", "Captured frame {0} of {1}: {2}", Timeline.Fmt(t, true), Path.GetFileName(file), png));
            StatusFile(Lang.F("Đã chụp khung hình {0}: {1}", "Captured frame {0}: {1}", Timeline.Fmt(t, true), Path.GetFileName(png))
                + (copied ? Lang.T(" (đã copy vào clipboard)", " (copied to clipboard)") : ""), png);
            Toast.Show(this, Lang.T("Đã chụp khung hình", "Frame captured"), Path.GetFileName(png) + (copied ? Lang.T(" · đã copy vào clipboard", " · copied to clipboard") : "")
                + Lang.T(" · ảnh hiện trong danh sách file của tool", " · the image is in the app's file list"), true);
            // Đang sửa video ngay trong cửa sổ chính => chỉ thêm ảnh vào dải ảnh, không chuyển khỏi video đang sửa
            if (embedded) tool.NotifyMediaSaved(png);
            else tool.NotifyCaptured(new List<string> { png });
        }

        // ---------- Bàn phím / chuột ----------

        protected override bool ProcessCmdKey(ref Message msg, Keys k) {
            if (busy) {
                if (k == Keys.Escape) { CancelJob(); return true; }
                return base.ProcessCmdKey(ref msg, k);
            }
            switch (k) {
                case Keys.Space: Safe(TogglePlay); return true;
                case Keys.Left: StepFrames(-1); return true;
                case Keys.Right: StepFrames(1); return true;
                case Keys.Shift | Keys.Left: Step(-1); return true;
                case Keys.Shift | Keys.Right: Step(1); return true;
                case Keys.Control | Keys.Left: Step(-5); return true;
                case Keys.Control | Keys.Right: Step(5); return true;
                case Keys.Home: if (playing) Pause(); SeekTo(0); return true;
                case Keys.End: if (playing) Pause(); SeekTo(info.Duration); return true;
                case Keys.I: SetIn(); return true;
                case Keys.O: SetOut(); return true;
                case Keys.Delete:
                case Keys.Back:
                case Keys.X: Safe(delegate { Mark(0); }); return true;
                case Keys.S: Safe(delegate { Mark(lastSpeed); }); return true;
                case Keys.R: Safe(Unmark); return true;
                case Keys.Escape: ClearSel(); return true;
                case Keys.Control | Keys.Z: Safe(Undo); return true;
                case Keys.Control | Keys.S: Safe(SaveMp4); return true;
                case Keys.G: Safe(SaveGif); return true;
                case Keys.P: Safe(SnapFrame); return true;
                case Keys.Control | Keys.O: Safe(OpenOther); return true;
                case Keys.F1: Safe(ShowShortcuts); return true;
                // Phóng to khung video (giống trình vẽ ảnh)
                case Keys.Control | Keys.D0:
                case Keys.Control | Keys.NumPad0: FitVideo(); return true;
                case Keys.Control | Keys.D1:
                case Keys.Control | Keys.NumPad1: SetVideoZoom(1); return true;
                case Keys.Control | Keys.Oemplus:
                case Keys.Control | Keys.Shift | Keys.Oemplus:
                case Keys.Control | Keys.Add: ZoomVideoStep(1.25); return true;
                case Keys.Control | Keys.OemMinus:
                case Keys.Control | Keys.Subtract: ZoomVideoStep(0.8); return true;
                // Phóng to timeline (giống Premiere): = / - / \
                case Keys.Oemplus:
                case Keys.Shift | Keys.Oemplus:
                case Keys.Add: tl.Zoom(0.75, tl.ZoomCenter); return true;
                case Keys.OemMinus:
                case Keys.Subtract: tl.Zoom(1.33, tl.ZoomCenter); return true;
                case Keys.OemPipe:
                case Keys.OemBackslash: tl.Fit(); return true;
            }
            return base.ProcessCmdKey(ref msg, k);
        }

        // Lăn chuột trên khung video => phóng to / thu nhỏ video (kể cả khi focus đang ở timeline).
        // Cửa sổ WMP đã bị vô hiệu (NoInput) nên bấm / kéo đi thẳng vào khung xem; phòng khi WMP vẫn nhận chuột:
        // chặn lại (không mở menu / toàn màn hình / giành focus) và xử lý như bấm vào khung xem.
        public bool PreFilterMessage(ref Message m) {
            int msg = m.Msg;
            if (msg == 0x20A) { // WM_MOUSEWHEEL
                if (!OverViewer()) return false;
                int delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
                Safe(delegate { ZoomVideoAt(screen.PointToClient(Cursor.Position), Math.Pow(1.25, delta / 120.0)); });
                return true;
            }
            if (wmp == null || wmp.IsDisposed || msg < 0x201 || msg > 0x209) return false;
            if (m.HWnd != wmp.Handle && !IsChild(wmp.Handle, m.HWnd)) return false;
            Point p = screen.PointToClient(Cursor.Position);
            if (msg == 0x201 || msg == 0x203) Safe(delegate { ViewerDown(p, msg == 0x203 ? 2 : 1); }); // WM_LBUTTONDOWN / WM_LBUTTONDBLCLK
            else if (msg == 0x205) Safe(delegate { ViewerUp(MouseButtons.Right, p); });               // WM_RBUTTONUP
            return true;
        }

        void Safe(Action a) {
            try { a(); } catch (Exception ex) {
                tool.Log(Lang.T("LỖI (sửa video): ", "ERROR (video editor): ") + ex.Message);
                Status(Lang.T("Lỗi: ", "Error: ") + ex.Message, true);
            }
        }

        // ---------- Đóng ----------

        protected override void OnFormClosing(FormClosingEventArgs e) {
            base.OnFormClosing(e);
            if (e.Cancel || e.CloseReason != CloseReason.UserClosing) return;
            if (busy) {
                if (MessageBox.Show(this, Lang.T("Đang lưu file. Huỷ và đóng cửa sổ?", "A file is being saved. Cancel and close the window?"), Lang.T("Sửa video", "Edit video"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) { e.Cancel = true; return; }
                CancelJob();
                return;
            }
            if (dirty && MessageBox.Show(this, Lang.T("Các đoạn đã cắt / tua nhanh chưa được lưu thành video mới.\n\nĐóng và bỏ các thay đổi này?",
                    "The cut / sped-up segments have not been saved as a new video.\n\nClose and discard these changes?"), Lang.T("Sửa video", "Edit video"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) e.Cancel = true;
        }

        protected override void OnFormClosed(FormClosedEventArgs e) {
            Shutdown();
            base.OnFormClosed(e);
        }

        // Dọn dẹp khi đóng (cửa sổ riêng) hoặc khi tool thoát (bản nhúng trong cửa sổ chính không nhận FormClosed)
        public void Shutdown() {
            if (shut) return;
            shut = true;
            if (busy) CancelJob();
            poll.Stop();
            poll.Dispose();
            Application.RemoveMessageFilter(this);
            ClearThumbs();
            try { if (wmp != null) { ocx.close(); wmp.Dispose(); } } catch { }
            if (still != null && still.Image != null) still.Image.Dispose();
            all.Remove(this);
        }
    }
}
