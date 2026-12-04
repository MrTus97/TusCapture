using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TusCapture {

    // Lưu video đã sửa kiểu "cắt thông minh": phần nằm giữa 2 khung khoá được copy nguyên (không mã hoá lại => rất nhanh,
    // giữ nguyên chất lượng gốc), chỉ mã hoá lại phần lẻ ở 2 đầu mỗi đoạn giữ lại (< 1 khoảng khung khoá) + các đoạn tua nhanh,
    // rồi ghép lại bằng concat (cũng không mã hoá lại). Video 8 phút: ~70 giây => ~5 giây.
    // Chỉ dùng khi phần mã hoá lại có đúng thông số giải mã (SPS / PPS) như video gốc => file ghép là H.264 chuẩn, phát được ở mọi nơi.
    // Không hợp (không phải H.264, khung khoá quá thưa, thông số khác...) hoặc lỗi giữa chừng => báo về để lưu theo cách cũ.
    public class SmartCut {
        public enum Result { Ok, NotSuitable, Failed, Cancelled }

        readonly string exe, src, encArgs, work;
        readonly int fps;
        volatile bool cancelled;
        Process proc;

        SmartCut(string exe, string src, string encArgs, int fps) {
            this.exe = exe;
            this.src = src;
            this.encArgs = encArgs;
            this.fps = fps;
            work = Path.Combine(AppInfo.TempDir, "smartcut_" + Guid.NewGuid().ToString("N"));
        }

        public void Cancel() {
            cancelled = true;
            try { Process p = proc; if (p != null && !p.HasExited) p.Kill(); } catch { }
        }

        // pieces: các đoạn giữ lại theo thứ tự (Speed 1 = bình thường, > 1 = tua nhanh); encArgs: tham số mã hoá giống lúc quay
        // (để phần mã hoá lại khớp thông số với video gốc). progress(0..1) và done(kết quả, ghi chú) chạy trên luồng giao diện
        // Tiếng theo các đoạn giữ lại: đoạn thường giữ nguyên tiếng, đoạn tua nhanh im lặng (đúng độ dài sau khi tua) -> nối thành [acat]
        public static string EditAudioFilter(List<VMark> ps, string input) {
            StringBuilder f = new StringBuilder();
            for (int i = 0; i < ps.Count; i++) {
                VMark p = ps[i];
                if (p.Speed == 1) f.Append(input + "atrim=start=" + F(p.A) + ":end=" + F(p.B) + ",asetpts=PTS-STARTPTS[q" + i + "];");
                else f.Append("anullsrc=r=48000:cl=stereo,atrim=duration=" + F((p.B - p.A) / p.Speed) + "[q" + i + "];");
            }
            for (int i = 0; i < ps.Count; i++) f.Append("[q" + i + "]");
            f.Append("concat=n=" + ps.Count + ":v=0:a=1[acat]");
            return f.ToString();
        }

        // audio = video gốc có tiếng => tiếng được cắt theo đúng các đoạn rồi ghép vào (hình vẫn lưu nhanh như cũ)
        public static SmartCut Start(string exe, string src, string codec, List<VMark> pieces, int fps, string encArgs, bool audio, string target,
                Action<double> progress, Action<Result, string> done) {
            System.Threading.SynchronizationContext ui = System.Threading.SynchronizationContext.Current;
            SmartCut sc = new SmartCut(exe, src, encArgs, fps);
            List<VMark> ps = pieces.Select(p => p.Clone()).ToList();
            System.Threading.Thread t = new System.Threading.Thread(delegate() {
                Result r;
                string note;
                try { r = sc.Run(codec, ps, audio, target, delegate(double v) { if (ui != null) ui.Post(delegate { progress(v); }, null); }, out note); }
                catch (Exception ex) { r = Result.Failed; note = ex.Message; }
                if (sc.cancelled) r = Result.Cancelled;
                try { if (Directory.Exists(sc.work)) Directory.Delete(sc.work, true); } catch { }
                if (r != Result.Ok) { try { if (File.Exists(target)) File.Delete(target); } catch { } }
                if (ui != null) ui.Post(delegate { done(r, note); }, null);
                else done(r, note);
            });
            t.IsBackground = true;
            t.Start();
            return sc;
        }

        class Seg {
            public string Kind;      // copy / enc / speed
            public double A, B, Speed = 1;
            public string File;
            public double Weight { get { return Kind == "copy" ? (B - A) * 0.02 : (B - A) / Speed; } } // thời gian xử lý ước lượng
        }

        static string F(double v) { return v.ToString("0.######", CultureInfo.InvariantCulture); }

        Result Run(string codec, List<VMark> pieces, bool audio, string target, Action<double> progress, out string note) {
            note = "";
            if (!string.Equals(codec, "h264", StringComparison.OrdinalIgnoreCase)) { note = Lang.T("video không phải H.264", "the video is not H.264"); return Result.NotSuitable; }

            // 1. Khung khoá: chỉ đọc gói (không giải mã), ~0,1 giây cho video vài phút
            byte[] crc;
            string err;
            if (Exec("-hide_banner -loglevel error -discard nokey -i " + Ffmpeg.Q(src) + " -map 0:v:0 -c copy -f framecrc -", out err, out crc) != 0) { note = Ffmpeg.LastLine(err); return cancelled ? Result.Cancelled : Result.Failed; }
            List<double> keys = Keyframes(Encoding.UTF8.GetString(crc));
            if (keys.Count < 2) { note = Lang.T("không đọc được khung khoá", "could not read the keyframes"); return Result.NotSuitable; }

            // 2. Chia đoạn: copy [K1, K2) giữa các khung khoá; mã hoá lại [A, K1) và [K2, B); đoạn tua nhanh mã hoá lại hết
            List<Seg> segs = new List<Seg>();
            foreach (VMark p in pieces) {
                if (p.Speed != 1) { segs.Add(new Seg { Kind = "speed", A = p.A, B = p.B, Speed = p.Speed }); continue; }
                double k1 = keys.Where(k => k >= p.A - 0.0005 && k < p.B).DefaultIfEmpty(-1).First();
                double k2 = keys.Where(k => k > p.A && k <= p.B + 0.0005).DefaultIfEmpty(-1).Last();
                if (k1 < 0 || k2 < 0 || k2 - k1 < 0.05) { segs.Add(new Seg { Kind = "enc", A = p.A, B = p.B }); continue; }
                if (k1 - p.A > 0.001) segs.Add(new Seg { Kind = "enc", A = p.A, B = k1 });
                segs.Add(new Seg { Kind = "copy", A = k1, B = k2 });
                if (p.B - k2 > 0.001) segs.Add(new Seg { Kind = "enc", A = k2, B = p.B });
            }
            if (!segs.Any(s => s.Kind == "copy")) { note = Lang.T("không có đoạn nào copy nguyên được", "no part can be copied as is"); return Result.NotSuitable; }

            Directory.CreateDirectory(work);
            string srcSets = null;
            double total = segs.Sum(s => s.Weight), doneW = 0;
            for (int i = 0; i < segs.Count; i++) {
                if (cancelled) return Result.Cancelled;
                Seg s = segs[i];
                s.File = Path.Combine(work, "seg" + i.ToString("000") + ".ts");
                string ts = " -muxdelay 0 -muxpreload 0 -f mpegts -y " + Ffmpeg.Q(s.File);
                string args;
                if (s.Kind == "copy")
                    args = "-hide_banner -loglevel error -ss " + F(s.A) + " -i " + Ffmpeg.Q(src) + " -t " + F(s.B - s.A - 0.004)
                        + " -map 0:v:0 -c copy -bsf:v h264_mp4toannexb" + ts;
                else if (s.Kind == "enc")
                    args = "-hide_banner -loglevel error -ss " + F(s.A) + " -t " + F(s.B - s.A) + " -i " + Ffmpeg.Q(src)
                        + " -map 0:v:0 " + encArgs + " -fps_mode passthrough" + ts;
                else
                    args = "-hide_banner -loglevel error -ss " + F(s.A) + " -t " + F(s.B - s.A) + " -i " + Ffmpeg.Q(src)
                        + " -map 0:v:0 -vf \"setpts=(PTS-STARTPTS)/" + F(s.Speed) + ",fps=" + fps + "\" " + encArgs + ts;
                byte[] none;
                if (Exec(args, out err, out none) != 0 || !File.Exists(s.File)) { note = Ffmpeg.LastLine(err); return cancelled ? Result.Cancelled : Result.Failed; }

                // Đoạn mã hoá lại đầu tiên: thông số giải mã phải trùng video gốc, không thì ghép sẽ không chuẩn => cách cũ
                if (s.Kind != "copy" && srcSets == null) {
                    srcSets = ParamSets(src);
                    string mine = ParamSets(s.File);
                    if (srcSets == "" || mine != srcSets) { note = Lang.T("thông số mã hoá khác video gốc", "encoding parameters differ from the original"); return Result.NotSuitable; }
                }
                doneW += s.Weight;
                progress(Math.Min(0.95, doneW / Math.Max(0.001, total)));
            }

            // 3. Ghép (không mã hoá lại)
            string list = Path.Combine(work, "list.txt");
            File.WriteAllLines(list, segs.Select(s => "file '" + s.File.Replace("\\", "/").Replace("'", "'\\''") + "'").ToArray());
            string vout = audio ? Path.Combine(work, "video.mp4") : target;
            byte[] none2;
            if (Exec("-hide_banner -loglevel error -f concat -safe 0 -i " + Ffmpeg.Q(list) + " -map 0:v -c copy -movflags +faststart -y " + Ffmpeg.Q(vout), out err, out none2) != 0
                    || !File.Exists(vout)) { note = Ffmpeg.LastLine(err); return cancelled ? Result.Cancelled : Result.Failed; }

            // 3b. Có tiếng: cắt tiếng theo các đoạn (mã hoá lại tiếng: nhẹ, nhanh) rồi ghép với hình (copy)
            if (audio) {
                if (cancelled) return Result.Cancelled;
                string aout = Path.Combine(work, "audio.m4a");
                if (Exec("-hide_banner -loglevel error -i " + Ffmpeg.Q(src) + " -filter_complex \"" + EditAudioFilter(pieces, "[0:a]") + "\" -map \"[acat]\" -c:a aac -b:a 192k -y " + Ffmpeg.Q(aout), out err, out none2) != 0
                        || !File.Exists(aout)) { note = Lang.T("tiếng: ", "audio: ") + Ffmpeg.LastLine(err); return cancelled ? Result.Cancelled : Result.Failed; }
                progress(0.97);
                if (Exec("-hide_banner -loglevel error -i " + Ffmpeg.Q(vout) + " -i " + Ffmpeg.Q(aout) + " -map 0:v -map 1:a -c copy -movflags +faststart -y " + Ffmpeg.Q(target), out err, out none2) != 0
                        || !File.Exists(target)) { note = Lang.T("tiếng: ", "audio: ") + Ffmpeg.LastLine(err); return cancelled ? Result.Cancelled : Result.Failed; }
            }

            // 4. Kiểm tra: độ dài file ghép phải khớp độ dài dự kiến
            double expect = pieces.Sum(p => (p.B - p.A) / p.Speed);
            double got = Ffmpeg.Probe(exe, target).Duration;
            if (Math.Abs(got - expect) > Math.Max(0.3, expect * 0.01)) {
                note = Lang.F("độ dài sai ({0} giây, cần {1} giây)", "wrong length ({0} s, expected {1} s)", F(Math.Round(got, 2)), F(Math.Round(expect, 2)));
                return Result.Failed;
            }
            progress(1);
            int encoded = segs.Count(s => s.Kind != "copy");
            note = Lang.F("copy nguyên {0} đoạn, mã hoá lại {1} đoạn ngắn", "copied {0} parts as is, re-encoded {1} short parts", segs.Count - encoded, encoded);
            return Result.Ok;
        }

        // Thời điểm (giây) các khung khoá từ "-f framecrc" (dòng "0, dts, pts, ...", đơn vị theo "#tb 0: a/b")
        static List<double> Keyframes(string crc) {
            Match tb = Regex.Match(crc, @"#tb 0:\s*(\d+)/(\d+)");
            List<double> keys = new List<double>();
            if (!tb.Success) return keys;
            double scale = double.Parse(tb.Groups[1].Value, CultureInfo.InvariantCulture) / double.Parse(tb.Groups[2].Value, CultureInfo.InvariantCulture);
            foreach (string line in crc.Split('\n')) {
                if (!line.StartsWith("0,")) continue;
                string[] f = line.Split(',');
                long pts;
                if (f.Length > 2 && long.TryParse(f[2].Trim(), out pts)) keys.Add(pts * scale);
            }
            keys.Sort();
            return keys;
        }

        // SPS / PPS ở khung đầu của file (dạng hex, sắp xếp) để so 2 file có cùng thông số giải mã không
        string ParamSets(string file) {
            byte[] h264;
            string err;
            if (Exec("-hide_banner -loglevel error -i " + Ffmpeg.Q(file) + " -map 0:v:0 -c copy -frames:v 1 -bsf:v h264_mp4toannexb -f h264 -", out err, out h264) != 0 || h264 == null) return "";
            List<int> starts = new List<int>();
            for (int i = 0; i + 3 < h264.Length; i++)
                if (h264[i] == 0 && h264[i + 1] == 0 && h264[i + 2] == 1) starts.Add(i + 3);
            SortedSet<string> sets = new SortedSet<string>(StringComparer.Ordinal);
            for (int k = 0; k < starts.Count; k++) {
                int s = starts[k], e = k + 1 < starts.Count ? starts[k + 1] - 3 : h264.Length;
                while (e > s && h264[e - 1] == 0) e--;
                int type = h264[s] & 31;
                if ((type == 7 || type == 8) && e > s) sets.Add(BitConverter.ToString(h264, s, e - s));
            }
            return string.Join("|", sets.ToArray());
        }

        // Chạy ffmpeg (luồng nền), gom stderr, lấy stdout dạng byte; Cancel() => dừng ngay
        int Exec(string args, out string err, out byte[] stdout) {
            err = "";
            stdout = null;
            if (cancelled) return -2;
            StringBuilder sb = new StringBuilder();
            using (Process p = new Process()) {
                p.StartInfo = Ffmpeg.Psi(exe, args);
                p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                p.Start();
                proc = p;
                ChildJob.Add(p);
                p.BeginErrorReadLine();
                if (cancelled) { try { p.Kill(); } catch { } }
                using (MemoryStream ms = new MemoryStream()) {
                    p.StandardOutput.BaseStream.CopyTo(ms);
                    stdout = ms.ToArray();
                }
                p.WaitForExit();
                proc = null;
                lock (sb) err = sb.ToString();
                return cancelled ? -2 : p.ExitCode;
            }
        }
    }
}
