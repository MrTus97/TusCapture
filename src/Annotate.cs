using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TusCapture {

    // None = không vẽ (hình vẫn hiện, chuột thao tác app bên dưới), Move = chọn / kéo / xoá hình đã vẽ
    // Pen = bút vẽ tự do, Line = đường thẳng, Ellipse = hình elip
    public enum AnnotMode { None, Arrow, Rect, Highlight, Text, Blur, Number, Move, Pen, Line, Ellipse }

    // Vẽ lên màn hình: mỗi màn hình 1 lớp phủ trong suốt luôn nằm trên cùng.
    // Lớp phủ KHÔNG bị loại khỏi quay / chụp => hình vẽ có trong video và ảnh chụp.
    // Toạ độ hình = pixel thật của màn hình ảo (màn hình phụ bên trái có x âm)
    public class Annotator : IDisposable {
        readonly Tool tool;
        readonly List<Shape> shapes = new List<Shape>();
        readonly List<AnnotLayer> layers = new List<AnnotLayer>();
        // Esc / Delete chỉ chiếm khi đang ở chế độ vẽ, thoát chế độ là trả lại cho app khác
        readonly HotkeyHost keys = new HotkeyHost();
        const int KeyEsc = 1, KeyDelete = 2;
        // Phím chỉ chiếm khi đang vẽ (kiểu ZoomIt): Ctrl+Z hoàn tác, E xoá hết, W / K bảng trắng / đen, Ctrl+↑↓ độ dày,
        // Tab (giữ để vẽ elip, chiếm để app bên dưới không nhận Tab), R G B Y O P màu, Shift + màu = bút tô sáng
        const int KeyUndo = 3, KeyErase = 4, KeyWhite = 5, KeyBlack = 6, KeyTab = 7, KeyThickUp = 8, KeyThickDown = 9, KeyColor = 20, KeyHighlight = 30;
        static readonly Keys[] ColorKeys = { Keys.R, Keys.G, Keys.B, Keys.Y, Keys.O, Keys.P };
        static readonly Color[] Palette = {
            Color.FromArgb(229, 57, 53), Color.FromArgb(67, 160, 71), Color.FromArgb(30, 136, 229),
            Color.FromArgb(253, 216, 53), Color.FromArgb(251, 140, 0), Color.FromArgb(236, 64, 122) };
        Color? inkPick, markPick;            // màu chọn bằng phím lúc vẽ (tới khi tắt app); Thiết lập đổi màu => bỏ
        Color inkPickEnv, markPickEnv;       // màu trong Thiết lập lúc chọn bằng phím
        Color penHl = Color.FromArgb(253, 216, 53);
        bool highlighter;                    // Shift + phím màu: bút vẽ tự do màu trong (bút tô sáng)
        int thickPick;                       // độ dày chọn bằng Ctrl + lăn chuột / Ctrl+↑↓ (0 = theo Thiết lập)
        Color? board;                        // W / K: bảng trắng / đen phủ màn hình đang vẽ
        Rectangle boardArea;
        readonly List<Shape> history = new List<Shape>(); // thứ tự vẽ => Ctrl+Z bỏ hình vừa vẽ
        AnnotHint hint;
        Point? barPos; // chỗ đã kéo thanh công cụ tới => lần vẽ sau hiện lại đúng chỗ đó
        AnnotMode mode;
        Shape selected, drawing, dragOrig;
        int dragHandle = -1;
        Point dragFrom;
        bool dragging, keyDel;
        bool hideSelection;   // đang chụp màn hình làm nền cho vùng mờ => không vẽ khung chọn
        bool prompting;       // đang gõ chữ => trả Esc / Delete cho ô nhập
        Point? pendingText;   // chế độ Chữ: bấm chỗ trống => nhả chuột thì mở ô nhập tại đây
        Shape textClick;      // chế độ Chữ: bấm (không kéo) vào chữ đã có => nhả chuột thì sửa chữ đó

        public Annotator(Tool tool) {
            this.tool = tool;
            keys.Pressed += delegate(object s, HotkeyEventArgs e) {
                tool.Safe(delegate {
                    if (e.Id == KeyEsc) SetMode(AnnotMode.None);
                    else if (e.Id == KeyDelete) DeleteSelected();
                    else if (e.Id == KeyUndo) UndoLast();
                    else if (e.Id == KeyErase) EraseAll();
                    else if (e.Id == KeyWhite) ToggleBoard(Color.White);
                    else if (e.Id == KeyBlack) ToggleBoard(Color.FromArgb(24, 24, 28));
                    else if (e.Id == KeyThickUp) ChangeThick(1);
                    else if (e.Id == KeyThickDown) ChangeThick(-1);
                    else if (e.Id >= KeyColor && e.Id < KeyColor + Palette.Length) PickColor(Palette[e.Id - KeyColor], false);
                    else if (e.Id >= KeyHighlight && e.Id < KeyHighlight + Palette.Length) PickColor(Palette[e.Id - KeyHighlight], true);
                });
            };
        }

        public AnnotMode Mode { get { return mode; } }
        public List<Shape> Shapes { get { return shapes; } }
        public bool Interactive { get { return mode != AnnotMode.None; } }
        public Shape Selected { get { return selected; } }
        public bool HideSelection { get { return hideSelection; } }

        static string ModeName(AnnotMode m) {
            switch (m) {
                case AnnotMode.Arrow: return Lang.T("Mũi tên", "Arrow");
                case AnnotMode.Rect: return Lang.T("Khung chữ nhật", "Rectangle");
                case AnnotMode.Highlight: return Lang.T("Tô sáng", "Highlight");
                case AnnotMode.Text: return Lang.T("Chữ", "Text");
                case AnnotMode.Blur: return Lang.T("Làm mờ", "Blur");
                case AnnotMode.Number: return Lang.T("Số tự tăng", "Numbering");
                case AnnotMode.Move: return Lang.T("Di chuyển hình", "Move drawings");
                case AnnotMode.Pen: return Lang.T("Bút", "Pen");
                case AnnotMode.Line: return Lang.T("Đường thẳng", "Line");
                case AnnotMode.Ellipse: return Lang.T("Elip", "Ellipse");
            }
            return "";
        }

        // Bấm phím của chế độ đang bật => thoát; chế độ khác => chuyển sang
        public void Toggle(AnnotMode m) {
            Win.MaskMenuKey(); // nhả Alt không bật menu / KeyTips của app đang mở
            SetMode(mode == m ? AnnotMode.None : m);
        }

        public void SetMode(AnnotMode m) {
            if (m == mode) return;
            dragging = false;
            drawing = null;
            pendingText = null;
            textClick = null;
            if (m != AnnotMode.Move) selected = null;
            if (m == AnnotMode.None) board = null; // thôi vẽ => bỏ bảng trắng / đen (để còn làm việc tiếp)
            highlighter = false; // bút tô sáng chỉ bật bằng Shift + phím màu
            mode = m;
            RegisterKeys();
            Refresh();
            ShowHint();
        }

        // Esc (thôi vẽ) khi đang ở chế độ vẽ, Delete khi có hình đang chọn. Đang gõ chữ => không chiếm phím nào
        void RegisterKeys() {
            keys.UnregisterAll();
            keyDel = false;
            if (prompting) return;
            if (mode != AnnotMode.None) {
                // 2 = MOD_CONTROL, 4 = MOD_SHIFT. Không chiếm được (app khác giữ) thì thôi, vẫn vẽ bằng chuột được
                keys.Register(KeyUndo, 2, (uint)Keys.Z);
                keys.Register(KeyErase, 0, (uint)Keys.E);
                keys.Register(KeyWhite, 0, (uint)Keys.W);
                keys.Register(KeyBlack, 0, (uint)Keys.K);
                keys.Register(KeyTab, 0, (uint)Keys.Tab);
                // Đang phóng to (LiveZoom): Ctrl+↑↓ là đổi mức phóng to, độ dày vẫn đổi bằng Ctrl + lăn chuột
                if (!LiveZoom.IsOn) {
                    keys.Register(KeyThickUp, 2, (uint)Keys.Up);
                    keys.Register(KeyThickDown, 2, (uint)Keys.Down);
                }
                for (int i = 0; i < ColorKeys.Length; i++) {
                    keys.Register(KeyColor + i, 0, (uint)ColorKeys[i]);
                    keys.Register(KeyHighlight + i, 4, (uint)ColorKeys[i]);
                }
                if (!keys.Register(KeyEsc, 0, (uint)Keys.Escape)) tool.Log(Lang.T("Vẽ: không chiếm được phím Esc (đang bị app khác dùng) -> bấm lại phím tắt để thoát chế độ vẽ",
                    "Draw: could not take the Esc key (used by another app) -> press the hotkey again to stop drawing"));
            }
            SyncDelete();
        }

        // Phóng to bật / tắt => lấy / nhả lại Ctrl+↑↓
        public void ResetKeys() {
            if (mode != AnnotMode.None) RegisterKeys();
        }

        // Xoá hết hình + thoát luôn chế độ đang chọn (đang vẽ khung / di chuyển... => không còn chọn nữa)
        public void Clear() {
            Win.MaskMenuKey();
            int n = shapes.Count;
            foreach (Shape s in shapes) Free(s);
            shapes.Clear();
            history.Clear();
            selected = drawing = textClick = null;
            dragging = false;
            if (mode != AnnotMode.None) SetMode(AnnotMode.None); else Refresh();
            if (n > 0) tool.Log(Lang.F("Đã xoá {0} hình vẽ trên màn hình", n == 1 ? "Cleared {0} drawing from the screen" : "Cleared {0} drawings from the screen", n));
        }

        public void DeleteSelected() {
            if (selected == null) return;
            shapes.Remove(selected);
            Free(selected);
            Select(null);
            dragging = false;
            Refresh();
        }

        // Vùng mờ giữ ảnh chụp màn hình => xoá hình thì trả bộ nhớ
        static void Free(Shape s) {
            s.FreeBlur();
            if (s.Backdrop != null) { s.Backdrop.Dispose(); s.Backdrop = null; }
        }

        // Delete chỉ chiếm khi đang di chuyển / đang chọn 1 hình, bỏ chọn là trả phím lại cho app khác
        void SyncDelete() {
            bool want = !prompting && (mode == AnnotMode.Move || (mode != AnnotMode.None && selected != null));
            if (want == keyDel) return;
            keyDel = want;
            if (want) keys.Register(KeyDelete, 0, (uint)Keys.Delete); else keys.Unregister(KeyDelete);
        }

        void Select(Shape s) {
            if (selected == s) return;
            selected = s;
            SyncDelete();
            if (hint != null && !hint.IsDisposed) hint.Invalidate(); // gợi ý trên thanh đổi theo
        }

        // Màu / độ dày đọc lại từ .env mỗi lần vẽ hình mới => đổi trong Thiết lập là áp dụng ngay
        Color EnvInk { get { return Util.ParseColor(tool.Env == null ? "" : tool.Env.Get("DRAW_COLOR", ""), Color.FromArgb(229, 57, 53)); } }
        Color EnvMark { get { return Util.ParseColor(tool.Env == null ? "" : tool.Env.Get("DRAW_HIGHLIGHT_COLOR", ""), Color.FromArgb(255, 235, 59)); } }
        // Màu chọn bằng phím R G B Y O P được dùng tới khi màu trong Thiết lập bị đổi
        public Color InkColor { get { Color e = EnvInk; return inkPick.HasValue && e.ToArgb() == inkPickEnv.ToArgb() ? inkPick.Value : e; } }
        public Color MarkColor { get { Color e = EnvMark; return markPick.HasValue && e.ToArgb() == markPickEnv.ToArgb() ? markPick.Value : e; } }
        public int Thick {
            get {
                if (thickPick > 0) return thickPick;
                int v;
                return tool.Env != null && int.TryParse(tool.Env.Get("DRAW_THICK", ""), out v) && v >= 1 && v <= 20 ? v : 4;
            }
        }
        public bool HighlighterPen { get { return highlighter; } }
        // Màu đang dùng (hiện trên thanh công cụ)
        public Color CurrentColor { get { return highlighter ? penHl : mode == AnnotMode.Highlight ? MarkColor : InkColor; } }
        public Color? Board { get { return board; } }
        public Rectangle BoardArea { get { return boardArea; } }

        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
        public static bool KeyDown(Keys k) { return (GetAsyncKeyState((int)k) & 0x8000) != 0; }

        // Giữ phím khi kéo để đổi hình ngay (kiểu ZoomIt): Shift = đường thẳng, Ctrl = khung, Tab = elip, Ctrl+Shift = mũi tên
        static ShapeKind? HeldKind() {
            bool ctrl = KeyDown(Keys.ControlKey), shift = KeyDown(Keys.ShiftKey);
            if (ctrl && shift) return ShapeKind.Arrow;
            if (shift) return ShapeKind.Line;
            if (ctrl) return ShapeKind.Rect;
            if (KeyDown(Keys.Tab)) return ShapeKind.Ellipse;
            return null;
        }

        // Đang vẽ nét + đang giữ Shift / Ctrl / Tab => hình sẽ vẽ (thanh công cụ làm sáng nút đó); None = không giữ phím nào
        public AnnotMode HeldMode {
            get {
                if (!StrokeMode) return AnnotMode.None;
                ShapeKind? k = HeldKind();
                if (k == ShapeKind.Line) return AnnotMode.Line;
                if (k == ShapeKind.Rect) return AnnotMode.Rect;
                if (k == ShapeKind.Ellipse) return AnnotMode.Ellipse;
                if (k == ShapeKind.Arrow) return AnnotMode.Arrow;
                return AnnotMode.None;
            }
        }

        // Chế độ vẽ nét (giữ phím đổi hình được); làm mờ / chữ / số / di chuyển thì không
        bool StrokeMode { get { return mode == AnnotMode.Pen || mode == AnnotMode.Line || mode == AnnotMode.Ellipse || mode == AnnotMode.Arrow || mode == AnnotMode.Rect || mode == AnnotMode.Highlight; } }

        static bool TwoPoint(ShapeKind k) { return k == ShapeKind.Line || k == ShapeKind.Rect || k == ShapeKind.Ellipse || k == ShapeKind.Arrow || k == ShapeKind.Highlight; }

        // Màu + độ dày cho hình mới / hình vừa đổi loại
        void Style(Shape s) {
            if (s.Kind == ShapeKind.Pen && highlighter) { s.Color = Color.FromArgb(110, penHl); s.Thick = Thick * 3 + 8; return; }
            s.Color = s.Kind == ShapeKind.Highlight ? MarkColor : InkColor;
            s.Thick = Thick;
        }

        // R G B Y O P: màu nét (đang ở Tô sáng thì màu tô sáng); Shift + phím: bút tô sáng màu đó. Đang chọn 1 hình => đổi màu hình đó
        void PickColor(Color c, bool hl) {
            if (hl) {
                penHl = c;
                highlighter = true;
                if (mode != AnnotMode.Pen) { mode = AnnotMode.Pen; RegisterKeys(); }
            } else {
                highlighter = false;
                if (mode == AnnotMode.Highlight) { markPick = c; markPickEnv = EnvMark; }
                else { inkPick = c; inkPickEnv = EnvInk; }
            }
            if (selected != null && selected.Kind != ShapeKind.Blur) {
                selected.Color = selected.Kind == ShapeKind.Pen && selected.Color.A < 255 ? Color.FromArgb(selected.Color.A, c) : c;
                Repaint(Reach(selected));
            }
            if (hint != null && !hint.IsDisposed) hint.Invalidate();
        }

        // Bấm ô màu trên thanh công cụ: màu kế tiếp trong bảng R G B Y O P
        public void CycleColor() {
            Color cur = CurrentColor;
            int i = Array.FindIndex(Palette, c => c.ToArgb() == cur.ToArgb());
            PickColor(Palette[(i + 1) % Palette.Length], highlighter);
        }

        // Ctrl + lăn chuột / Ctrl+↑↓: độ dày nét (chữ: cỡ chữ); đang chọn 1 hình => đổi luôn hình đó
        public void ChangeThick(int d) {
            int baseT = selected != null && selected.Kind != ShapeKind.Blur ? selected.Thick : Thick;
            if (selected != null && selected.Kind == ShapeKind.Pen && selected.Color.A < 255) baseT = Thick; // bút tô sáng dày gấp 3: chỉnh theo nét gốc
            int v = Math.Max(1, Math.Min(30, baseT + d));
            thickPick = v;
            if (selected != null && selected.Kind != ShapeKind.Blur) {
                Rectangle before = Reach(selected);
                if (selected.Kind == ShapeKind.Pen && selected.Color.A < 255) selected.Thick = v * 3 + 8; else selected.Thick = v;
                RepaintAround(before, selected);
            }
            if (hint != null && !hint.IsDisposed) hint.Invalidate();
        }

        // Ctrl+Z: bỏ hình vẽ gần nhất (còn trên màn hình)
        void UndoLast() {
            for (int i = history.Count - 1; i >= 0; i--) {
                Shape s = history[i];
                history.RemoveAt(i);
                if (!shapes.Contains(s)) continue;
                Rectangle r = Reach(s);
                shapes.Remove(s);
                if (selected == s) Select(null);
                Free(s);
                Repaint(r);
                return;
            }
        }

        // E: xoá hết hình nhưng vẫn ở chế độ vẽ (khác Xoá hết trên thanh / phím tắt: xoá + thôi vẽ)
        void EraseAll() {
            foreach (Shape s in shapes) Free(s);
            shapes.Clear();
            history.Clear();
            selected = drawing = textClick = null;
            dragging = false;
            SyncDelete();
            Refresh();
        }

        // W / K: bảng trắng / đen phủ màn hình có chuột để vẽ giải thích (bấm lại = tắt)
        void ToggleBoard(Color c) {
            board = board.HasValue && board.Value.ToArgb() == c.ToArgb() ? (Color?)null : c;
            boardArea = Screen.FromPoint(Cursor.Position).Bounds;
            Refresh();
        }

        // ---------- Lớp phủ ----------

        // Không có hình + không vẽ => đóng hết lớp phủ (trả bộ nhớ, màn hình cắm / rút thì lần sau tạo lại đúng)
        void Refresh() {
            if (shapes.Count == 0 && mode == AnnotMode.None) { CloseLayers(); return; }
            Rectangle[] screens = Screen.AllScreens.Select(s => s.Bounds).ToArray();
            if (layers.Count != screens.Length || layers.Any(l => !screens.Contains(l.Area))) {
                CloseLayers();
                foreach (Rectangle r in screens) {
                    AnnotLayer l = new AnnotLayer(this, r);
                    layers.Add(l);
                }
            }
            foreach (AnnotLayer l in layers) {
                l.SetInteractive(Interactive);
                l.Render();
                if (!l.Visible) l.Show();
                // Bấm vào taskbar... sẽ đẩy taskbar lên trên => đưa lớp phủ lên lại
                SetWindowPos(l.Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0013);
            }
            KeepBarsOnTop();
        }

        // Chỉ vẽ lại các màn hình có phần thay đổi (lúc đang kéo chuột)
        void Repaint(Rectangle dirty) {
            foreach (AnnotLayer l in layers) if (l.Area.IntersectsWith(dirty)) l.Render();
        }

        static Rectangle Reach(Shape s) {
            Rectangle r = s.Outline;
            r.Inflate(s.Thick * 5 + 16, s.Thick * 5 + 16); // đầu mũi tên + ô kéo khi đang chọn
            return r;
        }

        void CloseLayers() {
            foreach (AnnotLayer l in layers) l.Close();
            layers.Clear();
        }

        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);

        // Thanh quay video / thanh công cụ vẽ phải nằm trên lớp phủ để còn bấm được
        public void KeepBarsOnTop() {
            foreach (Form f in Application.OpenForms.Cast<Form>().ToArray())
                if ((f is RecordBar || f is AnnotHint || f is CountdownForm || f is CursorFx) && f.Visible)
                    SetWindowPos(f.Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0013); // HWND_TOPMOST, NOSIZE | NOMOVE | NOACTIVATE
        }

        void ShowHint() {
            if (mode == AnnotMode.None) {
                if (hint != null) { hint.Close(); hint = null; }
                return;
            }
            if (hint == null || hint.IsDisposed) {
                hint = new AnnotHint(this, tool, Screen.FromPoint(Cursor.Position).WorkingArea, barPos);
                hint.Show();
            } else hint.Invalidate();
            KeepBarsOnTop();
        }

        // Lớp phủ lỡ nằm đè lên thanh công cụ => lớp phủ chuyển chuột cho thanh (toạ độ màn hình)
        public AnnotHint BarAt(Point p) {
            return hint != null && !hint.IsDisposed && hint.Visible && hint.Bounds.Contains(p) ? hint : null;
        }

        public void BarLeave() {
            if (hint != null && !hint.IsDisposed) hint.PointerLeave();
        }

        public void BarMoved(Point p) { barPos = p; }

        public static string ModeKey(AnnotMode m) {
            switch (m) {
                case AnnotMode.Arrow: return "DRAW_ARROW_HOTKEY";
                case AnnotMode.Rect: return "DRAW_RECT_HOTKEY";
                case AnnotMode.Highlight: return "DRAW_HIGHLIGHT_HOTKEY";
                case AnnotMode.Text: return "DRAW_TEXT_HOTKEY";
                case AnnotMode.Blur: return "DRAW_BLUR_HOTKEY";
                case AnnotMode.Number: return "DRAW_NUMBER_HOTKEY";
                case AnnotMode.Move: return "DRAW_MOVE_HOTKEY";
                case AnnotMode.Pen: return "DRAW_PEN_HOTKEY";
            }
            return "";
        }

        // ---------- Chuột (toạ độ màn hình ảo) ----------

        // Hình bấm trúng: ô kéo của hình đang chọn trước, rồi tới các hình khác (trên cùng trước).
        // Đang vẽ chỉ bắt viền khung / tô sáng và thân mũi tên (vẽ vào lòng hình cũ vẫn được), sau cùng mới tới lòng hình đang chọn
        Shape Grab(Point p, out int handle) {
            handle = selected != null ? selected.HitHandle(p, 6) : -1;
            if (handle >= 0) return selected;
            bool edge = mode != AnnotMode.Move;
            for (int i = shapes.Count - 1; i >= 0; i--) if (edge ? shapes[i].HitEdge(p, 6) : shapes[i].Hit(p)) return shapes[i];
            return selected != null && selected.Hit(p) ? selected : null;
        }

        public Cursor CursorAt(Point p) {
            if (mode == AnnotMode.None) return Cursors.Default;
            int h;
            Shape s = Grab(p, out h);
            if (s == null) return mode == AnnotMode.Move ? Cursors.Default : mode == AnnotMode.Text ? Cursors.IBeam : Cursors.Cross;
            if (h >= 0) return s.Kind == ShapeKind.Arrow ? Cursors.Hand : (h % 2 == 0 ? Cursors.SizeNWSE : Cursors.SizeNESW);
            return mode == AnnotMode.Text && s.Kind == ShapeKind.Text ? Cursors.IBeam : Cursors.SizeAll;
        }

        public void MouseDown(Point p) {
            if (mode == AnnotMode.None || prompting) return;
            Rectangle before = selected != null ? Reach(selected) : Rectangle.Empty;
            Shape hit = Grab(p, out dragHandle);
            // Bấm trúng hình (cả lúc đang vẽ, khỏi phải sang Di chuyển) => chọn + kéo dời / đổi cỡ.
            // Di chuyển mà bấm chỗ trống => bỏ chọn
            if (hit != null || mode == AnnotMode.Move) {
                Select(hit);
                if (hit != null) {
                    if (hit.Kind == ShapeKind.Blur) PrepareBlurDrag(hit);
                    dragOrig = hit.Clone();
                    dragFrom = p;
                    dragging = true;
                    // Chế độ Chữ: bấm vào chữ đã có mà không kéo => sửa chữ đó
                    textClick = mode == AnnotMode.Text && hit.Kind == ShapeKind.Text && dragHandle < 0 ? hit : null;
                    // Hình đang chọn lên trên cùng để không bị hình khác che khi kéo
                    shapes.Remove(hit);
                    shapes.Add(hit);
                }
                RepaintAround(before, hit);
                return;
            }
            // Đang vẽ mà bấm chỗ trống => bỏ chọn hình (nếu có), quay lại vẽ như cũ (kéo luôn là vẽ hình mới)
            if (selected != null) { Select(null); Repaint(before); }
            if (mode == AnnotMode.Text) { pendingText = p; return; }
            Shape s = new Shape();
            s.Kind = mode == AnnotMode.Arrow ? ShapeKind.Arrow : mode == AnnotMode.Rect ? ShapeKind.Rect
                : mode == AnnotMode.Blur ? ShapeKind.Blur : mode == AnnotMode.Number ? ShapeKind.Number
                : mode == AnnotMode.Pen ? ShapeKind.Pen : mode == AnnotMode.Line ? ShapeKind.Line
                : mode == AnnotMode.Ellipse ? ShapeKind.Ellipse : ShapeKind.Highlight;
            ShapeKind? held = StrokeMode ? HeldKind() : null;
            if (held.HasValue) s.Kind = held.Value;
            Style(s);
            s.X1 = s.X2 = p.X;
            s.Y1 = s.Y2 = p.Y;
            if (s.Kind == ShapeKind.Pen) s.AddPoint(p);
            if (s.Kind == ShapeKind.Number) s.Text = NextNumber();
            // Làm mờ: chụp màn hình ngay lúc bấm (chưa có hình mới) => kéo tới đâu làm mờ tới đó
            if (s.Kind == ShapeKind.Blur) {
                s.Backdrop = CaptureAll();
                s.BackdropAt = SystemInformation.VirtualScreen.Location;
            }
            drawing = s;
            shapes.Add(s);
            dragging = true;
            if (s.Kind == ShapeKind.Number) Repaint(Reach(s));
        }

        public void MouseMove(Point p) {
            if (!dragging) return;
            Shape s = drawing ?? selected;
            if (s == null) return;
            if (textClick != null && Math.Abs(p.X - dragFrom.X) + Math.Abs(p.Y - dragFrom.Y) > 3) textClick = null; // kéo => không phải sửa chữ
            Rectangle before = Reach(s);
            if (drawing == null) {
                int dx = p.X - dragFrom.X, dy = p.Y - dragFrom.Y;
                if (dragHandle >= 0) s.DragHandle(dragOrig, dragHandle, dx, dy); else s.MoveFrom(dragOrig, dx, dy);
            } else if (s.Kind == ShapeKind.Number) {
                s.X1 = s.X2 = p.X; // số: giữ chuột kéo để đặt lại chỗ
                s.Y1 = s.Y2 = p.Y;
            } else if (s.Kind == ShapeKind.Pen) {
                s.AddPoint(p);
            } else {
                // Đổi phím giữ giữa chừng => đổi hình ngay (đường thẳng / khung / elip / mũi tên)
                ShapeKind? held = StrokeMode ? HeldKind() : null;
                if (held.HasValue && held.Value != s.Kind && TwoPoint(s.Kind)) { s.Kind = held.Value; Style(s); }
                s.X2 = p.X;
                s.Y2 = p.Y;
            }
            RepaintAround(before, s);
        }

        public void MouseUp(Point p) {
            if (pendingText.HasValue) {
                Point at = pendingText.Value;
                pendingText = null;
                Later(delegate { EditText(null, at); });
                return;
            }
            if (!dragging) return;
            MouseMove(p);
            dragging = false;
            Shape s = drawing ?? selected;
            if (drawing != null && drawing.IsTiny) {
                Rectangle r = Reach(drawing);
                shapes.Remove(drawing);
                Free(drawing);
                Repaint(r);
            } else if (s != null && s.Kind == ShapeKind.Blur) KeepBackdrop(s);
            if (drawing != null && shapes.Contains(drawing)) history.Add(drawing);
            drawing = null;
            if (textClick != null) {
                Shape t = textClick;
                textClick = null;
                Later(delegate { EditText(t, new Point(t.X1, t.Y1)); });
            }
        }

        // ---------- Làm mờ: ảnh nền chụp từ màn hình ----------

        // Chụp cả màn hình ảo (chờ lớp phủ vẽ xong; vòng sáng quanh chuột lúc quay video tạm ẩn để không lọt vào vùng mờ,
        // đang phóng to thì lấy nội dung thật chưa phóng to)
        static Bitmap CaptureAll() {
            Bitmap cap = null;
            CursorFx.WhileHidden(delegate {
                LiveZoom.WhileHidden(delegate {
                    ImageFx.FlushScreen();
                    cap = ImageFx.CaptureScreen(SystemInformation.VirtualScreen);
                });
            });
            return cap;
        }

        // Sắp kéo / đổi cỡ vùng mờ: chụp lại màn hình (bỏ khung chọn), dán ảnh gốc (chưa mờ) của chính vùng đó vào chỗ nó đang che
        // => nội dung bên dưới không bao giờ lộ ra trong video, kể cả 1 khung hình
        void PrepareBlurDrag(Shape s) {
            hideSelection = true;
            Repaint(Reach(s));
            Bitmap cap = CaptureAll();
            hideSelection = false;
            Rectangle vs = SystemInformation.VirtualScreen;
            if (s.Backdrop != null) {
                using (Graphics g = Graphics.FromImage(cap))
                    g.DrawImage(s.Backdrop, new Rectangle(s.BackdropAt.X - vs.X, s.BackdropAt.Y - vs.Y, s.Backdrop.Width, s.Backdrop.Height));
                s.Backdrop.Dispose();
            }
            s.FreeBlur();
            s.Backdrop = cap;
            s.BackdropAt = vs.Location;
        }

        // Thả chuột: chỉ giữ phần ảnh nền đúng vùng mờ (ảnh cả màn hình rất tốn bộ nhớ)
        static void KeepBackdrop(Shape s) {
            if (s.Backdrop == null) return;
            Point at;
            Bitmap c = ImageFx.Crop(s.Backdrop, s.BackdropAt, s.Bounds, out at);
            if (c == null) return;
            s.Backdrop.Dispose();
            s.FreeBlur();
            s.Backdrop = c;
            s.BackdropAt = at;
        }

        // ---------- Chữ / số ----------

        // Số tiếp theo = số lớn nhất đang có trên màn hình + 1 (xoá hết thì đếm lại từ 1)
        string NextNumber() {
            int max = 0, v;
            foreach (Shape s in shapes)
                if (s.Kind == ShapeKind.Number && int.TryParse(s.Text, out v)) max = Math.Max(max, v);
            return (max + 1).ToString();
        }

        // Ô nhập chữ tại at (existing = chữ đang sửa, null = chữ mới). Đang gõ thì Esc / Delete thuộc về ô nhập
        void EditText(Shape existing, Point at) {
            if (prompting) return;
            prompting = true;
            RegisterKeys();
            Color col = existing != null ? existing.Color : InkColor;
            int th = existing != null ? existing.Thick : Thick;
            TextPrompt.Open(at, Shape.TextFont(th, 1f), col, existing != null ? existing.Text : "", true, delegate(string t) {
                tool.Safe(delegate {
                    prompting = false;
                    RegisterKeys();
                    if (t == null) return;
                    if (existing != null) {
                        if (!shapes.Contains(existing)) return;
                        Rectangle before = Reach(existing);
                        existing.Text = t;
                        RepaintAround(before, existing);
                        return;
                    }
                    Shape s = new Shape();
                    s.Kind = ShapeKind.Text;
                    s.Color = col;
                    s.Thick = th;
                    s.X1 = s.X2 = at.X;
                    s.Y1 = s.Y2 = at.Y;
                    s.Text = t;
                    shapes.Add(s);
                    history.Add(s);
                    Refresh();
                });
            });
        }

        // Chạy sau khi xử lý xong sự kiện chuột (mở ô nhập lúc lớp phủ còn giữ chuột sẽ mất chuột / focus)
        static void Later(Action a) {
            Timer t = new Timer();
            t.Interval = 1;
            t.Tick += delegate { t.Stop(); t.Dispose(); a(); };
            t.Start();
        }

        void RepaintAround(Rectangle before, Shape s) {
            Rectangle r = s == null ? before : before.IsEmpty ? Reach(s) : Rectangle.Union(before, Reach(s));
            if (!r.IsEmpty) Repaint(r);
        }

        public void Dispose() {
            keys.Dispose();
            foreach (Shape s in shapes) Free(s);
            CloseLayers();
            if (hint != null) { hint.Close(); hint = null; }
        }
    }

    // Lớp phủ 1 màn hình: vẽ bằng UpdateLayeredWindow (trong suốt theo từng điểm ảnh => tô sáng nhìn xuyên được).
    // Không vẽ: click xuyên qua hoàn toàn. Đang vẽ: nền alpha = 1 (mắt không thấy) để bắt được chuột ở mọi chỗ
    public class AnnotLayer : Form {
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
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int index, int value);

        const int WS_EX_TRANSPARENT = 0x20;
        readonly Rectangle area;
        public Rectangle Area { get { return area; } }
        readonly Annotator owner;
        IntPtr dib, memDc, oldBmp;
        Bitmap surface;
        bool interactive;
        AnnotHint barPress;   // đang bấm / kéo trên thanh công cụ (thanh bị lớp phủ đè)
        bool barHover;

        public AnnotLayer(Annotator owner, Rectangle area) {
            this.owner = owner;
            this.area = area;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            Bounds = area;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams {
            get {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80000 | 0x08000000 | 0x80 | 0x8; // LAYERED | NOACTIVATE | TOOLWINDOW | TOPMOST
                if (!interactive) cp.ExStyle |= WS_EX_TRANSPARENT;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e) {
            base.OnHandleCreated(e);
            Win.NotFullscreen(Handle); // lớp phủ kín màn hình không làm taskbar bị đẩy xuống dưới các cửa sổ khác
            BITMAPINFOHEADER bi = new BITMAPINFOHEADER();
            bi.biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER));
            bi.biWidth = Area.Width;
            bi.biHeight = -Area.Height; // âm = dòng đầu ở trên, giống Bitmap của GDI+
            bi.biPlanes = 1;
            bi.biBitCount = 32;
            IntPtr screen = GetDC(IntPtr.Zero), bits;
            dib = CreateDIBSection(screen, ref bi, 0, out bits, IntPtr.Zero, 0);
            memDc = CreateCompatibleDC(screen);
            ReleaseDC(IntPtr.Zero, screen);
            if (dib == IntPtr.Zero) throw new Exception(Lang.T("Không tạo được lớp vẽ ", "Could not create the drawing layer ") + Area.Width + "x" + Area.Height);
            oldBmp = SelectObject(memDc, dib);
            surface = new Bitmap(Area.Width, Area.Height, Area.Width * 4, PixelFormat.Format32bppPArgb, bits);
            Render();
        }

        public void SetInteractive(bool on) {
            if (interactive == on) return;
            interactive = on;
            if (!IsHandleCreated) return;
            int ex = GetWindowLong(Handle, -20); // GWL_EXSTYLE
            SetWindowLong(Handle, -20, on ? ex & ~WS_EX_TRANSPARENT : ex | WS_EX_TRANSPARENT);
        }

        public void Render() {
            if (surface == null) return;
            using (Graphics g = Graphics.FromImage(surface)) {
                g.Clear(Color.FromArgb(interactive ? 1 : 0, 0, 0, 0));
                g.TranslateTransform(-Area.X, -Area.Y);
                if (owner.Board.HasValue && owner.BoardArea.IntersectsWith(Area))
                    using (SolidBrush b = new SolidBrush(owner.Board.Value)) g.FillRectangle(b, Rectangle.Intersect(owner.BoardArea, Area));
                foreach (Shape s in owner.Shapes) {
                    Rectangle r = s.Outline;
                    r.Inflate(s.Thick * 5 + 4, s.Thick * 5 + 4);
                    if (r.IntersectsWith(Area)) s.Draw(g);
                }
                if (owner.Selected != null && owner.Mode != AnnotMode.None && !owner.HideSelection) owner.Selected.DrawSelection(g, 1f);
            }
            IntPtr screen = GetDC(IntPtr.Zero);
            POINT dst = new POINT { X = Area.X, Y = Area.Y }, src = new POINT();
            SIZE size = new SIZE { W = Area.Width, H = Area.Height };
            BLENDFUNCTION blend = new BLENDFUNCTION { Op = 0, Flags = 0, Alpha = 255, Format = 1 }; // AC_SRC_OVER, AC_SRC_ALPHA
            UpdateLayeredWindow(Handle, screen, ref dst, ref size, memDc, ref src, 0, ref blend, 2); // ULW_ALPHA
            ReleaseDC(IntPtr.Zero, screen);
        }

        protected override void OnHandleDestroyed(EventArgs e) {
            Win.AllowFullscreen(Handle);
            base.OnHandleDestroyed(e);
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnPaint(PaintEventArgs e) { }

        Point Global(Point p) { return new Point(Area.X + p.X, Area.Y + p.Y); }

        // Bấm vẽ không kích hoạt + không đẩy lớp phủ lên trên => thanh công cụ / thanh quay video vẫn nằm trên, bấm được
        protected override void WndProc(ref Message m) {
            if (m.Msg == 0x21) { m.Result = (IntPtr)3; return; } // WM_MOUSEACTIVATE => MA_NOACTIVATE
            base.WndProc(ref m);
        }

        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Point p = Global(e.Location);
            Capture = true;
            AnnotHint bar = owner.BarAt(p);
            if (bar != null) { barPress = bar; bar.PointerDown(p); return; }
            owner.MouseDown(p);
        }

        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);
            Point p = Global(e.Location);
            Cursor c;
            if (barPress != null) {
                barPress.PointerMove(p);
                c = barPress.CursorAt(p);
            } else {
                // Đang kéo vẽ thì cứ vẽ tiếp, kể cả khi lướt qua chỗ thanh công cụ
                AnnotHint bar = e.Button == MouseButtons.Left ? null : owner.BarAt(p);
                if (bar != null) {
                    barHover = true;
                    bar.PointerMove(p);
                    c = bar.CursorAt(p);
                } else {
                    if (barHover) { barHover = false; owner.BarLeave(); }
                    if (e.Button == MouseButtons.Left) owner.MouseMove(p);
                    c = owner.CursorAt(p);
                }
            }
            if (Cursor != c) Cursor = c;
        }

        protected override void OnMouseUp(MouseEventArgs e) {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            Point p = Global(e.Location);
            AnnotHint bar = barPress;
            barPress = null;
            if (bar != null) { if (!bar.IsDisposed) bar.PointerUp(p); }
            else owner.MouseUp(p);
            Capture = false;
            owner.KeepBarsOnTop();
        }

        protected override void OnMouseLeave(EventArgs e) {
            base.OnMouseLeave(e);
            if (barHover) { barHover = false; owner.BarLeave(); }
        }

        // Ctrl + lăn chuột: độ dày nét / cỡ chữ (lớp phủ không được kích hoạt => đọc phím Ctrl trực tiếp)
        protected override void OnMouseWheel(MouseEventArgs e) {
            base.OnMouseWheel(e);
            if (Annotator.KeyDown(Keys.ControlKey) && owner.Interactive) owner.ChangeThick(e.Delta > 0 ? 1 : -1);
        }

        // Mất chuột giữa chừng (vd: hộp thoại khác bật lên) => chốt hình đang kéo / thôi kéo thanh
        protected override void OnMouseCaptureChanged(EventArgs e) {
            base.OnMouseCaptureChanged(e);
            if (barPress != null) {
                AnnotHint bar = barPress;
                barPress = null;
                if (!bar.IsDisposed) bar.PointerCancel();
                return;
            }
            owner.MouseUp(Cursor.Position);
        }

        protected override void Dispose(bool disposing) {
            if (surface != null) { surface.Dispose(); surface = null; }
            if (memDc != IntPtr.Zero) { SelectObject(memDc, oldBmp); DeleteDC(memDc); memDc = IntPtr.Zero; }
            if (dib != IntPtr.Zero) { DeleteObject(dib); dib = IntPtr.Zero; }
            base.Dispose(disposing);
        }
    }

    // Thanh nhỏ cuối màn hình khi đang vẽ, xếp theo phím Alt+1..8:
    //   [⋮⋮] [Xoá hết] | [Di chuyển] | [Mũi tên] [Khung] [Tô sáng] [Chữ] [Làm mờ] [Số] | [Thôi vẽ]   gợi ý
    // Bấm là đổi công cụ ngay lúc đang vẽ (không phải thoát ra trước); kéo tay nắm / chỗ trống để dời thanh khỏi chỗ cần vẽ.
    // Bấm không lấy focus của app đang vẽ lên; không bị quay / chụp vào video, ảnh.
    // Chuột: toạ độ màn hình, nhận từ chính thanh hoặc từ lớp phủ (khi lớp phủ lỡ nằm đè lên thanh)
    public class AnnotHint : Form {
        class Item {
            public string Glyph, Label, Key, Tip;
            public Color Ink;
            public AnnotMode Mode;
            public int Act;              // 0 = đổi chế độ, 1 = xoá hết, 2 = thôi vẽ, 3 = màu / độ dày, 4 = bảng phím
            public int Group;            // sang nhóm khác => vạch | chia
            public Rectangle Rect;
            public bool Hold;            // Key là phím GIỮ khi vẽ (Shift / Ctrl / Tab) => vẽ dạng nút phím
        }

        readonly Annotator owner;
        readonly List<Item> items = new List<Item>();
        readonly List<int> seps = new List<int>();
        readonly ToolTip tip = new ToolTip();
        readonly Font label = new Font("Segoe UI Semibold", 9.5f), keyFont = new Font("Segoe UI", 8f), help = new Font("Segoe UI", 9f);
        readonly float dpi;
        readonly Rectangle grip;
        int helpX = -1;                  // -1 = không đủ chỗ cho dòng gợi ý
        bool showKeys = true, toolLabels = true;
        int hot = -1, pressItem = -1;
        bool pressed, dragging;
        // Đang giữ Shift / Ctrl / Tab => nút hình tương ứng sáng lên (đọc phím mỗi 50 ms)
        readonly Timer holdTimer = new Timer();
        AnnotMode held = AnnotMode.None;
        Point pressAt, dragOffset;

        public AnnotHint(Annotator owner, Tool tool, Rectangle workArea, Point? at) {
            this.owner = owner;
            dpi = Ui.Dpi(); // không tạo handle sớm
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Color.FromArgb(30, 30, 36);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            tip.ShowAlways = true; // cửa sổ không active vẫn hiện chú thích

            Func<string, string> key = k => tool.Env == null ? "" : tool.Env.Get(k, "");
            Color ink = owner.InkColor, mark = owner.MarkColor, white = Color.FromArgb(235, 235, 240);
            Add(0, "\uE74D", Lang.T("Xoá hết", "Clear all"), key("DRAW_CLEAR_HOTKEY"), Color.FromArgb(255, 120, 110), AnnotMode.None, 1, Lang.T("Xoá hết hình đã vẽ và thôi vẽ", "Clear all drawings and stop drawing"));
            Add(1, "\uE8B0", Lang.T("Di chuyển", "Move"), key("DRAW_MOVE_HOTKEY"), white, AnnotMode.Move, 0,
                Lang.T("Chọn hình để kéo di chuyển / đổi kích thước, Delete: xoá hình đang chọn", "Select a drawing to move / resize it, Delete: remove the selected drawing"));
            Add(2, "\uEE56", Lang.T("Bút", "Pen"), key("DRAW_PEN_HOTKEY"), ink, AnnotMode.Pen, 0,
                Lang.T("Vẽ tự do. Giữ Shift: đường thẳng, Ctrl: khung, Tab: elip, Ctrl+Shift: mũi tên. Shift + R G B Y O P: bút tô sáng",
                    "Freehand drawing. Hold Shift: line, Ctrl: rectangle, Tab: ellipse, Ctrl+Shift: arrow. Shift + R G B Y O P: highlighter pen"));
            // Đường thẳng / mũi tên / khung / elip: ghi phím GIỮ khi vẽ (Shift / Ctrl+Shift / Ctrl / Tab); có gán phím tắt riêng thì ghi phím tắt
            HoldItem("\uE738", Lang.T("Thẳng", "Line"), "", "Shift", ink, AnnotMode.Line,
                Lang.T("Vẽ đường thẳng. Đang vẽ bằng bút: giữ Shift khi kéo chuột", "Draw straight lines. While drawing with the pen: hold Shift while dragging"));
            HoldItem("\uE72A", Lang.T("Mũi tên", "Arrow"), key("DRAW_ARROW_HOTKEY"), "Ctrl+Shift", ink, AnnotMode.Arrow,
                Lang.T("Vẽ mũi tên. Đang vẽ bằng bút: giữ Ctrl+Shift khi kéo chuột", "Draw arrows. While drawing with the pen: hold Ctrl+Shift while dragging"));
            HoldItem("\uE739", Lang.T("Khung", "Rectangle"), key("DRAW_RECT_HOTKEY"), "Ctrl", ink, AnnotMode.Rect,
                Lang.T("Vẽ khung chữ nhật. Đang vẽ bằng bút: giữ Ctrl khi kéo chuột", "Draw rectangles. While drawing with the pen: hold Ctrl while dragging"));
            HoldItem("\uEA3A", Lang.T("Elip", "Ellipse"), "", "Tab", ink, AnnotMode.Ellipse,
                Lang.T("Vẽ hình elip / tròn. Đang vẽ bằng bút: giữ Tab khi kéo chuột", "Draw ellipses / circles. While drawing with the pen: hold Tab while dragging"));
            Add(2, "\uE7E6", Lang.T("Tô sáng", "Highlight"), key("DRAW_HIGHLIGHT_HOTKEY"), mark, AnnotMode.Highlight, 0, Lang.T("Tô sáng vùng", "Highlight an area"));
            Add(2, "", Lang.T("Chữ", "Text"), key("DRAW_TEXT_HOTKEY"), ink, AnnotMode.Text, 0,
                Lang.T("Bấm chỗ cần ghi rồi gõ chữ: Enter = xong, Shift+Enter = xuống dòng, Esc = huỷ. Bấm vào chữ đã ghi để sửa",
                    "Click where you want the text and type: Enter = done, Shift+Enter = new line, Esc = cancel. Click existing text to edit it"));
            Add(2, "", Lang.T("Làm mờ", "Blur"), key("DRAW_BLUR_HOTKEY"), white, AnnotMode.Blur, 0,
                Lang.T("Kéo chọn vùng cần che (mờ theo nội dung lúc vẽ)", "Drag over the area to hide (blurs what is there when you draw it)"));
            Add(2, "", Lang.T("Số", "Number"), key("DRAW_NUMBER_HOTKEY"), ink, AnnotMode.Number, 0,
                Lang.T("Bấm để đặt số 1, 2, 3... (số tiếp theo = số lớn nhất đang có + 1, xoá hết thì đếm lại)", "Click to place 1, 2, 3... (next = highest number + 1, restarts after Clear all)"));
            Add(3, "", "30 px", "", white, AnnotMode.None, 3, Lang.T("Màu và độ dày nét đang dùng. Bấm: đổi màu. R G B Y O P: chọn màu, Ctrl + lăn chuột: độ dày",
                "Current color and line width. Click: change color. R G B Y O P: pick a color, Ctrl + mouse wheel: width"));
            Add(4, "\uE711", Lang.T("Thôi vẽ", "Stop"), "Esc", white, AnnotMode.None, 2, Lang.T("Thôi vẽ, hình vẫn giữ trên màn hình", "Stop drawing, drawings stay on screen"));

            Add(4, "\uE897", "", "", white, AnnotMode.None, 4, "");

            int h = D(44);
            grip = new Rectangle(D(6), D(8), D(14), h - D(16));
            int maxW = workArea.Width - D(20);
            int hw = Math.Min(D(420), Helps.Max(t => TextRenderer.MeasureText(t, help).Width));
            // Màn hình hẹp / DPI cao: bỏ dòng gợi ý, rồi bỏ chữ phím tắt, rồi chỉ còn biểu tượng công cụ
            // (tên + phím vẫn có trong chú thích, nút ? có bảng phím đầy đủ) => nút Thôi vẽ luôn nằm trong màn hình
            int right = 0;
            for (int level = 0; level < 4; level++) {
                showKeys = level < 2;
                toolLabels = level < 3;
                right = PlaceItems(h);
                if (level == 0) { if (right + D(10) + D(300) + D(14) <= maxW) { helpX = right + D(10); break; } }
                else if (right + D(4) <= maxW) break;
            }
            Size = new Size(helpX >= 0 ? Math.Min(helpX + hw + D(14), maxW) : Math.Min(right + D(4), maxW), h);
            // Lần trước đã kéo thanh đi đâu thì hiện lại ở đó (nếu tay nắm vẫn còn nằm trên 1 màn hình)
            Point gripAt = at.HasValue ? new Point(at.Value.X + grip.X + grip.Width / 2, at.Value.Y + Height / 2) : Point.Empty;
            if (at.HasValue && Screen.AllScreens.Any(sc => sc.WorkingArea.Contains(gripAt))) Location = at.Value;
            else Location = new Point(workArea.X + (workArea.Width - Width) / 2, workArea.Bottom - Height - D(14));
        }

        // Đặt vị trí các nút theo cách hiện (có / không chữ phím, tên công cụ); trả về mép phải nút cuối
        int PlaceItems(int h) {
            seps.Clear();
            int x = grip.Right + D(4);
            for (int i = 0; i < items.Count; i++) {
                Item it = items[i];
                if (i > 0 && it.Group != items[i - 1].Group) { seps.Add(x + D(4)); x += D(10); }
                int w = D(10) + D(18) + (ShowLabel(it) ? D(6) + TextRenderer.MeasureText(it.Label, label).Width : 0)
                    + (ShowKey(it) ? D(6) + TextRenderer.MeasureText(it.Key, keyFont).Width + (it.Hold ? D(6) : 0) : 0) + D(10);
                it.Rect = new Rectangle(x, D(5), w, h - D(10));
                x += w + D(2);
            }
            return x;
        }

        bool ShowLabel(Item it) { return it.Label != "" && (toolLabels || it.Group != 2); }
        bool ShowKey(Item it) { return showKeys && it.Key != ""; }

        // Nút hình vẽ được bằng giữ phím: không gán phím tắt riêng => ghi phím giữ (dạng nút phím)
        void HoldItem(string glyph, string text, string hotkey, string hold, Color ink, AnnotMode m, string tipText) {
            Add(2, glyph, text, hotkey != "" ? hotkey : hold, ink, m, 0, tipText);
            items[items.Count - 1].Hold = hotkey == "";
        }

        void Add(int group, string glyph, string text, string key, Color ink, AnnotMode m, int act, string tipText) {
            Item it = new Item();
            it.Group = group; it.Glyph = glyph; it.Label = text; it.Key = key; it.Ink = ink; it.Mode = m; it.Act = act; it.Tip = tipText;
            items.Add(it);
        }

        // Gợi ý cuối thanh: đang vẽ / đang vẽ + đang chọn 1 hình / di chuyển
        // (tính theo ngôn ngữ hiện tại: đổi ngôn ngữ không cần mở lại app)
        static string[] Helps {
            get {
                return new string[] {
                    Lang.T("Kéo để vẽ · giữ Shift / Ctrl / Tab đổi hình · R G B Y O P đổi màu · Ctrl+Z hoàn tác", "Drag to draw · hold Shift / Ctrl / Tab to switch shape · R G B Y O P color · Ctrl+Z undo"),
                    Lang.T("Đang chọn hình · Delete: xoá · bấm chỗ trống: vẽ tiếp", "Drawing selected · Delete: remove · click empty space: keep drawing"),
                    Lang.T("Kéo hình để di chuyển · Delete: xoá hình", "Drag a drawing to move it · Delete: remove it"),
                    Lang.T("Bấm để gõ chữ · bấm chữ đã có để sửa", "Click to type · click existing text to edit it"),
                    Lang.T("Bấm để đặt số · kéo số đã đặt để dời", "Click to place a number · drag a number to move it") };
            }
        }

        // Bảng phím đầy đủ (chú thích khi rê chuột vào chỗ trống trên thanh)
        static string KeysHelp {
            get {
                return Lang.T("Đang vẽ:\n"
                    + "  Giữ Shift: đường thẳng · Ctrl: khung · Tab: elip · Ctrl+Shift: mũi tên (nút hình đó sáng lên)\n"
                    + "  R G B Y O P: đỏ / xanh lá / xanh dương / vàng / cam / hồng\n"
                    + "  Shift + R G B Y O P: bút tô sáng màu đó\n"
                    + "  Ctrl + lăn chuột hoặc Ctrl+↑ / ↓: độ dày nét, cỡ chữ\n"
                    + "  Ctrl+Z: bỏ hình vừa vẽ · E: xoá hết · W / K: bảng trắng / đen · Esc: thôi vẽ\n"
                    + "Kéo tay nắm / chỗ trống để dời thanh",
                    "While drawing:\n"
                    + "  Hold Shift: line · Ctrl: rectangle · Tab: ellipse · Ctrl+Shift: arrow\n"
                    + "  R G B Y O P: red / green / blue / yellow / orange / pink\n"
                    + "  Shift + R G B Y O P: highlighter pen in that color\n"
                    + "  Ctrl + mouse wheel or Ctrl+Up / Down: line width, text size\n"
                    + "  Ctrl+Z: undo last drawing · E: erase all · W / K: whiteboard / blackboard · Esc: stop drawing\n"
                    + "Drag the grip / empty space to move the toolbar");
            }
        }

        string HelpNow {
            get {
                if (owner.Mode == AnnotMode.Move) return Helps[2];
                if (owner.Selected != null) return Helps[1];
                return Helps[owner.Mode == AnnotMode.Text ? 3 : owner.Mode == AnnotMode.Number ? 4 : 0];
            }
        }

        int D(int v) { return (int)Math.Round(v * dpi); }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams {
            get {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 | 0x80; // NOACTIVATE (bấm không lấy focus của app đang vẽ lên) | TOOLWINDOW
                return cp;
            }
        }

        protected override void WndProc(ref Message m) {
            if (m.Msg == 0x21) { m.Result = (IntPtr)3; return; } // WM_MOUSEACTIVATE => MA_NOACTIVATE
            base.WndProc(ref m);
        }

        protected override void OnHandleCreated(EventArgs e) {
            base.OnHandleCreated(e);
            Win.ExcludeFromCapture(Handle);
            using (GraphicsPath p = Ui.Round(new Rectangle(0, 0, Width, Height), D(10))) Region = new Region(p);
            holdTimer.Interval = 50;
            holdTimer.Tick += delegate {
                AnnotMode h = owner.HeldMode;
                if (h != held) { held = h; Invalidate(); }
            };
            holdTimer.Start();
        }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            // Tay nắm 6 chấm: kéo để dời thanh
            float dot = Math.Max(2, D(3));
            int gx = grip.X + grip.Width / 2, gy = grip.Y + grip.Height / 2;
            using (SolidBrush b = new SolidBrush(dragging ? Color.FromArgb(200, 200, 210) : Color.FromArgb(120, 120, 132)))
                for (int r = -1; r <= 1; r++)
                    for (int c = -1; c <= 1; c += 2)
                        g.FillEllipse(b, gx + c * D(3) - dot / 2, gy + r * D(6) - dot / 2, dot, dot);
            int ip = D(18);
            for (int i = 0; i < items.Count; i++) {
                Item it = items[i];
                bool on = it.Act == 0 && it.Mode == owner.Mode;
                bool hold = !on && it.Act == 0 && held != AnnotMode.None && it.Mode == held; // đang giữ phím của hình này
                if (on || hold || i == hot) {
                    using (GraphicsPath p = Ui.Round(it.Rect, D(6))) {
                        using (SolidBrush b = new SolidBrush(on ? Ui.Accent : hold ? Color.FromArgb(120, Ui.Accent) : Color.FromArgb(62, 62, 72))) g.FillPath(b, p);
                        if (hold) using (Pen pen = new Pen(Ui.Accent, Math.Max(1, D(2)))) g.DrawPath(pen, p);
                    }
                }
                int x = it.Rect.X + D(10);
                if (it.Act == 3) {
                    // Ô màu: tròn màu đang dùng (bút tô sáng: nửa trong) + độ dày
                    Color c = owner.CurrentColor;
                    int d = ip;
                    Rectangle sw = new Rectangle(x, it.Rect.Y + (it.Rect.Height - d) / 2, d, d);
                    using (SolidBrush b = new SolidBrush(owner.HighlighterPen ? Color.FromArgb(150, c) : c)) g.FillEllipse(b, sw);
                    using (Pen pen = new Pen(Color.FromArgb(200, 255, 255, 255), Math.Max(1, D(1)))) g.DrawEllipse(pen, sw);
                    TextRenderer.DrawText(g, owner.Thick + " px", label, new Rectangle(x + d + D(6), it.Rect.Y, it.Rect.Right - x - d - D(6), it.Rect.Height), Color.White,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                    continue;
                }
                using (Bitmap icon = Ui.Glyph(it.Glyph, on ? Color.White : it.Ink, ip)) g.DrawImage(icon, x, it.Rect.Y + (it.Rect.Height - ip) / 2, ip, ip);
                x += ip;
                if (ShowLabel(it)) {
                    x += D(6);
                    int lw = TextRenderer.MeasureText(g, it.Label, label).Width;
                    TextRenderer.DrawText(g, it.Label, label, new Rectangle(x, it.Rect.Y, lw + D(2), it.Rect.Height), Color.White,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                    x += lw;
                }
                if (ShowKey(it)) {
                    x += D(6);
                    Color kc = on || hold ? Color.FromArgb(220, 235, 255) : Color.FromArgb(150, 150, 160);
                    if (it.Hold) {
                        // Phím giữ: vẽ như 1 nút phím trên bàn phím (khác phím tắt bấm 1 lần)
                        Size ks = TextRenderer.MeasureText(it.Key, keyFont);
                        Rectangle kr = new Rectangle(x, it.Rect.Y + (it.Rect.Height - ks.Height - D(4)) / 2, ks.Width + D(6), ks.Height + D(4));
                        using (GraphicsPath p = Ui.Round(kr, D(4)))
                        using (Pen pen = new Pen(on || hold ? Color.FromArgb(200, 225, 255) : Color.FromArgb(105, 105, 118))) g.DrawPath(pen, p);
                        TextRenderer.DrawText(g, it.Key, keyFont, kr, kc, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                    } else
                        TextRenderer.DrawText(g, it.Key, keyFont, new Rectangle(x, it.Rect.Y, it.Rect.Right - x, it.Rect.Height), kc, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                }
            }
            using (Pen p = new Pen(Color.FromArgb(80, 80, 90)))
                foreach (int sx in seps) g.DrawLine(p, sx, D(10), sx, Height - D(10));
            if (helpX >= 0)
                TextRenderer.DrawText(g, HelpNow, help, new Rectangle(helpX, 0, Width - helpX - D(8), Height), Color.FromArgb(170, 170, 180),
                    TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        int HitItem(Point client) { return items.FindIndex(x => x.Rect.Contains(client)); }

        void SetHot(int h) {
            if (h == hot) return;
            hot = h;
            tip.SetToolTip(this, h < 0 || items[h].Act == 4 ? KeysHelp : items[h].Act == 3 ? items[h].Tip : items[h].Label + (items[h].Key == "" ? "" : "  (" + items[h].Key + ")") + "\n" + items[h].Tip);
            Invalidate();
        }

        public Cursor CursorAt(Point screen) {
            return !dragging && HitItem(PointToClient(screen)) >= 0 ? Cursors.Hand : Cursors.SizeAll;
        }

        public void PointerDown(Point screen) {
            pressed = true;
            dragging = false;
            pressAt = screen;
            pressItem = HitItem(PointToClient(screen));
            dragOffset = new Point(screen.X - Left, screen.Y - Top);
        }

        public void PointerMove(Point screen) {
            if (!pressed) { SetHot(HitItem(PointToClient(screen))); return; }
            if (pressItem >= 0) return; // bấm trên nút: nhả chuột ra mới tính
            if (!dragging && Math.Abs(screen.X - pressAt.X) + Math.Abs(screen.Y - pressAt.Y) > D(3)) { dragging = true; Invalidate(); }
            if (dragging) MoveTo(new Point(screen.X - dragOffset.X, screen.Y - dragOffset.Y));
        }

        public void PointerUp(Point screen) {
            if (!pressed) return;
            pressed = false;
            if (dragging) { dragging = false; owner.BarMoved(Location); Invalidate(); return; }
            int h = HitItem(PointToClient(screen));
            if (h < 0 || h != pressItem) return;
            Item it = items[h];
            // Bấm xong thanh có thể đóng luôn (thôi vẽ / xoá hết) => làm sau khi xử lý xong sự kiện chuột
            BeginInvoke((Action)delegate {
                if (it.Act == 1) owner.Clear();
                else if (it.Act == 2) owner.SetMode(AnnotMode.None);
                else if (it.Act == 3) owner.CycleColor();
                else if (it.Act == 4) { } // nút ?: chỉ để rê chuột xem bảng phím
                else owner.SetMode(it.Mode);
            });
        }

        public void PointerCancel() {
            if (!pressed) return;
            pressed = false;
            if (dragging) { dragging = false; owner.BarMoved(Location); Invalidate(); }
        }

        public void PointerLeave() {
            if (!pressed) SetHot(-1);
        }

        // Không cho kéo mất thanh ra ngoài các màn hình
        void MoveTo(Point p) {
            Rectangle v = SystemInformation.VirtualScreen;
            p.X = Math.Max(v.Left - Width + D(60), Math.Min(v.Right - D(60), p.X));
            p.Y = Math.Max(v.Top, Math.Min(v.Bottom - Height, p.Y));
            Location = p;
        }

        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left) PointerDown(PointToScreen(e.Location));
        }

        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);
            Point p = PointToScreen(e.Location);
            PointerMove(p);
            Cursor c = CursorAt(p);
            if (Cursor != c) Cursor = c;
        }

        protected override void OnMouseUp(MouseEventArgs e) {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left) PointerUp(PointToScreen(e.Location));
        }

        protected override void OnMouseLeave(EventArgs e) {
            base.OnMouseLeave(e);
            PointerLeave();
        }

        protected override void OnMouseCaptureChanged(EventArgs e) {
            base.OnMouseCaptureChanged(e);
            if (!Capture) PointerCancel();
        }

        protected override void OnFormClosed(FormClosedEventArgs e) {
            holdTimer.Dispose();
            tip.Dispose();
            label.Dispose(); keyFont.Dispose(); help.Dispose();
            base.OnFormClosed(e);
        }
    }

    public partial class Tool {
        Annotator annot;

        public Annotator Annot {
            get { if (annot == null) annot = new Annotator(this); return annot; }
        }

        void DisposeAnnot() {
            if (annot != null) { annot.Dispose(); annot = null; }
        }
    }
}
