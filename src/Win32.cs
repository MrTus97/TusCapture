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

    public class HotkeyEventArgs : EventArgs {
        public int Id;
        public HotkeyEventArgs(int id) { Id = id; }
    }
    // Cửa sổ ẩn chỉ để nhận WM_HOTKEY
    public class HotkeyHost : NativeWindow, IDisposable {
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mod, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        public event EventHandler<HotkeyEventArgs> Pressed;
        readonly List<int> ids = new List<int>();

        public HotkeyHost() { CreateHandle(new CreateParams()); }

        public bool Register(int id, uint mod, uint vk) {
            // 0x4000 = MOD_NOREPEAT: giữ phím không bị chụp liên tục
            if (!RegisterHotKey(Handle, id, mod | 0x4000, vk)) return false;
            ids.Add(id);
            return true;
        }

        public void Unregister(int id) {
            if (ids.Remove(id)) UnregisterHotKey(Handle, id);
        }

        public void UnregisterAll() {
            foreach (int id in ids) UnregisterHotKey(Handle, id);
            ids.Clear();
        }

        protected override void WndProc(ref Message m) {
            if (m.Msg == 0x0312 && Pressed != null) Pressed(this, new HotkeyEventArgs(m.WParam.ToInt32()));
            base.WndProc(ref m);
        }

        public void Dispose() {
            UnregisterAll();
            DestroyHandle();
        }
    }
    public static class Win {
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);

        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT r, int size);

        // Phần nhìn thấy của cửa sổ đang ở phía trước (bỏ viền trong suốt ~7px của Win10/11)
        public static Rectangle ForegroundRect() {
            IntPtr h = GetForegroundWindow();
            if (h == IntPtr.Zero) return Rectangle.Empty;
            RECT r;
            if (DwmGetWindowAttribute(h, 9, out r, Marshal.SizeOf(typeof(RECT))) != 0) GetWindowRect(h, out r); // DWMWA_EXTENDED_FRAME_BOUNDS
            return Rectangle.FromLTRB(r.L, r.T, r.R, r.B);
        }

        // Tiêu đề các cửa sổ đang mở (trừ cửa sổ của tool) - để chọn mẫu cho bước "Mở cửa sổ"
        public static List<string> WindowTitles() {
            List<string> l = new List<string>();
            uint me = (uint)Process.GetCurrentProcess().Id;
            StringBuilder sb = new StringBuilder(512);
            EnumWindows(delegate(IntPtr h, IntPtr p) {
                if (!IsWindowVisible(h)) return true;
                uint pid;
                GetWindowPid(h, out pid);
                if (pid == me) return true;
                sb.Length = 0;
                if (GetWindowText(h, sb, sb.Capacity) > 0 && !l.Contains(sb.ToString())) l.Add(sb.ToString());
                return true;
            }, IntPtr.Zero);
            return l;
        }

        // Đang thu nhỏ hoặc bị cửa sổ khác che => phóng to lên trước; đang hiện ở trước => thu nhỏ
        public static void Toggle(Form f) {
            IntPtr fg = GetForegroundWindow();
            bool front = fg == f.Handle || f.OwnedForms.Any(o => o.Visible && o.Handle == fg);
            if (f.WindowState != FormWindowState.Minimized && front) f.WindowState = FormWindowState.Minimized;
            else BringToFront(f);
        }

        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);

        static void Key(byte vk, bool up) { keybd_event(vk, 0, up ? 2u : 0u, UIntPtr.Zero); }

        // 0xE8 = phím không gán chức năng: chen vào giữa Alt down/up để Alt không mở menu
        public static void MaskMenuKey() { Key(0xE8, false); Key(0xE8, true); }

        // Chờ người dùng nhả Ctrl/Alt/Shift/Win của phím tắt, nếu không Ctrl+V sẽ thành Ctrl+Alt+V (Paste Special)
        public static void WaitModifiersUp(int timeoutMs) {
            int[] keys = { 0x10, 0x11, 0x12, 0x5B, 0x5C };
            DateTime end = DateTime.Now.AddMilliseconds(timeoutMs);
            while (DateTime.Now < end) {
                if (!keys.Any(k => (GetAsyncKeyState(k) & 0x8000) != 0)) return;
                System.Threading.Thread.Sleep(15);
            }
        }

        public static void SendCtrlV() {
            Key(0x11, false); Key(0x56, false); Key(0x56, true); Key(0x11, true);
        }

        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr pid);
        [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool attach);
        [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr h);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();

        // Windows chặn app khác giành foreground => gắn tạm vào luồng của cửa sổ đang foreground rồi mới đưa lên
        public static void ForceForeground(IntPtr h) {
            if (IsIconic(h)) ShowWindow(h, 9); // SW_RESTORE
            uint me = GetCurrentThreadId(), fg = GetWindowThreadProcessId(GetForegroundWindow(), IntPtr.Zero);
            bool attached = fg != 0 && fg != me && AttachThreadInput(me, fg, true);
            BringWindowToTop(h);
            SetForegroundWindow(h);
            if (attached) AttachThreadInput(me, fg, false);
        }

        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll", EntryPoint = "GetWindowThreadProcessId")] static extern uint GetWindowPid(IntPtr h, out uint pid);

        // Đưa lên trước cửa sổ đầu tiên (theo thứ tự đang xếp trên màn hình) có tiêu đề khớp mẫu.
        // Mẫu có * / ? => so khớp cả tiêu đề (vd: "EVD_*" khớp "EVD_abc.xlsx - Excel"); không có => chỉ cần chứa chuỗi đó.
        // Trả về tiêu đề cửa sổ đã mở, null nếu không thấy
        public static string ActivateByTitle(string pattern) {
            string p = pattern.Trim();
            Regex re = p.IndexOfAny(new char[] { '*', '?' }) >= 0
                ? new Regex("^" + Regex.Escape(p).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase)
                : new Regex(Regex.Escape(p), RegexOptions.IgnoreCase);
            uint me = (uint)Process.GetCurrentProcess().Id;
            IntPtr found = IntPtr.Zero;
            string title = null;
            StringBuilder sb = new StringBuilder(512);
            EnumWindows(delegate(IntPtr h, IntPtr l) {
                if (!IsWindowVisible(h)) return true;
                uint pid;
                GetWindowPid(h, out pid);
                if (pid == me) return true; // bỏ qua cửa sổ của chính tool
                sb.Length = 0;
                if (GetWindowText(h, sb, sb.Capacity) <= 0) return true;
                string t = sb.ToString();
                if (!re.IsMatch(t)) return true;
                found = h;
                title = t;
                return false;
            }, IntPtr.Zero);
            if (found == IntPtr.Zero) return null;
            ForceForeground(found);
            return title;
        }

        [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr h, uint affinity);

        // Cửa sổ vẫn hiện trên màn hình nhưng không bị quay / chụp (WDA_EXCLUDEFROMCAPTURE, Windows 10 2004 trở lên)
        public static void ExcludeFromCapture(IntPtr h) {
            try { SetWindowDisplayAffinity(h, 0x11); } catch { }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool SetProp(IntPtr h, string name, IntPtr data);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr RemoveProp(IntPtr h, string name);

        // Cửa sổ phủ kín 1 màn hình + luôn nằm trên (lớp vẽ lên màn hình...) => Windows tưởng là app toàn màn hình,
        // bỏ "luôn nằm trên" của taskbar => taskbar bị các cửa sổ khác che mất. NonRudeHWND: Explorer bỏ qua cửa sổ này.
        // Gọi khi vừa tạo handle (trước khi hiện), gỡ bằng AllowFullscreen trước khi huỷ cửa sổ.
        public static void NotFullscreen(IntPtr h) {
            try { SetProp(h, "NonRudeHWND", new IntPtr(1)); } catch { }
        }

        public static void AllowFullscreen(IntPtr h) {
            try { RemoveProp(h, "NonRudeHWND"); } catch { }
        }

        public static void BringToFront(Form f) {
            if (f.WindowState == FormWindowState.Minimized) f.WindowState = FormWindowState.Maximized;
            f.Show();
            ForceForeground(f.Handle);
            f.Activate();
        }
    }

    // Màn hình (DXGI output) cho ffmpeg ddagrab. ddagrab đánh số theo các output của card đồ hoạ mặc định (adapter 0),
    // thứ tự này có thể khác Screen.AllScreens nên phải tự hỏi DXGI
    public static class Dxgi {
        [ComImport, Guid("7b7166ec-21c7-44ae-b21a-c9ae321ae369"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDXGIFactory {
            void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent(); // IDXGIObject
            [PreserveSig] int EnumAdapters(uint index, out IDXGIAdapter adapter);
        }

        [ComImport, Guid("2411e7e1-12ac-4ccf-bd14-9798e8534dc0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDXGIAdapter {
            void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
            [PreserveSig] int EnumOutputs(uint index, out IDXGIOutput output);
        }

        [ComImport, Guid("ae02eedb-c735-4690-8d52-5a8dc20213aa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDXGIOutput {
            void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
            [PreserveSig] int GetDesc(out OutputDesc desc);
        }

        // DXGI_OUTPUT_DESC
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct OutputDesc {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            public int Left, Top, Right, Bottom;
            public int Attached;
            public int Rotation; // 0 = không rõ, 1 = không xoay
            public IntPtr Monitor;
        }

        [DllImport("dxgi.dll")] static extern int CreateDXGIFactory(ref Guid riid, out IDXGIFactory factory);

        // output_idx của màn hình chứa trọn vùng r (bounds = toạ độ màn hình đó). -1 = không dùng ddagrab được:
        // vùng nằm trên 2 màn hình, màn hình xoay, toạ độ bị Windows co giãn theo DPI, hoặc có màn hình nối với card đồ hoạ khác
        // (ffmpeg có thể chọn card khác => quay nhầm màn hình; chỉ khi mọi màn hình chung 1 card thì số thứ tự mới chắc đúng)
        public static int OutputFor(Rectangle r, out Rectangle bounds) {
            bounds = Rectangle.Empty;
            IDXGIFactory f = null;
            IDXGIAdapter a = null;
            try {
                Guid g = typeof(IDXGIFactory).GUID;
                if (CreateDXGIFactory(ref g, out f) != 0 || f == null) return -1;
                if (f.EnumAdapters(0, out a) != 0 || a == null) return -1;
                List<OutputDesc> outs = new List<OutputDesc>();
                for (uint i = 0; i < 16; i++) {
                    IDXGIOutput o;
                    if (a.EnumOutputs(i, out o) != 0 || o == null) break;
                    try {
                        OutputDesc d;
                        if (o.GetDesc(out d) != 0) return -1;
                        outs.Add(d);
                    } finally { Marshal.ReleaseComObject(o); }
                }
                Screen[] all = Screen.AllScreens;
                if (outs.Count(x => x.Attached != 0) != all.Length) return -1;
                for (int i = 0; i < outs.Count; i++) {
                    OutputDesc d = outs[i];
                    Rectangle b = Rectangle.FromLTRB(d.Left, d.Top, d.Right, d.Bottom);
                    if (d.Attached == 0 || !b.Contains(r)) continue;
                    if (d.Rotation > 1) return -1;
                    string name = d.DeviceName;
                    Screen sc = all.FirstOrDefault(s => string.Equals(s.DeviceName, name, StringComparison.OrdinalIgnoreCase));
                    if (sc == null || sc.Bounds != b) return -1;
                    bounds = b;
                    return i;
                }
            } catch {
            } finally {
                if (a != null) Marshal.ReleaseComObject(a);
                if (f != null) Marshal.ReleaseComObject(f);
            }
            return -1;
        }
    }
}
