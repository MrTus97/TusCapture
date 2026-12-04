using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace TusCapture {

    // Điểm vào của TusCapture.exe (bản build / bản trên Store). Chạy từ mã nguồn thì TusCapture.ps1 làm việc tương tự.
    public static class Program {
        // Mở app lần 2 => báo cho cửa sổ đang chạy hiện lên rồi thoát (2 bản cùng chạy sẽ tranh nhau phím tắt)
        public static readonly int ShowMessage = RegisterWindowMessage("TusCapture.ShowMainWindow");

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int RegisterWindowMessage(string name);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr w, IntPtr l);

        [STAThread]
        public static int Main(string[] args) {
            bool first;
            using (System.Threading.Mutex single = new System.Threading.Mutex(true, "Local\\TusCapture.SingleInstance", out first)) {
                if (!first) {
                    PostMessage((IntPtr)0xFFFF, ShowMessage, IntPtr.Zero, IntPtr.Zero); // HWND_BROADCAST
                    return 0;
                }
                Application.ThreadException += delegate(object s, System.Threading.ThreadExceptionEventArgs e) { Crash(e.Exception, false); };
                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { Crash(e.ExceptionObject as Exception, true); };

                string env = AppInfo.Init(AppDomain.CurrentDomain.BaseDirectory, null);
                // Toạ độ tính theo pixel thật, không bị ảnh hưởng bởi DPI scaling (125%, 150%...)
                Editor.SetProcessDPIAware();
                Application.EnableVisualStyles();
                Tool tool = new Tool(env, AppInfo.DataDir);
                try { Editor.RunApp(tool); } // đổi ngôn ngữ => thay cửa sổ chính, không thoát app
                finally { tool.Dispose(); }
                GC.KeepAlive(single);
            }
            return 0;
        }

        // Lỗi không lường trước: ghi crash.log trong thư mục dữ liệu và báo cho người dùng thay vì hộp lỗi .NET khó hiểu
        static void Crash(Exception ex, bool fatal) {
            string log = "";
            try {
                log = Path.Combine(AppInfo.DataDir != "" ? AppInfo.DataDir : AppInfo.TempDir, "crash.log");
                Directory.CreateDirectory(Path.GetDirectoryName(log));
                File.AppendAllText(log, "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + AppInfo.Name + " " + AppInfo.Version
                    + "\r\n" + ex + "\r\n\r\n", new UTF8Encoding(false));
            } catch { }
            try {
                MessageBox.Show(Lang.T("Đã xảy ra lỗi không mong muốn", "An unexpected error occurred") + ":\n\n"
                    + (ex == null ? "?" : ex.Message) + (log == "" ? "" : "\n\n" + Lang.T("Chi tiết đã ghi vào", "Details were saved to") + ":\n" + log)
                    + (fatal ? "\n\n" + Lang.T("Ứng dụng sẽ đóng.", "The app will close.") : ""),
                    AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
            } catch { }
        }
    }
}
