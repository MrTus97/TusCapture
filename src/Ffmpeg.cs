using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace TusCapture {

    // ffmpeg: tìm file exe, chạy lệnh, đọc thông tin video
    public static class Ffmpeg {
        public class Info {
            public double Duration, Fps;
            public double Start;        // mốc thời gian đầu file (giây), "start:" của ffmpeg -i
            public bool HasAudio;
            public int Width, Height;
            public string Codec = "";   // vd h264, hevc (dùng để biết có lưu nhanh kiểu cắt thông minh được không)
        }

        // Số thập phân luôn dùng dấu chấm (máy để định dạng Việt Nam dùng dấu phẩy => ffmpeg hiểu sai)
        public static string F(double v) { return v.ToString("0.###", CultureInfo.InvariantCulture); }
        public static string Q(string p) { return "\"" + p + "\""; }

        // FFMPEG_EXE trong .env -> ffmpeg kèm theo app (bản Store) -> thư mục tool -> PATH -> nơi winget cài
        public static string Find(Env env, string baseDir) {
            List<string> c = new List<string>();
            if (env != null) {
                string p = env.Get("FFMPEG_EXE", "");
                if (p != "") c.Add(env.FullPath(p));
            }
            if (AppInfo.AppDir != "") c.Add(Path.Combine(AppInfo.AppDir, @"ffmpeg\ffmpeg.exe"));
            c.Add(Path.Combine(baseDir, @"ffmpeg\bin\ffmpeg.exe"));
            c.Add(Path.Combine(baseDir, @"ffmpeg\ffmpeg.exe"));
            c.Add(Path.Combine(baseDir, "ffmpeg.exe"));
            foreach (string d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')) {
                string t = d.Trim().Trim('"');
                if (t == "") continue;
                try { c.Add(Path.Combine(Environment.ExpandEnvironmentVariables(t), "ffmpeg.exe")); } catch { }
            }
            string la = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            c.Add(Path.Combine(la, @"Microsoft\WinGet\Links\ffmpeg.exe"));
            foreach (string f in c) {
                try { if (File.Exists(f)) return f; } catch { }
            }
            // winget cài bản portable vào Packages\Gyan.FFmpeg_...\ffmpeg-x.y-full_build\bin\ffmpeg.exe
            try {
                foreach (string root in new string[] { Path.Combine(la, @"Microsoft\WinGet\Packages"),
                        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"WinGet\Packages") }) {
                    if (!Directory.Exists(root)) continue;
                    foreach (string d in Directory.GetDirectories(root, "*FFmpeg*"))
                        foreach (string f in Directory.GetFiles(d, "ffmpeg.exe", SearchOption.AllDirectories)) return f;
                }
            } catch { }
            return null;
        }

        // Bộ mã hoá H.264 theo bản ffmpeg đang dùng:
        //  - libx264 (bản GPL, vd Gyan / winget): nét nhất
        //  - h264_mf: bộ mã hoá có sẵn của Windows (Media Foundation) - bản LGPL kèm theo app trên Store không có libx264
        //  - mpeg4: dự phòng (Windows bản N không có Media Foundation)
        // fast = true khi quay màn hình (ít tốn CPU), false khi lưu video đã sửa (nét hơn)
        static readonly Dictionary<string, string> encoders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static string H264Args(string exe, bool fast) {
            string enc;
            lock (encoders) {
                if (!encoders.TryGetValue(exe, out enc)) {
                    string list = Listing(exe, "-encoders");
                    enc = Regex.IsMatch(list, @"\slibx264\s") ? "libx264" : Regex.IsMatch(list, @"\sh264_mf\s") && MfWorks(exe) ? "h264_mf" : "mpeg4";
                    encoders[exe] = enc;
                }
            }
            if (enc == "libx264") return fast ? "-c:v libx264 -preset ultrafast -crf 23 -pix_fmt yuv420p" : "-c:v libx264 -preset veryfast -crf 20 -pix_fmt yuv420p";
            if (enc == "h264_mf") return "-c:v h264_mf -rate_control quality -quality " + (fast ? "75" : "85") + " -pix_fmt nv12";
            return "-c:v mpeg4 -q:v " + (fast ? "4" : "2") + " -pix_fmt yuv420p";
        }

        // ffmpeg có filter ddagrab (Desktop Duplication, từ ffmpeg 6.0) không
        static readonly Dictionary<string, bool> ddagrab = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        public static bool HasDdagrab(string exe) {
            bool ok;
            lock (ddagrab) {
                if (!ddagrab.TryGetValue(exe, out ok)) {
                    ok = Regex.IsMatch(Listing(exe, "-filters"), @"\sddagrab\s");
                    ddagrab[exe] = ok;
                }
            }
            return ok;
        }

        // Dò sẵn ở luồng nền bộ mã hoá H.264 (H264Args) + ddagrab (HasDdagrab) của exe => lúc bắt đầu quay đã có kết quả,
        // không phải chạy "ffmpeg -filters / -encoders" trên luồng giao diện ngay sau khi đếm ngược xong.
        // Lần chạy ffmpeg đầu tiên (mới bật máy, exe ~200 MB, Defender quét) có thể mất vài giây => chạy sớm cũng làm "nóng" exe cho lần quay
        static readonly Dictionary<string, System.Threading.Thread> probes = new Dictionary<string, System.Threading.Thread>(StringComparer.OrdinalIgnoreCase);

        public static void WarmUp(string exe) {
            if (string.IsNullOrEmpty(exe)) return;
            lock (probes) {
                if (probes.ContainsKey(exe)) return;
                System.Threading.Thread t = new System.Threading.Thread(delegate() {
                    try { HasDdagrab(exe); H264Args(exe, true); } catch { }
                });
                t.IsBackground = true;
                probes[exe] = t;
                t.Start();
            }
        }

        // false = đang dò dở ở luồng nền (gọi H264Args / HasDdagrab lúc này sẽ phải chờ). Chưa từng WarmUp => true (tự dò như cũ)
        public static bool Probed(string exe) {
            System.Threading.Thread t;
            lock (probes) return string.IsNullOrEmpty(exe) || !probes.TryGetValue(exe, out t) || !t.IsAlive;
        }

        // "-encoders" / "-filters" in danh sách ra stdout (Run chỉ gom stderr)
        static string Listing(string exe, string what) {
            try {
                using (Process p = new Process()) {
                    p.StartInfo = Psi(exe, "-hide_banner " + what);
                    p.Start();
                    p.BeginErrorReadLine();
                    string o = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(15000);
                    return o;
                }
            } catch { return ""; }
        }

        // Thử mã hoá 1 khung hình bằng h264_mf (Windows bản N / thiếu Media Feature Pack thì lỗi)
        static bool MfWorks(string exe) {
            string log;
            try { return Run(exe, "-hide_banner -loglevel error -f lavfi -i color=c=black:s=64x64:d=0.2 -frames:v 1 -c:v h264_mf -pix_fmt nv12 -f null -", 15000, out log) == 0; }
            catch { return false; }
        }

        public static ProcessStartInfo Psi(string exe, string args) {
            ProcessStartInfo si = new ProcessStartInfo(exe, args);
            si.UseShellExecute = false;
            si.CreateNoWindow = true;
            si.RedirectStandardError = true;
            si.RedirectStandardOutput = true;
            si.StandardErrorEncoding = Encoding.UTF8;
            si.StandardOutputEncoding = Encoding.UTF8;
            return si;
        }

        // Chạy và chờ xong; log = toàn bộ stderr. Trả về exit code (-1 = quá thời gian)
        public static int Run(string exe, string args, int timeoutMs, out string log) {
            StringBuilder sb = new StringBuilder();
            int code;
            using (Process p = new Process()) {
                p.StartInfo = Psi(exe, args);
                p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                p.OutputDataReceived += delegate { };
                p.Start();
                ChildJob.Add(p);
                p.BeginErrorReadLine();
                p.BeginOutputReadLine();
                if (p.WaitForExit(timeoutMs)) {
                    p.WaitForExit(); // đợi đọc hết output
                    code = p.ExitCode;
                } else {
                    try { p.Kill(); } catch { }
                    p.WaitForExit(2000);
                    code = -1;
                }
            }
            lock (sb) log = sb.ToString();
            return code;
        }

        // Dòng lỗi cuối cùng của ffmpeg (để hiện cho người dùng)
        public static string LastLine(string log) {
            string[] l = (log ?? "").Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            return l.Length == 0 ? "" : l[l.Length - 1].Trim();
        }

        // Thời lượng, kích thước, fps (đọc từ "ffmpeg -i")
        public static Info Probe(string exe, string file) {
            string log;
            Run(exe, "-hide_banner -i " + Q(file), 20000, out log);
            Info i = new Info();
            Match m = Regex.Match(log, @"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)");
            if (m.Success)
                i.Duration = int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60
                    + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            m = Regex.Match(log, @"Duration:[^\n]*?start:\s*(-?[\d.]+)");
            double st;
            if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out st)) i.Start = st;
            i.HasAudio = Regex.IsMatch(log, @"Stream #\d+:\d+.*?: Audio:");
            m = Regex.Match(log, @"Video:\s*(\w+)");
            if (m.Success) i.Codec = m.Groups[1].Value;
            m = Regex.Match(log, @"Video:.*?,\s*(\d{2,5})x(\d{2,5})[\s,\[]");
            if (m.Success) { i.Width = int.Parse(m.Groups[1].Value); i.Height = int.Parse(m.Groups[2].Value); }
            m = Regex.Match(log, @"Video:.*?([\d.]+) fps");
            if (!m.Success) m = Regex.Match(log, @"Video:.*?([\d.]+) tbr");
            double fps;
            if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out fps)) i.Fps = fps;
            return i;
        }

        // Đường dẫn gọn để ghi vào .env (C:\Users\x\AppData\Local\... -> %LOCALAPPDATA%\...)
        public static string Portable(string path) {
            string la = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (path.StartsWith(la + "\\", StringComparison.OrdinalIgnoreCase)) return "%LOCALAPPDATA%" + path.Substring(la.Length);
            return path;
        }

        public static bool HasWinget() {
            string la = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (File.Exists(Path.Combine(la, @"Microsoft\WindowsApps\winget.exe"))) return true;
            foreach (string d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')) {
                try { if (d.Trim() != "" && File.Exists(Path.Combine(d.Trim(), "winget.exe"))) return true; } catch { }
            }
            return false;
        }
    }

    // ffmpeg chạy nền: báo tiến độ (số giây video đã xử lý) và kết quả về luồng giao diện
    public class FfJob {
        Process proc;
        volatile bool cancelled;
        public bool Cancelled { get { return cancelled; } }

        public void Cancel() {
            cancelled = true;
            try { if (proc != null && !proc.HasExited) proc.Kill(); } catch { }
        }

        // args nên có "-progress pipe:1 -nostats" nếu cần tiến độ
        public static FfJob Start(string exe, string args, Action<double> progress, Action<int, string> done) {
            System.Threading.SynchronizationContext ui = System.Threading.SynchronizationContext.Current;
            FfJob j = new FfJob();
            System.Threading.Thread t = new System.Threading.Thread(delegate() {
                StringBuilder err = new StringBuilder();
                int code = -1;
                try {
                    using (Process p = new Process()) {
                        p.StartInfo = Ffmpeg.Psi(exe, args);
                        p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) lock (err) err.AppendLine(e.Data); };
                        p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e) {
                            if (e.Data == null || progress == null) return;
                            Match m = Regex.Match(e.Data, @"^out_time_(?:us|ms)=(\d+)");
                            if (!m.Success) return;
                            double sec = long.Parse(m.Groups[1].Value) / 1000000.0;
                            if (ui != null) ui.Post(delegate { progress(sec); }, null);
                        };
                        p.Start();
                        j.proc = p;
                        ChildJob.Add(p);
                        p.BeginErrorReadLine();
                        p.BeginOutputReadLine();
                        if (j.cancelled) { try { p.Kill(); } catch { } }
                        p.WaitForExit();
                        code = p.ExitCode;
                    }
                } catch (Exception ex) { lock (err) err.AppendLine(ex.Message); }
                string log;
                lock (err) log = err.ToString();
                if (ui != null) ui.Post(delegate { done(code, log); }, null);
                else done(code, log);
            });
            t.IsBackground = true;
            t.Start();
            return j;
        }
    }

    // Gắn tiến trình ffmpeg vào 1 Job: tool tắt (kể cả bị kill) thì ffmpeg tắt theo, không chạy ngầm mãi
    public static class ChildJob {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr attr, string name);
        [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr job, int cls, IntPtr info, uint len);
        [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr proc);

        [StructLayout(LayoutKind.Sequential)]
        struct BasicLimit {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct IoCounters { public ulong R, W, O, RB, WB, OB; }
        [StructLayout(LayoutKind.Sequential)]
        struct ExtLimit {
            public BasicLimit Basic;
            public IoCounters Io;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        static IntPtr job;

        public static void Add(Process p) {
            try {
                if (job == IntPtr.Zero) {
                    IntPtr j = CreateJobObject(IntPtr.Zero, null);
                    if (j == IntPtr.Zero) return;
                    ExtLimit e = new ExtLimit();
                    e.Basic.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                    int len = Marshal.SizeOf(typeof(ExtLimit));
                    IntPtr ptr = Marshal.AllocHGlobal(len);
                    try {
                        Marshal.StructureToPtr(e, ptr, false);
                        SetInformationJobObject(j, 9, ptr, (uint)len); // JobObjectExtendedLimitInformation
                    } finally { Marshal.FreeHGlobal(ptr); }
                    job = j;
                }
                AssignProcessToJobObject(job, p.Handle);
            } catch { }
        }
    }

    // Ảnh thu nhỏ của file video lấy từ Windows (giống Explorer), không cần ffmpeg
    public static class ShellThumb {
        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory {
            [PreserveSig] int GetImage(Size2 size, int flags, out IntPtr phbm);
        }
        [StructLayout(LayoutKind.Sequential)] struct Size2 { public int cx, cy; }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);

        public static Bitmap Get(string path, int w, int h) {
            IShellItemImageFactory f = null;
            try {
                Guid iid = typeof(IShellItemImageFactory).GUID;
                if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out f) != 0 || f == null) return null;
                Size2 s;
                s.cx = w;
                s.cy = h;
                IntPtr hb;
                // SIIGBF_BIGGERSIZEOK | SIIGBF_THUMBNAILONLY: chỉ lấy ảnh thật của video, không lấy icon
                if (f.GetImage(s, 0x1 | 0x8, out hb) != 0 || hb == IntPtr.Zero) return null;
                try {
                    using (Bitmap b = Image.FromHbitmap(hb)) return new Bitmap(b);
                } finally { DeleteObject(hb); }
            } catch { return null; }
            finally { if (f != null) Marshal.ReleaseComObject(f); }
        }
    }

    // Chưa có ffmpeg: cài tự động bằng winget / chọn file ffmpeg.exe có sẵn
    public class FfmpegSetupForm : Form {
        static FfmpegSetupForm current;
        readonly Tool tool;
        readonly Action<string> then;
        readonly Label info = new Label();
        readonly Button install = new Button(), pick = new Button(), web = new Button(), cancel = new Button();
        readonly Timer poll = new Timer();
        Process winget;
        DateTime deadline;

        public static void ShowFor(Tool tool, Action<string> then) {
            if (current != null && !current.IsDisposed) { current.Activate(); return; }
            current = new FfmpegSetupForm(tool, then);
            current.Show();
            Win.ForceForeground(current.Handle);
        }

        FfmpegSetupForm(Tool tool, Action<string> then) {
            this.tool = tool;
            this.then = then;
            float dpi;
            dpi = Ui.Dpi(); // không tạo handle sớm (OnHandleCreated cần dpi)
            Func<int, int> D = v => (int)Math.Round(v * dpi);
            Text = Lang.T("Cần ffmpeg để quay / sửa video", "ffmpeg is needed to record / edit video");
            Icon = Ui.AppIcon("\uE714");
            Font = new Font("Segoe UI", 9.75f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            BackColor = Color.White;
            ClientSize = new Size(D(560), D(220));

            info.Location = new Point(D(18), D(16));
            info.Size = new Size(D(524), D(120));
            info.Text = Lang.T("Chưa tìm thấy ffmpeg.exe – phần mềm miễn phí dùng để quay màn hình và cắt video.\n\n"
                + "• Cài tự động: tool chạy winget (gói Gyan.FFmpeg, khoảng 100 MB) trong 1 cửa sổ riêng, cài xong tự dùng luôn.\n"
                + "• Hoặc chọn file ffmpeg.exe có sẵn trên máy (đường dẫn sẽ được lưu vào FFMPEG_EXE trong .env).",
                "ffmpeg.exe was not found – free software used to record the screen and cut video.\n\n"
                + "• Install automatically: the app runs winget (package Gyan.FFmpeg, about 100 MB) in a separate window and uses it once installed.\n"
                + "• Or pick an ffmpeg.exe already on this PC (the path is saved to FFMPEG_EXE in .env).");
            Controls.Add(info);

            int y = D(160), x = D(18);
            foreach (Button b in new Button[] { install, pick, web, cancel }) {
                b.AutoSize = true;
                b.AutoSizeMode = AutoSizeMode.GrowAndShrink;
                b.Padding = new Padding(D(8), D(3), D(8), D(3));
                b.Location = new Point(x, y);
                b.FlatStyle = FlatStyle.System;
                Controls.Add(b);
            }
            install.Text = Lang.T("Cài tự động (winget)", "Install (winget)");
            // Bản Store đã kèm ffmpeg => không cài phần mềm khác bằng winget
            install.Enabled = !AppInfo.Packaged && Ffmpeg.HasWinget();
            install.Visible = !AppInfo.Packaged;
            pick.Text = Lang.T("Chọn ffmpeg.exe...", "Find ffmpeg.exe...");
            web.Text = Lang.T("Tải thủ công", "Manual download");
            cancel.Text = Lang.T("Huỷ", "Cancel");
            Load += delegate {
                int px = D(18);
                foreach (Button b in new Button[] { install, pick, web, cancel }) { if (b == install && AppInfo.Packaged) continue; b.Left = px; px = b.Right + D(8); }
            };
            install.Click += delegate { StartWinget(); };
            pick.Click += delegate { PickFile(); };
            web.Click += delegate { try { Process.Start("https://www.gyan.dev/ffmpeg/builds/"); } catch { } };
            cancel.Click += delegate { Close(); };
            CancelButton = cancel;
            AcceptButton = install.Enabled ? install : pick;

            poll.Interval = 2000;
            poll.Tick += delegate { CheckInstalled(); };
            FormClosed += delegate { poll.Dispose(); current = null; };
        }

        void StartWinget() {
            try {
                ProcessStartInfo si = new ProcessStartInfo("winget", "install -e --id Gyan.FFmpeg --accept-source-agreements --accept-package-agreements");
                si.UseShellExecute = true; // hiện cửa sổ console để thấy tiến độ cài
                winget = Process.Start(si);
            } catch (Exception ex) {
                MessageBox.Show(this, Lang.T("Không chạy được winget: ", "Could not run winget: ") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            tool.Log(Lang.T("Đang cài ffmpeg bằng winget (Gyan.FFmpeg)...", "Installing ffmpeg with winget (Gyan.FFmpeg)..."));
            install.Enabled = false;
            info.Text = Lang.T("Đang cài ffmpeg bằng winget, xem tiến độ ở cửa sổ winget...\n\nCài xong cửa sổ này tự đóng và tiếp tục.",
                "Installing ffmpeg with winget, see the progress in the winget window...\n\nWhen it finishes, this window closes and continues automatically.");
            deadline = DateTime.Now.AddMinutes(15);
            poll.Start();
        }

        void CheckInstalled() {
            string exe = Ffmpeg.Find(tool.Env, tool.BaseDir);
            if (exe != null) { Done(exe); return; }
            bool exited = false;
            try { exited = winget == null || winget.HasExited; } catch { exited = true; }
            if (exited || DateTime.Now > deadline) {
                poll.Stop();
                install.Enabled = true;
                info.Text = Lang.T("Chưa cài được ffmpeg (xem thông báo trong cửa sổ winget).\n\n"
                    + "Có thể thử lại, hoặc tải bản \"release essentials\" ở trang gyan.dev, giải nén rồi bấm \"Chọn ffmpeg.exe...\" (thư mục bin).",
                    "Could not install ffmpeg (see the messages in the winget window).\n\n"
                    + "You can try again, or download the \"release essentials\" build from gyan.dev, extract it and click \"Find ffmpeg.exe...\" (bin folder).");
            }
        }

        void PickFile() {
            using (OpenFileDialog d = new OpenFileDialog()) {
                d.Title = Lang.T("Chọn ffmpeg.exe", "Select ffmpeg.exe");
                d.Filter = "ffmpeg.exe|ffmpeg.exe|" + Lang.T("Chương trình", "Programs") + "|*.exe";
                if (d.ShowDialog(this) != DialogResult.OK) return;
                Done(d.FileName);
            }
        }

        void Done(string exe) {
            poll.Stop();
            tool.Env.Set("FFMPEG_EXE", Ffmpeg.Portable(exe));
            tool.Log(Lang.T("Đã có ffmpeg: ", "ffmpeg found: ") + exe);
            Close();
            if (then != null) tool.Safe(delegate { then(exe); });
        }
    }
}
