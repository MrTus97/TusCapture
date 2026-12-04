using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace TusCapture {

    // Nối nhiều video thành 1 video mới (video gốc giữ nguyên): cỡ khung theo video đầu tiên (video khác cỡ thêm viền đen),
    // chuyển cảnh: nối liền / mờ dần qua màu đen / qua màu trắng (0,5 giây). Video không có tiếng => im lặng đoạn đó
    public static class VideoMerge {
        public const string None = "none", FadeBlack = "fadeblack", FadeWhite = "fadewhite";
        public const double FadeSec = 0.5;

        static string F(double v) { return v.ToString("0.###", CultureInfo.InvariantCulture); }

        // Tham số ffmpeg (đã có -i các file, chưa có file ra). total = độ dài video nối (giây), null = lỗi (err)
        public static string Args(string exe, List<string> files, string transition, out double total, out string err) {
            total = 0;
            err = null;
            List<Ffmpeg.Info> infos = new List<Ffmpeg.Info>();
            foreach (string f in files) {
                Ffmpeg.Info i = Ffmpeg.Probe(exe, f);
                if (i.Duration <= 0 || i.Width <= 0) { err = Lang.F("không đọc được video {0}", "could not read the video {0}", Path.GetFileName(f)); return null; }
                infos.Add(i);
            }
            int w = infos[0].Width - infos[0].Width % 2, h = infos[0].Height - infos[0].Height % 2;
            double fps = infos[0].Fps > 0 && infos[0].Fps <= 120 ? Math.Round(infos[0].Fps) : 30;
            bool audio = infos.Any(i => i.HasAudio);
            // Chuyển cảnh không được dài quá nửa đoạn ngắn nhất
            double d = transition == None ? 0 : Math.Min(FadeSec, infos.Min(i => i.Duration) / 2 - 0.05);
            if (d < 0.1) d = 0;
            StringBuilder fc = new StringBuilder();
            for (int k = 0; k < infos.Count; k++) {
                double dur = infos[k].Duration;
                fc.Append("[" + k + ":v]scale=" + w + ":" + h + ":force_original_aspect_ratio=decrease,pad=" + w + ":" + h + ":(ow-iw)/2:(oh-ih)/2:color=black,setsar=1,fps="
                    + F(fps) + ",format=yuv420p,settb=AVTB,setpts=PTS-STARTPTS[v" + k + "];");
                if (audio) {
                    // Tiếng đúng bằng độ dài hình (thiếu thì đệm im lặng) => chuyển cảnh tiếng khớp chuyển cảnh hình
                    if (infos[k].HasAudio) fc.Append("[" + k + ":a]aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo,asetpts=PTS-STARTPTS,");
                    else fc.Append("anullsrc=r=48000:cl=stereo,");
                    fc.Append("apad=whole_dur=" + F(dur) + ",atrim=end=" + F(dur) + "[a" + k + "];");
                }
            }
            string vOut, aOut = null;
            if (d <= 0) {
                for (int k = 0; k < infos.Count; k++) fc.Append("[v" + k + "]" + (audio ? "[a" + k + "]" : ""));
                fc.Append("concat=n=" + infos.Count + ":v=1:a=" + (audio ? "1" : "0") + "[vo]" + (audio ? "[ao]" : ""));
                vOut = "[vo]";
                if (audio) aOut = "[ao]";
                total = infos.Sum(i => i.Duration);
            } else {
                string tr = transition == FadeWhite ? "fadewhite" : "fadeblack";
                string cv = "[v0]", ca = "[a0]";
                double offset = infos[0].Duration - d;
                for (int k = 1; k < infos.Count; k++) {
                    fc.Append(cv + "[v" + k + "]xfade=transition=" + tr + ":duration=" + F(d) + ":offset=" + F(offset) + "[x" + k + "];");
                    cv = "[x" + k + "]";
                    if (audio) {
                        fc.Append(ca + "[a" + k + "]acrossfade=d=" + F(d) + "[y" + k + "];");
                        ca = "[y" + k + "]";
                    }
                    offset += infos[k].Duration - d;
                }
                vOut = cv;
                if (audio) aOut = ca;
                total = infos.Sum(i => i.Duration) - d * (infos.Count - 1);
            }
            string fcs = fc.ToString().TrimEnd(';');
            StringBuilder a = new StringBuilder("-hide_banner -loglevel error -nostats -progress pipe:1");
            foreach (string f in files) a.Append(" -i " + Ffmpeg.Q(f));
            a.Append(" -filter_complex " + Ffmpeg.Q(fcs) + " -map " + Ffmpeg.Q(vOut));
            a.Append(aOut != null ? " -map " + Ffmpeg.Q(aOut) + " -c:a aac -b:a 192k" : " -an");
            a.Append(" " + Ffmpeg.H264Args(exe, false) + " -movflags +faststart");
            return a.ToString();
        }
    }

    // Hộp chọn video để nối: danh sách (video đang mở đứng đầu), thêm / lên / xuống / bỏ, kiểu chuyển cảnh
    public class MergeForm : Form {
        readonly ListBox list = new ListBox();
        readonly ComboBox trans = new ComboBox();
        readonly Button add = new Button(), up = new Button(), down = new Button(), remove = new Button(), ok = new Button(), cancel = new Button();
        readonly List<string> files = new List<string>();

        public List<string> Files { get { return files; } }
        public string Transition { get { return trans.SelectedIndex == 1 ? VideoMerge.FadeBlack : trans.SelectedIndex == 2 ? VideoMerge.FadeWhite : VideoMerge.None; } }

        public MergeForm(string current) {
            float dpi = Ui.Dpi();
            Func<int, int> D = v => (int)Math.Round(v * dpi);
            Text = Lang.T("Nối thêm video", "Append videos");
            Icon = Ui.AppIcon("");
            Font = new Font("Segoe UI", 9.75f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.White;
            ClientSize = new Size(D(560), D(400));
            int pad = D(16), bw = D(110);

            Label head = new Label();
            head.Text = Lang.T("Các video sẽ được nối theo thứ tự này (trên trước, dưới sau):", "The videos are joined in this order (top first):");
            head.Bounds = new Rectangle(pad, D(12), ClientSize.Width - pad * 2, D(22));
            head.UseMnemonic = false;
            Controls.Add(head);

            list.Bounds = new Rectangle(pad, D(38), ClientSize.Width - pad * 3 - bw, D(220));
            list.IntegralHeight = false;
            list.HorizontalScrollbar = true;
            Controls.Add(list);
            int bx = list.Right + pad, by = list.Top;
            foreach (Button b in new Button[] { add, up, down, remove }) {
                b.Bounds = new Rectangle(bx, by, bw, D(30));
                by += D(36);
                Controls.Add(b);
            }
            add.Text = Lang.T("Thêm video...", "Add videos...");
            up.Text = Lang.T("Lên", "Move up");
            down.Text = Lang.T("Xuống", "Move down");
            remove.Text = Lang.T("Bỏ khỏi danh sách", "Remove");
            add.Click += delegate { AddFiles(); };
            up.Click += delegate { MoveItem(-1); };
            down.Click += delegate { MoveItem(1); };
            remove.Click += delegate {
                int i = list.SelectedIndex;
                if (i < 0) return;
                files.RemoveAt(i);
                Fill(Math.Min(i, files.Count - 1));
            };
            list.SelectedIndexChanged += delegate { UpdateButtons(); };

            Label tl = new Label();
            tl.Text = Lang.T("Chuyển cảnh giữa các video:", "Transition between videos:");
            tl.AutoSize = true;
            tl.Location = new Point(pad, list.Bottom + D(18));
            Controls.Add(tl);
            trans.DropDownStyle = ComboBoxStyle.DropDownList;
            trans.Items.AddRange(new object[] {
                Lang.T("Không (nối liền)", "None (straight cut)"),
                Lang.T("Mờ dần qua màu đen (0,5 giây)", "Fade through black (0.5 s)"),
                Lang.T("Mờ dần qua màu trắng (0,5 giây)", "Fade through white (0.5 s)") });
            trans.SelectedIndex = 0;
            Controls.Add(trans);
            trans.Bounds = new Rectangle(tl.Left + tl.PreferredWidth + D(8), list.Bottom + D(14), D(260), D(26));

            Label info = new Label();
            info.Text = Lang.T("Lưu thành video mới <tên video đầu>_merged.mp4 cùng thư mục, các video gốc giữ nguyên. Khung hình theo cỡ video đầu tiên (video khác cỡ được thêm viền đen); video không có tiếng thì đoạn đó im lặng.",
                "Saved as a new video <first video name>_merged.mp4 in the same folder; the original videos are kept. The frame size follows the first video (other sizes get black bars); videos without audio are silent.");
            info.ForeColor = Color.FromArgb(100, 104, 112);
            info.Bounds = new Rectangle(pad, trans.Bottom + D(10), ClientSize.Width - pad * 2, D(52));
            info.UseMnemonic = false;
            Controls.Add(info);

            ok.Text = Lang.T("Nối video", "Join videos");
            ok.Font = new Font(Font, FontStyle.Bold);
            ok.Bounds = new Rectangle(ClientSize.Width - pad - D(90) - D(8) - D(130), ClientSize.Height - D(46), D(130), D(32));
            ok.DialogResult = DialogResult.OK;
            cancel.Text = Lang.T("Huỷ", "Cancel");
            cancel.Bounds = new Rectangle(ClientSize.Width - pad - D(90), ClientSize.Height - D(46), D(90), D(32));
            cancel.DialogResult = DialogResult.Cancel;
            Controls.Add(ok);
            Controls.Add(cancel);
            AcceptButton = ok;
            CancelButton = cancel;

            files.Add(current);
            Fill(0);
            Shown += delegate { if (files.Count < 2) AddFiles(); };
        }

        void AddFiles() {
            using (OpenFileDialog d = new OpenFileDialog()) {
                d.Title = Lang.T("Chọn video để nối thêm (chọn được nhiều)", "Select videos to append (multiple allowed)");
                d.Filter = "Video|*.mp4;*.mkv;*.mov;*.avi;*.wmv;*.webm|" + Lang.T("Tất cả", "All files") + "|*.*";
                d.Multiselect = true;
                if (files.Count > 0) d.InitialDirectory = Path.GetDirectoryName(files[files.Count - 1]);
                if (d.ShowDialog(this) != DialogResult.OK) return;
                files.AddRange(d.FileNames.OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
                Fill(files.Count - 1);
            }
        }

        void MoveItem(int dir) {
            int i = list.SelectedIndex, j = i + dir;
            if (i < 0 || j < 0 || j >= files.Count) return;
            string t = files[i];
            files[i] = files[j];
            files[j] = t;
            Fill(j);
        }

        void Fill(int sel) {
            list.BeginUpdate();
            list.Items.Clear();
            for (int i = 0; i < files.Count; i++) list.Items.Add((i + 1) + ".  " + Path.GetFileName(files[i]) + "   (" + Path.GetDirectoryName(files[i]) + ")");
            list.EndUpdate();
            if (sel >= 0 && sel < files.Count) list.SelectedIndex = sel;
            UpdateButtons();
        }

        void UpdateButtons() {
            int i = list.SelectedIndex;
            up.Enabled = i > 0;
            down.Enabled = i >= 0 && i < files.Count - 1;
            remove.Enabled = i >= 0 && files.Count > 1;
            ok.Enabled = files.Count >= 2;
        }
    }
}
