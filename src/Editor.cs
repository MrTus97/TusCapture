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

    // Select = công cụ chọn/sửa đối tượng, không phải loại hình
    // Blur = làm mờ vùng; Number = số tự tăng trong hình tròn (X1, Y1 = tâm, Text = số)
    // Pen = bút vẽ tự do (Points), Line = đường thẳng, Ellipse = hình elip (thêm sau, giữ số cũ => file hình vẽ cũ đọc đúng)
    public enum ShapeKind { Rect, Arrow, Text, Highlight, Blur, Number, Select, Pen, Line, Ellipse }
    // Toạ độ theo pixel của ảnh => cùng 1 đối tượng vẽ giống hệt nhau trên mọi ảnh
    public class Shape {
        public ShapeKind Kind;
        public int X1, Y1, X2, Y2, Thick;
        public Color Color;
        public string Text = "";
        // Bút vẽ tự do: các điểm của nét (X1..Y2 = khung bao, cập nhật bằng FitPoints)
        public List<Point> Points;
        // Làm mờ trên màn hình: ảnh chụp màn hình (chưa mờ) chứa vùng của hình, BackdropAt = toạ độ góc trái trên của ảnh đó.
        // Trên ảnh (trình sửa ảnh) không dùng: ảnh gốc được truyền vào Draw(g, ảnh)
        public Image Backdrop;
        public Point BackdropAt;
        Bitmap blurBmp;
        Image blurSrc;
        Rectangle blurRect, blurClip;

        public Rectangle Bounds {
            get { return Rectangle.FromLTRB(Math.Min(X1, X2), Math.Min(Y1, Y2), Math.Max(X1, X2), Math.Max(Y1, Y2)); }
        }

        public bool IsTiny {
            get {
                if (Kind == ShapeKind.Text || Kind == ShapeKind.Number) return false;
                if (Kind == ShapeKind.Pen) return Points == null || Points.Count < 2 || (Math.Abs(X2 - X1) < 3 && Math.Abs(Y2 - Y1) < 3);
                if (Kind == ShapeKind.Arrow || Kind == ShapeKind.Line) return Math.Abs(X2 - X1) < 3 && Math.Abs(Y2 - Y1) < 3;
                return Math.Abs(X2 - X1) < 3 || Math.Abs(Y2 - Y1) < 3;
            }
        }

        // Cỡ chữ (px) theo độ dày nét, scale = tỉ lệ đang xem (ô nhập chữ trên ảnh đang phóng to / thu nhỏ)
        public static Font TextFont(int thick, float scale) {
            return new Font("Segoe UI", Math.Max(6f, (thick * 5 + 8) * scale), FontStyle.Bold, GraphicsUnit.Pixel);
        }

        Font MakeFont() { return TextFont(Thick, 1f); }

        // Bán kính hình tròn của số tự tăng
        public int Radius { get { return Thick * 3 + 10; } }

        public void Draw(Graphics g) { Draw(g, null); }

        // src = ảnh nền để làm mờ (trình sửa ảnh); null => dùng Backdrop (vẽ trên màn hình)
        public void Draw(Graphics g, Image src) {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            switch (Kind) {
                case ShapeKind.Blur:
                    DrawBlur(g, src);
                    break;
                case ShapeKind.Number:
                    DrawNumber(g);
                    break;
                case ShapeKind.Rect:
                    using (Pen p = new Pen(Color, Thick)) {
                        p.Alignment = PenAlignment.Inset;
                        g.DrawRectangle(p, Bounds);
                    }
                    break;
                case ShapeKind.Highlight:
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(90, Color))) g.FillRectangle(b, Bounds);
                    break;
                case ShapeKind.Pen:
                    if (Points == null || Points.Count < 2) break;
                    using (Pen p = new Pen(Color, Thick)) {
                        p.StartCap = p.EndCap = LineCap.Round;
                        p.LineJoin = LineJoin.Round;
                        g.DrawLines(p, Points.ToArray()); // 1 nét liền => bút tô sáng (màu trong) chỗ chồng không đậm hơn
                    }
                    break;
                case ShapeKind.Line:
                    using (Pen p = new Pen(Color, Thick)) {
                        p.StartCap = p.EndCap = LineCap.Round;
                        g.DrawLine(p, X1, Y1, X2, Y2);
                    }
                    break;
                case ShapeKind.Ellipse:
                    using (Pen p = new Pen(Color, Thick)) g.DrawEllipse(p, Bounds);
                    break;
                case ShapeKind.Arrow:
                    using (Pen p = new Pen(Color, Thick))
                    using (AdjustableArrowCap cap = new AdjustableArrowCap(4, 4, true)) {
                        p.CustomEndCap = cap;
                        g.DrawLine(p, X1, Y1, X2, Y2);
                    }
                    break;
                case ShapeKind.Text:
                    using (Font f = MakeFont())
                    using (SolidBrush b = new SolidBrush(Color)) g.DrawString(Text, f, b, X1, Y1);
                    break;
            }
        }

        // Vùng mờ: làm mờ phần ảnh nền nằm dưới hình (giữ lại kết quả, chỉ tính lại khi hình / ảnh nền đổi)
        void DrawBlur(Graphics g, Image src) {
            Rectangle b = Bounds;
            if (b.Width < 2 || b.Height < 2) return;
            Image img = src ?? Backdrop;
            Point at = src != null ? Point.Empty : BackdropAt;
            if (img == null) {
                // Chưa có ảnh nền (không lẽ xảy ra) => ô xám mờ để vẫn thấy vùng
                using (SolidBrush br = new SolidBrush(Color.FromArgb(200, 128, 128, 128))) g.FillRectangle(br, b);
                return;
            }
            Rectangle r = new Rectangle(b.X - at.X, b.Y - at.Y, b.Width, b.Height);
            if (blurBmp == null || blurSrc != img || blurRect != r) {
                if (blurBmp != null) blurBmp.Dispose();
                blurBmp = ImageFx.Blur(img, r, out blurClip);
                blurSrc = img;
                blurRect = r;
            }
            if (blurBmp == null) return;
            InterpolationMode im = g.InterpolationMode;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.DrawImage(blurBmp, new Rectangle(blurClip.X + at.X, blurClip.Y + at.Y, blurClip.Width, blurClip.Height));
            g.InterpolationMode = im;
        }

        // Số tự tăng: hình tròn đặc màu vẽ, viền trắng mảnh, số màu trắng ở giữa
        void DrawNumber(Graphics g) {
            int r = Radius;
            Rectangle c = new Rectangle(X1 - r, Y1 - r, r * 2, r * 2);
            using (SolidBrush b = new SolidBrush(Color)) g.FillEllipse(b, c);
            using (Pen p = new Pen(Color.FromArgb(235, 255, 255, 255), Math.Max(1.5f, r / 9f))) g.DrawEllipse(p, c);
            string t = Text ?? "";
            float size = r * (t.Length <= 1 ? 1.15f : t.Length == 2 ? 0.95f : 0.75f);
            using (Font f = new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Pixel))
            using (StringFormat sf = new StringFormat())
            using (SolidBrush w = new SolidBrush(Color.White)) {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                g.DrawString(t, f, w, new RectangleF(c.X, c.Y + r * 0.04f, c.Width, c.Height), sf);
            }
        }

        // Bỏ ảnh làm mờ đã tính (giải phóng bộ nhớ khi xoá hình trên màn hình)
        public void FreeBlur() {
            if (blurBmp != null) { blurBmp.Dispose(); blurBmp = null; }
            blurSrc = null;
        }

        // Bản sao không dùng chung ảnh làm mờ đã tính (2 hình dùng chung 1 Bitmap sẽ giải phóng nhầm của nhau)
        public Shape Clone() {
            Shape s = (Shape)MemberwiseClone();
            s.blurBmp = null;
            s.blurSrc = null;
            if (Points != null) s.Points = new List<Point>(Points);
            return s;
        }

        // Bút: thêm điểm (bỏ điểm quá sát điểm trước cho nét mượt, nhẹ) + cập nhật khung bao
        public void AddPoint(Point p) {
            if (Points == null) Points = new List<Point>();
            if (Points.Count > 0) { Point l = Points[Points.Count - 1]; if (Math.Abs(l.X - p.X) + Math.Abs(l.Y - p.Y) < 2) return; }
            Points.Add(p);
            FitPoints();
        }

        public void FitPoints() {
            if (Points == null || Points.Count == 0) return;
            X1 = Points.Min(q => q.X); Y1 = Points.Min(q => q.Y);
            X2 = Points.Max(q => q.X); Y2 = Points.Max(q => q.Y);
        }

        // Khung bao thật (chữ thì đo theo font, số = hình vuông bao hình tròn)
        public Rectangle Outline {
            get {
                if (Kind == ShapeKind.Number) { int r = Radius; return new Rectangle(X1 - r, Y1 - r, r * 2, r * 2); }
                if (Kind != ShapeKind.Text) return Bounds;
                using (Font f = MakeFont()) {
                    Size sz = TextRenderer.MeasureText(Text, f);
                    return new Rectangle(X1, Y1, sz.Width, sz.Height);
                }
            }
        }

        public bool Hit(Point pt) {
            int tol = Thick + 4;
            if (Kind == ShapeKind.Arrow || Kind == ShapeKind.Line) return DistToSegment(pt) <= tol;
            if (Kind == ShapeKind.Pen) return DistToPolyline(pt) <= Thick / 2.0 + 4;
            if (Kind == ShapeKind.Ellipse) return EllipseR(pt, tol) <= 1;
            if (Kind == ShapeKind.Number) {
                double dx = pt.X - X1, dy = pt.Y - Y1;
                return Math.Sqrt(dx * dx + dy * dy) <= Radius + 4;
            }
            Rectangle r = Outline;
            r.Inflate(tol, tol);
            return r.Contains(pt);
        }

        // Chỉ bắt viền khung / tô sáng, thân mũi tên, ô chữ: đang vẽ mà bấm vào lòng khung cũ thì vẫn vẽ được hình mới.
        // tol = độ rộng thêm 2 bên nét (đơn vị toạ độ của hình)
        public bool HitEdge(Point pt, float tol) {
            if (Kind == ShapeKind.Arrow || Kind == ShapeKind.Line) return DistToSegment(pt) <= Thick + tol;
            if (Kind == ShapeKind.Pen) return DistToPolyline(pt) <= Thick / 2.0 + tol;
            if (Kind == ShapeKind.Ellipse) {
                // Chỉ bắt quanh viền elip (không bắt 4 góc ngoài elip / lòng elip)
                double band = Thick / 2.0 + tol;
                return EllipseR(pt, band) <= 1 && EllipseR(pt, -band) >= 1;
            }
            if (Kind == ShapeKind.Text || Kind == ShapeKind.Number) return Hit(pt);
            int t = (int)Math.Ceiling(Thick + tol);
            Rectangle o = Outline, inner = Outline;
            o.Inflate(t, t);
            inner.Inflate(-t, -t);
            return o.Contains(pt) && (inner.Width <= 0 || inner.Height <= 0 || !inner.Contains(pt));
        }

        // Ô kéo để đổi kích thước: khung/tô sáng = 4 góc (TL, TR, BR, BL), mũi tên = 2 đầu, chữ = không có
        public Point[] Handles {
            get {
                if (Kind == ShapeKind.Arrow || Kind == ShapeKind.Line) return new Point[] { new Point(X1, Y1), new Point(X2, Y2) };
                if (Kind == ShapeKind.Text || Kind == ShapeKind.Number) return new Point[0];
                return new Point[] { new Point(X1, Y1), new Point(X2, Y1), new Point(X2, Y2), new Point(X1, Y2) };
            }
        }

        public int HitHandle(Point pt, float tol) {
            Point[] h = Handles;
            for (int i = 0; i < h.Length; i++)
                if (Math.Abs(h[i].X - pt.X) <= tol && Math.Abs(h[i].Y - pt.Y) <= tol) return i;
            return -1;
        }

        // Kéo ô thứ i (theo Handles) tới vị trí mới, tính từ bản gốc o
        public void DragHandle(Shape o, int i, int dx, int dy) {
            if (Kind == ShapeKind.Arrow || Kind == ShapeKind.Line) {
                if (i == 0) { X1 = o.X1 + dx; Y1 = o.Y1 + dy; } else { X2 = o.X2 + dx; Y2 = o.Y2 + dy; }
                return;
            }
            if (i == 0 || i == 3) X1 = o.X1 + dx; else X2 = o.X2 + dx;
            if (i == 0 || i == 1) Y1 = o.Y1 + dy; else Y2 = o.Y2 + dy;
            if (Kind == ShapeKind.Pen && o.Points != null) {
                // Bút: co giãn các điểm theo khung mới
                double sx = (X2 - X1) / (double)Math.Max(1, o.X2 - o.X1), sy = (Y2 - Y1) / (double)Math.Max(1, o.Y2 - o.Y1);
                int nx = X1, ny = Y1;
                Points = o.Points.Select(q => new Point(nx + (int)Math.Round((q.X - o.X1) * sx), ny + (int)Math.Round((q.Y - o.Y1) * sy))).ToList();
                FitPoints();
            }
        }

        public void MoveFrom(Shape o, int dx, int dy) {
            X1 = o.X1 + dx; Y1 = o.Y1 + dy; X2 = o.X2 + dx; Y2 = o.Y2 + dy;
            if (Kind == ShapeKind.Pen && o.Points != null) Points = o.Points.Select(q => new Point(q.X + dx, q.Y + dy)).ToList();
        }

        // Viền nét đứt + ô vuông kéo, độ dày tính theo tỉ lệ đang xem để luôn rõ
        public void DrawSelection(Graphics g, float scale) {
            g.SmoothingMode = SmoothingMode.None;
            Rectangle r = Outline;
            bool seg = Kind == ShapeKind.Arrow || Kind == ShapeKind.Line;
            if (seg) r.Inflate(Thick + 2, Thick + 2);
            using (Pen p = new Pen(Color.FromArgb(0, 120, 212), 1.5f / scale)) {
                p.DashStyle = DashStyle.Dash;
                if (!seg) g.DrawRectangle(p, r);
            }
            float hs = 9f / scale;
            using (Pen p = new Pen(Color.FromArgb(0, 120, 212), 1.5f / scale))
                foreach (Point h in Handles) {
                    RectangleF hr = new RectangleF(h.X - hs / 2, h.Y - hs / 2, hs, hs);
                    g.FillRectangle(Brushes.White, hr);
                    g.DrawRectangle(p, hr.X, hr.Y, hr.Width, hr.Height);
                }
        }

        // Khoảng cách tới nét bút (đường gấp khúc)
        double DistToPolyline(Point p) {
            if (Points == null || Points.Count == 0) return double.MaxValue;
            double best = double.MaxValue;
            for (int i = 0; i < Points.Count; i++) {
                Point a = Points[i], b = i + 1 < Points.Count ? Points[i + 1] : a;
                double dx = b.X - a.X, dy = b.Y - a.Y, len = dx * dx + dy * dy;
                double t = len == 0 ? 0 : Math.Max(0, Math.Min(1, ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len));
                double x = a.X + t * dx - p.X, y = a.Y + t * dy - p.Y;
                best = Math.Min(best, Math.Sqrt(x * x + y * y));
            }
            return best;
        }

        // Vị trí so với elip nở rộng thêm grow (âm = thu nhỏ): < 1 trong, > 1 ngoài
        double EllipseR(Point p, double grow) {
            Rectangle b = Bounds;
            double a = b.Width / 2.0 + grow, c = b.Height / 2.0 + grow;
            if (a <= 0.5 || c <= 0.5) return grow < 0 ? 2 : 0; // elip quá nhỏ: thu nhỏ hết => coi như ngoài
            double x = (p.X - (b.X + b.Width / 2.0)) / a, y = (p.Y - (b.Y + b.Height / 2.0)) / c;
            return Math.Sqrt(x * x + y * y);
        }

        double DistToSegment(Point p) {
            double dx = X2 - X1, dy = Y2 - Y1, len = dx * dx + dy * dy;
            double t = len == 0 ? 0 : Math.Max(0, Math.Min(1, ((p.X - X1) * dx + (p.Y - Y1) * dy) / len));
            double x = X1 + t * dx - p.X, y = Y1 + t * dy - p.Y;
            return Math.Sqrt(x * x + y * y);
        }
    }
    // 1 ô preview = 1 ảnh. Linked = đang được chọn để vẽ chung với các ảnh khác
    public class Canvas : Control {
        public Editor Ed;
        public string FilePath;
        public Image Img;
        public bool Linked = true;
        public List<Shape> Shapes = new List<Shape>();
        // Hình vẽ đã tự lưu lần gần nhất (ShapeStore.Serialize) => chỉ ghi file khi có thay đổi
        public string SavedText = "";
        public const int Header = 28;

        public Canvas() {
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Color.FromArgb(45, 45, 48);
            ForeColor = Color.Gainsboro;
            Cursor = Cursors.Cross;
        }

        // Tỉ lệ vừa khung (không phóng quá 100%)
        public float FitScale {
            get {
                float s = Math.Min(1f, Math.Min((Width - 10f) / Img.Width, (Height - Header - 6f) / Img.Height));
                return Math.Max(0.05f, s);
            }
        }

        // Ed.Zoom > 0 => mọi ảnh dùng chung tỉ lệ và tâm nhìn (toạ độ ảnh) để so sánh khớp nhau
        public float ViewScale { get { return Ed.Zoom > 0 ? Ed.Zoom : FitScale; } }

        public PointF ViewCenter { get { return new PointF(Width / 2f, Header + (Height - Header) / 2f); } }

        public PointF Origin {
            get {
                float s = ViewScale;
                if (Ed.Zoom <= 0) return new PointF(Math.Max(5, (Width - Img.Width * s) / 2f), Header);
                PointF vc = ViewCenter;
                return new PointF(vc.X - Ed.Center.X * s, vc.Y - Ed.Center.Y * s);
            }
        }

        bool panning;
        Point panLast;

        public Point ToImage(Point p) {
            PointF o = Origin;
            float s = ViewScale;
            return new Point((int)Math.Round((p.X - o.X) / s), (int)Math.Round((p.Y - o.Y) / s));
        }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            ControlPaint.DrawCheckBox(g, new Rectangle(8, 6, 16, 16), Linked ? ButtonState.Checked | ButtonState.Flat : ButtonState.Flat);
            string info = Path.GetFileName(FilePath) + "   " + Img.Width + "x" + Img.Height + "   " + Math.Round(ViewScale * 100) + "%   "
                + Shapes.Count + Lang.T(" đối tượng", " shapes");
            Rectangle cb = CopyButton;
            TextRenderer.DrawText(g, info, Font, new Rectangle(30, 0, cb.X - 36, Header), ForeColor,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = Ui.Round(cb, 4))
            using (SolidBrush br = new SolidBrush(copyHover ? Ui.Accent : Color.FromArgb(70, 70, 76))) g.FillPath(br, path);
            int ip = cb.Height - 8;
            using (Bitmap icon = Ui.Glyph("", Color.White, ip)) g.DrawImage(icon, cb.X + 6, cb.Y + 4, ip, ip);
            TextRenderer.DrawText(g, Lang.T("Sao chép", "Copy"), Font, new Rectangle(cb.X + ip + 8, cb.Y, cb.Width - ip - 10, cb.Height), Color.White,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
            g.SmoothingMode = SmoothingMode.None;
            PointF o = Origin;
            float s = ViewScale;
            g.SetClip(new Rectangle(0, Header, Width, Height - Header));
            g.TranslateTransform(o.X, o.Y);
            g.ScaleTransform(s, s);
            g.InterpolationMode = s < 1 ? InterpolationMode.HighQualityBicubic : InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(Img, new Rectangle(0, 0, Img.Width, Img.Height));
            g.IntersectClip(new Rectangle(0, 0, Img.Width, Img.Height));
            foreach (Shape sh in Shapes) sh.Draw(g, Img);
            if (Ed.Current != null && Ed.CurrentTargets.Contains(this)) Ed.Current.Draw(g, Img);
            if (Ed.Selected != null && Shapes.Contains(Ed.Selected)) {
                // Viền chọn được vẽ tràn ra ngoài mép ảnh để ô kéo ở góc không bị cắt
                g.ResetTransform();
                g.SetClip(new Rectangle(0, Header, Width, Height - Header));
                g.TranslateTransform(o.X, o.Y);
                g.ScaleTransform(s, s);
                Ed.Selected.DrawSelection(g, s);
            }
            g.ResetTransform();
            g.ResetClip();
            if (Linked) using (Pen p = new Pen(Ui.Accent, 3)) g.DrawRectangle(p, 1, 1, Width - 3, Height - 3);
        }

        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e);
            Focus(); // để nhận lăn chuột
            if (e.Y < Header) {
                if (e.Button != MouseButtons.Left) return;
                if (CopyButton.Contains(e.Location)) Ed.CopyImage(this); else Ed.ToggleLink(this);
                return;
            }
            // Kéo chuột giữa, hoặc giữ Space + kéo chuột trái = di chuyển vùng xem
            if (e.Button == MouseButtons.Middle || (e.Button == MouseButtons.Left && Ed.SpaceDown)) {
                panning = true;
                panLast = e.Location;
                Cursor = Cursors.SizeAll;
                return;
            }
            Ed.CanvasDown(this, ToImage(e.Location), e.Button);
        }

        protected override void OnMouseWheel(MouseEventArgs e) {
            base.OnMouseWheel(e);
            if (e.Y >= Header) Ed.ZoomAt(this, e.Location, e.Delta > 0 ? 1.25f : 0.8f);
        }

        // Nút "Sao chép" ở góc phải thanh tiêu đề: copy ảnh gốc + hình đã vẽ để dán vào Excel, Word...
        bool copyHover;
        Rectangle CopyButton { get { return new Rectangle(Width - 104, 3, 98, Header - 6); } }

        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);
            bool hover = CopyButton.Contains(e.Location);
            if (hover != copyHover) { copyHover = hover; Invalidate(CopyButton); }
            if (panning) {
                Ed.PanBy(e.X - panLast.X, e.Y - panLast.Y);
                panLast = e.Location;
                return;
            }
            Point p = ToImage(e.Location);
            Cursor = e.Y < Header ? Cursors.Hand : Ed.SpaceDown ? Cursors.SizeAll : Ed.CursorAt(this, p);
            Ed.CanvasMove(p);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e) {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left && e.Y >= Header) Ed.CanvasDoubleClick(this, ToImage(e.Location));
        }

        protected override void OnMouseLeave(EventArgs e) {
            base.OnMouseLeave(e);
            if (copyHover) { copyHover = false; Invalidate(CopyButton); }
        }

        protected override void OnMouseUp(MouseEventArgs e) {
            base.OnMouseUp(e);
            if (panning) { panning = false; Cursor = Cursors.Cross; return; }
            Ed.CanvasUp();
        }
    }
    // Cửa sổ chính: preview để vẽ ảnh / sửa video (trên) + dải ảnh thu nhỏ (dưới). Thiết lập / .env / nhật ký nằm trong menu góc trên bên trái
    public class Editor : Form {
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();

        public Shape Current;
        public List<Canvas> CurrentTargets = new List<Canvas>();
        // Zoom = 0: vừa khung; > 0: tỉ lệ chung cho mọi ảnh, Center = điểm (toạ độ ảnh) nằm giữa khung nhìn
        public float Zoom;
        public PointF Center { get; set; }
        public bool SpaceDown;

        readonly Tool tool;
        SettingsForm settings;
        string folder = "", suffix = "_edited";
        readonly Stack<Dictionary<Canvas, List<Shape>>> undo = new Stack<Dictionary<Canvas, List<Shape>>>();
        ShapeKind tool_ = ShapeKind.Rect;
        Color color = Color.Red;
        int thick = 3;
        bool pendingOpen;
        bool recRestore;                        // tool đang hiện lúc bắt đầu quay => quay xong hiện lại
        List<string> pendingShots = new List<string>();
        List<Canvas> canvases = new List<Canvas>();
        FileStrip strip;                        // dải ảnh thu nhỏ dưới khung preview
        VideoEditor video;                      // trình sửa video nhúng trong khung preview
        bool videoMode;                         // khung preview đang hiện trình sửa video
        bool stripCollapsed, stripStateLoaded;  // dải ảnh đang thu gọn (STRIP_COLLAPSED trong .env)
        int stripHeight;                        // chiều cao dải ảnh trước khi thu gọn
        const int MaxPreview = 12;              // số ảnh tối đa mở cùng lúc trên preview
        Label keysLabel = new Label();          // danh sách đầy đủ phím tắt (xổ ra khi bấm nút ?)
        Panel hintBar = new Panel();            // thanh lệnh của workflow đang dùng, ngay dưới thanh lệnh chính
        ToolStripDropDown keysDrop;
        CommandBar bar;                         // thanh lệnh kiểu Windows 11 (thay ribbon)
        CmdItem capItem, wfItem, langItem, keysItem;
        TableLayoutPanel host = new TableLayoutPanel();
        SplitContainer split = new SplitContainer();
        StatusStrip statusBar = new StatusStrip();
        Timer pickTimer = new Timer();
        Timer autoSave = new Timer();           // tự lưu hình vẽ sau mỗi thao tác
        string exportDir;                       // nơi lưu ảnh hợp nhất (Ctrl+S) lần gần nhất
        ToolStrip drawBar = new ToolStrip();    // thanh vẽ gắn trên khung preview
        Dictionary<ShapeKind, ToolStripButton> toolButtons = new Dictionary<ShapeKind, ToolStripButton>();
        ToolStripButton colorBtn;
        ToolStripStatusLabel lastLog = new ToolStripStatusLabel();
        ToolStripStatusLabel status = new ToolStripStatusLabel();
        ToolStripStatusLabel pos = new ToolStripStatusLabel();
        float dpiScale = 1;

        // Mốc thời gian trong tên ảnh: yyyyMMddHHmmss (mới) hoặc yyyyMMdd_HHmmss_fff (ảnh cũ)
        static readonly Regex Stamp = new Regex(@"\d{8}_\d{6}_\d{3}|\d{14}");

        public Editor(Tool tool) {
            this.tool = tool;
            Text = AppInfo.Name;
            Font = new Font("Segoe UI", 9.5f);
            Width = 1600; Height = 950;
            StartPosition = FormStartPosition.CenterScreen;
            WindowState = FormWindowState.Maximized;
            KeyPreview = true;
            AllowDrop = true;

            BuildToolbar();
            lastLog.Spring = true;
            lastLog.TextAlign = ContentAlignment.MiddleLeft;
            lastLog.IsLink = true;
            lastLog.LinkBehavior = LinkBehavior.HoverUnderline;
            lastLog.ToolTipText = Lang.T("Bấm để xem nhật ký", "Click to view the log");
            lastLog.Click += delegate { ShowSettings(SettingsForm.PageLog); };
            pos.ForeColor = status.ForeColor = Color.FromArgb(96, 96, 104);
            statusBar.Items.Add(lastLog);
            statusBar.Items.Add(pos);
            statusBar.Items.Add(status);

            split.Dock = DockStyle.Fill;
            split.Orientation = Orientation.Horizontal;   // trên: preview, dưới: dải ảnh thu nhỏ
            split.FixedPanel = FixedPanel.Panel2;
            strip = new FileStrip(dpiScale);
            strip.Dock = DockStyle.Fill;
            strip.SelectionChanged += delegate { pickTimer.Stop(); pickTimer.Start(); };
            // Bấm đúp / Enter: video => sửa video; ảnh => chọn mọi ảnh chụp cùng lúc
            strip.ItemActivated += delegate(FileItem it) {
                if (it.Video) tool.Safe(delegate { ShowVideo(it.Path); });
                else SelectSameShot();
            };
            strip.DeleteRequested += delegate { tool.Safe(DeleteImages); };
            strip.ToggleRequested += delegate { SetStripCollapsed(!stripCollapsed, true); };
            strip.FilterChanged += delegate {
                if (tool.Env == null || !stripStateLoaded) return;
                tool.Env.Set("STRIP_FILTER", strip.KindFilter == 1 ? "image" : strip.KindFilter == 2 ? "video" : "all");
                tool.Env.Set("STRIP_DRAWN", strip.DrawnOnly ? "true" : "false");
                tool.Env.Set("STRIP_DAYS", strip.DaysFilter.ToString());
            };
            ContextMenuStrip lm = new ContextMenuStrip();
            ToolStripMenuItem openVid = new ToolStripMenuItem(Lang.T("Sửa video", "Edit video") + "\tEnter", null, delegate { tool.Safe(delegate { ShowVideo(SelectedVideo()); }); });
            lm.Items.Add(openVid);
            lm.Opening += delegate { openVid.Visible = SelectedVideo() != null; };
            lm.Items.Add(Lang.T("Xoá vào Thùng rác", "Move to Recycle Bin") + "\tDelete", null, delegate { tool.Safe(DeleteImages); });
            lm.Items.Add(Lang.T("Hiện trong Explorer", "Show in Explorer"), null, delegate {
                FileItem it = strip.FocusedItem;
                if (it != null) Process.Start("explorer.exe", "/select,\"" + it.Path + "\"");
            });
            strip.ContextMenuStrip = lm;
            BuildHintBar();
            split.Panel2.Controls.Add(strip);
            host.Dock = DockStyle.Fill;
            BuildDrawBar();
            split.Panel1.Controls.Add(host);
            split.Panel1.Controls.Add(drawBar);
            // Thứ tự dock: thanh trạng thái (dưới) -> thanh lệnh -> thanh lệnh workflow -> nội dung (Fill)
            Controls.Add(split);
            Controls.Add(hintBar);
            Controls.Add(bar);
            Controls.Add(statusBar);

            pickTimer.Interval = 150;
            pickTimer.Tick += delegate { pickTimer.Stop(); OnPick(); };
            // Vẽ / sửa / xoá hình xong 0,7 giây thì tự lưu (không ghi file liên tục khi đang thao tác)
            autoSave.Interval = 700;
            autoSave.Tick += delegate { SaveShapes(); };

            DragEnter += delegate(object s, DragEventArgs e) { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
            DragDrop += delegate(object s, DragEventArgs e) { OpenFiles((string[])e.Data.GetData(DataFormats.FileDrop)); };
            FormClosing += delegate(object s, FormClosingEventArgs e) {
                SaveShapes();
                if (switching) return; // đổi ngôn ngữ: đã hỏi trước khi dựng lại cửa sổ
                if (VideoEditor.AnyUnsaved() && MessageBox.Show(this, Lang.T("Video đang sửa còn thay đổi chưa lưu (hoặc đang lưu dở).\n\nVẫn thoát tool?", "The video being edited has unsaved changes (or is still saving).\n\nExit TusCapture anyway?"), Lang.T("Sửa video", "Video editor"),
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) e.Cancel = true;
            };

            FormClosed += delegate {
                DetachTool();
                if (video != null) video.Shutdown();
            };

            TieTool();
            // Chụp lúc app đang thu nhỏ / ở sau => khi quay lại app thì mở các ảnh đó lên
            Activated += delegate { if (pendingOpen) BeginInvoke((Action)OpenShots); };
            UpdateStatus();
        }

        // ---------- Sự kiện của Tool: đăng ký / gỡ (đổi ngôn ngữ => cửa sổ cũ gỡ hết, cửa sổ mới đăng ký lại) ----------

        readonly List<Action> untie = new List<Action>();

        void TieTool() {
            Action<string> logged = delegate(string line) { lastLog.Text = line; };
            tool.Logged += logged;
            untie.Add(delegate { tool.Logged -= logged; });
            tool.Captured += OnCaptured;
            untie.Add(delegate { tool.Captured -= OnCaptured; });
            Action toggle = delegate { Win.Toggle(this); };
            tool.ToggleRequested += toggle;
            untie.Add(delegate { tool.ToggleRequested -= toggle; });
            Action hide = delegate { WindowState = FormWindowState.Minimized; };
            tool.HideRequested += hide;
            untie.Add(delegate { tool.HideRequested -= hide; });
            Action<string, string, bool> show = delegate(string title, string msg, bool ok) {
                Win.BringToFront(this);
                OpenShots();
                Toast.Show(this, title, msg, ok);
            };
            tool.ShowRequested += show;
            untie.Add(delegate { tool.ShowRequested -= show; });
            tool.CopyAllRequested += CopyAll;
            untie.Add(delegate { tool.CopyAllRequested -= CopyAll; });
            // Bước workflow "show": hiện tool + mở preview ảnh vừa chụp; "tool:X": chọn sẵn công cụ vẽ
            Action showTool = delegate {
                Win.BringToFront(this);
                OpenShots();
            };
            tool.ShowToolRequested += showTool;
            untie.Add(delegate { tool.ShowToolRequested -= showTool; });
            Action<ShapeKind> select = delegate(ShapeKind k) { SetTool(k); };
            tool.SelectToolRequested += select;
            untie.Add(delegate { tool.SelectToolRequested -= select; });
            tool.WorkflowChanged += OnWorkflowChanged;
            untie.Add(delegate { tool.WorkflowChanged -= OnWorkflowChanged; });
            // Bước "Chụp màn hình" thu nhỏ tool trước nếu tool đang hiện
            Func<bool> shown = () => Visible && WindowState != FormWindowState.Minimized;
            tool.IsToolShown = shown;
            untie.Add(delegate { if (tool.IsToolShown == shown) tool.IsToolShown = null; });
            tool.ConfigChanged += OnConfig;
            untie.Add(delegate { tool.ConfigChanged -= OnConfig; });
            // Quay màn hình: ẩn tool khi bắt đầu, quay xong hiện lại + mở trình sửa video
            Action recStart = delegate {
                recRestore = Visible && WindowState != FormWindowState.Minimized;
                if (recRestore) WindowState = FormWindowState.Minimized;
            };
            tool.RecordStarting += recStart;
            untie.Add(delegate { tool.RecordStarting -= recStart; });
            tool.RecordFinished += OnRecordFinished;
            untie.Add(delegate { tool.RecordFinished -= OnRecordFinished; });
            Action<string> saved = delegate(string f) { if (IsUnder(f, folder)) RescanFiles(); };
            tool.MediaSaved += saved;
            untie.Add(delegate { tool.MediaSaved -= saved; });
        }

        void DetachTool() {
            foreach (Action a in untie) a();
            untie.Clear();
        }

        // ---------- Đổi ngôn ngữ: dựng lại cửa sổ chính ngay (Tool, phím tắt, workflow, hình vẽ trên màn hình giữ nguyên) ----------

        static ApplicationContext appContext;
        bool switching;                 // đang được thay bằng cửa sổ mới
        string[] reopenFiles;           // cửa sổ mới mở lại đúng các ảnh / video / trang thiết lập đang xem
        string reopenVideo;
        int reopenSettings = -1;

        // Vòng chạy chính (TusCapture.ps1 / Program.Main): đổi ngôn ngữ chỉ thay cửa sổ, vòng chạy (và mọi cửa sổ nền) giữ nguyên
        public static void RunApp(Tool tool) {
            appContext = new ApplicationContext(new Editor(tool));
            try { Application.Run(appContext); } finally { appContext = null; }
        }

        // code: auto / vi / en; settingsPage >= 0 => mở lại hộp Thiết lập ở trang đó
        public void SwitchLanguage(string code, int settingsPage) {
            code = (code ?? "").Trim().ToLowerInvariant();
            if (code != "vi" && code != "en") code = "auto";
            if (code == Lang.Setting || switching) return;
            string title = Lang.T("Đổi ngôn ngữ", "Change language");
            if (tool.IsRecording || tool.IsRecSaving) {
                MessageBox.Show(this, Lang.T("Đang quay video. Dừng quay rồi đổi ngôn ngữ.", "A recording is in progress. Stop it, then change the language."), title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (VideoEditor.AnyUnsaved() && MessageBox.Show(this, Lang.T("Video đang sửa còn thay đổi chưa lưu (hoặc đang lưu dở). Đổi ngôn ngữ sẽ bỏ các thay đổi này.\n\nVẫn đổi?",
                    "The video being edited has unsaved changes (or is still saving). Changing the language discards them.\n\nChange anyway?"), title,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            if (WorkflowForm.HasUnsaved && MessageBox.Show(this, Lang.T("Cửa sổ Workflow còn thay đổi chưa lưu. Đổi ngôn ngữ sẽ bỏ các thay đổi này.\n\nVẫn đổi?",
                    "The Workflow window has unsaved changes. Changing the language discards them.\n\nChange anyway?"), title,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            tool.Env.Set("LANGUAGE", code);
            Lang.Init(code);
            tool.Log(Lang.F("Đã đổi ngôn ngữ: {0}", "Language changed: {0}", Lang.Name(code)));
            if (appContext == null || appContext.MainForm != this) {
                // Chạy kiểu cũ (không qua RunApp) => không thay được cửa sổ
                MessageBox.Show(this, Lang.T("Mở lại TusCapture để áp dụng ngôn ngữ mới.", "Restart TusCapture to apply the new language."), title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            SaveShapes();
            Editor next = new Editor(tool);
            next.reopenFiles = canvases.Select(c => c.FilePath).ToArray();
            next.reopenVideo = videoMode && video != null && !video.IsDisposed && video.FilePath != "" ? video.FilePath : null;
            next.reopenSettings = settingsPage;
            next.StartPosition = FormStartPosition.Manual;
            next.WindowState = FormWindowState.Normal;
            next.Bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            next.WindowState = WindowState == FormWindowState.Minimized ? FormWindowState.Normal : WindowState;
            switching = true;
            DetachTool();
            appContext.MainForm = next;  // đóng cửa sổ này không làm thoát app
            Close();
            next.Show();
        }

        // Cửa sổ vừa dựng lại (đổi ngôn ngữ): mở lại ảnh / video / trang thiết lập như trước
        void Reopen() {
            if (reopenFiles != null && reopenFiles.Length > 0) {
                string[] files = reopenFiles.Where(File.Exists).ToArray();
                if (files.Length > 0 && LoadFiles(files)) SelectPaths(files);
            }
            if (reopenVideo != null && File.Exists(reopenVideo)) tool.Safe(delegate { ShowVideo(reopenVideo); });
            if (reopenSettings >= 0) ShowSettings(reopenSettings);
            reopenFiles = null;
            reopenVideo = null;
            reopenSettings = -1;
        }

        void OnCaptured(List<string> files) {
            RescanFiles();
            pendingShots.AddRange(files);
            pendingOpen = true;
            if (Form.ActiveForm == this && WindowState != FormWindowState.Minimized) OpenShots();
        }

        void OnRecordFinished(string file, string msg, bool ok) {
            // Quay xong: hiện lại tool + mở video vừa quay để sửa ngay trong khung preview
            if (recRestore || file != null) Win.BringToFront(this);
            recRestore = false;
            if (file != null) {
                RescanFiles();
                ShowVideo(file);
            }
            if (msg != null) Toast.Show(this, ok ? Lang.T("Đã quay xong video", "Recording finished") : Lang.T("Quay màn hình không thành công", "Screen recording failed"), msg, ok);
        }

        // Video đầu tiên trong các file đang chọn ở danh sách
        string SelectedVideo() { return SelectedPaths().FirstOrDefault(IsVideo); }

        void BrowseVideo() {
            using (OpenFileDialog d = new OpenFileDialog()) {
                d.InitialDirectory = folder;
                d.Filter = "Video|*.mp4;*.mkv;*.mov;*.avi;*.wmv;*.webm|" + Lang.T("Tất cả", "All files") + "|*.*";
                if (d.ShowDialog(this) == DialogResult.OK) ShowVideo(d.FileName);
            }
        }

        // Mở preview các ảnh mới nhất (tối đa PREVIEW_MAX ảnh, mỗi tiền tố 1 ảnh => chụp NEW rồi OLD thì mở cả 2)
        void OpenShots() {
            if (!pendingOpen) return;
            pendingOpen = false;
            string[] files = Latest(FolderImages().Concat(pendingShots.Where(File.Exists)).Distinct(StringComparer.OrdinalIgnoreCase));
            pendingShots.Clear();
            if (files.Length > 0 && LoadFiles(files)) SelectPaths(files);
        }

        protected override void OnLoad(EventArgs e) {
            base.OnLoad(e);
            // Dải ảnh cao ~170px (kéo thanh chia để đổi), phần còn lại cho preview
            split.Panel2MinSize = (int)(90 * dpiScale);
            split.SplitterDistance = Math.Max(split.Panel1MinSize, split.Height - (int)(170 * dpiScale));
        }

        protected override void OnShown(EventArgs e) {
            base.OnShown(e);
            tool.Start();
            Reopen();
        }

        // Bảng phím tắt vẽ tay: mỗi phím 1 dòng, cột phím in đậm, chữ dài thì "…" (rê chuột để xem đủ)
        List<string[]> keyRows = new List<string[]>();
        Font keyBold;
        ToolTip keyTip = new ToolTip();
        int KeyRowH { get { return (int)Math.Ceiling(keysLabel.Font.GetHeight() + 5 * dpiScale); } }
        int KeyColW { get { return (int)(92 * dpiScale); } }

        void UpdateKeysLabel() {
            keyRows = tool.Hotkeys.ToList();
            keysLabel.Text = "";
            keysLabel.Height = keyRows.Count * KeyRowH + keysLabel.Padding.Vertical;
            keysLabel.Invalidate();
            // Thanh phím: các lệnh có phím tắt của workflow đang dùng (bấm vào để chạy)
            hintRows = tool.Hotkeys.Where(h => h[3].StartsWith("WF:")).ToList();
            hintBar.Invalidate();
        }

        // ---------- Thanh lệnh của workflow đang dùng (ngang, luôn hiện) ----------

        List<string[]> hintRows = new List<string[]>();
        List<Rectangle> hintRects = new List<Rectangle>();
        ToolTip hintTip = new ToolTip();

        void BuildHintBar() {
            hintBar.Dock = DockStyle.Top;
            hintBar.Height = (int)(34 * dpiScale);
            hintBar.BackColor = Color.White;
            hintBar.Font = new Font("Segoe UI", 9.5f);
            hintBar.Paint += PaintHints;
            hintBar.Resize += delegate { hintBar.Invalidate(); };
            hintBar.MouseMove += delegate(object s, MouseEventArgs e) {
                int i = hintRects.FindIndex(r => r.Contains(e.Location));
                bool on = i >= 0 && i < hintRows.Count;
                hintBar.Cursor = on ? Cursors.Hand : Cursors.Default;
                string t = !on ? "" : hintRows[i][0] + "   " + hintRows[i][1] + (hintRows[i][2] == "" ? "" : Lang.T("  (lỗi: phím không dùng được)", "  (error: this key can't be used)")) + Lang.T("\nBấm để chạy lệnh", "\nClick to run the command");
                if (hintTip.GetToolTip(hintBar) != t) hintTip.SetToolTip(hintBar, t);
            };
            hintBar.MouseClick += delegate(object s, MouseEventArgs e) {
                int i = hintRects.FindIndex(r => r.Contains(e.Location));
                if (e.Button != MouseButtons.Left || i < 0 || i >= hintRows.Count) return;
                RunCommandNamed(hintRows[i][3].Substring(3));
            };
            // Typed DoubleBuffered là protected => bật qua reflection để thanh không nháy khi vẽ lại
            typeof(Panel).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(hintBar, true, null);

            // Danh sách đầy đủ: bảng vẽ tay + dòng "Sửa phím tắt..." ở cuối
            keysLabel.Padding = new Padding(8, 8, 8, 8);
            keysLabel.BackColor = Color.White;
            keysLabel.Font = new Font("Segoe UI", 9.5f);
            keysLabel.Width = (int)(560 * dpiScale);
            keysLabel.Cursor = Cursors.Hand;
            keysLabel.Click += delegate { keysDrop.Close(); ShowSettings(SettingsForm.PageHotkeys); };
            keysLabel.Paint += PaintKeys;
            keysLabel.MouseMove += KeysHover;
            keysDrop = new ToolStripDropDown();
            Fluent.Style(keysDrop, dpiScale);
            keysDrop.Padding = new Padding(1);
            ToolStripControlHost host = new ToolStripControlHost(keysLabel);
            host.Margin = new Padding(0);
            host.Padding = new Padding(0);
            host.AutoSize = false;
            keysDrop.Items.Add(host);
            keysDrop.Opening += delegate { host.Size = keysLabel.Size; };
        }

        void UpdateWorkflowButton() {
            WfDoc a = tool.ActiveWorkflow;
            wfItem.Text = "Workflow: " + (a == null ? Lang.T("Tắt", "Off") : a.Name);
            UpdateCaptureItem();
            bar.Invalidate();
            hintBar.Invalidate();
        }

        void OnWorkflowChanged() {
            UpdateKeysLabel();
            UpdateWorkflowButton();
        }

        void RunCommandNamed(string name) {
            WfDoc w = tool.ActiveWorkflow;
            WfCmd c = w == null ? null : w.Find(name);
            if (c != null) tool.Safe(delegate { tool.RunCommand(w, c); });
        }

        void OpenWorkflowEditor() { tool.Safe(delegate { WorkflowForm.Open(tool, this); }); }

        // Menu Workflow: chọn workflow đang dùng (mỗi workflow = 1 bộ lệnh + phím tắt, vd theo từng dự án) + chạy lệnh
        ContextMenuStrip WorkflowMenu() {
            ContextMenuStrip m = Fluent.Menu(dpiScale);
            Fluent.Header(m, Lang.T("Workflow đang dùng", "Active workflow"));
            foreach (WfDoc w in tool.Workflows) {
                WfDoc ww = w;
                ToolStripMenuItem it = Fluent.Item(m, dpiScale, w.Name, null, Color.Empty, Lang.F("{0} lệnh", "{0} commands", w.Commands.Count),
                    delegate { tool.Safe(delegate { tool.SetActiveWorkflow(ww); }); });
                it.Checked = w == tool.ActiveWorkflow;
            }
            WfDoc a = tool.ActiveWorkflow;
            if (a != null && a.Commands.Count > 0) {
                m.Items.Add(new ToolStripSeparator());
                Fluent.Header(m, Lang.T("Chạy lệnh", "Run a command"));
                foreach (WfCmd c in a.Commands) {
                    WfCmd cc = c;
                    WfStepType t = c.Steps.Count == 0 ? null : WfCatalog.Find(c.Steps[0].Kind);
                    ToolStripMenuItem it = Fluent.Item(m, dpiScale, c.Name, t == null ? "" : t.Glyph, Ui.Accent,
                        c.Hotkey != "" ? c.Hotkey : c.On != "" ? WfCatalog.EventLabel(c.On) : "",
                        delegate { tool.Safe(delegate { tool.RunCommand(tool.ActiveWorkflow, cc); }); });
                    it.ToolTipText = c.Steps.Count == 0 ? Lang.T("Chưa có bước nào", "No steps yet") : string.Join("  →  ", c.Steps.Select(WfCatalog.Describe).ToArray());
                }
            }
            m.Items.Add(new ToolStripSeparator());
            Fluent.Item(m, dpiScale, Lang.T("Soạn workflow...", "Edit workflows..."), "", Ui.Accent, null, OpenWorkflowEditor);
            Fluent.Item(m, dpiScale, Lang.T("Thư mục workflow", "Workflow folder"), "", Color.FromArgb(202, 138, 4), null,
                delegate { tool.Safe(delegate { Util.OpenFolder(tool.WorkflowDir); }); });
            return m;
        }

        void ShowAllKeys() {
            keysLabel.Height = (keyRows.Count + 1) * KeyRowH + keysLabel.Padding.Vertical; // +1 dòng "Sửa phím tắt..."
            Point p = bar.BelowRight(keysItem);
            keysDrop.Show(new Point(p.X - keysLabel.Width - 2, p.Y));
        }

        void PaintHints(object sender, PaintEventArgs e) {
            Graphics g = e.Graphics;
            float d = dpiScale;
            using (Pen p = new Pen(Fluent.Stroke)) g.DrawLine(p, 0, hintBar.Height - 1, hintBar.Width, hintBar.Height - 1);
            if (keyBold == null) keyBold = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            hintRects.Clear();
            int x = (int)(12 * d), h = hintBar.Height, right = hintBar.Width - (int)(12 * d);
            if (hintRows.Count == 0) {
                TextRenderer.DrawText(g, tool.ActiveWorkflow == null ? Lang.T("Chưa dùng workflow nào: chọn ở nút Workflow trên thanh lệnh", "No workflow in use: pick one with the Workflow button on the command bar")
                    : Lang.F("Workflow \"{0}\" chưa có lệnh nào có phím tắt (Workflow > Soạn workflow)", "Workflow \"{0}\" has no commands with hotkeys (Workflow > Edit workflows)", tool.ActiveWorkflow.Name), hintBar.Font,
                    new Rectangle(x, 0, Math.Max(0, right - x), h), Color.FromArgb(110, 110, 118), TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                return;
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            foreach (string[] r in hintRows) {
                bool bad = r[2] != "";
                Size ks = TextRenderer.MeasureText(g, r[0], keyBold);
                Size ls = TextRenderer.MeasureText(g, r[1], hintBar.Font);
                int kw = ks.Width + (int)(10 * d), w = kw + ls.Width + (int)(8 * d);
                if (x + kw + (int)(40 * d) > right) break;
                w = Math.Min(w, right - x);
                // Ô phím: nền xanh nhạt bo góc, chữ đậm
                Rectangle kr = new Rectangle(x, (h - ks.Height - (int)(6 * d)) / 2, kw, ks.Height + (int)(6 * d));
                using (GraphicsPath gp = Ui.Round(kr, (int)(4 * d)))
                using (SolidBrush b = new SolidBrush(bad ? Color.FromArgb(253, 231, 233) : Color.FromArgb(222, 235, 251))) g.FillPath(b, gp);
                TextRenderer.DrawText(g, r[0], keyBold, kr, bad ? Color.FromArgb(196, 43, 28) : Ui.Accent,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                Rectangle lr = new Rectangle(kr.Right + (int)(6 * d), 0, w - kw - (int)(6 * d), h);
                TextRenderer.DrawText(g, r[1], hintBar.Font, lr, bad ? Color.FromArgb(196, 43, 28) : Color.FromArgb(40, 40, 46),
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                hintRects.Add(new Rectangle(x, 0, w, h));
                x += w + (int)(22 * d);
            }
        }

        void PaintKeys(object sender, PaintEventArgs e) {
            Graphics g = e.Graphics;
            if (keyBold == null) keyBold = new Font(keysLabel.Font, FontStyle.Bold);
            int y = keysLabel.Padding.Top, x = keysLabel.Padding.Left, w = keysLabel.Width - keysLabel.Padding.Horizontal;
            foreach (string[] h in keyRows) {
                bool bad = h[2] != "";
                Color c = bad ? Color.FromArgb(196, 43, 28) : Color.FromArgb(40, 40, 46);
                TextRenderer.DrawText(g, h[0], keyBold, new Rectangle(x, y, KeyColW, KeyRowH), bad ? c : Ui.Accent,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                TextRenderer.DrawText(g, h[1] + (bad ? Lang.T("  (LỖI)", "  (ERROR)") : ""), keysLabel.Font, new Rectangle(x + KeyColW, y, w - KeyColW, KeyRowH), c,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                y += KeyRowH;
            }
            TextRenderer.DrawText(g, Lang.T("Sửa phím tắt...", "Edit hotkeys..."), keysLabel.Font, new Rectangle(x, y, w, KeyRowH), Ui.Accent,
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        // Rê chuột lên 1 dòng => hiện đủ chữ
        void KeysHover(object sender, MouseEventArgs e) {
            int i = (e.Y - keysLabel.Padding.Top) / KeyRowH;
            string t = i >= 0 && i < keyRows.Count ? keyRows[i][0] + "   " + keyRows[i][1] + (keyRows[i][2] == "" ? "" : Lang.T("  (lỗi: phím không dùng được)", "  (error: this key can't be used)")) : Lang.T("Bấm để xem / sửa phím tắt", "Click to view / edit hotkeys");
            if (keyTip.GetToolTip(keysLabel) != t) keyTip.SetToolTip(keysLabel, t);
        }

        void OnConfig() {
            UpdateKeysLabel();
            UpdateWorkflowButton();
            string f = tool.SnapRoot().TrimEnd('\\');
            suffix = string.IsNullOrEmpty(tool.EditSuffix) ? "_edited" : tool.EditSuffix;
            foreach (CmdItem it in bar.Items)
                if (it.HotkeyKey != null) it.Hotkey = tool.Env.Raw(it.HotkeyKey);
            bar.Invalidate();
            if (!stripStateLoaded) {
                stripStateLoaded = true;
                if (tool.Env.Bool("STRIP_COLLAPSED", false)) SetStripCollapsed(true, false);
                string kf = tool.Env.Get("STRIP_FILTER", "all").Trim().ToLowerInvariant();
                int days;
                if (!int.TryParse(tool.Env.Get("STRIP_DAYS", "0"), out days)) days = 0;
                strip.SetFilter(kf == "image" ? 1 : kf == "video" ? 2 : 0, tool.Env.Bool("STRIP_DRAWN", false), days);
            }
            bool changed = f != folder;
            folder = f;
            Directory.CreateDirectory(folder);
            RescanFiles();
            // Lần đầu (hoặc vừa đổi thư mục ảnh): mở sẵn các ảnh mới nhất
            if (changed) {
                string[] latest = Latest(FolderImages());
                if (latest.Length > 0 && LoadFiles(latest)) SelectPaths(latest);
            }
        }

        void ShowSettings(int tab) {
            if (settings == null || settings.IsDisposed) {
                settings = new SettingsForm(tool);
                settings.Owner = this;
            }
            settings.ShowTab(tab);
        }

        // ---------- Toolbar ----------

        int IconPx { get { return (int)Math.Round(20 * dpiScale); } }

        Bitmap Swatch(Color c) {
            int px = IconPx;
            Bitmap b = new Bitmap(px, px);
            using (Graphics g = Graphics.FromImage(b))
            using (GraphicsPath path = Ui.Round(new Rectangle(2, 2, px - 5, px - 5), 4))
            using (SolidBrush br = new SolidBrush(c))
            using (Pen p = new Pen(Color.FromArgb(120, 0, 0, 0))) {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillPath(br, path);
                g.DrawPath(p, path);
            }
            return b;
        }

        Bitmap LineWidthIcon() {
            int px = IconPx;
            Bitmap b = new Bitmap(px, px);
            using (Graphics g = Graphics.FromImage(b))
            using (SolidBrush br = new SolidBrush(Ui.IconColor)) {
                float y = px * 0.18f;
                for (int i = 1; i <= 3; i++) {
                    float h = px * 0.07f * i;
                    g.FillRectangle(br, px * 0.12f, y, px * 0.76f, h);
                    y += h + px * 0.14f;
                }
            }
            return b;
        }

        // ---------- Thanh lệnh (kiểu Windows 11) ----------

        // Menu ⋯ (Xem thêm): lệnh phụ
        ContextMenuStrip MoreMenu() {
            float d = dpiScale;
            ContextMenuStrip m = Fluent.Menu(d);
            Fluent.Item(m, d, Lang.T("Nhật ký", "Log"), "", Ui.IconColor, null, delegate { ShowSettings(SettingsForm.PageLog); });
            Fluent.Item(m, d, Lang.T("Mở file cấu hình .env", "Open the .env config file"), "", Ui.IconColor, null,
                delegate { tool.Safe(delegate { Process.Start("notepad.exe", "\"" + tool.EnvPath + "\""); }); });
            Fluent.Item(m, d, Lang.T("Đọc lại .env", "Reload .env"), "", Ui.IconColor, null, delegate { tool.Safe(tool.LoadEnv); });
            m.Items.Add(new ToolStripSeparator());
            Fluent.Item(m, d, Lang.T("Giới thiệu TusCapture", "About TusCapture"), "", Ui.IconColor, null, ShowAbout);
            Fluent.Item(m, d, Lang.T("Thoát", "Exit"), "", Color.FromArgb(196, 43, 28), null, Close);
            return m;
        }

        // Lệnh có bước "Chụp màn hình" của workflow đang dùng
        List<WfCmd> CaptureCommands() {
            WfDoc w = tool.ActiveWorkflow;
            return w == null ? new List<WfCmd>() : w.Commands.Where(c => c.Steps.Any(x => x.Kind == "capture")).ToList();
        }

        // Nút Chụp: chạy lệnh chụp đầu tiên của workflow đang dùng, ▾ chọn lệnh chụp khác
        void UpdateCaptureItem() {
            if (capItem == null) return;
            WfCmd first = CaptureCommands().FirstOrDefault();
            capItem.Text = first == null ? Lang.T("Chụp", "Capture") : first.Name;
            capItem.Hotkey = first == null ? "" : first.Hotkey;
            capItem.Tip = first == null
                ? Lang.T("Workflow đang dùng chưa có lệnh chụp: thêm lệnh có bước \"Chụp màn hình\" trong cửa sổ Workflow",
                    "The active workflow has no capture commands: add a command with a \"Capture screen\" step in the Workflow window")
                : string.Join("  →  ", first.Steps.Select(WfCatalog.Describe).ToArray());
            capItem.Run = first == null ? (Action)null : delegate { tool.Safe(delegate { tool.RunCommand(tool.ActiveWorkflow, first); }); };
        }

        ContextMenuStrip CaptureMenu() {
            float d = dpiScale;
            ContextMenuStrip m = Fluent.Menu(d);
            List<WfCmd> caps = CaptureCommands();
            if (caps.Count == 0) Fluent.Item(m, d, Lang.T("Workflow đang dùng chưa có lệnh chụp", "The active workflow has no capture commands"), null, Color.Empty, null, null).Enabled = false;
            foreach (WfCmd c in caps) {
                WfCmd cc = c;
                ToolStripMenuItem it = Fluent.Item(m, d, c.Name, "", Ui.Accent, c.Hotkey, delegate { tool.Safe(delegate { tool.RunCommand(tool.ActiveWorkflow, cc); }); });
                it.ToolTipText = string.Join("  →  ", c.Steps.Select(WfCatalog.Describe).ToArray());
            }
            Fluent.Item(m, d, Lang.T("Copy chữ trong vùng màn hình (OCR)", "Copy text from a screen area (OCR)"), "\uE8C8", Ui.IconColor, Key("OCR_HOTKEY"), OcrOnScreen);
            m.Items.Add(new ToolStripSeparator());
            Fluent.Item(m, d, caps.Count == 0 ? Lang.T("Thêm lệnh chụp...", "Add a capture command...") : Lang.T("Soạn workflow...", "Edit workflows..."), "", Ui.Accent, null, OpenWorkflowEditor);
            return m;
        }

        ContextMenuStrip RecordMenu() {
            float d = dpiScale;
            ContextMenuStrip m = Fluent.Menu(d);
            Fluent.Item(m, d, Lang.T("Quay màn hình", "Record screen"), "", Color.FromArgb(220, 38, 38), Key("REC_HOTKEY"), delegate { tool.Safe(tool.ToggleRecord); });
            Fluent.Item(m, d, Lang.T("Phóng to quanh con trỏ", "Zoom in around the pointer"), "", Ui.IconColor, Key("LIVEZOOM_HOTKEY"), ZoomOnScreen);
            Fluent.Item(m, d, Lang.T("Mở video để sửa...", "Open a video to edit..."), "", Ui.IconColor, null, delegate { tool.Safe(BrowseVideo); });
            m.Items.Add(new ToolStripSeparator());
            Fluent.Item(m, d, Lang.T("Tuỳ chọn quay...", "Recording options..."), "", Ui.IconColor, null, delegate { ShowSettings(SettingsForm.PageRecord); });
            return m;
        }

        ContextMenuStrip DrawMenu() {
            float d = dpiScale;
            Color ink = Ui.IconColor, red = Color.FromArgb(196, 43, 28), orange = Color.FromArgb(202, 138, 4);
            ContextMenuStrip m = Fluent.Menu(d);
            Fluent.Header(m, Lang.T("Vẽ đè lên mọi cửa sổ (tool tự thu nhỏ). Esc: thôi vẽ", "Draw over every window (the app minimizes). Esc: stop drawing"));
            Fluent.Item(m, d, Lang.T("Bút (vẽ tự do)", "Pen (freehand)"), "\uEE56", red, Key("DRAW_PEN_HOTKEY"), delegate { DrawOnScreen(AnnotMode.Pen); });
            Fluent.Item(m, d, Lang.T("Đường thẳng", "Line"), "\uE738", red, Lang.T("giữ Shift", "hold Shift"), delegate { DrawOnScreen(AnnotMode.Line); });
            Fluent.Item(m, d, Lang.T("Mũi tên", "Arrow"), "", red, KeyOr("DRAW_ARROW_HOTKEY", Lang.T("giữ Ctrl+Shift", "hold Ctrl+Shift")), delegate { DrawOnScreen(AnnotMode.Arrow); });
            Fluent.Item(m, d, Lang.T("Khung", "Rectangle"), "", red, KeyOr("DRAW_RECT_HOTKEY", Lang.T("giữ Ctrl", "hold Ctrl")), delegate { DrawOnScreen(AnnotMode.Rect); });
            Fluent.Item(m, d, Lang.T("Elip", "Ellipse"), "\uEA3A", red, Lang.T("giữ Tab", "hold Tab"), delegate { DrawOnScreen(AnnotMode.Ellipse); });
            Fluent.Item(m, d, Lang.T("Tô sáng", "Highlight"), "", orange, Key("DRAW_HIGHLIGHT_HOTKEY"), delegate { DrawOnScreen(AnnotMode.Highlight); });
            Fluent.Item(m, d, Lang.T("Chữ", "Text"), "", red, Key("DRAW_TEXT_HOTKEY"), delegate { DrawOnScreen(AnnotMode.Text); });
            Fluent.Item(m, d, Lang.T("Làm mờ", "Blur"), "", ink, Key("DRAW_BLUR_HOTKEY"), delegate { DrawOnScreen(AnnotMode.Blur); });
            Fluent.Item(m, d, Lang.T("Số tự tăng", "Numbering"), "", red, Key("DRAW_NUMBER_HOTKEY"), delegate { DrawOnScreen(AnnotMode.Number); });
            m.Items.Add(new ToolStripSeparator());
            Fluent.Item(m, d, Lang.T("Chọn / di chuyển hình", "Select / move drawings"), "", ink, Key("DRAW_MOVE_HOTKEY"), delegate { DrawOnScreen(AnnotMode.Move); });
            Fluent.Item(m, d, Lang.T("Xoá hết hình đã vẽ", "Clear all drawings"), "", red, Key("DRAW_CLEAR_HOTKEY"), delegate { tool.Safe(delegate { tool.Annot.Clear(); }); });
            m.Items.Add(new ToolStripSeparator());
            Fluent.Item(m, d, Lang.T("Màu & nét...", "Color & width..."), "", ink, null, delegate { ShowSettings(SettingsForm.PageDraw); });
            return m;
        }

        ContextMenuStrip LangMenu() {
            float d = dpiScale;
            ContextMenuStrip m = Fluent.Menu(d);
            foreach (string code in new string[] { "auto", "vi", "en" }) {
                string c = code;
                Fluent.Item(m, d, Lang.Name(c), null, Color.Empty, null, delegate { BeginInvoke((Action)delegate { SwitchLanguage(c, -1); }); }).Checked = Lang.Setting == c;
            }
            return m;
        }

        string Key(string envKey) { return tool.Env == null ? "" : tool.Env.Raw(envKey); }

        // Phím của chức năng; chưa gán => cách khác (vd "giữ Ctrl" khi vẽ bằng bút)
        string KeyOr(string envKey, string alt) { string k = Key(envKey); return k == "" ? alt : k; }

        // Nút vẽ lên màn hình: thu nhỏ tool trước để vẽ đè lên các cửa sổ khác
        void DrawOnScreen(AnnotMode m) {
            WindowState = FormWindowState.Minimized;
            Timer t = new Timer();
            t.Interval = 350;
            t.Tick += delegate { t.Stop(); t.Dispose(); tool.Safe(delegate { tool.Annot.Toggle(m); }); };
            t.Start();
        }

        // Copy chữ (OCR) từ menu: thu nhỏ tool trước để chọn được vùng chữ ở cửa sổ phía sau
        void OcrOnScreen() {
            WindowState = FormWindowState.Minimized;
            Timer t = new Timer();
            t.Interval = 350;
            t.Tick += delegate { t.Stop(); t.Dispose(); tool.Safe(tool.OcrRegion); };
            t.Start();
        }

        // Nút "Copy chữ": đang chọn 1 khung / vùng tô sáng => đọc chữ trong khung đó; không thì đọc các ảnh đang chọn (viền xanh)
        void CopyTextOcr() {
            if (canvases.Count == 0) { tool.Log(Lang.T("Chưa có ảnh nào trong preview để đọc chữ", "No images in the preview to read text from")); return; }
            Shape sel = SelectedAlive ? Selected : null;
            Canvas owner = sel == null ? null : canvases.FirstOrDefault(c => c.Shapes.Contains(sel));
            if (owner != null && (sel.Kind == ShapeKind.Rect || sel.Kind == ShapeKind.Highlight)) {
                Rectangle r = Rectangle.Intersect(sel.Bounds, new Rectangle(0, 0, owner.Img.Width, owner.Img.Height));
                if (r.Width >= 4 && r.Height >= 4) {
                    using (Bitmap b = new Bitmap(r.Width, r.Height))
                    using (Graphics g = Graphics.FromImage(b)) {
                        g.DrawImage(owner.Img, new Rectangle(0, 0, r.Width, r.Height), r, GraphicsUnit.Pixel);
                        tool.OcrToClipboard(new List<Image> { b }, Lang.T("khung đang chọn", "the selected rectangle"));
                    }
                    return;
                }
            }
            List<Canvas> targets = canvases.Where(c => c.Linked).ToList();
            if (targets.Count == 0) targets = canvases.ToList();
            tool.OcrToClipboard(targets.Select(c => c.Img).ToList(), targets.Count == 1 ? Path.GetFileName(targets[0].FilePath) : Lang.F("{0} ảnh", "{0} images", targets.Count));
        }

        // Phóng to (LiveZoom) từ menu: thu nhỏ tool trước (như vẽ lên màn hình) rồi mới phóng to màn hình có chuột
        void ZoomOnScreen() {
            WindowState = FormWindowState.Minimized;
            Timer t = new Timer();
            t.Interval = 350;
            t.Tick += delegate { t.Stop(); t.Dispose(); tool.Safe(tool.ToggleZoom); };
            t.Start();
        }

        // Phiên bản, nơi lưu dữ liệu, giấy phép phần mềm bên thứ ba (ffmpeg LGPL)
        void ShowAbout() {
            string notices = Path.Combine(AppInfo.AppDir, "ThirdPartyNotices.txt");
            string text = AppInfo.Name + " " + AppInfo.Version + "\n\n"
                + Lang.T("Chụp màn hình, vẽ chú thích, quay và sửa video, dán ảnh vào Excel theo workflow.",
                    "Capture the screen, annotate, record and edit video, paste images into Excel with workflows.") + "\n\n"
                + Lang.T("Cấu hình", "Settings") + ": " + tool.EnvPath + "\n"
                + Lang.T("Thư mục ảnh", "Image folder") + ": " + tool.SnapRoot() + "\n\n"
                + Lang.T("Quay / sửa video dùng FFmpeg (https://ffmpeg.org), giấy phép LGPL.",
                    "Video recording and editing use FFmpeg (https://ffmpeg.org), licensed under the LGPL.");
            if (File.Exists(notices)) {
                if (MessageBox.Show(this, text + "\n\n" + Lang.T("Xem giấy phép phần mềm bên thứ ba?", "View third-party licenses?"),
                        Lang.T("Giới thiệu", "About"), MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                    tool.Safe(delegate { Process.Start("notepad.exe", "\"" + notices + "\""); });
            } else MessageBox.Show(this, text, Lang.T("Giới thiệu", "About"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // Mở TusCapture.exe lần nữa khi đang chạy => bản mới báo (Program.ShowMessage) rồi thoát, bản này hiện lên
        protected override void WndProc(ref Message m) {
            if (Program.ShowMessage != 0 && m.Msg == Program.ShowMessage) { Win.BringToFront(this); return; }
            base.WndProc(ref m);
        }

        void BuildToolbar() {
            using (Graphics g = CreateGraphics()) dpiScale = g.DpiX / 96f;
            Icon = AppInfo.BrandIcon() ?? Ui.AppIcon("");
            bar = new CommandBar(dpiScale);
            bar.MoreMenu = MoreMenu;
            Color red = Color.FromArgb(196, 43, 28), orange = Color.FromArgb(202, 138, 4);

            // Bên trái: chụp / quay / vẽ, file ảnh, sao chép
            capItem = bar.Add(new CmdItem { Glyph = "", Ink = Ui.Accent, Text = Lang.T("Chụp", "Capture"), Menu = CaptureMenu });
            bar.Add(new CmdItem {
                Glyph = "", Ink = Color.FromArgb(220, 38, 38), Text = Lang.T("Quay màn hình", "Record screen"), HotkeyKey = "REC_HOTKEY",
                Tip = Lang.T("Chọn vùng / toàn màn hình rồi quay; bấm lần nữa (hoặc nút Dừng trên thanh nhỏ) để dừng, quay xong tự mở trình sửa video",
                    "Choose a region / full screen, then record; click again (or Stop on the small bar) to stop, the video editor opens when done"),
                Run = delegate { tool.Safe(tool.ToggleRecord); }, Menu = RecordMenu });
            bar.Add(new CmdItem { Glyph = "", Ink = red, Text = Lang.T("Vẽ lên màn hình", "Draw on screen"),
                Tip = Lang.T("Mũi tên, khung, tô sáng, chữ, làm mờ, số... đè lên mọi cửa sổ", "Arrows, rectangles, highlights, text, blur, numbers... over every window"), Menu = DrawMenu });
            bar.Separator(false);
            bar.Add(new CmdItem { Glyph = "", Text = Lang.T("Mở", "Open"), Tip = Lang.T("Mở file ảnh khác để xem / sửa", "Open other image files to view / edit"), Run = BrowseFiles });
            bar.Add(new CmdItem { Glyph = "", Ink = orange, Text = Lang.T("Thư mục ảnh", "Image folder"), Tip = Lang.T("Mở thư mục ảnh trong Explorer", "Open the image folder in Explorer"),
                Run = delegate { tool.Safe(delegate { Util.OpenFolder(folder != "" ? folder : tool.SnapRoot()); }); } });
            bar.Add(new CmdItem { Glyph = "", Text = Lang.T("Tải lại", "Reload"), Hotkey = "F5", Tip = Lang.T("Quét lại thư mục ảnh", "Rescan the image folder"), Run = RescanFiles });
            bar.Separator(false);
            bar.Add(new CmdItem { Glyph = "", Text = Lang.T("Sao chép", "Copy"), Hotkey = "Ctrl+C",
                Tip = Lang.T("Sao chép các ảnh đang mở ở preview (kèm hình vẽ) vào clipboard, dùng cho bước Dán / Chèn Excel",
                    "Copy the images open in the preview (with drawings) to the clipboard, for the Paste / Insert into Excel steps"),
                Run = delegate { tool.Safe(CopyAllAndNotify); } });

            // Bên phải: workflow, phím tắt, thiết lập, ngôn ngữ
            wfItem = bar.Add(new CmdItem { Right = true, Glyph = "", Ink = Ui.Accent, Text = "Workflow",
                Tip = Lang.T("Chọn workflow đang dùng, chạy lệnh, soạn workflow", "Choose the active workflow, run a command, edit workflows"), Menu = WorkflowMenu });
            bar.Separator(true);
            langItem = bar.Add(new CmdItem { Right = true, Glyph = "", Text = Lang.En ? "English" : "Tiếng Việt",
                Tip = Lang.T("Ngôn ngữ giao diện (áp dụng ngay)", "Display language (applies right away)"), Menu = LangMenu });
            keysItem = bar.Add(new CmdItem { Right = true, IconOnly = true, Glyph = "", Tip = Lang.T("Tất cả phím tắt", "All hotkeys"), Run = ShowAllKeys });
            bar.Add(new CmdItem { Right = true, IconOnly = true, Glyph = "", Tip = Lang.T("Thiết lập", "Settings"), Run = delegate { ShowSettings(SettingsForm.PageGeneral); } });
        }

        // ---------- Thanh vẽ dọc bên trái khung preview: chỉ gồm những gì dùng cho ảnh đang xem ----------

        void BuildDrawBar() {
            int px = (int)Math.Round(18 * dpiScale);
            drawBar.GripStyle = ToolStripGripStyle.Hidden;
            drawBar.Padding = new Padding((int)(6 * dpiScale), (int)(3 * dpiScale), (int)(6 * dpiScale), (int)(3 * dpiScale));
            drawBar.ImageScalingSize = new Size(px, px);
            drawBar.Renderer = new BarRenderer();
            Color ink = Ui.IconColor, blue = Ui.Accent, red = Color.FromArgb(196, 43, 28);

            AddTool(Lang.T("Chọn", "Select"), "\uE8B0", Lang.T("Chọn / di chuyển / đổi kích thước / xoá đối tượng chưa lưu (V)", "Select / move / resize / delete unsaved shapes (V)"), ShapeKind.Select);
            AddTool(Lang.T("Khung", "Rectangle"), "\uE739", Lang.T("Khung chữ nhật (R)\nBấm viền / thân hình đã vẽ để dời, bấm chỗ trống để vẽ tiếp", "Rectangle (R)\nClick the edge / body of a drawn shape to move it, click an empty spot to keep drawing"), ShapeKind.Rect);
            AddTool(Lang.T("Mũi tên", "Arrow"), "\uE72A", Lang.T("Mũi tên (A)\nBấm viền / thân hình đã vẽ để dời, bấm chỗ trống để vẽ tiếp", "Arrow (A)\nClick the edge / body of a drawn shape to move it, click an empty spot to keep drawing"), ShapeKind.Arrow);
            AddTool(Lang.T("Chữ", "Text"), "\uE8D2", Lang.T("Chèn chữ (T)\nBấm viền / thân hình đã vẽ để dời, bấm chỗ trống để vẽ tiếp", "Insert text (T)\nClick the edge / body of a drawn shape to move it, click an empty spot to keep drawing"), ShapeKind.Text);
            AddTool(Lang.T("Tô sáng", "Highlight"), "\uE7E6", Lang.T("Tô sáng vùng (H)\nBấm viền / thân hình đã vẽ để dời, bấm chỗ trống để vẽ tiếp", "Highlight a region (H)\nClick the edge / body of a drawn shape to move it, click an empty spot to keep drawing"), ShapeKind.Highlight);
            AddTool(Lang.T("Làm mờ", "Blur"), "", Lang.T("Làm mờ vùng để che thông tin (B)\nKéo chuột chọn vùng cần làm mờ", "Blur a region to hide information (B)\nDrag to select the region to blur"), ShapeKind.Blur);
            AddTool(Lang.T("Số", "Number"), "", Lang.T("Số tự tăng (N)\nBấm để đặt số 1, 2, 3... (số tiếp theo = số lớn nhất đang có + 1)", "Auto-numbering (N)\nClick to place 1, 2, 3... (next number = highest number so far + 1)"), ShapeKind.Number);
            drawBar.Items.Add(new ToolStripSeparator());

            colorBtn = DrawButton(Lang.T("Màu", "Color"), null, ink, Lang.T("Màu nét / chữ (đổi màu cả đối tượng đang chọn)", "Line / text color (also recolors the selected shape)"), delegate {
                using (ColorDialog d = new ColorDialog()) {
                    d.Color = color;
                    d.FullOpen = true;
                    if (d.ShowDialog(this) == DialogResult.OK) { color = d.Color; UpdateColorBtn(); ApplyToSelected(x => x.Color = color); }
                }
            });
            UpdateColorBtn();
            // Cỡ nét: chọn trong menu xổ ra (thanh dọc không đặt được ô chọn số)
            ToolStripDropDownButton sizeBtn = new ToolStripDropDownButton(Lang.T("Cỡ nét: ", "Size: ") + thick, LineWidthIcon());
            sizeBtn.ToolTipText = Lang.T("Độ dày nét / cỡ chữ (đổi cả đối tượng đang chọn)", "Line width / text size (also changes the selected shape)");
            sizeBtn.DropDownDirection = ToolStripDropDownDirection.Right;
            for (int i = 1; i <= 10; i++) {
                int v = i;
                ToolStripMenuItem mi = new ToolStripMenuItem(v.ToString());
                mi.Click += delegate {
                    thick = v;
                    sizeBtn.Text = Lang.T("Cỡ nét: ", "Size: ") + v;
                    ApplyToSelected(sh => sh.Thick = thick);
                };
                sizeBtn.DropDownItems.Add(mi);
            }
            sizeBtn.DropDownOpening += delegate {
                foreach (ToolStripItem it in sizeBtn.DropDownItems) ((ToolStripMenuItem)it).Checked = it.Text == thick.ToString();
            };
            drawBar.Items.Add(sizeBtn);
            drawBar.Items.Add(new ToolStripSeparator());

            DrawButton(Lang.T("Hoàn tác", "Undo"), "\uE7A7", ink, Lang.T("Hoàn tác (Ctrl+Z)", "Undo (Ctrl+Z)"), delegate { Undo(); });
            DrawButton(Lang.T("Xoá hết", "Clear all"), "\uE74D", red, Lang.T("Xoá đối tượng trên các ảnh đang chọn", "Delete the shapes on the selected images"), delegate { ClearLinked(); });
            DrawButton(Lang.T("Vẽ chung", "Draw on all"), "\uE73A", blue, Lang.T("Chọn hết: vẽ 1 lần, mọi ảnh đang mở cùng có", "Select all: draw once and every open image gets it"), delegate { SetLinkAll(true); });
            DrawButton(Lang.T("Chỉ ảnh này", "This image only"), "\uE739", ink, Lang.T("Bỏ chọn hết: chỉ vẽ trên ảnh đang thao tác", "Deselect all: draw only on the image you're working on"), delegate { SetLinkAll(false); });
            drawBar.Items.Add(new ToolStripSeparator());
            DrawButton(Lang.T("Lưu ảnh gộp", "Save merged"), "\uE74E", blue, Lang.T("Gộp ảnh + hình vẽ thành 1 file ảnh, chọn nơi lưu (Ctrl+S).\n"
                + "Không cần bấm để giữ hình vẽ: hình vẽ luôn tự lưu, mở lại ảnh vẫn sửa / xoá từng hình được.",
                "Merge the image + drawings into one image file and choose where to save it (Ctrl+S).\n"
                + "You don't need this to keep your drawings: they are always saved automatically, and you can still edit / delete each one when you reopen the image."), delegate { tool.Safe(ExportFlat); });
            DrawButton(Lang.T("Copy chữ", "Copy text"), "\uE8C8", blue, Lang.T("Đọc chữ trong ảnh (OCR có sẵn của Windows) rồi copy vào clipboard.\n"
                + "Đang chọn 1 khung / vùng tô sáng => chỉ đọc chữ trong khung đó; không thì đọc các ảnh đang chọn (viền xanh).",
                "Read the text in the image (built-in Windows OCR) and copy it to the clipboard.\n"
                + "With a rectangle / highlight selected => only the text inside it; otherwise the selected images (blue border)."), delegate { tool.Safe(CopyTextOcr); });

            // Thu phóng: dồn xuống dưới cùng (nút thêm trước nằm dưới cùng)
            ToolStripButton z;
            z = DrawButton("100%", "\uE71E", ink, Lang.T("Kích thước thật (Ctrl+1)", "Actual size (Ctrl+1)"), delegate { ZoomActual(); });
            z.Alignment = ToolStripItemAlignment.Right;
            z = DrawButton(Lang.T("Vừa khung", "Fit to window"), "\uE9A6", ink, Lang.T("Vừa khung (Ctrl+0)", "Fit to window (Ctrl+0)"), delegate { FitView(); });
            z.Alignment = ToolStripItemAlignment.Right;
            z = DrawButton(Lang.T("Thu nhỏ", "Zoom out"), "\uE71F", ink, Lang.T("Thu nhỏ mọi ảnh (lăn chuột xuống / Ctrl -)", "Zoom out all images (scroll down / Ctrl -)"), delegate { ZoomStep(0.8f); });
            z.Alignment = ToolStripItemAlignment.Right;
            z = DrawButton(Lang.T("Phóng to", "Zoom in"), "\uE8A3", ink, Lang.T("Phóng to mọi ảnh (lăn chuột lên / Ctrl +)", "Zoom in all images (scroll up / Ctrl +)"), delegate { ZoomStep(1.25f); });
            z.Alignment = ToolStripItemAlignment.Right;
            BarRenderer.MakeVertical(drawBar, dpiScale);
            SetTool(ShapeKind.Rect);
        }

        ToolStripButton DrawButton(string text, string glyph, Color c, string tip, EventHandler click) {
            ToolStripButton b = new ToolStripButton(text, glyph == null ? null : Ui.Glyph(glyph, c, drawBar.ImageScalingSize.Width));
            b.ToolTipText = tip;
            b.Padding = new Padding(3, 1, 3, 1);
            b.TextImageRelation = TextImageRelation.ImageBeforeText;
            b.Click += click;
            drawBar.Items.Add(b);
            return b;
        }

        void AddTool(string text, string glyph, string tip, ShapeKind kind) {
            toolButtons[kind] = DrawButton(text, glyph, Ui.IconColor, tip, delegate { SetTool(kind); });
        }

        Control FocusedControl() {
            Control f = ActiveControl;
            while (f is ContainerControl && ((ContainerControl)f).ActiveControl != null) f = ((ContainerControl)f).ActiveControl;
            return f;
        }

        void SetTool(ShapeKind kind) {
            if (kind != ShapeKind.Select) Deselect();
            tool_ = kind;
            foreach (KeyValuePair<ShapeKind, ToolStripButton> kv in toolButtons) kv.Value.Checked = kv.Key == kind;
        }

        void UpdateColorBtn() {
            Image old = colorBtn.Image;
            colorBtn.Image = Swatch(color);
            if (old != null) old.Dispose();
        }

        // ---------- File ----------

        static bool IsImage(string f) {
            string ext = Path.GetExtension(f).ToLowerInvariant();
            return ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".bmp";
        }

        static bool IsVideo(string f) {
            string ext = Path.GetExtension(f).ToLowerInvariant();
            // *.saving.mp4 = file tạm trình sửa video đang ghi dở
            return (ext == ".mp4" || ext == ".mkv" || ext == ".mov" || ext == ".avi" || ext == ".wmv" || ext == ".webm")
                && !Path.GetFileNameWithoutExtension(f).EndsWith(".saving", StringComparison.OrdinalIgnoreCase);
        }

        bool IsEdited(string f) { return Path.GetFileNameWithoutExtension(f).EndsWith(suffix, StringComparison.OrdinalIgnoreCase); }

        static Image LoadImage(string path) {
            using (MemoryStream ms = new MemoryStream(File.ReadAllBytes(path)))
            using (Image tmp = Image.FromStream(ms)) return new Bitmap(tmp);
        }

        static string ShotKey(string f) {
            Match m = Stamp.Match(Path.GetFileNameWithoutExtension(f));
            return m.Success ? m.Value : File.GetLastWriteTime(f).ToString("yyyyMMddHHmmss");
        }

        // ---------- Danh sách ảnh: tất cả ảnh / video trong thư mục ảnh (không chia thư mục con) ----------

        static bool IsUnder(string path, string dir) {
            return dir != "" && (string.Equals(path, dir, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(dir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));
        }

        // Ảnh + video trong thư mục ảnh
        FileInfo[] AllMedia() {
            if (folder == "" || !Directory.Exists(folder)) return new FileInfo[0];
            return new DirectoryInfo(folder).GetFiles().Where(f => IsImage(f.Name) || IsVideo(f.Name)).ToArray();
        }

        // Ảnh chụp (bỏ ảnh hợp nhất <tên>_edited) - dùng khi tự mở preview lúc mở tool
        string[] FolderImages() {
            return AllMedia().Where(f => IsImage(f.Name) && !IsEdited(f.FullName)).Select(f => f.FullName).ToArray();
        }

        // Tiền tố tên ảnh = phần trước dấu _ đầu tiên (vd NEW_2026... => NEW); null nếu không có
        static string PrefixOf(string f) {
            string n = Path.GetFileNameWithoutExtension(f);
            int i = n.IndexOf('_');
            return i > 0 ? n.Substring(0, i) : null;
        }

        // Chỉ lấy PreviewMax ảnh mới nhất, rồi xếp theo tên. Trong số đó mỗi tiền tố chỉ giữ ảnh mới nhất
        // (vd 2 ảnh gần nhất đều là NEW_... => chỉ mở 1 ảnh)
        string[] Latest(IEnumerable<string> files) {
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return files.OrderByDescending(f => File.GetLastWriteTime(f)).ThenByDescending(f => f, StringComparer.OrdinalIgnoreCase)
                .Take(tool.PreviewMax)
                .Where(f => { string p = PrefixOf(f); return p == null || seen.Add(p); })
                .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase).ToArray();
        }

        // Quét lại thư mục ảnh (mới nhất bên trái), giữ lựa chọn = file đang mở
        public void RescanFiles() {
            Dictionary<string, long> drawn = ShapeStore.Ticks(folder);
            List<FileItem> items = new List<FileItem>();
            foreach (FileInfo f in AllMedia().OrderByDescending(x => x.LastWriteTime).ThenByDescending(x => x.Name, StringComparer.OrdinalIgnoreCase)) {
                long st;
                drawn.TryGetValue(f.Name, out st);
                items.Add(new FileItem(f, IsVideo(f.Name), st));
            }
            strip.SetItems(items, OpenPaths());
        }

        // File đang mở ở khung preview: video đang sửa, hoặc các ảnh
        IEnumerable<string> OpenPaths() {
            if (videoMode && video != null && video.FilePath != "") return new string[] { video.FilePath };
            return canvases.Select(c => c.FilePath).ToList();
        }

        // Đánh dấu "Đã sửa" + làm mới thumbnail ngay sau khi tự lưu hình vẽ (không cần quét lại thư mục)
        void MarkEdited(string path, bool on) {
            strip.SetShapesTicks(path, on ? ShapeStore.TicksOf(path) : 0);
        }

        // ---------- Xoá ảnh ----------

        void DeleteImages() {
            string[] sel = SelectedPaths();
            if (sel.Length == 0) return;
            SaveShapes(); // ghi nốt hình vẽ đang chờ tự lưu
            // Video đang sửa: Windows Media Player giữ file => bỏ video ra khỏi trình sửa trước khi xoá
            if (video != null && video.FilePath != "" && sel.Contains(video.FilePath, StringComparer.OrdinalIgnoreCase)) {
                if (video.Busy) {
                    tool.Log(Lang.F("Video {0} đang được lưu, chưa xoá được", "Video {0} is being saved and can't be deleted yet", Path.GetFileName(video.FilePath)));
                    sel = sel.Where(p => !string.Equals(p, video.FilePath, StringComparison.OrdinalIgnoreCase)).ToArray();
                    if (sel.Length == 0) return;
                } else {
                    video.Unload();
                    SetVideoMode(false);
                }
            }
            HashSet<string> set = new HashSet<string>(sel, StringComparer.OrdinalIgnoreCase);
            // Đóng ảnh bị xoá khỏi preview, các ảnh khác giữ nguyên cả hình đã vẽ
            foreach (Canvas c in canvases.Where(c => set.Contains(c.FilePath)).ToList()) {
                canvases.Remove(c);
                c.Img.Dispose();
                c.Dispose();
            }
            LayoutCanvases();
            int n = 0;
            foreach (string f in sel) {
                try {
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(f,
                        Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    ShapeStore.Recycle(f);
                    n++;
                } catch (Exception ex) {
                    tool.Log(Lang.F("Không xoá được {0}: {1}", "Couldn't delete {0}: {1}", Path.GetFileName(f), ex.Message));
                }
            }
            tool.Log(Lang.F("Đã xoá {0} file vào Thùng rác: {1}", "Moved {0} file(s) to the Recycle Bin: {1}", n, string.Join(", ", sel.Select(Path.GetFileName).ToArray())));
            int idx = strip.FocusIndex;
            RescanFiles();
            if (canvases.Count == 0 && !videoMode && strip.Items.Count > 0) {
                // Chọn sẵn file kế tiếp để bấm Delete liên tục được
                SelectPaths(new string[] { strip.Items[Math.Min(Math.Max(0, idx), strip.Items.Count - 1)].Path });
                OnPick();
            }
        }

        string[] SelectedPaths() { return strip.SelectedPaths; }

        void SelectPaths(IEnumerable<string> paths) { strip.SetSelection(paths); }

        void OnPick() {
            string[] all = SelectedPaths();
            string[] sel = all.Where(IsImage).ToArray();
            if (sel.Length == 0) {
                // Chỉ chọn video => sửa video ngay trong khung preview
                string v = all.FirstOrDefault(IsVideo);
                if (v != null) tool.Safe(delegate { ShowVideo(v); });
                return;
            }
            if (sel.Length > MaxPreview) {
                tool.Log(Lang.F("Chỉ mở tối đa {0} ảnh cùng lúc trên preview (đang chọn {1} ảnh)", "The preview opens at most {0} images at once ({1} selected)", MaxPreview, sel.Length));
                sel = sel.Take(MaxPreview).ToArray();
            }
            if (sel.Length == canvases.Count && sel.All(p => canvases.Any(c => string.Equals(c.FilePath, p, StringComparison.OrdinalIgnoreCase)))) {
                SetVideoMode(false); // quay lại đúng các ảnh đang mở
                return;
            }
            if (!LoadFiles(sel)) SelectPaths(canvases.Select(c => c.FilePath));
        }

        void SelectSameShot() {
            FileItem it = strip.FocusedItem;
            if (it == null) return;
            string key = ShotKey(it.Path);
            SelectPaths(strip.Items.Where(f => !f.Video && ShotKey(f.Path) == key).Select(f => f.Path));
            pickTimer.Stop();
            OnPick();
        }

        void OpenFiles(string[] paths) {
            string[] imgs = paths.Where(p => File.Exists(p) && IsImage(p)).ToArray();
            if (imgs.Length == 0) {
                string v = paths.FirstOrDefault(p => File.Exists(p) && IsVideo(p));
                if (v != null) tool.Safe(delegate { ShowVideo(v); });
                return;
            }
            if (!LoadFiles(imgs)) return;
            SelectPaths(imgs);
        }

        void BrowseFiles() {
            using (OpenFileDialog d = new OpenFileDialog()) {
                d.Multiselect = true;
                d.InitialDirectory = folder;
                d.Filter = Lang.T("Ảnh", "Images") + "|*.png;*.jpg;*.jpeg;*.bmp|" + Lang.T("Video (mở trình sửa video)", "Video (opens the video editor)") + "|*.mp4;*.mkv;*.mov;*.avi;*.wmv;*.webm";
                if (d.ShowDialog(this) == DialogResult.OK) OpenFiles(d.FileNames);
            }
        }

        // Thứ tự preview: theo tên file (ảnh nhiều tiền tố thì xếp theo tiền tố, vd NEW_ trên OLD_)
        static string[] PreviewOrder(IEnumerable<string> files) {
            return files.OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase).ToArray();
        }

        bool LoadFiles(string[] files) {
            SaveShapes(); // lưu hình vẽ của các ảnh đang mở trước khi đổi ảnh
            SetVideoMode(false);
            files = PreviewOrder(files);
            foreach (Canvas c in canvases) { c.Img.Dispose(); c.Dispose(); }
            canvases.Clear();
            undo.Clear();
            Current = null;
            Zoom = 0;
            Selected = null;
            dragging = false;
            foreach (string f in files) {
                Canvas c = new Canvas();
                c.Ed = this;
                c.FilePath = f;
                try { c.Img = LoadImage(f); }
                catch (Exception ex) { c.Dispose(); MessageBox.Show(this, Lang.F("Không mở được {0}: {1}", "Couldn't open {0}: {1}", f, ex.Message)); continue; }
                // Hình vẽ đã tự lưu lần trước => nạp lại, vẫn chọn / sửa / xoá từng hình được
                try { c.Shapes = ShapeStore.Load(f); }
                catch (Exception ex) { tool.Log(Lang.F("Không đọc được hình vẽ của {0}: {1}", "Couldn't read the drawings of {0}: {1}", Path.GetFileName(f), ex.Message)); }
                c.SavedText = ShapeStore.Serialize(c.Shapes);
                c.Dock = DockStyle.Fill;
                c.Margin = new Padding(3);
                canvases.Add(c);
            }
            LayoutCanvases();
            return true;
        }

        // 2 ảnh xếp trên dưới (ảnh chụp màn hình thường bè ngang), nhiều hơn thì chia lưới
        void LayoutCanvases() {
            host.SuspendLayout();
            host.Controls.Clear();
            int n = Math.Max(1, canvases.Count);
            int cols = n == 2 ? 1 : (int)Math.Ceiling(Math.Sqrt(n));
            int rows = (int)Math.Ceiling(n / (double)cols);
            host.ColumnStyles.Clear();
            host.RowStyles.Clear();
            host.ColumnCount = cols;
            host.RowCount = rows;
            for (int i = 0; i < cols; i++) host.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / cols));
            for (int i = 0; i < rows; i++) host.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / rows));
            for (int i = 0; i < canvases.Count; i++) host.Controls.Add(canvases[i], i % cols, i / cols);
            host.ResumeLayout(true);
            UpdateStatus();
        }

        // Ảnh gốc + các đối tượng đã vẽ, đúng kích thước gốc
        static Bitmap Render(Canvas c) { return ShapeStore.Render(c.Img, c.Shapes); }

        public void CopyImage(Canvas c) {
            try {
                using (Bitmap bmp = Render(c)) Util.ToClipboard(bmp);
                tool.Log(Lang.T("Đã sao chép ảnh: ", "Copied image: ") + Path.GetFileName(c.FilePath) + (c.Shapes.Count > 0 ? Lang.F(" (kèm {0} đối tượng đã vẽ)", " (with {0} drawn shapes)", c.Shapes.Count) : ""));
                tool.RunEvent("copy-image");
            } catch (Exception ex) {
                tool.Log(Lang.T("Không sao chép được ảnh: ", "Couldn't copy the image: ") + ex.Message);
            }
        }

        // Sao chép từ trong tool (Ctrl+C / nút Sao chép) => chạy lệnh workflow "tự chạy sau khi sao chép" (nếu có)
        void CopyAllAndNotify() {
            CopyAll();
            tool.RunEvent("copy-all");
        }

        // Sao chép tất cả ảnh đang preview (kèm hình đã vẽ) theo thứ tự trên màn hình -> ô 1, 2...
        public void CopyAll() {
            if (canvases.Count == 0) { tool.Log(Lang.T("Chưa có ảnh nào trong preview để sao chép", "No images in the preview to copy")); return; }
            tool.SetSlots(canvases.Select(c => Render(c)).ToList(), canvases.Select(c => Path.GetFileName(c.FilePath)).ToList());
        }

        // Tự lưu hình vẽ của từng ảnh đang mở (chỉ ảnh có thay đổi). Ảnh gốc không bị sửa.
        void SaveShapes() {
            autoSave.Stop();
            foreach (Canvas c in canvases) {
                string body = ShapeStore.Serialize(c.Shapes);
                if (body == c.SavedText) continue;
                try {
                    ShapeStore.Save(c.FilePath, body);
                    c.SavedText = body;
                    MarkEdited(c.FilePath, body != "");
                } catch (Exception ex) {
                    tool.Log(Lang.F("Không lưu được hình vẽ của {0}: {1}", "Couldn't save the drawings of {0}: {1}", Path.GetFileName(c.FilePath), ex.Message));
                }
            }
        }

        // Ctrl+S: gộp ảnh + hình vẽ thành 1 file ảnh, hỏi nơi lưu cho từng ảnh đang preview. Ảnh gốc giữ nguyên.
        void ExportFlat() {
            SaveShapes();
            if (canvases.Count == 0) { tool.Log(Lang.T("Chưa có ảnh nào trong preview để lưu", "No images in the preview to save")); return; }
            bool intoFolder = false;
            foreach (Canvas c in canvases) {
                string target = null;
                using (SaveFileDialog d = new SaveFileDialog()) {
                    d.Title = Lang.T("Lưu ảnh đã gộp hình vẽ – ", "Save merged image – ") + Path.GetFileName(c.FilePath);
                    d.InitialDirectory = exportDir ?? Path.GetDirectoryName(c.FilePath);
                    d.FileName = Path.GetFileNameWithoutExtension(c.FilePath) + suffix + ".png";
                    d.Filter = Lang.T("Ảnh PNG", "PNG image") + "|*.png|" + Lang.T("Ảnh JPEG", "JPEG image") + "|*.jpg;*.jpeg|" + Lang.T("Ảnh BMP", "BMP image") + "|*.bmp";
                    d.DefaultExt = "png";
                    d.AddExtension = true;
                    d.OverwritePrompt = true;
                    while (target == null) {
                        if (d.ShowDialog(this) != DialogResult.OK) return; // Huỷ => dừng, không lưu các ảnh sau
                        if (string.Equals(Path.GetFullPath(d.FileName), Path.GetFullPath(c.FilePath), StringComparison.OrdinalIgnoreCase)) {
                            MessageBox.Show(this, Lang.T("Không ghi đè lên ảnh gốc (ảnh gốc cần giữ nguyên để còn sửa hình vẽ).\nHãy chọn tên khác.", "Can't overwrite the original image (it must stay unchanged so the drawings can still be edited).\nPlease choose another name."),
                                Lang.T("Lưu ảnh gộp", "Save merged image"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            continue;
                        }
                        target = d.FileName;
                    }
                }
                exportDir = Path.GetDirectoryName(target);
                using (Bitmap bmp = Render(c)) bmp.Save(target, Util.FormatOf(target));
                tool.Log(Lang.T("Đã lưu ảnh hợp nhất: ", "Saved merged image: ") + target + (c.Shapes.Count > 0 ? Lang.F(" (kèm {0} hình vẽ)", " (with {0} drawings)", c.Shapes.Count) : ""));
                if (IsUnder(target, folder)) intoFolder = true;
            }
            if (intoFolder) RescanFiles();
        }

        // ---------- Vẽ ----------

        void Redraw() { foreach (Canvas c in canvases) c.Invalidate(); }

        // ---------- Video: sửa ngay trong khung preview ----------

        void ShowVideo(string path) {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            if (video != null && !video.IsDisposed) {
                if (string.Equals(video.FilePath, path, StringComparison.OrdinalIgnoreCase)) { SetVideoMode(true); SelectPaths(new string[] { path }); return; }
                if (video.Busy) {
                    tool.Log(Lang.F("Đang lưu video {0}, chờ lưu xong rồi mở video khác", "Saving video {0}; wait until it's saved before opening another video", Path.GetFileName(video.FilePath)));
                    SetVideoMode(true);
                    SelectPaths(new string[] { video.FilePath });
                    return;
                }
                if (video.Dirty && video.FilePath != "") {
                    SetVideoMode(true);
                    if (MessageBox.Show(this, Lang.F("Video {0} còn các đoạn đã cắt / tua nhanh chưa lưu.\n\nMở video khác và bỏ các thay đổi này?", "Video {0} has unsaved cut / sped-up segments.\n\nOpen another video and discard these changes?", Path.GetFileName(video.FilePath)),
                            Lang.T("Sửa video", "Video editor"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) {
                        SelectPaths(new string[] { video.FilePath });
                        return;
                    }
                }
            }
            tool.WithFfmpeg(delegate(string exe) {
                if (video == null || video.IsDisposed) {
                    video = VideoEditor.CreateEmbedded(tool, exe);
                    video.Visible = false;
                    split.Panel1.Controls.Add(video);
                    video.BringToFront();
                }
                SaveShapes();
                SetVideoMode(true);
                video.LoadVideo(path);
                SelectPaths(new string[] { path });
                UpdateStatus();
            });
        }

        // Thu gọn dải ảnh còn 1 thanh tiêu đề (dành chỗ cho ảnh / video) hoặc mở rộng lại như cũ
        void SetStripCollapsed(bool c, bool save) {
            if (c == stripCollapsed) return;
            int hh = strip.HeaderH, min = (int)(90 * dpiScale);
            stripCollapsed = c;
            strip.Collapsed = c;
            if (c) {
                stripHeight = split.Panel2.Height;
                split.Panel2MinSize = hh;
                split.SplitterDistance = Math.Max(split.Panel1MinSize, split.Height - split.SplitterWidth - hh);
                split.IsSplitterFixed = true;
            } else {
                split.IsSplitterFixed = false;
                int h = Math.Max(min, stripHeight > hh ? stripHeight : (int)(170 * dpiScale));
                split.SplitterDistance = Math.Max(split.Panel1MinSize, split.Height - split.SplitterWidth - h);
                split.Panel2MinSize = min;
            }
            if (save && tool.Env != null) tool.Env.Set("STRIP_COLLAPSED", c ? "true" : "false");
        }

        // Đổi khung preview giữa vẽ ảnh và sửa video (ảnh đang mở vẫn giữ nguyên, quay lại là có)
        void SetVideoMode(bool on) {
            if (on && (video == null || video.IsDisposed)) on = false;
            if (!on && video != null && !video.IsDisposed) {
                video.PausePlayback();
                video.Visible = false;
            }
            videoMode = on;
            host.Visible = !on;
            drawBar.Visible = !on;
            if (on) video.Visible = true;
            UpdateStatus();
        }

        // ---------- Phóng to / thu nhỏ (đồng bộ mọi ảnh) ----------

        // Giữ nguyên điểm ảnh nằm dưới con trỏ khi đổi tỉ lệ
        public void ZoomAt(Canvas c, Point m, float factor) {
            float old = c.ViewScale;
            PointF o = c.Origin;
            PointF img = new PointF((m.X - o.X) / old, (m.Y - o.Y) / old);
            float ns = Math.Max(0.05f, Math.Min(16f, old * factor));
            if (factor < 1 && ns <= c.FitScale) { FitView(); return; }
            Zoom = ns;
            PointF vc = c.ViewCenter;
            Center = new PointF(img.X - (m.X - vc.X) / ns, img.Y - (m.Y - vc.Y) / ns);
            Redraw();
            UpdateStatus();
        }

        void ZoomStep(float factor) {
            if (canvases.Count == 0) return;
            Canvas c = canvases[0];
            PointF vc = c.ViewCenter;
            if (Zoom <= 0) {
                // Từ vừa khung: lấy tâm ảnh làm tâm phóng
                PointF o = c.Origin;
                float s = c.ViewScale;
                vc = new PointF(o.X + c.Img.Width * s / 2f, o.Y + c.Img.Height * s / 2f);
            }
            ZoomAt(c, Point.Round(vc), factor);
        }

        void ZoomActual() {
            if (canvases.Count == 0) return;
            Canvas c = canvases[0];
            if (Zoom <= 0) Center = new PointF(c.Img.Width / 2f, c.Img.Height / 2f);
            Zoom = 1;
            Redraw();
            UpdateStatus();
        }

        void FitView() {
            Zoom = 0;
            Redraw();
            UpdateStatus();
        }

        public void PanBy(int dx, int dy) {
            if (Zoom <= 0) return;
            Center = new PointF(Center.X - dx / Zoom, Center.Y - dy / Zoom);
            Redraw();
        }

        protected override void OnKeyDown(KeyEventArgs e) {
            // Đang sửa video, focus ở dải ảnh: Space = phát / dừng video
            if (videoMode && e.KeyCode == Keys.Space && video != null && !(FocusedControl() is TextBoxBase)) {
                video.TogglePlayback();
                e.Handled = e.SuppressKeyPress = true;
                return;
            }
            if (e.KeyCode == Keys.Space && !(FocusedControl() is TextBoxBase)) {
                if (!SpaceDown) { SpaceDown = true; foreach (Canvas c in canvases) c.Cursor = Cursors.SizeAll; }
                e.Handled = e.SuppressKeyPress = true;
                return;
            }
            base.OnKeyDown(e);
        }

        protected override void OnKeyUp(KeyEventArgs e) {
            if (e.KeyCode == Keys.Space && SpaceDown) {
                SpaceDown = false;
                foreach (Canvas c in canvases) c.Cursor = Cursors.Cross;
            }
            base.OnKeyUp(e);
        }

        protected override void OnDeactivate(EventArgs e) {
            base.OnDeactivate(e);
            SpaceDown = false;
        }

        void UpdateStatus() {
            if (videoMode && video != null) { status.Text = Lang.T("Đang sửa video", "Editing video") + "  |  " + Path.GetFileName(video.FilePath); return; }
            status.Text = Lang.F("{0} ảnh  |  {1} đang chọn  |  ", "{0} images  |  {1} selected  |  ", canvases.Count, canvases.Count(c => c.Linked))
                + (Zoom <= 0 ? Lang.T("Vừa khung", "Fit to window") : "Zoom " + Math.Round(Zoom * 100) + "%");
        }

        // Hình vẽ vừa đổi => vẽ lại + hẹn tự lưu
        void Changed() {
            Redraw();
            UpdateStatus();
            autoSave.Stop();
            autoSave.Start();
        }

        void PushUndo() {
            Dictionary<Canvas, List<Shape>> snap = new Dictionary<Canvas, List<Shape>>();
            foreach (Canvas c in canvases) snap[c] = new List<Shape>(c.Shapes);
            undo.Push(snap);
        }

        void Undo() {
            if (undo.Count == 0) return;
            foreach (KeyValuePair<Canvas, List<Shape>> kv in undo.Pop()) kv.Key.Shapes = kv.Value;
            Changed();
        }

        // Vẽ lên ảnh đang chọn => vẽ lên tất cả ảnh đang chọn; vẽ lên ảnh không chọn => chỉ ảnh đó
        List<Canvas> Targets(Canvas c) {
            return c.Linked ? canvases.Where(x => x.Linked).ToList() : new List<Canvas> { c };
        }

        public void ToggleLink(Canvas c) {
            c.Linked = !c.Linked;
            c.Invalidate();
            UpdateStatus();
        }

        void SetLinkAll(bool on) {
            foreach (Canvas c in canvases) c.Linked = on;
            Redraw();
            UpdateStatus();
        }

        void ClearLinked() {
            List<Canvas> t = canvases.Where(c => c.Linked && c.Shapes.Count > 0).ToList();
            if (t.Count == 0) return;
            PushUndo();
            foreach (Canvas c in t) c.Shapes = new List<Shape>();
            Changed();
        }

        Shape NewShape(Point p, string text) {
            Shape s = new Shape();
            s.Kind = tool_;
            s.X1 = s.X2 = p.X;
            s.Y1 = s.Y2 = p.Y;
            s.Color = color;
            s.Thick = thick;
            s.Text = text;
            return s;
        }

        // ---------- Chọn / sửa đối tượng chưa lưu ----------

        public Shape Selected;
        bool dragging, dragDetached;
        int dragHandle;          // -1 = di chuyển cả hình, >= 0 = ô kéo đổi kích thước
        Point dragStart;
        Shape dragOrig;

        static float HandleTol(Canvas c) { return 7f / c.ViewScale; }

        Shape TopShapeAt(Canvas c, Point p) {
            for (int i = c.Shapes.Count - 1; i >= 0; i--) if (c.Shapes[i].Hit(p)) return c.Shapes[i];
            return null;
        }

        // Thay hình bằng bản sao trước khi sửa => Hoàn tác (Ctrl+Z) trả lại được hình cũ.
        // Hình vẽ chung trên nhiều ảnh là cùng 1 đối tượng nên sửa ở 1 ảnh, các ảnh kia đổi theo.
        Shape Detach(Shape s) {
            PushUndo();
            Shape n = s.Clone();
            foreach (Canvas c in canvases) {
                int i = c.Shapes.IndexOf(s);
                if (i >= 0) c.Shapes[i] = n;
            }
            Selected = n;
            return n;
        }

        bool SelectedAlive { get { return Selected != null && canvases.Any(c => c.Shapes.Contains(Selected)); } }

        void Deselect() {
            if (Selected == null) return;
            Selected = null;
            Redraw();
        }

        void DeleteSelected() {
            if (!SelectedAlive) return;
            PushUndo();
            foreach (Canvas c in canvases) c.Shapes.Remove(Selected);
            Selected = null;
            Changed();
        }

        // Đổi màu / cỡ nét khi đang chọn 1 hình => áp dụng cho hình đó
        void ApplyToSelected(Action<Shape> change) {
            if (!SelectedAlive) return;
            change(Detach(Selected));
            Changed();
        }

        // Hình bấm trúng: ô kéo của hình đang chọn trước.
        // Công cụ Chọn: hình trên cùng tại đó (bấm đâu trong hình cũng được).
        // Đang vẽ (khung, mũi tên...): chỉ bắt viền / thân hình (vẽ vào lòng khung cũ vẫn được), sau cùng mới tới lòng hình đang chọn
        Shape Grab(Canvas c, Point p, out int handle) {
            bool sel = Selected != null && c.Shapes.Contains(Selected);
            handle = sel ? Selected.HitHandle(p, HandleTol(c)) : -1;
            if (handle >= 0) return Selected;
            if (tool_ == ShapeKind.Select) return TopShapeAt(c, p);
            float tol = 6f / c.ViewScale; // ~6 điểm ảnh trên màn hình, ở mọi mức phóng to
            for (int i = c.Shapes.Count - 1; i >= 0; i--) if (c.Shapes[i].HitEdge(p, tol)) return c.Shapes[i];
            return sel && Selected.Hit(p) ? Selected : null;
        }

        public Cursor CursorAt(Canvas c, Point p) {
            if (Current != null) return Cursors.Cross; // đang kéo vẽ hình mới
            if (dragging) return dragHandle >= 0 ? Cursors.SizeNWSE : Cursors.SizeAll;
            int h;
            Shape s = Grab(c, p, out h);
            if (s == null) return tool_ == ShapeKind.Select ? Cursors.Default : Cursors.Cross;
            if (h >= 0) return s.Kind == ShapeKind.Arrow ? Cursors.Hand : (h % 2 == 0 ? Cursors.SizeNWSE : Cursors.SizeNESW);
            return Cursors.SizeAll;
        }

        void SelectDown(Canvas c, Point p) {
            int h;
            Shape s = Grab(c, p, out h);
            if (h < 0) {
                Selected = s;
                Redraw();
                if (Selected == null) return;
            }
            dragging = true;
            dragDetached = false;
            dragHandle = h;
            dragStart = p;
            dragOrig = Selected.Clone();
        }

        void SelectMove(Point p) {
            int dx = p.X - dragStart.X, dy = p.Y - dragStart.Y;
            if (!dragDetached) {
                if (dx == 0 && dy == 0) return;
                Detach(Selected);
                dragDetached = true;
            }
            if (dragHandle < 0) Selected.MoveFrom(dragOrig, dx, dy);
            else Selected.DragHandle(dragOrig, dragHandle, dx, dy);
            Rectangle r = Selected.Bounds;
            pos.Text = "x=" + r.X + " y=" + r.Y + "  " + r.Width + " x " + r.Height;
            Redraw();
        }

        public void CanvasDoubleClick(Canvas c, Point p) {
            Shape s = TopShapeAt(c, p);
            if (s == null || s.Kind != ShapeKind.Text) return;
            AskText(c, new Point(s.X1, s.Y1), s.Color, s.Thick, s.Text, delegate(string t) {
                if (t == null || t == s.Text || !canvases.Any(x => x.Shapes.Contains(s))) return;
                Selected = s;
                ApplyToSelected(x => x.Text = t);
            });
        }

        // Ô nhập chữ ngay trên ảnh tại điểm p (toạ độ ảnh), chữ to theo tỉ lệ đang xem => gõ thấy đúng như chữ sẽ vẽ
        void AskText(Canvas c, Point p, Color col, int thk, string text, Action<string> done) {
            PointF o = c.Origin;
            float s = c.ViewScale;
            Point at = c.PointToScreen(new Point((int)Math.Round(o.X + p.X * s), (int)Math.Round(o.Y + p.Y * s)));
            TextPrompt.Open(at, Shape.TextFont(thk, s), col, text, false, delegate(string t) { tool.Safe(delegate { done(t); }); });
        }

        // Số tiếp theo = số lớn nhất đang có trên các ảnh sẽ vẽ + 1 (xoá hết thì đếm lại từ 1)
        static string NextNumber(IEnumerable<Canvas> cs) {
            int max = 0, v;
            foreach (Canvas c in cs)
                foreach (Shape s in c.Shapes)
                    if (s.Kind == ShapeKind.Number && int.TryParse(s.Text, out v)) max = Math.Max(max, v);
            return (max + 1).ToString();
        }

        public void CanvasDown(Canvas c, Point p, MouseButtons b) {
            if (b == MouseButtons.Left && tool_ == ShapeKind.Select) { SelectDown(c, p); return; }
            if (b == MouseButtons.Left) {
                // Đang vẽ mà bấm trúng hình đã vẽ => chọn + dời / đổi cỡ hình đó luôn (khỏi phải sang công cụ Chọn);
                // bấm chỗ trống => bỏ chọn, vẽ tiếp như cũ
                int h;
                if (Grab(c, p, out h) != null) { SelectDown(c, p); return; }
                Deselect();
            }
            if (b == MouseButtons.Right) {
                // Chuột phải = xoá đối tượng trên cùng tại vị trí đó (cả trên các ảnh đang chọn)
                for (int i = c.Shapes.Count - 1; i >= 0; i--) {
                    Shape s = c.Shapes[i];
                    if (!s.Hit(p)) continue;
                    PushUndo();
                    foreach (Canvas x in Targets(c)) x.Shapes.Remove(s);
                    Changed();
                    return;
                }
                return;
            }
            if (b != MouseButtons.Left) return;
            if (tool_ == ShapeKind.Text) {
                Shape s = NewShape(p, "");
                AskText(c, p, s.Color, s.Thick, "", delegate(string t) {
                    if (t == null) return;
                    List<Canvas> targets = Targets(c).Where(x => canvases.Contains(x)).ToList();
                    if (targets.Count == 0) return;
                    PushUndo();
                    s.Text = t;
                    foreach (Canvas x in targets) x.Shapes.Add(s);
                    Changed();
                });
                return;
            }
            if (tool_ == ShapeKind.Number) {
                List<Canvas> targets = Targets(c);
                PushUndo();
                Shape s = NewShape(p, NextNumber(targets));
                foreach (Canvas x in targets) x.Shapes.Add(s);
                Changed();
                return;
            }
            Current = NewShape(p, "");
            CurrentTargets = Targets(c);
        }

        public void CanvasMove(Point p) {
            if (dragging) { SelectMove(p); return; }
            if (Current == null) { pos.Text = "x=" + p.X + " y=" + p.Y; return; }
            Current.X2 = p.X;
            Current.Y2 = p.Y;
            Rectangle r = Current.Bounds;
            pos.Text = "x=" + r.X + " y=" + r.Y + "  " + r.Width + " x " + r.Height;
            foreach (Canvas c in CurrentTargets) c.Invalidate();
        }

        public void CanvasUp() {
            if (dragging) {
                dragging = false;
                if (dragDetached) Changed();
                return;
            }
            if (Current == null) return;
            Shape s = Current;
            List<Canvas> targets = CurrentTargets;
            Current = null;
            CurrentTargets = new List<Canvas>();
            if (s.IsTiny) { Redraw(); return; }
            PushUndo();
            foreach (Canvas c in targets) c.Shapes.Add(s);
            Changed();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys k) {
            // Đang gõ trong ô nhập (vd ô tìm tên ở dải ảnh): mọi phím để cho ô nhập, trừ Ctrl+S / F5
            if (FocusedControl() is TextBoxBase && k != (Keys.Control | Keys.S) && k != Keys.F5)
                return base.ProcessCmdKey(ref msg, k);
            // Đang sửa video: phím của trình sửa video do chính nó xử lý; ở đây chỉ giữ vài phím chung
            if (videoMode) {
                if (k == Keys.F5) { RescanFiles(); return true; }
                return base.ProcessCmdKey(ref msg, k);
            }
            // ← → : ảnh trước / sau (dải ảnh đang focus thì nó tự xử lý, kể cả Shift để chọn thêm)
            if ((k == Keys.Left || k == Keys.Right) && !(FocusedControl() is FileStrip) && !(FocusedControl() is TextBoxBase)) {
                strip.MoveBy(k == Keys.Left ? -1 : 1);
                return true;
            }
            switch (k) {
                case Keys.Control | Keys.Z: Undo(); return true;
                case Keys.Control | Keys.S: tool.Safe(ExportFlat); return true;
                case Keys.Control | Keys.C:
                    if (FocusedControl() is TextBoxBase) break; // đang gõ chữ thì để Ctrl+C copy chữ
                    tool.Safe(CopyAllAndNotify);
                    return true;
                case Keys.F5: RescanFiles(); return true;
                case Keys.Control | Keys.D0: case Keys.Control | Keys.NumPad0: FitView(); return true;
                case Keys.Control | Keys.D1: case Keys.Control | Keys.NumPad1: ZoomActual(); return true;
                case Keys.Control | Keys.Oemplus: case Keys.Control | Keys.Add: ZoomStep(1.25f); return true;
                case Keys.Control | Keys.OemMinus: case Keys.Control | Keys.Subtract: ZoomStep(0.8f); return true;
                case Keys.R: SetTool(ShapeKind.Rect); return true;
                case Keys.A: SetTool(ShapeKind.Arrow); return true;
                case Keys.T: SetTool(ShapeKind.Text); return true;
                case Keys.H: SetTool(ShapeKind.Highlight); return true;
                case Keys.B: SetTool(ShapeKind.Blur); return true;
                case Keys.N: SetTool(ShapeKind.Number); return true;
                case Keys.V: SetTool(ShapeKind.Select); return true;
                case Keys.Escape: if (Selected != null) { Deselect(); return true; } break;
                case Keys.Delete:
                    // Đang chọn 1 hình trên ảnh => xoá hình; còn lại (danh sách ảnh) xử lý như cũ
                    if (SelectedAlive && FocusedControl() is Canvas) { DeleteSelected(); return true; }
                    break;
            }
            return base.ProcessCmdKey(ref msg, k);
        }
    }
}
