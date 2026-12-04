using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace TusCapture {

    // Region = kéo chọn vùng, Window = 1 cửa sổ, Screen = cả màn hình, WorkArea = màn hình trừ taskbar
    public enum RecMode { Region, Window, Screen, WorkArea }

    // Ghi âm khi quay: âm thanh máy tính và / hoặc micro (+ lọc tạp âm cho micro)
    public class RecAudio {
        public bool System, Mic, Denoise = true;
        public string MicId = "";
        public bool Any { get { return System || Mic; } }
    }

    // Quay màn hình bằng ffmpeg (ddagrab, không được thì gdigrab). Tạm dừng = kết thúc 1 đoạn, tiếp tục = quay đoạn mới; dừng = ghép các đoạn thành mp4
    public class ScreenRecorder {
        readonly string exe, dir;
        readonly Rectangle area;
        readonly int fps;
        readonly bool mouse;
        readonly RecAudio audio;
        readonly List<string> segs = new List<string>();
        // Âm thanh của từng đoạn (cùng thứ tự với segs, null = đoạn không thu âm): mốc T0 chung cho hình + tiếng
        class SegAudio {
            public long T0Qpc;       // QPC (100 ns)
            public double T0WallUs;  // giờ hệ thống (µs từ 1/1/1970) cùng lúc với T0Qpc - ffmpeg đánh mốc hình theo giờ này
            public AudioCapture Sys, Mic;
        }
        readonly List<SegAudio> segAudio = new List<SegAudio>();
        AudioCapture armSys, armMic;   // đã mở sẵn lúc đếm ngược
        // Lỗi thu âm / ghép tiếng (để báo), "" = không lỗi
        public string AudioNote = "";
        readonly StringBuilder log = new StringBuilder();
        readonly Stopwatch clock = new Stopwatch();
        TimeSpan segStart, lost;
        string dda;
        Process cur;

        // armed = { âm thanh máy tính, micro } đã mở sẵn lúc đếm ngược (ArmAudio), có thể null
        public ScreenRecorder(string exe, Rectangle area, int fps, bool mouse, RecAudio audio, AudioCapture[] armed) {
            this.exe = exe;
            this.area = area;
            this.fps = fps;
            this.mouse = mouse;
            this.audio = audio != null && audio.Any ? audio : null;
            if (armed != null && this.audio != null) { armSys = armed[0]; armMic = armed[1]; }
            dda = DdaSource();
            dir = Path.Combine(AppInfo.TempDir, "rec_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff"));
            Directory.CreateDirectory(dir);
        }

        // Mở sẵn thiết bị âm thanh (lần đầu mở mất ~1 giây) lúc đếm ngược => bắt đầu quay là có tiếng ngay.
        // Phần thu trước lúc quay sẽ bị cắt theo mốc thời gian khi ghép
        public static AudioCapture[] ArmAudio(RecAudio a) {
            if (a == null || !a.Any) return null;
            Directory.CreateDirectory(AppInfo.TempDir);
            string b = Path.Combine(AppInfo.TempDir, "recaudio_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff"));
            AudioCapture[] r = new AudioCapture[2];
            if (a.System) { r[0] = new AudioCapture(true, null); r[0].StartAsync(b + "_sys.wav"); }
            if (a.Mic) { r[1] = new AudioCapture(false, a.MicId); r[1].StartAsync(b + "_mic.wav"); }
            return r;
        }

        // Dừng + xoá file của các nguồn thu đã mở sẵn mà không dùng (huỷ lúc đếm ngược)
        public static void DropArmed(AudioCapture[] armed) {
            if (armed == null) return;
            foreach (AudioCapture c in armed) {
                if (c == null) continue;
                c.Stop();
                try { if (c.WavPath != null) File.Delete(c.WavPath); } catch { }
            }
        }

        [DllImport("kernel32.dll")] static extern void GetSystemTimePreciseAsFileTime(out long ft);

        // Giờ hệ thống chính xác tới µs (cùng nguồn với RTCTIME của ffmpeg)
        static double WallUs() {
            long ft;
            try { GetSystemTimePreciseAsFileTime(out ft); } catch { ft = DateTime.UtcNow.ToFileTimeUtc(); }
            return (ft - 116444736000000000L) / 10.0;
        }

        // Desktop Duplication (ddagrab) lấy hình thẳng từ card đồ hoạ: đủ 60 khung hình/giây, gdigrab chỉ ~45 ở full HD.
        // null = dùng gdigrab (vùng nằm trên 2 màn hình, màn hình xoay, ffmpeg cũ chưa có ddagrab...)
        string DdaSource() {
            Rectangle b;
            int idx = Dxgi.OutputFor(area, out b);
            if (idx < 0 || !Ffmpeg.HasDdagrab(exe)) return null;
            return "ddagrab=output_idx=" + idx + ":framerate=" + fps + ":draw_mouse=" + (mouse ? "1" : "0")
                + ":offset_x=" + (area.X - b.X) + ":offset_y=" + (area.Y - b.Y) + ":video_size=" + area.Width + "x" + area.Height
                + ",hwdownload,format=bgra";
        }

        public string Method { get { return dda != null ? "ddagrab" : "gdigrab"; } }

        public TimeSpan Elapsed { get { return clock.Elapsed - lost; } }

        // ffmpeg của đoạn đang quay đã tự thoát => lỗi
        public bool Died {
            get { try { return cur != null && cur.HasExited; } catch { return true; } }
        }

        public string LastError { get { lock (log) return Ffmpeg.LastLine(log.ToString()); } }

        public void Start() {
            string n = (segs.Count + 1).ToString("000");
            string f = Path.Combine(dir, "seg_" + n + ".mkv");
            // Thu âm: mốc T0 chung. Khung hình đầu tiên được đánh mốc = giờ hệ thống lúc có hình - T0 (giữ nguyên nhờ -copyts),
            // mẫu âm đầu tiên = QPC - T0 => lúc ghép biết chính xác tiếng lệch hình bao nhiêu
            SegAudio sa = null;
            string stamp = "";
            if (audio != null) {
                if (armSys == null && armMic == null) {
                    if (audio.System) { armSys = new AudioCapture(true, null); armSys.StartAsync(Path.Combine(dir, "seg_" + n + "_sys.wav")); }
                    if (audio.Mic) { armMic = new AudioCapture(false, audio.MicId); armMic.StartAsync(Path.Combine(dir, "seg_" + n + "_mic.wav")); }
                }
                sa = new SegAudio { Sys = armSys, Mic = armMic };
                armSys = armMic = null;
                sa.T0Qpc = AudioCapture.NowQpc();
                sa.T0WallUs = WallUs();
                stamp = "setpts='if(eq(N,0),st(0,RTCTIME-" + sa.T0WallUs.ToString("0", System.Globalization.CultureInfo.InvariantCulture)
                    + "-PTS*TB*1000000));PTS+ld(0)/(TB*1000000)'";
            }
            // mkv: tool bị tắt đột ngột thì phần đã quay vẫn đọc được; -g = 1 khung hình gốc mỗi giây để tua trên trình sửa cho nhanh
            string src = dda != null ? " -f lavfi -i " + Ffmpeg.Q(dda + (stamp == "" ? "" : "," + stamp))
                : " -f gdigrab -framerate " + fps + " -draw_mouse " + (mouse ? "1" : "0")
                + " -offset_x " + area.X + " -offset_y " + area.Y + " -video_size " + area.Width + "x" + area.Height + " -i desktop"
                + (stamp == "" ? "" : " -vf " + Ffmpeg.Q(stamp));
            string args = "-hide_banner -loglevel error -nostats" + src
                + " " + Ffmpeg.H264Args(exe, true) + " -g " + fps
                + (stamp == "" ? "" : " -copyts")
                + " -y " + Ffmpeg.Q(f);
            Process p = new Process();
            p.StartInfo = Ffmpeg.Psi(exe, args);
            p.StartInfo.RedirectStandardInput = true;
            p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) lock (log) log.AppendLine(e.Data); };
            p.OutputDataReceived += delegate { };
            p.Start();
            ChildJob.Add(p);
            p.BeginErrorReadLine();
            p.BeginOutputReadLine();
            cur = p;
            segs.Add(f);
            segAudio.Add(sa);
            segStart = clock.Elapsed;
            clock.Start();
        }

        // Kết thúc đoạn đang quay: gửi "q" để ffmpeg ghi file đúng cách, quá lâu thì kill
        public void Pause(int waitMs) {
            clock.Stop();
            if (cur == null) return;
            try {
                if (!cur.HasExited) {
                    cur.StandardInput.Write("q");
                    cur.StandardInput.Flush();
                }
            } catch { }
            try {
                if (!cur.WaitForExit(waitMs)) { cur.Kill(); cur.WaitForExit(3000); }
            } catch { }
            cur.Dispose();
            cur = null;
            // Hình dừng rồi mới dừng tiếng => tiếng phủ hết đoạn hình
            SegAudio sa = segAudio.Count > 0 ? segAudio[segAudio.Count - 1] : null;
            if (sa != null) {
                foreach (AudioCapture c in new AudioCapture[] { sa.Sys, sa.Mic }) {
                    if (c == null) continue;
                    c.Stop();
                    if (c.Error != null && AudioNote.IndexOf(c.Error, StringComparison.Ordinal) < 0)
                        AudioNote = (AudioNote == "" ? "" : AudioNote + "; ") + (c.Loopback ? Lang.T("âm thanh máy tính: ", "computer audio: ") : Lang.T("micro: ", "microphone: ")) + c.Error;
                }
            }
        }

        // Nguồn thu âm đang lỗi (để báo ngay lúc quay), "" = không
        public string AudioProblem {
            get {
                SegAudio sa = segAudio.Count > 0 ? segAudio[segAudio.Count - 1] : null;
                if (sa == null) return "";
                List<string> l = new List<string>();
                if (sa.Sys != null && sa.Sys.Error != null) l.Add(Lang.T("âm thanh máy tính: ", "computer audio: ") + sa.Sys.Error);
                if (sa.Mic != null && sa.Mic.Error != null) l.Add(Lang.T("micro: ", "microphone: ") + sa.Mic.Error);
                return string.Join("; ", l.ToArray());
            }
        }

        // ffmpeg ddagrab chết (máy không hỗ trợ, Remote Desktop, đổi độ phân giải, màn hình UAC...) => quay tiếp bằng gdigrab.
        // Đoạn vừa chết mà chưa quay được gì (< 2 giây) thì bỏ. true = đã chuyển sang gdigrab và đang quay
        public bool FallBackToGdi() {
            if (dda == null || !Died) return false;
            Pause(1000);
            TimeSpan seg = clock.Elapsed - segStart;
            if (seg.TotalSeconds < 2) {
                string f = segs[segs.Count - 1];
                segs.RemoveAt(segs.Count - 1);
                try { File.Delete(f); } catch { }
                DeleteAudio(segAudio[segAudio.Count - 1]);
                segAudio.RemoveAt(segAudio.Count - 1);
                lost += seg;
            }
            dda = null;
            try { Start(); return true; } catch (Exception ex) { lock (log) log.AppendLine(ex.Message); return false; }
        }

        static void DeleteAudio(SegAudio sa) {
            if (sa == null) return;
            foreach (AudioCapture c in new AudioCapture[] { sa.Sys, sa.Mic }) {
                if (c == null) continue;
                c.Stop();
                try { if (c.WavPath != null) File.Delete(c.WavPath); } catch { }
            }
        }

        static string F(double v) { return v.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture); }

        // Ghép tiếng vào 1 đoạn hình: cắt / bù đầu tiếng cho khớp khung hình đầu tiên (theo mốc T0), bù lệch nhịp đồng hồ card âm thanh,
        // micro lọc tạp âm, trộn 2 nguồn, độ dài = đúng độ dài hình. Hình giữ nguyên (copy). null = OK, không thì lỗi
        string MuxAudio(string video, SegAudio sa, string output) {
            Ffmpeg.Info vi = Ffmpeg.Probe(exe, video);
            if (vi.Duration <= 0) return Lang.T("không đọc được đoạn video", "could not read the video segment");
            double vs = vi.Start; // giây kể từ T0 (nhờ -copyts)
            StringBuilder fc = new StringBuilder();
            StringBuilder ins = new StringBuilder();
            List<string> labels = new List<string>();
            int k = 1;
            if (sa != null)
                foreach (AudioCapture c in new AudioCapture[] { sa.Sys, sa.Mic }) {
                    if (c == null || c.Frames <= 0 || c.WavPath == null || !File.Exists(c.WavPath)) continue;
                    List<string> f = new List<string>();
                    double rate = c.MeasuredRate;
                    if (rate > 0 && Math.Abs(rate / c.SampleRate - 1) > 0.00005) { f.Add("asetrate=" + (int)Math.Round(rate)); f.Add("aresample=" + c.SampleRate); }
                    double off = vs - (c.FirstQpc - sa.T0Qpc) / 1e7; // giây tính từ đầu file WAV tới khung hình đầu tiên
                    if (off >= 0) f.Add("atrim=start=" + F(off));
                    else f.Add("adelay=" + (int)Math.Round(-off * 1000) + ":all=1");
                    f.Add("asetpts=PTS-STARTPTS");
                    if (!c.Loopback && audio.Denoise) { f.Add("highpass=f=80"); f.Add("afftdn=nr=12:nf=-40"); }
                    fc.Append("[" + k + ":a]" + string.Join(",", f.ToArray()) + "[a" + k + "];");
                    ins.Append(" -i " + Ffmpeg.Q(c.WavPath));
                    labels.Add("[a" + k + "]");
                    k++;
                }
            if (labels.Count == 0) {
                // Đoạn này không thu được tiếng => im lặng (các đoạn phải cùng có tiếng mới ghép được)
                ins.Append(" -f lavfi -i anullsrc=r=48000:cl=stereo");
                labels.Add("[1:a]");
            }
            // amix chia đều âm lượng cho số nguồn => nhân lại (giữ nguyên độ to của từng nguồn)
            fc.Append(labels.Count == 1 ? labels[0] + "anull" : string.Join("", labels.ToArray()) + "amix=inputs=" + labels.Count + ":duration=longest,volume=" + labels.Count);
            fc.Append(",apad=whole_dur=" + F(vi.Duration) + ",atrim=end=" + F(vi.Duration) + "[aout]");
            string log;
            int code = Ffmpeg.Run(exe, "-hide_banner -loglevel error -i " + Ffmpeg.Q(video) + ins + " -filter_complex " + Ffmpeg.Q(fc.ToString())
                + " -map 0:v -map \"[aout]\" -c:v copy -c:a aac -b:a 192k -y " + Ffmpeg.Q(output), 600000, out log);
            if (code != 0 || !File.Exists(output) || new FileInfo(output).Length < 1024) return Ffmpeg.LastLine(log);
            return null;
        }

        // Dừng + ghép các đoạn thành mp4 (hình không mã hoá lại => rất nhanh; có thu âm thì tiếng được ghép khớp từng đoạn).
        // Trả về null nếu thành công, không thì nội dung lỗi
        public string Finish(string output) {
            Pause(10000);
            List<int> ok = Enumerable.Range(0, segs.Count).Where(i => File.Exists(segs[i]) && new FileInfo(segs[i]).Length > 1024).ToList();
            if (ok.Count == 0) {
                string e = LastError;
                return Lang.T("ffmpeg không ghi được video", "ffmpeg could not write the video") + (e == "" ? "" : ": " + e);
            }
            List<string> parts = null;
            if (audio != null) {
                parts = new List<string>();
                foreach (int i in ok) {
                    string av = Path.Combine(dir, "seg_" + (i + 1).ToString("000") + "_av.mkv");
                    string err = MuxAudio(segs[i], segAudio[i], av);
                    if (err != null) {
                        AudioNote = (AudioNote == "" ? "" : AudioNote + "; ") + Lang.T("không ghép được tiếng: ", "could not add the audio: ") + err;
                        parts = null;
                        break;
                    }
                    parts.Add(av);
                }
            }
            if (parts == null) parts = ok.Select(i => segs[i]).ToList(); // không thu âm / ghép tiếng lỗi => video không tiếng
            string list = Path.Combine(dir, "list.txt");
            File.WriteAllLines(list, parts.Select(f => "file '" + Path.GetFileName(f) + "'").ToArray(), new UTF8Encoding(false));
            Directory.CreateDirectory(Path.GetDirectoryName(output));
            string log2;
            int code = Ffmpeg.Run(exe, "-hide_banner -loglevel error -f concat -safe 0 -i " + Ffmpeg.Q(list)
                + " -c copy -movflags +faststart -y " + Ffmpeg.Q(output), 180000, out log2);
            if (code != 0 || !File.Exists(output) || new FileInfo(output).Length == 0)
                return Lang.F("Không ghép được video (file tạm vẫn giữ ở {0}): {1}", "Could not join the video (temporary files kept in {0}): {1}", dir, Ffmpeg.LastLine(log2));
            Cleanup();
            return null;
        }

        public void Cleanup() {
            // Dừng mọi nguồn thu âm còn chạy (huỷ quay...) rồi mới xoá file tạm
            DropArmed(new AudioCapture[] { armSys, armMic });
            armSys = armMic = null;
            foreach (SegAudio sa in segAudio) DeleteAudio(sa);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    public partial class Tool {
        enum RecState { Idle, Options, Preparing, Countdown, Recording, Paused, Saving }

        RecState recState;
        RecordOptionsForm recOpts;
        RecordBar recBar;
        RecBorder recBorder;
        CountdownForm recCount;
        ScreenRecorder rec;
        System.Threading.Thread recSaver;
        Rectangle recArea;
        RecMode recMode;
        bool recMouse, recHighlight, recClicks;
        RecAudio recAudio;
        AudioCapture[] recArm;   // nguồn thu âm mở sẵn lúc đếm ngược
        HotkeyHost recKeys;      // phím tạm dừng / dừng / huỷ: chỉ chiếm trong lúc quay
        readonly Dictionary<int, Action> recKeyActions = new Dictionary<int, Action>();
        bool recAudioWarned;
        CursorFx recFx;
        string recExe;
        DateTime recStart;

        // Sắp quay: cửa sổ chính tự ẩn
        public event Action RecordStarting;
        // Quay xong / huỷ / lỗi: (file mp4 hoặc null, thông báo hoặc null, thành công?)
        public event Action<string, string, bool> RecordFinished;
        // Trình sửa video vừa lưu file mới (mp4 / gif) => danh sách file cập nhật lại
        public event Action<string> MediaSaved;

        public bool IsRecording { get { return recState == RecState.Recording || recState == RecState.Paused; } }
        public bool IsRecPaused { get { return recState == RecState.Paused; } }
        public bool IsRecSaving { get { return recState == RecState.Saving; } }
        public TimeSpan RecElapsed { get { return rec == null ? TimeSpan.Zero : rec.Elapsed; } }

        int EnvInt(string key, int def, int min, int max) {
            int v;
            return Env != null && int.TryParse(Env.Get(key, ""), out v) && v >= min && v <= max ? v : def;
        }

        public int RecFps { get { return EnvInt("REC_FPS", 60, 1, 60); } }
        public int RecCountdown { get { return EnvInt("REC_COUNTDOWN", 3, 0, 10); } }
        public int GifFps { get { return EnvInt("GIF_FPS", 10, 1, 30); } }
        public int GifWidth { get { return EnvInt("GIF_WIDTH", 1280, 0, 7680); } }
        public string RecName { get { return Env == null ? "REC" : Env.Get("REC_NAME", "REC"); } }
        // Vòng sáng quanh chuột / hiệu ứng click khi quay (bật / tắt ở hộp Quay màn hình, màu / kiểu ở Thiết lập)
        public bool RecHighlight { get { return Env == null || Env.Bool("REC_CURSOR_HIGHLIGHT", true); } }
        public bool RecClicks { get { return Env == null || Env.Bool("REC_CLICKS", true); } }

        // Ghi âm khi quay (bật / tắt ở hộp Quay màn hình, nhớ lần chọn trước)
        public RecAudio RecAudioPrefs {
            get {
                RecAudio a = new RecAudio();
                a.System = Env != null && Env.Bool("REC_AUDIO_SYSTEM", false);
                a.Mic = Env != null && Env.Bool("REC_AUDIO_MIC", false);
                a.Denoise = Env == null || Env.Bool("REC_MIC_DENOISE", true);
                a.MicId = Env == null ? "" : Env.Get("REC_MIC_DEVICE", "");
                return a;
            }
        }

        // ripple = vòng sóng lan ra, dot = chấm tròn, none = tắt
        public static string ClickFxName(string v) {
            v = (v ?? "").Trim().ToLowerInvariant();
            return v == "dot" || v == "none" ? v : "ripple";
        }

        CursorFx.Options CursorFxOptions() {
            CursorFx.Options o = new CursorFx.Options();
            o.Highlight = recHighlight;
            o.Clicks = recClicks;
            o.HiColor = Util.ParseColor(Env.Get("REC_CURSOR_COLOR", ""), Color.FromArgb(255, 245, 157));
            o.HiOpacity = EnvInt("REC_CURSOR_OPACITY", 45, 5, 100);
            o.HiSize = EnvInt("REC_CURSOR_SIZE", 56, 16, 300);
            o.LeftFx = ClickFxName(Env.Get("REC_CLICK_LEFT", "ripple"));
            o.RightFx = ClickFxName(Env.Get("REC_CLICK_RIGHT", "ripple"));
            o.LeftColor = Util.ParseColor(Env.Get("REC_CLICK_LEFT_COLOR", ""), Color.FromArgb(30, 136, 229));
            o.RightColor = Util.ParseColor(Env.Get("REC_CLICK_RIGHT_COLOR", ""), Color.FromArgb(229, 57, 53));
            o.ClickSize = EnvInt("REC_CLICK_SIZE", 70, 20, 400);
            return o;
        }

        void ShowCursorFx() {
            HideCursorFx();
            if (!recHighlight && !recClicks) return;
            try {
                recFx = new CursorFx(CursorFxOptions());
                recFx.Show();
            } catch (Exception ex) {
                recFx = null;
                Log(Lang.T("Không bật được hiệu ứng chuột: ", "Could not turn on the mouse effects: ") + ex.Message);
            }
        }

        void HideCursorFx() {
            if (recFx == null) return;
            try { recFx.Close(); } catch { }
            recFx = null;
        }
        public string RecHotkey { get { return Env == null ? "" : Env.Get("REC_HOTKEY", ""); } }

        // "Đang quay: Ctrl+F9 tạm dừng · Ctrl+F10 dừng & lưu · Ctrl+F11 huỷ" (bỏ qua phím chưa gán)
        public string RecKeysHint() {
            List<string> l = new List<string>();
            Func<string, string> k = x => Env == null ? "" : Env.Get(x, "");
            string stopKey = k("REC_STOP_HOTKEY") != "" ? k("REC_STOP_HOTKEY") : RecHotkey;
            if (k("REC_PAUSE_HOTKEY") != "") l.Add(k("REC_PAUSE_HOTKEY") + Lang.T(" tạm dừng", " pause"));
            if (stopKey != "") l.Add(stopKey + Lang.T(" dừng & lưu", " stop & save"));
            if (k("REC_CANCEL_HOTKEY") != "") l.Add(k("REC_CANCEL_HOTKEY") + Lang.T(" huỷ", " cancel"));
            return l.Count == 0 ? Lang.T("Khi quay có thanh nhỏ để Tạm dừng / Dừng", "A small bar lets you Pause / Stop while recording")
                : Lang.T("Đang quay: ", "While recording: ") + string.Join(" · ", l.ToArray()) + Lang.T(" (ghi trên thanh nhỏ)", " (shown on the small bar)");
        }

        // Chiếm phím tạm dừng / dừng / huỷ khi bắt đầu quay (quay xong trả lại cho app khác)
        void RegisterRecKeys() {
            UnregisterRecKeys();
            if (hotkeysSuspended) return;
            recKeys = new HotkeyHost();
            recKeys.Pressed += delegate(object s, HotkeyEventArgs e) {
                Action a;
                if (recKeyActions.TryGetValue(e.Id, out a)) Safe(a);
            };
            List<string> bad = new List<string>();
            int id = 0;
            foreach (HotkeyDef d in SystemHotkeyDefs().Where(x => x.RecOnly)) {
                uint mod, vk;
                if (!Util.TryHotkey(d.Hotkey, out mod, out vk)) continue;
                int i = ++id;
                if (recKeys.Register(i, mod, vk)) recKeyActions[i] = d.Run; else bad.Add(d.Hotkey);
            }
            if (bad.Count > 0) Log(Lang.F("Không chiếm được phím {0} khi quay (app khác đang dùng) => dùng nút trên thanh quay", "Could not take {0} while recording (used by another app) => use the buttons on the recording bar",
                string.Join(", ", bad.ToArray())));
        }

        void UnregisterRecKeys() {
            if (recKeys != null) { recKeys.Dispose(); recKeys = null; }
            recKeyActions.Clear();
        }

        // Phím Huỷ khi đang quay: hỏi lại như nút Huỷ trên thanh quay
        public void AskCancelRecord() {
            if (recBar != null && !recBar.IsDisposed) recBar.AskCancel();
        }

        public string FfmpegExe() { return Ffmpeg.Find(Env, BaseDir); }

        // Có ffmpeg => chạy then(exe); chưa có => mở hộp thoại cài / chọn file, xong mới chạy
        public void WithFfmpeg(Action<string> then) {
            string exe = FfmpegExe();
            if (exe != null) { then(exe); return; }
            FfmpegSetupForm.ShowFor(this, then);
        }

        // Mở app: dò sẵn ffmpeg ở luồng nền để lần quay đầu tiên không phải chờ. Chưa có ffmpeg => bỏ qua (không hiện hộp thoại cài)
        public void WarmUpRecorder() {
            string exe = FfmpegExe();
            if (exe != null) Ffmpeg.WarmUp(exe);
        }

        public void NotifyCaptured(List<string> files) { if (Captured != null) Captured(files); }
        public void NotifyMediaSaved(string file) { if (MediaSaved != null) MediaSaved(file); }

        // Chạy a sau ms mili giây (trên luồng giao diện)
        void After(int ms, Action a) {
            Timer t = new Timer();
            t.Interval = Math.Max(1, ms);
            t.Tick += delegate { t.Stop(); t.Dispose(); Safe(a); };
            t.Start();
        }

        // Phím tắt / nút "Quay màn hình": chưa quay => hiện tuỳ chọn; đang ở tuỳ chọn => bắt đầu; đang quay => dừng và lưu
        public void ToggleRecord() {
            switch (recState) {
                case RecState.Idle:
                    WithFfmpeg(delegate(string exe) { recExe = exe; ShowRecordOptions(); });
                    break;
                case RecState.Options:
                    if (recOpts != null) recOpts.StartNow();
                    break;
                case RecState.Countdown:
                    CancelRecord();
                    break;
                case RecState.Recording:
                case RecState.Paused:
                    StopRecord();
                    break;
                case RecState.Saving:
                    Log(Lang.T("Đang lưu video, vui lòng chờ...", "Saving video, please wait..."));
                    break;
            }
        }

        void ShowRecordOptions() {
            if (recState != RecState.Idle) return;
            recState = RecState.Options;
            // Dò ffmpeg (bộ mã hoá, ddagrab) ở luồng nền trong lúc người dùng chọn tuỳ chọn + đếm ngược
            Ffmpeg.WarmUp(recExe);
            recOpts = new RecordOptionsForm(this);
            recOpts.FormClosed += delegate {
                recOpts = null;
                if (recState == RecState.Options) recState = RecState.Idle;
            };
            recOpts.Show();
            Win.ForceForeground(recOpts.Handle);
        }

        public static RecMode ParseMode(string v) {
            switch ((v ?? "").Trim().ToLowerInvariant()) {
                case "region": return RecMode.Region;
                case "window": return RecMode.Window;
                case "screen": return RecMode.Screen;
                default: return RecMode.WorkArea;
            }
        }

        public static string ModeText(RecMode m) {
            return m == RecMode.Region ? "region" : m == RecMode.Window ? "window" : m == RecMode.Screen ? "screen" : "workarea";
        }

        // Màn hình theo thứ tự từ trái sang phải (REC_SCREEN=1, 2...)
        public static Screen[] OrderedScreens() {
            return Screen.AllScreens.OrderBy(x => x.Bounds.X).ThenBy(x => x.Bounds.Y).ToArray();
        }

        // Bấm "Bắt đầu quay" ở hộp tuỳ chọn. screenNo: 1, 2... (từ trái sang phải)
        // Khoá tỉ lệ 16:9 khi kéo chọn vùng quay
        public bool RecLock169 { get { return Env != null && Env.Get("REC_RATIO", "").Trim() == "16:9"; } }

        public void BeginRecord(RecMode mode, int screenNo, bool mouse, bool highlight, bool clicks, bool lock169, RecAudio audio) {
            if (recState != RecState.Options && recState != RecState.Idle) return;
            recMode = mode;
            recMouse = mouse;
            recHighlight = highlight;
            recClicks = clicks;
            Env.Set("REC_MODE", ModeText(mode));
            if (mode != RecMode.Region) Env.Set("REC_SCREEN", screenNo.ToString());
            Env.Set("REC_MOUSE", mouse ? "true" : "false");
            Env.Set("REC_CURSOR_HIGHLIGHT", highlight ? "true" : "false");
            Env.Set("REC_CLICKS", clicks ? "true" : "false");
            Env.Set("REC_RATIO", lock169 ? "16:9" : "");
            recAudio = audio;
            if (audio != null) {
                Env.Set("REC_AUDIO_SYSTEM", audio.System ? "true" : "false");
                Env.Set("REC_AUDIO_MIC", audio.Mic ? "true" : "false");
                Env.Set("REC_MIC_DENOISE", audio.Denoise ? "true" : "false");
                Env.Set("REC_MIC_DEVICE", audio.MicId ?? "");
            }
            recState = RecState.Preparing;
            CloseZoom(); // đang phóng to cả màn hình => tắt để chọn vùng cho đúng
            // Cửa sổ tool đang hiện => chờ tool thu nhỏ xong rồi mới chọn vùng / đếm ngược; tool đã ẩn sẵn thì chỉ chờ hộp tuỳ chọn đóng hẳn
            bool shown = IsToolShown != null && IsToolShown();
            if (RecordStarting != null) RecordStarting();
            After(shown ? 350 : 50, delegate {
                Rectangle r;
                if (mode == RecMode.Region) {
                    Rectangle last;
                    Util.TryRect(Env.Get("REC_RECT", ""), out last);
                    using (RegionPicker p = new RegionPicker(Lang.T("Chọn vùng quay video", "Select the area to record"))) {
                        if (Util.OnScreen(last)) p.Initial = last;
                        p.Lock169 = lock169;
                        p.ShowDialog();
                        r = p.Result;
                    }
                    if (r.IsEmpty) { EndRecord(null, null, false); Log(Lang.T("Đã huỷ quay màn hình", "Screen recording cancelled")); return; }
                    Env.Set("REC_RECT", Util.RectText(r));
                } else if (mode == RecMode.Window) {
                    // Bấm chọn 1 cửa sổ => quay đúng khung cửa sổ đó (cửa sổ được đưa lên trước; dời cửa sổ thì vùng quay không đi theo)
                    IntPtr w;
                    string title;
                    using (WindowPicker p = new WindowPicker(Lang.T("Chọn cửa sổ quay video", "Select the window to record"))) {
                        p.ShowDialog();
                        r = p.Result;
                        w = p.ResultWindow;
                        title = p.ResultTitle;
                    }
                    if (r.IsEmpty) { EndRecord(null, null, false); Log(Lang.T("Đã huỷ quay màn hình", "Screen recording cancelled")); return; }
                    Win.ForceForeground(w);
                    if (title != "") Log(Lang.F("Quay cửa sổ: {0}", "Recording window: {0}", title));
                } else {
                    Screen[] all = OrderedScreens();
                    Screen sc = screenNo >= 1 && screenNo <= all.Length ? all[screenNo - 1] : Screen.FromPoint(Cursor.Position);
                    r = mode == RecMode.Screen ? sc.Bounds : sc.WorkingArea;
                }
                r = Rectangle.Intersect(r, SystemInformation.VirtualScreen);
                // x264 (yuv420p) cần chiều rộng / cao chẵn
                r.Width -= r.Width % 2;
                r.Height -= r.Height % 2;
                if (r.Width < 16 || r.Height < 16) { EndRecord(null, Lang.T("Vùng quay quá nhỏ: ", "Recording area is too small: ") + Util.RectText(r), false); return; }
                recArea = r;
                StartCountdown();
            });
        }

        void StartCountdown() {
            int n = RecCountdown;
            recState = RecState.Countdown;
            // Mở sẵn micro / loa trong lúc đếm ngược (lần đầu mở mất ~1 giây)
            ScreenRecorder.DropArmed(recArm);
            recArm = ScreenRecorder.ArmAudio(recAudio);
            if (n <= 0) { StartRecording(); return; }
            recCount = new CountdownForm(recArea, n, delegate {
                recCount = null;
                // Số đếm đã loại khỏi hình quay (ExcludeFromCapture) và ffmpeg cần ~0,3 giây mới có khung hình đầu => không cần chờ số biến mất
                After(1, StartRecording);
            });
            recCount.Show();
        }

        void StartRecording() {
            if (recState != RecState.Countdown) return; // đã huỷ trong lúc đếm ngược
            // ffmpeg còn đang được dò ở luồng nền (lần đầu chạy ffmpeg có thể mất vài giây) => chờ tiếp, không treo giao diện
            if (!Ffmpeg.Probed(recExe)) { After(30, StartRecording); return; }
            recStart = DateTime.Now;
            rec = new ScreenRecorder(recExe, recArea, RecFps, recMouse, recAudio, recArm);
            recArm = null;
            recAudioWarned = false;
            try { rec.Start(); } catch (Exception ex) {
                rec.Cleanup();
                rec = null;
                EndRecord(null, Lang.F("Không chạy được ffmpeg ({0}): {1}", "Could not run ffmpeg ({0}): {1}", recExe, ex.Message), false);
                return;
            }
            recState = RecState.Recording;
            RegisterRecKeys();
            bool part = recMode == RecMode.Region || recMode == RecMode.Window;
            if (part) { recBorder = new RecBorder(recArea); recBorder.Show(); }
            recBar = new RecordBar(this, recArea, part);
            recBar.Show();
            ShowCursorFx();
            string snd = recAudio == null || !recAudio.Any ? Lang.T("không tiếng", "no audio")
                : recAudio.System && recAudio.Mic ? Lang.T("tiếng máy tính + micro", "computer audio + microphone")
                : recAudio.System ? Lang.T("tiếng máy tính", "computer audio") : Lang.T("micro", "microphone");
            Log(Lang.F("Bắt đầu quay màn hình {0}, {1} khung hình/giây ({2}, {3})", "Screen recording started {0}, {1} fps ({2}, {3})", Util.RectText(recArea), RecFps, rec.Method, snd)
                + (RecHotkey == "" ? "" : Lang.F(" (bấm {0} để dừng)", " (press {0} to stop)", RecHotkey)));
        }

        // Thanh điều khiển gọi mỗi 0,5 giây: ffmpeg chết giữa chừng => báo lỗi / lưu phần đã quay
        public void RecTick() {
            // Micro / loa lỗi giữa chừng (rút tai nghe...) => báo 1 lần, vẫn quay tiếp hình
            if (rec != null && !recAudioWarned && recState == RecState.Recording) {
                string p = rec.AudioProblem;
                if (p != "") { recAudioWarned = true; Log(Lang.T("Không thu được âm thanh: ", "Could not record audio: ") + p); }
            }
            if (recState != RecState.Recording || rec == null || !rec.Died) return;
            string err = rec.LastError;
            if (rec.Method == "ddagrab") {
                if (rec.FallBackToGdi()) {
                    Log(Lang.F("Không quay được bằng ddagrab ({0}), chuyển sang gdigrab", "ddagrab capture failed ({0}), switched to gdigrab",
                        err == "" ? Lang.T("lỗi không rõ", "unknown error") : err));
                    return;
                }
                err = rec.LastError;
            }
            if (rec.Elapsed.TotalSeconds < 3) {
                rec.Pause(1000);
                rec.Cleanup();
                rec = null;
                EndRecord(null, Lang.T("ffmpeg không quay được: ", "ffmpeg could not record: ") + (err == "" ? Lang.T("lỗi không rõ", "unknown error") : err), false);
                return;
            }
            Log(Lang.F("ffmpeg dừng đột ngột ({0}), lưu phần đã quay", "ffmpeg stopped unexpectedly ({0}), saving what was recorded", err));
            StopRecord();
        }

        public void TogglePause() {
            if (recState == RecState.Recording) {
                rec.Pause(5000);
                recState = RecState.Paused;
                HideCursorFx();
                Log(Lang.F("Tạm dừng quay ({0})", "Recording paused ({0})", Fmt(rec.Elapsed)));
            } else if (recState == RecState.Paused) {
                try { rec.Start(); } catch (Exception ex) { Log(Lang.T("Không quay tiếp được: ", "Could not resume recording: ") + ex.Message); StopRecord(); return; }
                recState = RecState.Recording;
                ShowCursorFx();
                Log(Lang.T("Quay tiếp", "Recording resumed"));
            }
            if (recBar != null) recBar.UpdateState();
        }

        static string Fmt(TimeSpan t) { return ((int)t.TotalMinutes).ToString("00") + ":" + t.Seconds.ToString("00"); }

        // Video lưu cùng chỗ với ảnh chụp (thư mục ảnh), tên theo REC_FILE ({name} = REC_NAME)
        string RecOutputPath(DateTime when) {
            string dir = SnapRoot();
            Directory.CreateDirectory(dir);
            string name = Util.Fill(Env.Get("REC_FILE", "{name}_{datetime}.mp4"), RecName, when, 0);
            if (!name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) name = Path.GetFileNameWithoutExtension(name) + ".mp4";
            return Util.Unique(Path.Combine(dir, name));
        }

        public void StopRecord() {
            if (!IsRecording) return;
            recState = RecState.Saving;
            UnregisterRecKeys();
            CloseZoom();
            HideCursorFx();
            if (recBorder != null) { recBorder.Close(); recBorder = null; }
            if (recBar != null) recBar.UpdateState();
            ScreenRecorder r = rec;
            string output = RecOutputPath(recStart);
            System.Threading.SynchronizationContext ui = System.Threading.SynchronizationContext.Current;
            recSaver = new System.Threading.Thread(delegate() {
                string err;
                try { err = r.Finish(output); } catch (Exception ex) { err = ex.Message; }
                ui.Post(delegate {
                    recSaver = null;
                    rec = null;
                    if (r.AudioNote != "" && !recAudioWarned) Log(Lang.T("Âm thanh: ", "Audio: ") + r.AudioNote);
                    if (err != null) { EndRecord(null, err, false); return; }
                    string len = Fmt(r.Elapsed);
                    Log(Lang.F("Đã quay video {0} ({1})", "Recorded video {0} ({1})", output, len));
                    if (BeepOn) { try { Console.Beep(1500, 60); } catch { } }
                    EndRecord(output, Path.GetFileName(output) + " (" + len + ")", true);
                }, null);
            });
            recSaver.IsBackground = true;
            recSaver.Start();
        }

        public void CancelRecord() {
            if (recState == RecState.Countdown) {
                if (recCount != null) { recCount.Cancel(); recCount = null; }
                ScreenRecorder.DropArmed(recArm);
                recArm = null;
            } else if (IsRecording) {
                rec.Pause(3000);
                rec.Cleanup();
                rec = null;
            } else return;
            Log(Lang.T("Đã huỷ quay màn hình", "Screen recording cancelled"));
            EndRecord(null, null, false);
        }

        void EndRecord(string file, string msg, bool ok) {
            UnregisterRecKeys();
            CloseZoom();
            ScreenRecorder.DropArmed(recArm);
            recArm = null;
            HideCursorFx();
            if (recBar != null) { recBar.Close(); recBar = null; }
            if (recBorder != null) { recBorder.Close(); recBorder = null; }
            if (recCount != null) { recCount.Cancel(); recCount = null; }
            recState = RecState.Idle;
            if (msg != null && !ok) Log(Lang.T("LỖI quay màn hình: ", "ERROR recording screen: ") + msg);
            if (RecordFinished != null) RecordFinished(file, msg, ok);
        }

        // Tắt tool lúc đang quay => vẫn lưu phần đã quay
        void DisposeRecorder() {
            try {
                UnregisterRecKeys();
                HideCursorFx();
                if (recCount != null) recCount.Cancel();
                if (rec != null && IsRecording) {
                    string output = RecOutputPath(recStart);
                    if (rec.Finish(output) == null) Log(Lang.T("Đã lưu video đang quay: ", "Saved the recording in progress: ") + output);
                }
                if (recSaver != null) recSaver.Join(30000);
            } catch { }
        }
    }
}
