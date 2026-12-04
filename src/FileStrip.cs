using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TusCapture {

    // 1 file (ảnh / video) trong dải thumbnail
    public class FileItem {
        public readonly string Path, Name;
        public readonly DateTime Time;
        public readonly long Ticks;      // giờ sửa file (UTC) => file đổi thì tạo lại thumbnail
        public readonly bool Video;
        public long ShapesTicks;         // giờ tự lưu hình vẽ gần nhất, 0 = ảnh không có hình vẽ

        public bool Edited { get { return ShapesTicks != 0; } }
        public string Key { get { return Path + "|" + Ticks + "|" + ShapesTicks; } }

        public FileItem(FileInfo f, bool video, long shapesTicks) {
            Path = f.FullName;
            Name = f.Name;
            Time = f.LastWriteTime;
            Ticks = f.LastWriteTimeUtc.Ticks;
            Video = video;
            ShapesTicks = shapesTicks;
        }

        public override string ToString() { return Name; }
    }

    // Thumbnail tạo ở luồng nền: giải mã 1 ảnh 1920x1080 mất vài chục ms, làm trên luồng giao diện thì cuộn / mở tool bị giật.
    // Ô đang hiện trên màn hình được làm trước; ô đã cuộn qua thì bỏ qua. Chỉ giữ 1 số thumbnail gần nhất trong bộ nhớ.
    class ThumbCache : IDisposable {
        public const int W = 256, H = 144;
        const int Keep = 200;

        class Req { public string Key, Path; public bool Video; public long ShapesTicks; }

        readonly Control owner;
        // Chỉ dùng trên luồng giao diện
        readonly Dictionary<string, Bitmap> byKey = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> keyOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, long> used = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        long clock;
        // Dùng chung với luồng nền
        readonly object gate = new object();
        readonly List<Req> queue = new List<Req>();
        readonly HashSet<string> pending = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        HashSet<string> wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly System.Threading.AutoResetEvent signal = new System.Threading.AutoResetEvent(false);
        volatile bool stopped;

        public ThumbCache(Control owner) {
            this.owner = owner;
            System.Threading.Thread t = new System.Threading.Thread(Work);
            t.IsBackground = true;
            t.SetApartmentState(System.Threading.ApartmentState.STA); // ảnh thu nhỏ của video lấy qua COM (shell)
            t.Priority = System.Threading.ThreadPriority.BelowNormal;
            t.Start();
        }

        // Thumbnail của item. Chưa có => xếp hàng tạo, tạm trả về thumbnail cũ của file đó (nếu có) để khỏi nháy.
        // ready = false: đang tạo; ready = true và null: không đọc được file
        public Bitmap Get(FileItem it, out bool ready) {
            string key = it.Key;
            Bitmap b;
            if (byKey.TryGetValue(key, out b)) { used[key] = ++clock; ready = true; return b; }
            ready = false;
            lock (gate) {
                if (pending.Add(key)) {
                    Req r = new Req();
                    r.Key = key; r.Path = it.Path; r.Video = it.Video; r.ShapesTicks = it.ShapesTicks;
                    queue.Add(r);
                    signal.Set();
                }
            }
            string old;
            if (keyOf.TryGetValue(it.Path, out old) && byKey.TryGetValue(old, out b)) return b;
            return null;
        }

        public void SetWanted(IEnumerable<string> keys) {
            HashSet<string> w = new HashSet<string>(keys, StringComparer.OrdinalIgnoreCase);
            lock (gate) wanted = w;
        }

        void Work() {
            while (!stopped) {
                Req r = null;
                lock (gate) {
                    while (queue.Count > 0) {
                        Req x = queue[queue.Count - 1]; // xin sau cùng = đang hiện trên màn hình
                        queue.RemoveAt(queue.Count - 1);
                        if (wanted.Contains(x.Key)) { r = x; break; }
                        pending.Remove(x.Key);
                    }
                }
                if (r == null) { signal.WaitOne(); continue; }
                Bitmap bmp = null;
                try { bmp = Make(r); } catch { bmp = null; }
                if (stopped) { if (bmp != null) bmp.Dispose(); return; }
                Req done = r;
                Bitmap result = bmp;
                try {
                    owner.BeginInvoke((Action)delegate { Store(done, result); });
                } catch {
                    if (result != null) result.Dispose();
                    lock (gate) pending.Remove(done.Key);
                }
            }
        }

        void Store(Req r, Bitmap bmp) {
            lock (gate) pending.Remove(r.Key);
            if (stopped) { if (bmp != null) bmp.Dispose(); return; }
            string old;
            if (keyOf.TryGetValue(r.Path, out old) && !string.Equals(old, r.Key, StringComparison.OrdinalIgnoreCase)) Drop(old);
            Bitmap prev;
            if (byKey.TryGetValue(r.Key, out prev) && prev != null && prev != bmp) prev.Dispose();
            byKey[r.Key] = bmp; // null = không đọc được, không thử lại liên tục
            keyOf[r.Path] = r.Key;
            used[r.Key] = ++clock;
            Trim();
            owner.Invalidate();
        }

        void Drop(string key) {
            Bitmap b;
            if (byKey.TryGetValue(key, out b) && b != null) b.Dispose();
            byKey.Remove(key);
            used.Remove(key);
            int bar = key.IndexOf('|');
            string path = bar < 0 ? key : key.Substring(0, bar), cur;
            if (keyOf.TryGetValue(path, out cur) && string.Equals(cur, key, StringComparison.OrdinalIgnoreCase)) keyOf.Remove(path);
        }

        void Trim() {
            if (byKey.Count <= Keep) return;
            HashSet<string> w;
            lock (gate) w = wanted;
            foreach (string k in used.OrderBy(kv => kv.Value).Select(kv => kv.Key).Where(k => !w.Contains(k)).Take(byKey.Count - Keep + 40).ToList())
                Drop(k);
        }

        static Bitmap Make(Req r) {
            if (r.Video) {
                using (Bitmap src = ShellThumb.Get(r.Path, W, H)) return src == null ? null : Fit(src, null);
            }
            using (FileStream fs = new FileStream(r.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (Image src = Image.FromStream(fs, false, false)) {
                List<Shape> shapes = null;
                if (r.ShapesTicks != 0) { try { shapes = ShapeStore.Load(r.Path); } catch { } }
                return Fit(src, shapes);
            }
        }

        // Thu nhỏ vừa W x H; ảnh có hình vẽ => vẽ luôn các hình lên (nét được làm đậm để nhìn rõ khi thu nhỏ)
        static Bitmap Fit(Image src, List<Shape> shapes) {
            float s = Math.Min(1f, Math.Min((float)W / src.Width, (float)H / src.Height));
            Bitmap b = new Bitmap(Math.Max(1, (int)(src.Width * s)), Math.Max(1, (int)(src.Height * s)));
            using (Graphics g = Graphics.FromImage(b)) {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(src, 0, 0, b.Width, b.Height);
                if (shapes != null && shapes.Count > 0) {
                    float sx = (float)b.Width / src.Width;
                    g.PixelOffsetMode = PixelOffsetMode.Default;
                    g.ScaleTransform(sx, (float)b.Height / src.Height);
                    g.SetClip(new Rectangle(0, 0, src.Width, src.Height));
                    int minThick = (int)Math.Ceiling(1.6f / Math.Max(0.01f, sx));
                    foreach (Shape sh in shapes) {
                        Shape d = sh.Clone();
                        if (d.Kind == ShapeKind.Rect || d.Kind == ShapeKind.Arrow) d.Thick = Math.Max(d.Thick, minThick);
                        d.Draw(g, src);
                    }
                }
            }
            return b;
        }

        public void Dispose() {
            stopped = true;
            signal.Set();
            foreach (Bitmap b in byKey.Values) if (b != null) b.Dispose();
            byKey.Clear();
            keyOf.Clear();
            used.Clear();
        }
    }

    // Dải ảnh thu nhỏ nằm ngang dưới khung preview: mới nhất bên trái, lăn chuột để cuộn.
    // Tự vẽ (double buffer) và chỉ vẽ các ô đang hiện => cuộn mượt kể cả khi thư mục có vài nghìn ảnh.
    public class FileStrip : Control {
        public event Action SelectionChanged;          // người dùng đổi lựa chọn (chuột / bàn phím)
        public event Action<FileItem> ItemActivated;   // bấm đúp / Enter
        public event Action DeleteRequested;           // phím Delete
        public event Action ToggleRequested;           // bấm thanh tiêu đề: thu gọn / mở rộng
        public event Action FilterChanged;             // người dùng đổi bộ lọc (để lưu lại lựa chọn)

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr wp, string lp);

        readonly List<FileItem> all = new List<FileItem>();    // mọi file trong thư mục ảnh
        readonly List<FileItem> items = new List<FileItem>();  // file đang hiện (sau khi lọc)
        // Bộ lọc: loại (0 tất cả / 1 ảnh / 2 video), chỉ ảnh đã vẽ, số ngày gần đây (0 = mọi ngày), ô tìm tên / tiền tố
        int kindFilter, daysFilter;
        bool drawnOnly;
        readonly TextBox search = new TextBox();
        // Vùng bấm trên thanh tiêu đề (tính lại khi đổi kích thước / bộ lọc)
        readonly Rectangle[] rKind = new Rectangle[3];
        Rectangle rDrawn, rDays;
        int infoX;
        readonly Font headFont = new Font("Segoe UI Semibold", 9f);
        Bitmap chevUp, chevDown;
        bool collapsed, headerHover;
        int lastChip = -2;
        readonly HashSet<string> sel = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HScrollBar bar = new HScrollBar();
        readonly ToolTip tip = new ToolTip();
        readonly ThumbCache cache;
        readonly float dpi;
        readonly Font nameFont = new Font("Segoe UI", 9f), smallFont = new Font("Segoe UI", 8.5f), badgeFont = new Font("Segoe UI", 8f, FontStyle.Bold);
        int scroll, anchor = -1, focus = -1, hover = -1;

        public FileStrip(float dpi) {
            this.dpi = dpi;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
                | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            BackColor = Color.FromArgb(243, 244, 247);
            bar.Dock = DockStyle.Bottom;
            bar.TabStop = false;
            bar.Cursor = Cursors.Default;
            bar.Scroll += delegate { SetScroll(bar.Value); };
            Controls.Add(bar);
            search.BorderStyle = BorderStyle.FixedSingle;
            search.Font = nameFont;
            search.TextChanged += delegate { ApplyFilter(); };
            search.KeyDown += delegate(object o, KeyEventArgs e) {
                if (e.KeyCode == Keys.Escape) { search.Text = ""; e.Handled = e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Down) { Focus(); e.Handled = e.SuppressKeyPress = true; }
            };
            search.HandleCreated += delegate { SendMessage(search.Handle, 0x1501, (IntPtr)1, Lang.T("Tìm tên / tiền tố...", "Search name / prefix...")); }; // EM_SETCUEBANNER
            tip.SetToolTip(search, Lang.T("Chỉ hiện file có tên chứa chữ này (vd: NEW). Esc: xoá", "Only show files whose name contains this text (e.g. NEW). Esc: clear"));
            Controls.Add(search);
            cache = new ThumbCache(this);
            LayoutHeader();
        }

        protected override void Dispose(bool disposing) {
            if (disposing) {
                cache.Dispose();
                nameFont.Dispose(); smallFont.Dispose(); badgeFont.Dispose(); headFont.Dispose();
                if (chevUp != null) chevUp.Dispose();
                if (chevDown != null) chevDown.Dispose();
                tip.Dispose();
            }
            base.Dispose(disposing);
        }

        // ---------- Kích thước ô ----------

        int D(int v) { return (int)Math.Round(v * dpi); }
        int Pad { get { return D(6); } }
        int Gap { get { return D(4); } }
        int TextH { get { return nameFont.Height + smallFont.Height + D(4); } }
        // Thanh tiêu đề trên cùng; thu gọn thì dải ảnh chỉ còn thanh này
        public int HeaderH { get { return D(26); } }
        int CellH { get { return Math.Max(D(60), ClientSize.Height - HeaderH - bar.Height - Pad * 2); } }
        int ThumbH { get { return Math.Max(D(30), CellH - TextH - Pad * 2); } }
        int ThumbW { get { return ThumbH * 16 / 9; } }
        int CellW { get { return ThumbW + Pad * 2; } }
        int Step { get { return CellW + Gap; } }
        int ContentW { get { return items.Count == 0 ? 0 : Pad * 2 + items.Count * Step - Gap; } }
        int MaxScroll { get { return Math.Max(0, ContentW - ClientSize.Width); } }

        Rectangle CellRect(int i) { return new Rectangle(Pad + i * Step - scroll, HeaderH + Pad, CellW, CellH); }

        int IndexAt(Point p) {
            if (collapsed || p.Y >= ClientSize.Height - bar.Height || p.Y < HeaderH + Pad) return -1;
            int x = p.X + scroll - Pad;
            if (x < 0) return -1;
            int i = x / Step;
            if (i >= items.Count || x % Step >= CellW) return -1;
            return i;
        }

        void UpdateBar() {
            int max = MaxScroll;
            scroll = Math.Max(0, Math.Min(scroll, max));
            if (max <= 0) {
                bar.Enabled = false;
                bar.Value = 0;
                bar.Maximum = 0;
                bar.LargeChange = 1;
            } else {
                bar.Enabled = true;
                bar.Minimum = 0;
                bar.Maximum = ContentW - 1;
                bar.LargeChange = Math.Max(1, ClientSize.Width);
                bar.SmallChange = Math.Max(1, Step);
                bar.Value = scroll;
            }
        }

        void SetScroll(int v) {
            int s = Math.Max(0, Math.Min(v, MaxScroll));
            if (s == scroll && bar.Value == s) return;
            scroll = s;
            if (bar.Enabled && bar.Value != s) bar.Value = s;
            Invalidate();
        }

        public void EnsureVisible(int i) {
            if (i < 0 || i >= items.Count) return;
            int x = Pad + i * Step;
            if (x - Pad < scroll) SetScroll(x - Pad);
            else if (x + CellW + Pad > scroll + ClientSize.Width) SetScroll(x + CellW + Pad - ClientSize.Width);
        }

        protected override void OnResize(EventArgs e) {
            base.OnResize(e);
            LayoutHeader();
            UpdateBar();
        }

        // Thu gọn: chỉ còn thanh tiêu đề (tên ảnh đang chọn), ← → vẫn chuyển ảnh được (Editor gọi MoveBy)
        public bool Collapsed {
            get { return collapsed; }
            set {
                collapsed = value;
                bar.Visible = !value;
                hover = -1;
                LayoutHeader();
                UpdateBar();
                Invalidate();
            }
        }

        // Chọn ảnh trước / sau (d = -1 / +1), như bấm ← →
        public void MoveBy(int d) {
            if (items.Count == 0) return;
            int from = focus >= 0 ? focus : d > 0 ? -1 : items.Count;
            int to = Math.Max(0, Math.Min(items.Count - 1, from + d));
            sel.Clear();
            sel.Add(items[to].Path);
            anchor = focus = to;
            EnsureVisible(to);
            Invalidate();
            Changed();
        }

        // ---------- Dữ liệu / lựa chọn ----------

        public IList<FileItem> Items { get { return items.AsReadOnly(); } }

        public int IndexOf(string path) {
            return items.FindIndex(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase));
        }

        // Thay danh sách file, giữ lựa chọn = keep (file đang mở) và vị trí cuộn
        public void SetItems(IEnumerable<FileItem> list, IEnumerable<string> keep) {
            all.Clear();
            all.AddRange(list);
            HashSet<string> present = new HashSet<string>(all.Select(x => x.Path), StringComparer.OrdinalIgnoreCase);
            sel.Clear();
            foreach (string p in keep) if (present.Contains(p)) sel.Add(p);
            ApplyFilter();
        }

        public int KindFilter { get { return kindFilter; } }
        public bool DrawnOnly { get { return drawnOnly; } }
        public int DaysFilter { get { return daysFilter; } }

        // Đặt bộ lọc theo code (lúc mở tool, đọc từ .env) - không phát FilterChanged
        public void SetFilter(int kind, bool drawn, int days) {
            kindFilter = Math.Max(0, Math.Min(2, kind));
            drawnOnly = drawn;
            daysFilter = days == 1 || days == 7 || days == 30 ? days : 0;
            ApplyFilter();
        }

        void UserFilter() {
            ApplyFilter();
            if (FilterChanged != null) FilterChanged();
        }

        static string DaysText(int d) { return d == 1 ? Lang.T("Hôm nay", "Today") : d > 1 ? Lang.F("{0} ngày gần đây", "Last {0} days", d) : Lang.T("Mọi ngày", "All dates"); }

        void ApplyFilter() {
            string q = search.Text.Trim();
            DateTime from = daysFilter <= 0 ? DateTime.MinValue : DateTime.Today.AddDays(-(daysFilter - 1));
            string focusPath = focus >= 0 && focus < items.Count ? items[focus].Path : null;
            items.Clear();
            foreach (FileItem it in all) {
                if (kindFilter == 1 && it.Video) continue;
                if (kindFilter == 2 && !it.Video) continue;
                if (drawnOnly && !it.Edited) continue;
                if (it.Time < from) continue;
                if (q != "" && it.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                items.Add(it);
            }
            focus = focusPath == null ? -1 : IndexOf(focusPath);
            if (focus < 0 || !sel.Contains(items[focus].Path)) focus = items.FindIndex(x => sel.Contains(x.Path));
            anchor = focus;
            hover = -1;
            LayoutHeader();
            UpdateBar();
            Invalidate();
        }

        public string[] SelectedPaths { get { return items.Where(x => sel.Contains(x.Path)).Select(x => x.Path).ToArray(); } }

        public int FocusIndex { get { return focus; } }

        public FileItem FocusedItem {
            get {
                if (focus >= 0 && focus < items.Count && sel.Contains(items[focus].Path)) return items[focus];
                return items.FirstOrDefault(x => sel.Contains(x.Path));
            }
        }

        // Chọn theo code (không phát sự kiện SelectionChanged)
        public void SetSelection(IEnumerable<string> paths) {
            sel.Clear();
            foreach (string p in paths) if (all.Any(x => string.Equals(x.Path, p, StringComparison.OrdinalIgnoreCase))) sel.Add(p);
            focus = anchor = items.FindIndex(x => sel.Contains(x.Path));
            if (focus >= 0) EnsureVisible(focus);
            Invalidate();
        }

        // Hình vẽ vừa tự lưu / xoá => cập nhật nhãn "Đã sửa" và thumbnail
        public void SetShapesTicks(string path, long ticks) {
            FileItem it = all.FirstOrDefault(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase));
            if (it == null || it.ShapesTicks == ticks) return;
            it.ShapesTicks = ticks;
            if (drawnOnly) ApplyFilter(); else Invalidate();
        }

        void Changed() { if (SelectionChanged != null) SelectionChanged(); }

        void SelectRange(int a, int b) {
            sel.Clear();
            for (int i = Math.Min(a, b); i <= Math.Max(a, b); i++) sel.Add(items[i].Path);
        }

        // ---------- Vẽ ----------

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            DrawHeader(g);
            if (collapsed) { cache.SetWanted(new string[0]); return; }
            if (items.Count == 0) {
                cache.SetWanted(new string[0]);
                TextRenderer.DrawText(g, all.Count == 0 ? Lang.T("Chưa có ảnh nào trong thư mục ảnh", "No images in the image folder yet") : Lang.T("Không có file nào khớp bộ lọc", "No files match the filter"), nameFont, new Rectangle(0, HeaderH, Width, ClientSize.Height - HeaderH - bar.Height),
                    Color.FromArgb(120, 120, 128), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                return;
            }
            int first = Math.Max(0, (scroll - Pad) / Step), last = Math.Min(items.Count - 1, (scroll + ClientSize.Width) / Step);
            // Tạo trước vài ô hai bên => cuộn tới là có sẵn
            int pre = Math.Max(0, first - 4), post = Math.Min(items.Count - 1, last + 4);
            List<string> keys = new List<string>();
            for (int i = first; i <= last; i++) keys.Add(items[i].Key);
            for (int i = pre; i <= post; i++) if (i < first || i > last) keys.Add(items[i].Key);
            cache.SetWanted(keys);
            for (int i = first; i <= last; i++) DrawCell(g, i);
            bool ready;
            for (int i = pre; i <= post; i++) if (i < first || i > last) cache.Get(items[i], out ready);
        }

        const TextFormatFlags HF = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;

        string HeaderTitle() {
            return Lang.T("Ảnh & video (", "Images & videos (") + (items.Count == all.Count ? all.Count.ToString() : items.Count + " / " + all.Count) + ")";
        }

        static string[] KindText { get { return new string[] { Lang.T("Tất cả", "All"), Lang.T("Ảnh", "Images"), Lang.T("Video", "Videos") }; } }

        // ▼ Ảnh & video (N)  [Tất cả|Ảnh|Video] [Đã vẽ] [Mọi ngày ▾] [ô tìm]  · ảnh đang chọn .......... Thu gọn
        void LayoutHeader() {
            int hh = HeaderH, x = D(10) + D(14) + D(8);
            x += TextRenderer.MeasureText(HeaderTitle(), headFont, Size.Empty, HF).Width + D(14);
            int ch = hh - D(8), cy = (hh - ch) / 2;
            for (int i = 0; i < 3; i++) {
                int w = TextRenderer.MeasureText(KindText[i], smallFont, Size.Empty, HF).Width + D(16);
                rKind[i] = new Rectangle(x, cy, w, ch);
                x += w - 1;
            }
            x += D(10);
            int dw = TextRenderer.MeasureText(Lang.T("✓ Đã vẽ", "✓ Drawn"), smallFont, Size.Empty, HF).Width + D(16);
            rDrawn = new Rectangle(x, cy, dw, ch);
            x += dw + D(6);
            int yw = TextRenderer.MeasureText(DaysText(30) + "  ▾", smallFont, Size.Empty, HF).Width + D(16);
            rDays = new Rectangle(x, cy, yw, ch);
            x += yw + D(10);
            int sw = D(170);
            search.Bounds = new Rectangle(x, (hh - search.Height) / 2, sw, search.Height);
            infoX = x + sw + D(12);
        }

        void DrawChip(Graphics g, Rectangle r, string text, bool on, Color onColor) {
            using (SolidBrush b = new SolidBrush(on ? Color.FromArgb(40, onColor) : Color.White)) g.FillRectangle(b, r);
            using (Pen p = new Pen(on ? onColor : Color.FromArgb(200, 203, 210))) g.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1);
            TextRenderer.DrawText(g, text, smallFont, r, on ? onColor : Color.FromArgb(60, 60, 66), HF | TextFormatFlags.HorizontalCenter);
        }

        void DrawHeader(Graphics g) {
            int hh = HeaderH;
            Rectangle hr = new Rectangle(0, 0, ClientSize.Width, hh);
            using (SolidBrush b = new SolidBrush(headerHover ? Color.FromArgb(226, 230, 238) : Color.FromArgb(236, 238, 243))) g.FillRectangle(b, hr);
            using (Pen p = new Pen(Color.FromArgb(214, 217, 224))) {
                g.DrawLine(p, 0, 0, Width, 0);
                if (!collapsed) g.DrawLine(p, 0, hh - 1, Width, hh - 1);
            }
            int ip = D(14);
            if (chevUp == null) { chevUp = Ui.Glyph("\uE70E", Ui.IconColor, ip); chevDown = Ui.Glyph("\uE70D", Ui.IconColor, ip); }
            g.DrawImage(collapsed ? chevUp : chevDown, D(10), (hh - ip) / 2, ip, ip);
            string title = HeaderTitle();
            TextRenderer.DrawText(g, title, headFont, new Rectangle(D(10) + ip + D(8), 0, TextRenderer.MeasureText(g, title, headFont, Size.Empty, HF).Width + 2, hh),
                Color.FromArgb(40, 40, 46), HF);
            for (int i = 0; i < 3; i++) DrawChip(g, rKind[i], KindText[i], kindFilter == i, Ui.Accent);
            DrawChip(g, rDrawn, drawnOnly ? Lang.T("✓ Đã vẽ", "✓ Drawn") : Lang.T("Đã vẽ", "Drawn"), drawnOnly, Color.FromArgb(16, 124, 16));
            DrawChip(g, rDays, DaysText(daysFilter) + "  ▾", daysFilter != 0, Ui.Accent);

            string right = collapsed ? Lang.T("Mở rộng", "Expand") : Lang.T("Thu gọn", "Collapse");
            Size rs = TextRenderer.MeasureText(g, right, smallFont, Size.Empty, HF);
            int rx = ClientSize.Width - rs.Width - D(12);
            TextRenderer.DrawText(g, right, smallFont, new Rectangle(rx, 0, rs.Width + 2, hh), Color.FromArgb(96, 96, 104), HF);
            // Ảnh đang chọn (khi thu gọn vẫn biết đang xem ảnh nào)
            string info = "";
            if (sel.Count > 1) info = Lang.F("{0} file đang chọn", "{0} files selected", sel.Count);
            else { FileItem it = FocusedItem; if (it != null) info = it.Name + "   " + it.Time.ToString("dd/MM HH:mm:ss"); }
            if (info != "" && rx - D(12) > infoX + D(40))
                TextRenderer.DrawText(g, "·   " + info, nameFont, new Rectangle(infoX, 0, rx - D(12) - infoX, hh), Color.FromArgb(80, 80, 88), HF | TextFormatFlags.EndEllipsis);
        }

        // Chỗ bấm trên thanh tiêu đề: 0-2 = loại file, 3 = Đã vẽ, 4 = theo ngày, -1 = còn lại (thu gọn / mở rộng)
        int HeaderHit(Point p) {
            for (int i = 0; i < 3; i++) if (rKind[i].Contains(p)) return i;
            if (rDrawn.Contains(p)) return 3;
            if (rDays.Contains(p)) return 4;
            return -1;
        }

        void ShowDaysMenu() {
            ContextMenuStrip m = new ContextMenuStrip();
            foreach (int d in new int[] { 0, 1, 7, 30 }) {
                int dd = d;
                ToolStripMenuItem it = new ToolStripMenuItem(DaysText(d));
                it.Checked = daysFilter == d;
                it.Click += delegate { daysFilter = dd; UserFilter(); };
                m.Items.Add(it);
            }
            m.Show(this, new Point(rDays.Left, rDays.Bottom));
        }

        void DrawCell(Graphics g, int i) {
            FileItem it = items[i];
            Rectangle r = CellRect(i);
            bool selected = sel.Contains(it.Path);
            if (selected || i == hover) {
                using (SolidBrush b = new SolidBrush(selected ? Color.FromArgb(214, 234, 250) : Color.FromArgb(228, 231, 237))) g.FillRectangle(b, r);
            }
            if (selected) using (Pen p = new Pen(Ui.Accent, D(2))) { p.Alignment = PenAlignment.Inset; g.DrawRectangle(p, r); }
            else if (i == focus && Focused) using (Pen p = new Pen(Color.FromArgb(160, 160, 170))) { p.DashStyle = DashStyle.Dot; g.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1); }

            Rectangle tr = new Rectangle(r.X + Pad, r.Y + Pad, ThumbW, ThumbH);
            using (SolidBrush b = new SolidBrush(Color.FromArgb(45, 45, 48))) g.FillRectangle(b, tr);
            bool ready;
            Bitmap t = cache.Get(it, out ready);
            if (t != null) {
                float s = Math.Min((float)tr.Width / t.Width, (float)tr.Height / t.Height);
                int w = Math.Max(1, (int)(t.Width * s)), h = Math.Max(1, (int)(t.Height * s));
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.DrawImage(t, new Rectangle(tr.X + (tr.Width - w) / 2, tr.Y + (tr.Height - h) / 2, w, h));
            } else {
                TextRenderer.DrawText(g, ready ? Lang.T("Không xem được", "Can't preview") : Lang.T("Đang tải…", "Loading…"), smallFont, tr, Color.FromArgb(150, 150, 158),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
            if (it.Video) {
                // Nút play mờ giữa ảnh thu nhỏ
                int d = Math.Min(tr.Height / 2, D(36));
                Rectangle pr = new Rectangle(tr.X + (tr.Width - d) / 2, tr.Y + (tr.Height - d) / 2, d, d);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (SolidBrush b = new SolidBrush(Color.FromArgb(170, 0, 0, 0))) g.FillEllipse(b, pr);
                float cx = pr.X + d * 0.54f, cy = pr.Y + d / 2f, a = d * 0.22f;
                g.FillPolygon(Brushes.White, new PointF[] { new PointF(cx - a * 0.8f, cy - a), new PointF(cx - a * 0.8f, cy + a), new PointF(cx + a, cy) });
                g.SmoothingMode = SmoothingMode.None;
                Badge(g, "Video", Color.FromArgb(220, 38, 38), tr.X + D(3), tr.Bottom - D(3), false);
            }
            if (it.Edited) Badge(g, Lang.T("Đã sửa", "Edited"), Color.FromArgb(16, 124, 16), tr.Right - D(3), tr.Y + D(3), true);

            Rectangle nr = new Rectangle(tr.X, tr.Bottom + D(3), tr.Width, nameFont.Height);
            TextRenderer.DrawText(g, it.Name, nameFont, nr, Color.FromArgb(32, 32, 36), TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, it.Time.ToString("dd/MM HH:mm:ss"), smallFont, new Rectangle(tr.X, nr.Bottom, tr.Width, smallFont.Height),
                Color.FromArgb(110, 110, 118), TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }

        // Nhãn nhỏ trên ảnh thu nhỏ. right = true: x là mép phải; nhãn "Video" thì y là mép dưới
        void Badge(Graphics g, string text, Color c, int x, int y, bool right) {
            Size sz = TextRenderer.MeasureText(g, text, badgeFont, Size.Empty, TextFormatFlags.NoPadding);
            int w = sz.Width + D(8), h = sz.Height + D(2);
            Rectangle br = new Rectangle(right ? x - w : x, right ? y : y - h, w, h);
            using (SolidBrush b = new SolidBrush(c)) g.FillRectangle(b, br);
            TextRenderer.DrawText(g, text, badgeFont, br, Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }

        // ---------- Chuột ----------

        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e);
            Focus();
            if (e.Y < HeaderH) {
                if (e.Button != MouseButtons.Left) return;
                int h = HeaderHit(e.Location);
                if (h >= 0 && h <= 2) { kindFilter = h; UserFilter(); }
                else if (h == 3) { drawnOnly = !drawnOnly; UserFilter(); }
                else if (h == 4) ShowDaysMenu();
                else if (ToggleRequested != null) ToggleRequested();
                return;
            }
            int i = IndexAt(e.Location);
            if (i < 0) return;
            string p = items[i].Path;
            if (e.Button == MouseButtons.Left) {
                if ((ModifierKeys & Keys.Control) != 0) { if (!sel.Remove(p)) sel.Add(p); anchor = i; }
                else if ((ModifierKeys & Keys.Shift) != 0 && anchor >= 0 && anchor < items.Count) SelectRange(anchor, i);
                else { sel.Clear(); sel.Add(p); anchor = i; }
                focus = i;
                Invalidate();
                Changed();
            } else if (e.Button == MouseButtons.Right && !sel.Contains(p)) {
                // Chuột phải vào ô chưa chọn => chọn riêng ô đó rồi mới hiện menu
                sel.Clear();
                sel.Add(p);
                anchor = focus = i;
                Invalidate();
                Changed();
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e) {
            base.OnMouseDoubleClick(e);
            int i = IndexAt(e.Location);
            if (i >= 0 && e.Button == MouseButtons.Left && ItemActivated != null) ItemActivated(items[i]);
        }

        protected override void OnMouseWheel(MouseEventArgs e) {
            base.OnMouseWheel(e);
            SetScroll(scroll - e.Delta * Step / 120);
        }

        // Lăn ngang (touchpad / chuột có lăn ngang)
        protected override void WndProc(ref Message m) {
            if (m.Msg == 0x020E) { // WM_MOUSEHWHEEL
                int delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
                SetScroll(scroll + delta * Step / 120);
                m.Result = (IntPtr)1;
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);
            int chip = e.Y < HeaderH ? HeaderHit(e.Location) : -2;
            bool hh = chip == -1;
            int i = IndexAt(e.Location);
            Cursor = e.Y < HeaderH ? Cursors.Hand : Cursors.Default;
            if (i == hover && hh == headerHover && chip == lastChip) return;
            lastChip = chip;
            hover = i;
            headerHover = hh;
            Invalidate();
            string t = "";
            if (chip >= 0 && chip <= 2) t = chip == 0 ? Lang.T("Hiện cả ảnh và video", "Show both images and videos") : chip == 1 ? Lang.T("Chỉ hiện ảnh", "Show images only") : Lang.T("Chỉ hiện video", "Show videos only");
            else if (chip == 3) t = Lang.T("Chỉ hiện ảnh có hình vẽ (nhãn \"Đã sửa\")", "Show only images with drawings (\"Edited\" label)");
            else if (chip == 4) t = Lang.T("Lọc theo ngày chụp / quay", "Filter by capture / recording date");
            else if (hh) t = collapsed ? Lang.T("Mở rộng dải ảnh", "Expand the image strip") : Lang.T("Thu gọn dải ảnh để có thêm chỗ cho ảnh / video (← → vẫn chuyển ảnh được)", "Collapse the image strip to make room for the image / video (← → still switch images)");
            else if (i >= 0) {
                FileItem it = items[i];
                t = it.Name + "\n" + it.Time.ToString("dd/MM/yyyy HH:mm:ss")
                    + (it.Video ? Lang.T("\nVideo: bấm để sửa ngay trong khung preview", "\nVideo: click to edit it right in the preview") : it.Edited ? Lang.T("\nCó hình vẽ (mở lại vẫn sửa được)", "\nHas drawings (still editable when reopened)") : "");
            }
            tip.SetToolTip(this, t);
        }

        protected override void OnMouseLeave(EventArgs e) {
            base.OnMouseLeave(e);
            if (hover < 0 && !headerHover) return;
            hover = -1;
            headerHover = false;
            Invalidate();
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        // ---------- Bàn phím: ← → chuyển ảnh (Shift: chọn thêm), Home / End, Ctrl+A, Delete, Enter ----------

        protected override bool IsInputKey(Keys k) {
            Keys c = k & Keys.KeyCode;
            if (c == Keys.Left || c == Keys.Right || c == Keys.Up || c == Keys.Down || c == Keys.Home || c == Keys.End) return true;
            return base.IsInputKey(k);
        }

        protected override void OnKeyDown(KeyEventArgs e) {
            base.OnKeyDown(e);
            if (e.Handled || items.Count == 0) return;
            int n = items.Count, to;
            switch (e.KeyCode) {
                case Keys.Left: case Keys.Up: to = Math.Max(0, focus - 1); break;
                case Keys.Right: case Keys.Down: to = Math.Min(n - 1, focus + 1); break;
                case Keys.Home: to = 0; break;
                case Keys.End: to = n - 1; break;
                case Keys.A:
                    if (!e.Control) return;
                    sel.Clear();
                    foreach (FileItem it in items) sel.Add(it.Path);
                    Invalidate();
                    Changed();
                    e.Handled = true;
                    return;
                case Keys.Delete:
                    if (DeleteRequested != null) DeleteRequested();
                    e.Handled = true;
                    return;
                case Keys.Enter:
                    FileItem f = FocusedItem;
                    if (f != null && ItemActivated != null) ItemActivated(f);
                    e.Handled = true;
                    return;
                default:
                    return;
            }
            if (e.Shift && anchor >= 0 && anchor < n) SelectRange(anchor, to);
            else { sel.Clear(); sel.Add(items[to].Path); anchor = to; }
            focus = to;
            EnsureVisible(to);
            Invalidate();
            Changed();
            e.Handled = true;
        }
    }
}
