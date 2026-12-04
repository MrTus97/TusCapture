using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace TusCapture {

    // Hộp Thiết lập kiểu Windows 11 Settings: danh mục bên trái, mỗi thiết lập là 1 thẻ (icon + tên + mô tả, điều khiển bên phải).
    // Đổi là lưu ngay vào .env và áp dụng luôn (không có nút Lưu); giá trị sai báo đỏ ngay trên thẻ và không lưu.
    public class SettingsForm : Form {
        public const int PageGeneral = 0, PageCapture = 1, PageRecord = 2, PageDraw = 3, PageHotkeys = 4, PageWorkflow = 5, PageLog = 6, PageAbout = 7;

        readonly Tool tool;
        readonly float dpi;
        readonly SettingsNav nav;
        readonly Panel content = new Panel();
        readonly List<Control> pages = new List<Control>();
        readonly TextBox log = new TextBox();
        readonly Label savedTip = new Label();
        readonly Timer savedTimer = new Timer(), later = new Timer();
        readonly List<KeyValuePair<Control, Action>> refreshers = new List<KeyValuePair<Control, Action>>(); // cập nhật trạng thái (phím tắt, ffmpeg...) sau khi lưu
        int page;
        bool applying, stale;
        string laterKey, laterValue;
        SettingCard laterCard;

        int D(float v) { return (int)Math.Round(v * dpi); }

        public SettingsForm(Tool tool) {
            this.tool = tool;
            dpi = Ui.Dpi();
            Text = Lang.T("Thiết lập", "Settings");
            Icon = Ui.AppIcon("");
            Font = new Font("Segoe UI", 9.5f);
            BackColor = Fluent.Page;
            Size = new Size(D(1100), D(780));
            MinimumSize = new Size(D(780), D(540));
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = false;
            KeyPreview = true;

            string[][] items = {
                new string[] { Lang.T("Chung", "General"), "" },
                new string[] { Lang.T("Chụp & lưu ảnh", "Capture & images"), "" },
                new string[] { Lang.T("Quay video", "Screen recording"), "" },
                new string[] { Lang.T("Vẽ lên màn hình", "Draw on screen"), "" },
                new string[] { Lang.T("Phím tắt", "Hotkeys"), "" },
                new string[] { "Workflow", "" },
                new string[] { Lang.T("Nhật ký", "Log"), "" },
                new string[] { Lang.T("Giới thiệu", "About"), "" },
            };
            nav = new SettingsNav(dpi, items);
            nav.Dock = DockStyle.Left;
            nav.Width = D(280);
            nav.Picked += ShowPage;

            for (int i = 0; i < items.Length; i++) {
                Control p = i == PageLog ? BuildLogPage() : (Control)new SettingsPage(dpi, items[i][0]);
                p.Visible = false;
                pages.Add(p);
                content.Controls.Add(p);
            }
            content.Dock = DockStyle.Fill;
            content.BackColor = Fluent.Page;

            // "✔ Đã lưu" hiện thoáng qua ở góc trên bên phải sau mỗi lần lưu
            savedTip.AutoSize = true;
            savedTip.ForeColor = Fluent.Ok;
            savedTip.BackColor = Fluent.Page;
            savedTip.Font = new Font("Segoe UI", 9.5f);
            savedTip.Text = Lang.T("✔  Đã lưu", "✔  Saved");
            savedTip.Visible = false;
            content.Controls.Add(savedTip);
            content.Resize += delegate { savedTip.Location = new Point(content.Width - savedTip.Width - D(40), D(36)); };
            savedTimer.Interval = 1800;
            savedTimer.Tick += delegate { savedTimer.Stop(); savedTip.Visible = false; };
            later.Interval = 600;
            later.Tick += delegate { FlushLater(); };

            Controls.Add(content);
            Controls.Add(nav);

            log.Lines = tool.Lines.ToArray();
            tool.Logged += OnLogged;
            tool.ConfigChanged += OnConfig;
            tool.WorkflowChanged += OnWorkflowChanged;
            FormClosing += delegate(object s, FormClosingEventArgs e) {
                FlushLater();
                if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
            };
            VisibleChanged += delegate {
                if (!Visible) { FlushLater(); tool.ResumeHotkeys(); return; }
                if (stale) Rebuild();
            };
            // Chuyển sang app khác giữa lúc đang gán phím => bật lại phím tắt
            Deactivate += delegate { tool.ResumeHotkeys(); RefreshStatus(); };
            Activated += delegate { if (FocusedControl() is HotkeyBox) tool.SuspendHotkeys(); };
            Rebuild();
            ShowPage(0);
        }

        Control FocusedControl() {
            Control f = ActiveControl;
            while (f is ContainerControl && ((ContainerControl)f).ActiveControl != null) f = ((ContainerControl)f).ActiveControl;
            return f;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys k) {
            if (k == Keys.Escape && !(FocusedControl() is HotkeyBox)) { Hide(); return true; }
            return base.ProcessCmdKey(ref msg, k);
        }

        protected override void Dispose(bool disposing) {
            tool.Logged -= OnLogged;
            tool.ConfigChanged -= OnConfig;
            tool.WorkflowChanged -= OnWorkflowChanged;
            if (disposing) { savedTimer.Dispose(); later.Dispose(); }
            base.Dispose(disposing);
        }

        public void ShowTab(int i) {
            ShowPage(i);
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }

        void ShowPage(int i) {
            page = Math.Max(0, Math.Min(pages.Count - 1, i));
            for (int k = 0; k < pages.Count; k++) pages[k].Visible = k == page;
            nav.Selected = page;
            SettingsPage sp = pages[page] as SettingsPage;
            if (sp != null) sp.Relayout();
            savedTip.BringToFront();
        }

        void OnLogged(string line) {
            if (IsDisposed) return;
            log.AppendText(line + "\r\n");
        }

        // Cấu hình đổi từ nơi khác (sửa .env, Đọc lại .env, Thiết lập vẽ...) => dựng lại các trang; do chính hộp này lưu thì thôi
        void OnConfig() {
            if (IsDisposed || applying) return;
            if (Visible) Rebuild(); else stale = true;
        }

        void OnWorkflowChanged() {
            if (IsDisposed || applying) return;
            if (Visible) { BuildHotkeys(); BuildWorkflow(); } else stale = true;
        }

        // ---------- Lưu ----------

        // Ghi 1 giá trị vào .env rồi nạp lại cấu hình => áp dụng ngay (phím tắt đăng ký lại, cửa sổ chính cập nhật)
        void Apply(string key, string value, SettingCard card) {
            if (tool.Env == null) return;
            value = value ?? "";
            if (card != null && card.Error != "") { card.Error = ""; Relayout(card); }
            if (tool.Env.Raw(key) == value) return;
            tool.Env.Set(key, value);
            applying = true;
            try { tool.LoadEnv(); } finally { applying = false; }
            RefreshStatus();
            savedTip.Visible = true;
            savedTip.BringToFront();
            savedTimer.Stop();
            savedTimer.Start();
        }

        // Ô số: bấm − / + liên tục => chỉ lưu khi dừng tay
        void ApplyLater(string key, string value, SettingCard card) {
            if (laterKey != null && laterKey != key) FlushLater();
            laterKey = key;
            laterValue = value;
            laterCard = card;
            later.Stop();
            later.Start();
        }

        void FlushLater() {
            later.Stop();
            if (laterKey == null) return;
            string k = laterKey, v = laterValue;
            SettingCard c = laterCard;
            laterKey = null;
            tool.Safe(delegate { Apply(k, v, c); });
        }

        void Watch(Control c, Action a) { refreshers.Add(new KeyValuePair<Control, Action>(c, a)); }

        void RefreshStatus() {
            refreshers.RemoveAll(x => x.Key.IsDisposed);
            foreach (KeyValuePair<Control, Action> x in refreshers.ToArray()) x.Value();
        }

        void Fail(SettingCard card, string err) {
            card.Error = err ?? "";
            Relayout(card);
        }

        static void Relayout(Control c) {
            for (Control p = c; p != null; p = p.Parent) {
                SettingsPage sp = p as SettingsPage;
                if (sp != null) { sp.Relayout(); return; }
            }
        }

        // ---------- Điều khiển ----------

        FluentButton Button(string text, bool accent, Action a) {
            FluentButton b = new FluentButton(dpi);
            b.Text = text;
            b.Accent = accent;
            b.FitWidth();
            if (a != null) b.Click += delegate { tool.Safe(a); };
            return b;
        }

        FluentButton IconButton(string glyph, string tip, Action a) {
            FluentButton b = new FluentButton(dpi);
            b.Glyph = glyph;
            b.Width = D(32);
            b.Click += delegate { tool.Safe(a); };
            new ToolTip().SetToolTip(b, tip);
            return b;
        }

        ToggleSwitch Toggle(SettingCard card, string key, bool value) {
            ToggleSwitch t = new ToggleSwitch(dpi);
            t.Checked = value;
            t.Toggled += delegate { tool.Safe(delegate { Apply(key, t.Checked ? "true" : "false", card); }); };
            return card.Add(t);
        }

        FluentNumber Number(SettingCard card, string key, int value, int min, int max, int step) {
            FluentNumber n = new FluentNumber(dpi, 116, min, max, step, value);
            n.Changed += delegate { ApplyLater(key, n.Value.ToString(), card); };
            return card.Add(n);
        }

        // Ô chữ: lưu khi rời ô / Enter; check trả về lỗi (null = hợp lệ)
        FluentTextBox TextField(SettingCard card, string key, string value, int width, Func<string, string> check) {
            FluentTextBox t = new FluentTextBox(dpi, width);
            t.Content = value;
            Action commit = delegate {
                string v = t.Content.Trim();
                string err = check == null ? null : check(v);
                if (err != null) { Fail(card, err); return; }
                tool.Safe(delegate { Apply(key, v, card); });
            };
            t.Box.Leave += delegate { commit(); };
            t.Box.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; commit(); } };
            return card.Add(t);
        }

        ColorPick ColorField(SettingCard card, string key, Color value) {
            ColorPick c = new ColorPick(dpi);
            c.Value = Util.ParseColor(tool.Env.Raw(key), value);
            c.Click += delegate {
                using (ColorDialog d = new ColorDialog()) {
                    d.Color = c.Value;
                    d.FullOpen = true;
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    c.Value = d.Color;
                    tool.Safe(delegate { Apply(key, Util.ColorText(d.Color), card); });
                }
            };
            return card.Add(c);
        }

        FluentCombo Combo(SettingCard card, string[][] choices, string value, Action<string> changed) {
            FluentCombo c = new FluentCombo(dpi);
            foreach (string[] ch in choices) c.Add(ch[0], ch[1]);
            c.Value = value;
            c.Width = Math.Max(D(150), c.WidestWidth());
            c.Changed += delegate { tool.Safe(delegate { changed(c.Value); }); };
            return card.Add(c);
        }

        int IntOf(string key, int def) {
            int v;
            return int.TryParse(tool.Env.Raw(key), out v) ? v : def;
        }

        static string NotEmpty(string v) { return v == "" ? Lang.T("không được để trống", "must not be empty") : null; }

        // ---------- Dựng các trang ----------

        void Rebuild() {
            if (IsDisposed || tool.Env == null) return;
            stale = false;
            refreshers.Clear();
            BuildGeneral();
            BuildCapture();
            BuildRecord();
            BuildDraw();
            BuildHotkeys();
            BuildWorkflow();
            BuildAbout();
        }

        SettingsPage Page(int i) {
            SettingsPage p = (SettingsPage)pages[i];
            p.Clear();
            return p;
        }

        void Done(SettingsPage p) { if (p.Visible) p.Relayout(); }

        void BuildGeneral() {
            SettingsPage p = Page(PageGeneral);
            SettingCard c = p.Card("", Lang.T("Ngôn ngữ", "Language"), Lang.T("Ngôn ngữ của giao diện TusCapture. Đổi là áp dụng ngay.", "The TusCapture display language. Changes apply right away."));
            FluentCombo lang = null;
            lang = Combo(c, new string[][] { new string[] { "auto", Lang.Name("auto") }, new string[] { "vi", "Tiếng Việt" }, new string[] { "en", "English" } }, Lang.Setting, delegate(string code) {
                Editor ed = Owner as Editor;
                if (ed == null) { Apply("LANGUAGE", code, null); return; }
                // Cửa sổ chính dựng lại bằng ngôn ngữ mới rồi mở lại trang này; huỷ giữa chừng => trả ô chọn về như cũ
                BeginInvoke((Action)delegate {
                    ed.SwitchLanguage(code, PageGeneral);
                    if (!IsDisposed) lang.Value = Lang.Setting;
                });
            });

            c = p.Card("", Lang.T("Kêu bíp khi chụp xong", "Beep after capturing"), Lang.T("Âm báo ngắn mỗi lần chụp màn hình", "A short sound after each screenshot"));
            Toggle(c, "BEEP", tool.BeepOn);

            c = p.Card("", Lang.T("Số ảnh mở sẵn ở preview", "Images to preview"),
                Lang.T("Số ảnh mới nhất được mở sẵn khi chụp xong / khi mở TusCapture", "How many of the newest images open after capturing / when TusCapture starts"));
            Number(c, "PREVIEW_MAX", Math.Max(1, Math.Min(9, tool.PreviewMax)), 1, 9, 1);

            c = p.Card("", Lang.T("File cấu hình", "Config file"), tool.EnvPath);
            c.Add(Button(Lang.T("Mở bằng Notepad", "Open in Notepad"), false, delegate { Process.Start("notepad.exe", "\"" + tool.EnvPath + "\""); }));
            c.Add(Button(Lang.T("Đọc lại", "Reload"), false, tool.LoadEnv));
            Done(p);
        }

        void BuildCapture() {
            SettingsPage p = Page(PageCapture);
            SettingCard dir = p.Card("", Lang.T("Thư mục ảnh", "Image folder"), tool.SnapRoot());
            dir.Add(Button(Lang.T("Đổi thư mục...", "Change..."), false, delegate {
                using (FolderBrowserDialog d = new FolderBrowserDialog()) {
                    d.SelectedPath = tool.SnapRoot();
                    if (d.ShowDialog(this) == DialogResult.OK) Apply("SNAP_DIR", d.SelectedPath, dir);
                    dir.Desc = tool.SnapRoot();
                    Relayout(dir);
                }
            }));
            dir.Add(Button(Lang.T("Mở", "Open"), false, delegate { Util.OpenFolder(tool.SnapRoot()); }));

            SettingCard c;

            c = p.Card("", Lang.T("Chụp xong copy luôn vào clipboard", "Copy to the clipboard after capturing"),
                Lang.T("Áp dụng cho mọi lệnh chụp. Chỉ muốn vài lệnh: bật \"Copy vào clipboard\" trong bước Chụp màn hình của lệnh đó (Workflow).",
                    "Applies to every capture command. For only some commands: turn on \"Copy to clipboard\" in that command's Capture screen step (Workflow)."));
            Toggle(c, "COPY_TO_CLIPBOARD", tool.CopyClipboard);

            // Copy chữ (OCR): phím tắt + ngôn ngữ OCR của Windows
            string ok2 = tool.Env.Get("OCR_HOTKEY", "");
            c = p.Card("\\uE8C8", Lang.T("Copy chữ trong ảnh (OCR)", "Copy text from images (OCR)"),
                Lang.T("Phím tắt: ", "Hotkey: ") + (ok2 == "" ? Lang.T("chưa gán (gán ở trang Phím tắt)", "not set (set it on the Hotkeys page)") : ok2)
                + Lang.T(" => kéo chọn vùng, chữ vào clipboard. Có cả nút Copy chữ trong trình sửa ảnh và bước workflow. Dùng OCR có sẵn của Windows (offline). Tự động = đọc cả tiếng Anh + tiếng Nhật... (các ngôn ngữ OCR đã cài) rồi ghép lại; Windows chưa có OCR tiếng Việt nên chữ tiếng Việt sẽ không dấu.",
                    " => drag over an area, the text goes to the clipboard. Also a Copy text button in the image editor and a workflow step. Uses the built-in Windows OCR (offline). Automatic = reads with every installed OCR language (e.g. English + Japanese) and merges the results."));
            List<string[]> ol = new List<string[]>();
            ol.Add(new string[] { "", Lang.T("Tự động (mọi ngôn ngữ OCR đã cài)", "Automatic (all installed OCR languages)") });
            foreach (Ocr.Lang2 x in Ocr.Languages()) ol.Add(new string[] { x.Tag, x.Name });
            SettingCard oc = c;
            Combo(c, ol.ToArray(), tool.OcrLanguage, v => Apply("OCR_LANGUAGE", v, oc));

            c = p.Card("", Lang.T("Hậu tố ảnh gộp", "Merged image suffix"),
                Lang.F("Ctrl+S gộp ảnh + hình vẽ thành <tên gốc>{0}.png. Hình vẽ luôn tự lưu riêng, ảnh gốc giữ nguyên.",
                    "Ctrl+S merges image + drawings into <original name>{0}.png. Drawings are always saved separately, the original image is kept.", tool.EditSuffix));
            TextField(c, "EDIT_SUFFIX", tool.Env.Raw("EDIT_SUFFIX") == "" ? tool.EditSuffix : tool.Env.Raw("EDIT_SUFFIX"), 140,
                v => v == "" ? Lang.T("không được để trống (sẽ trùng tên ảnh gốc)", "must not be empty (would clash with the original image name)") : null);

            c = p.Card("", Lang.T("Vùng chụp, tiền tố tên file, phím chụp", "Capture area, file name prefix, capture hotkey"),
                Lang.T("Đặt trong bước \"Chụp màn hình\" của từng lệnh workflow. Tên file ảnh: <tiền tố>_<yyyyMMddHHmmss>.png",
                    "Set in the \"Capture screen\" step of each workflow command. Image file name: <prefix>_<yyyyMMddHHmmss>.png"));
            c.Add(Button(Lang.T("Soạn workflow...", "Edit workflows..."), false, delegate { WorkflowForm.Open(tool, Owner as Form ?? this); }));
            Done(p);
        }

        void BuildRecord() {
            SettingsPage p = Page(PageRecord);
            string key = tool.RecHotkey;
            SettingCard c = p.Card("", Lang.T("Quay màn hình", "Record screen"),
                Lang.T("Phím tắt: ", "Hotkey: ") + (key == "" ? Lang.T("chưa gán (gán ở trang Phím tắt)", "not set (set it on the Hotkeys page)") : key)
                + Lang.T(". Chọn vùng / toàn màn hình rồi quay, bấm lần nữa để dừng. Video lưu cùng thư mục ảnh, quay xong tự mở trình sửa video.",
                    ". Choose a region / full screen and record, press again to stop. Videos are saved in the image folder; the video editor opens when done.") + " " + tool.RecKeysHint() + ".");
            c.Add(Button(Lang.T("Quay màn hình", "Record screen"), true, tool.ToggleRecord));
            c.Add(Button(Lang.T("Sửa video...", "Edit video..."), false, delegate {
                using (OpenFileDialog d = new OpenFileDialog()) {
                    d.Filter = "Video|*.mp4;*.mkv;*.mov;*.avi;*.wmv;*.webm|" + Lang.T("Tất cả", "All files") + "|*.*";
                    d.InitialDirectory = tool.SnapRoot();
                    if (d.ShowDialog(this) == DialogResult.OK) VideoEditor.Open(tool, d.FileName);
                }
            }));

            // ffmpeg: trạng thái cập nhật sau mỗi lần đổi
            SettingCard ff = p.Card("", "ffmpeg", "");
            Action ffState = delegate {
                string found = tool.FfmpegExe();
                ff.Desc = found == null ? Lang.T("Chưa có ffmpeg: bấm Cài tự động (winget) hoặc Chọn file ffmpeg.exe", "ffmpeg not found: click Auto install (winget) or Browse for ffmpeg.exe")
                    : Lang.T("✔ Đang dùng ", "✔ Using ") + found + (tool.Env.Raw("FFMPEG_EXE") == "" ? Lang.T("  (tự tìm)", "  (auto-detected)") : "");
                ff.DescColor = found == null ? Fluent.Error : Fluent.Ok;
                Relayout(ff);
            };
            ff.Add(Button(Lang.T("Chọn file...", "Browse..."), false, delegate {
                using (OpenFileDialog d = new OpenFileDialog()) {
                    d.Filter = "ffmpeg.exe|ffmpeg.exe|" + Lang.T("Chương trình", "Programs") + "|*.exe";
                    if (d.ShowDialog(this) == DialogResult.OK) Apply("FFMPEG_EXE", Ffmpeg.Portable(d.FileName), ff);
                }
            }));
            if (!AppInfo.Packaged) ff.Add(Button(Lang.T("Cài tự động", "Auto install"), false, delegate { FfmpegSetupForm.ShowFor(tool, delegate { tool.LoadEnv(); }); }));
            if (tool.Env.Raw("FFMPEG_EXE") != "") ff.Add(Button(Lang.T("Tự tìm", "Auto-detect"), false, delegate { Apply("FFMPEG_EXE", "", ff); }));
            Watch(ff, ffState);
            ffState();

            c = p.Card("", Lang.T("Khung hình / giây", "Frames per second"), Lang.T("60 = mượt nhất. Thấp hơn thì file nhẹ hơn, ít tốn CPU hơn.", "60 = smoothest. Lower makes smaller files and uses less CPU."));
            Number(c, "REC_FPS", tool.RecFps, 5, 60, 5);
            c = p.Card("", Lang.T("Đếm ngược", "Countdown"), Lang.T("Số giây chờ trước khi bắt đầu quay (0 = quay ngay)", "Seconds to wait before recording starts (0 = start right away)"));
            Number(c, "REC_COUNTDOWN", tool.RecCountdown, 0, 10, 1);
            c = p.Card("", Lang.T("Quay cả con trỏ chuột", "Record the mouse pointer"), "");
            Toggle(c, "REC_MOUSE", tool.Env.Bool("REC_MOUSE", true));

            // Ghi âm khi quay (bật / tắt nhanh ở hộp Quay màn hình)
            p.Section(Lang.T("Âm thanh", "Audio"));
            RecAudio ra = tool.RecAudioPrefs;
            c = p.Card("\uE767", Lang.T("Ghi âm thanh máy tính", "Record computer audio"),
                Lang.T("Tiếng phát ra loa / tai nghe (video, nhạc, cuộc gọi...)", "What plays on your speakers / headphones (videos, music, calls...)"));
            Toggle(c, "REC_AUDIO_SYSTEM", ra.System);
            c = p.Card("\uE720", Lang.T("Ghi âm micro", "Record the microphone"),
                Lang.T("Bật / tắt nhanh ở hộp Quay màn hình (có thanh đo mức âm để thử micro trước khi quay)", "Quick toggle in the Record screen dialog (with a level meter to test the microphone before recording)"));
            Toggle(c, "REC_AUDIO_MIC", ra.Mic);
            string defMic;
            List<AudioCapture.Device> micList = AudioCapture.Mics(out defMic);
            AudioCapture.Device dm = micList.FirstOrDefault(m => m.Id == defMic);
            List<string[]> mc = new List<string[]>();
            mc.Add(new string[] { "", Lang.T("Mặc định của Windows", "Windows default") + (dm != null && dm.Name != "" ? " (" + dm.Name + ")" : "") });
            foreach (AudioCapture.Device m in micList) mc.Add(new string[] { m.Id, m.Name == "" ? m.Id : m.Name });
            // Micro đã chọn trước đây giờ không cắm => vẫn hiện để không mất lựa chọn
            if (ra.MicId != "" && !micList.Any(m => m.Id == ra.MicId)) mc.Add(new string[] { ra.MicId, Lang.T("(micro đã chọn – đang không cắm)", "(selected microphone – not connected)") });
            c = p.Card("", Lang.T("Micro dùng để ghi", "Microphone to use"), "");
            SettingCard micCard = c;
            Combo(c, mc.ToArray(), ra.MicId, v => Apply("REC_MIC_DEVICE", v, micCard));
            c = p.Card("", Lang.T("Lọc tạp âm micro", "Reduce microphone noise"),
                Lang.T("Giảm tiếng ồn nền (quạt, tiếng xì) và tiếng ù tần số thấp khi lưu video", "Reduce background noise (fans, hiss) and low rumble when the video is saved"));
            Toggle(c, "REC_MIC_DENOISE", ra.Denoise);

            // Phóng to khi quay (LiveZoom): phím tắt + mức mặc định (Ctrl+↑ / ↓ lúc đang phóng to cũng lưu lại mức mới)
            p.Section(Lang.T("Phóng to khi quay", "Zoom while recording"));
            string zk = tool.Env.Get("LIVEZOOM_HOTKEY", "");
            c = p.Card("\uE71E", Lang.T("Phóng to quanh con trỏ", "Zoom in around the pointer"),
                Lang.T("Phím tắt: ", "Hotkey: ") + (zk == "" ? Lang.T("chưa gán (gán ở trang Phím tắt)", "not set (set it on the Hotkeys page)") : zk)
                + Lang.T(" hoặc nút kính lúp trên thanh quay. Vùng phóng to đi theo con trỏ, vẫn bấm / gõ / cuộn chuột bình thường, video ghi lại hình phóng to. Ctrl+↑ / ↓: đổi mức.",
                    " or the magnifier button on the recording bar. The zoomed view follows the pointer, you can still click / type / scroll, and the video shows the zoom. Ctrl+Up / Down: change the level."));
            List<string[]> lv = new List<string[]>();
            for (float z = LiveZoom.MinLevel; z <= LiveZoom.MaxLevel + 0.01f; z += LiveZoom.Step) lv.Add(new string[] { LiveZoom.LevelText(z), LiveZoom.LevelText(z) + "x" });
            SettingCard zc = c;
            Combo(c, lv.ToArray(), LiveZoom.LevelText(tool.ZoomLevel), v => Apply("LIVEZOOM_LEVEL", v, zc));
            c.Add(Button(Lang.T("Đổi phím tắt", "Change hotkey"), false, delegate { ShowPage(PageHotkeys); }));

            p.Section(Lang.T("File video", "Video file"));
            c = p.Card("", Lang.T("Tên video", "Video name"), Lang.T("= {name} trong tên file video", "= {name} in the video file name"));
            TextField(c, "REC_NAME", tool.Env.Raw("REC_NAME") == "" ? "REC" : tool.Env.Raw("REC_NAME"), 140, NotEmpty);
            c = p.Card("", Lang.T("Tên file video", "Video file name"), Lang.T("vd REC_20261125_101500_123.mp4, luôn lưu dạng .mp4", "e.g. REC_20261125_101500_123.mp4, always saved as .mp4"));
            TextField(c, "REC_FILE", tool.Env.Raw("REC_FILE") == "" ? "{name}_{datetime}.mp4" : tool.Env.Raw("REC_FILE"), 240, NotEmpty);

            p.Section(Lang.T("Hiệu ứng chuột trong video", "Mouse effects in the video"));
            c = p.Card("", Lang.T("Tô sáng con trỏ", "Highlight the pointer"), Lang.T("Vòng màu đi theo con trỏ trong video", "A colored circle follows the pointer in the video"));
            Toggle(c, "REC_CURSOR_HIGHLIGHT", tool.RecHighlight);
            c = p.Card("", Lang.T("Màu tô sáng", "Highlight color"), "");
            ColorField(c, "REC_CURSOR_COLOR", Color.FromArgb(255, 245, 157));
            c = p.Card("", Lang.T("Cỡ tô sáng (px)", "Highlight size (px)"), "");
            Number(c, "REC_CURSOR_SIZE", IntOf("REC_CURSOR_SIZE", 56), 16, 300, 4);
            c = p.Card("", Lang.T("Độ đậm tô sáng (%)", "Highlight opacity (%)"), "");
            Number(c, "REC_CURSOR_OPACITY", IntOf("REC_CURSOR_OPACITY", 45), 5, 100, 5);
            c = p.Card("", Lang.T("Hiệu ứng khi click chuột", "Mouse click effects"), "");
            Toggle(c, "REC_CLICKS", tool.RecClicks);
            string[][] fx = { new string[] { "ripple", Lang.T("Vòng sóng", "Ripple") }, new string[] { "dot", Lang.T("Chấm tròn", "Dot") }, new string[] { "none", Lang.T("Tắt", "Off") } };
            foreach (string side in new string[] { "LEFT", "RIGHT" }) {
                string k = "REC_CLICK_" + side;
                SettingCard sc = p.Card(side == "LEFT" ? "" : "", side == "LEFT" ? Lang.T("Click trái", "Left click") : Lang.T("Click phải", "Right click"), "");
                Combo(sc, fx, Tool.ClickFxName(tool.Env.Raw(k)), v => Apply(k, v, sc));
                ColorField(sc, k + "_COLOR", side == "LEFT" ? Color.FromArgb(30, 136, 229) : Color.FromArgb(229, 57, 53));
            }
            c = p.Card("", Lang.T("Cỡ hiệu ứng click (px)", "Click effect size (px)"), Lang.T("Đường kính lớn nhất", "Largest diameter"));
            Number(c, "REC_CLICK_SIZE", IntOf("REC_CLICK_SIZE", 70), 20, 400, 5);

            p.Section(Lang.T("Xuất GIF", "GIF export"));
            c = p.Card("", Lang.T("Khung hình / giây của GIF", "GIF frames per second"), "");
            Number(c, "GIF_FPS", tool.GifFps, 5, 30, 1);
            c = p.Card("", Lang.T("Chiều rộng tối đa của GIF (px)", "GIF max width (px)"), Lang.T("0 = giữ nguyên kích thước video", "0 = keep the video size"));
            Number(c, "GIF_WIDTH", tool.GifWidth, 0, 3840, 160);
            Done(p);
        }

        void BuildDraw() {
            SettingsPage p = Page(PageDraw);
            Func<string, string> key = k => tool.Env.Get(k, "") == "" ? Lang.T("(chưa gán)", "(not set)") : tool.Env.Get(k, "");
            // Mũi tên / khung không gán phím => vẽ bằng bút + giữ phím
            Func<string, string, string> keyOr = (k, alt) => tool.Env.Get(k, "") == "" ? alt : tool.Env.Get(k, "");
            SettingCard c = p.Card("", Lang.T("Phím tắt vẽ", "Drawing hotkeys"), Lang.F(
                "Bút {8} · Mũi tên {0} · Khung {1} · Tô sáng {2} · Chữ {3} · Làm mờ {4} · Số {5} · Chọn / di chuyển {6} · Xoá hết {7}. Đang vẽ: giữ Shift / Ctrl / Tab / Ctrl+Shift = đường thẳng / khung / elip / mũi tên; R G B Y O P đổi màu (Shift = bút tô sáng); Ctrl + lăn chuột: độ dày; Ctrl+Z: hoàn tác; W / K: bảng trắng / đen; E: xoá hết. Bấm lại phím đó hoặc Esc để thôi vẽ (hình vẫn giữ). Hình vẽ có trong video và ảnh chụp.",
                "Pen {8} · Arrow {0} · Rectangle {1} · Highlight {2} · Text {3} · Blur {4} · Number {5} · Select / move {6} · Clear all {7}. While drawing: hold Shift / Ctrl / Tab / Ctrl+Shift = line / rectangle / ellipse / arrow; R G B Y O P change the color (Shift = highlighter pen); Ctrl + mouse wheel: line width; Ctrl+Z: undo; W / K: whiteboard / blackboard; E: erase all. Press the same key again or Esc to stop drawing (drawings stay). Drawings appear in videos and screenshots.",
                keyOr("DRAW_ARROW_HOTKEY", Lang.T("bút + giữ Ctrl+Shift", "pen + hold Ctrl+Shift")), keyOr("DRAW_RECT_HOTKEY", Lang.T("bút + giữ Ctrl", "pen + hold Ctrl")), key("DRAW_HIGHLIGHT_HOTKEY"), key("DRAW_TEXT_HOTKEY"),
                key("DRAW_BLUR_HOTKEY"), key("DRAW_NUMBER_HOTKEY"), key("DRAW_MOVE_HOTKEY"), key("DRAW_CLEAR_HOTKEY"), key("DRAW_PEN_HOTKEY")));
            c.Add(Button(Lang.T("Đổi phím tắt", "Change hotkeys"), false, delegate { ShowPage(PageHotkeys); }));
            c = p.Card("", Lang.T("Màu mũi tên / khung / chữ / số", "Arrow / rectangle / text / number color"), "");
            ColorField(c, "DRAW_COLOR", tool.Annot.InkColor);
            c = p.Card("", Lang.T("Màu tô sáng", "Highlight color"), "");
            ColorField(c, "DRAW_HIGHLIGHT_COLOR", tool.Annot.MarkColor);
            c = p.Card("", Lang.T("Độ dày nét (px)", "Line thickness (px)"), "");
            Number(c, "DRAW_THICK", tool.Annot.Thick, 1, 20, 1);
            Done(p);
        }

        static string HotkeyGlyph(string key) {
            switch (key) {
                case "REC_HOTKEY": return "";
                case "DRAW_ARROW_HOTKEY": return "";
                case "DRAW_PEN_HOTKEY": return "\uEE56";
                case "LIVEZOOM_HOTKEY": return "\uE71E";
                case "OCR_HOTKEY": return "\uE8C8";
                case "REC_PAUSE_HOTKEY": return "\uE769";
                case "REC_STOP_HOTKEY": return "\uE71A";
                case "REC_CANCEL_HOTKEY": return "\uE711";
                case "DRAW_RECT_HOTKEY": return "";
                case "DRAW_HIGHLIGHT_HOTKEY": return "";
                case "DRAW_TEXT_HOTKEY": return "";
                case "DRAW_BLUR_HOTKEY": return "";
                case "DRAW_NUMBER_HOTKEY": return "";
                case "DRAW_MOVE_HOTKEY": return "";
                case "DRAW_CLEAR_HOTKEY": return "";
                case "TOGGLE_HOTKEY": return "";
            }
            return "";
        }

        // Trạng thái 1 phím: chưa gán / đang hoạt động / lỗi đăng ký
        void HotkeyState(SettingCard c, string key, string value) {
            string err;
            tool.HotkeyStatus.TryGetValue(key, out err);
            if ((value ?? "").Trim() == "") { c.Desc = Lang.T("Chưa gán", "Not set"); c.DescColor = Fluent.Sub; }
            else if (string.IsNullOrEmpty(err)) {
                bool recOnly = tool.SystemHotkeyDefs().Any(d => d.Key == key && d.RecOnly);
                c.Desc = recOnly ? Lang.T("✔ Dùng khi đang quay (chỉ chiếm phím trong lúc quay)", "✔ Used while recording (the key is only taken during recording)") : Lang.T("✔ Đang hoạt động", "✔ Active");
                c.DescColor = Fluent.Ok;
            }
            else { c.Desc = "✖ " + err; c.DescColor = Fluent.Error; }
        }

        // Phím mới trùng phím chung khác / phím của lệnh trong workflow đang dùng? (null = không trùng)
        string HotkeyConflict(string key, string v) {
            uint m1, k1;
            if (v == "") return null;
            if (!Util.TryHotkey(v, out m1, out k1)) return Lang.T("phím tắt không hợp lệ", "invalid hotkey");
            foreach (Tool.HotkeyDef d in tool.SystemHotkeyDefs()) {
                uint m2, k2;
                if (d.Key != key && Util.TryHotkey(tool.Env.Raw(d.Key), out m2, out k2) && m1 == m2 && k1 == k2)
                    return Lang.F("{0} đang dùng cho \"{1}\"", "{0} is already used for \"{1}\"", v, d.Label);
            }
            if (tool.ActiveWorkflow != null)
                foreach (WfCmd c in tool.ActiveWorkflow.Commands) {
                    uint m2, k2;
                    if (Util.TryHotkey(c.Hotkey, out m2, out k2) && m1 == m2 && k1 == k2)
                        return Lang.F("{0} đang dùng cho lệnh \"{1}\" của workflow {2}", "{0} is already used by command \"{1}\" of workflow {2}", v, c.Name, tool.ActiveWorkflow.Name);
                }
            return null;
        }

        void BuildHotkeys() {
            SettingsPage p = Page(PageHotkeys);
            p.Note(Lang.T("Phím tắt chung, dùng được ở mọi nơi (kể cả khi TusCapture đang thu nhỏ). Bấm vào ô rồi bấm tổ hợp phím (Backspace: xoá, Esc: huỷ); đổi là áp dụng ngay. "
                + "Phím chụp ảnh / sao chép / dán... là phím của từng lệnh trong workflow.",
                "System-wide hotkeys that work anywhere (even while TusCapture is minimized). Click a box and press a key combination (Backspace: clear, Esc: cancel); changes apply right away. "
                + "Hotkeys for capturing / copying / pasting... belong to each command in the workflow."));
            foreach (Tool.HotkeyDef d in tool.SystemHotkeyDefs()) {
                Tool.HotkeyDef def = d;
                SettingCard c = p.Card(HotkeyGlyph(d.Key), d.Label, "");
                HotkeyState(c, d.Key, tool.Env.Raw(d.Key));
                HotkeyBox hb = new HotkeyBox();
                hb.Text = hb.Original = tool.Env.Raw(d.Key);
                hb.BorderStyle = BorderStyle.None;
                hb.Font = new Font("Segoe UI", 9.75f);
                FluentTextBox frame = new FluentTextBox(dpi, 150);
                frame.Controls.Remove(frame.Box);
                hb.Dock = DockStyle.Fill;
                frame.Controls.Add(hb);
                frame.Cursor = Cursors.Hand;
                hb.GotFocus += delegate { frame.Invalidate(); };
                hb.LostFocus += delegate { frame.Invalidate(); };
                hb.Enter += delegate { tool.SuspendHotkeys(); };
                hb.Leave += delegate {
                    tool.ResumeHotkeys();
                    // Phím bị từ chối (trùng / sai) => ô trở lại phím đang dùng
                    if (hb.Text.Trim() != tool.Env.Raw(def.Key)) hb.Text = hb.Original = tool.Env.Raw(def.Key);
                    RefreshStatus();
                };
                hb.TextChanged += delegate {
                    string v = hb.Text.Trim();
                    if (v == tool.Env.Raw(def.Key)) { if (c.Error != "") Fail(c, null); return; }
                    string err = HotkeyConflict(def.Key, v);
                    if (err != null) { Fail(c, err); return; }
                    tool.Safe(delegate { Apply(def.Key, v, c); });
                    hb.Original = v;
                };
                c.Add(frame);
                c.Add(IconButton("", Lang.T("Bỏ phím tắt", "Remove hotkey"), delegate { hb.Text = ""; tool.ResumeHotkeys(); RefreshStatus(); }));
                Watch(c, delegate { HotkeyState(c, def.Key, tool.Env.Raw(def.Key)); Relayout(c); });
            }

            WfDoc w = tool.ActiveWorkflow;
            p.Section(Lang.T("Lệnh của workflow đang dùng", "Commands of the active workflow") + (w == null ? "" : ": " + w.Name));
            AddCommandCards(p, w);
            Done(p);
        }

        // Thẻ cho từng lệnh của workflow (phím tắt / tự chạy khi + các bước) + nút Soạn workflow
        void AddCommandCards(SettingsPage p, WfDoc w) {
            if (w != null) {
                foreach (WfCmd cmd in w.Commands) {
                    WfStepType t = cmd.Steps.Count == 0 ? null : WfCatalog.Find(cmd.Steps[0].Kind);
                    string trig = cmd.Hotkey != "" ? cmd.Hotkey : cmd.On != "" ? WfCatalog.EventLabel(cmd.On) : Lang.T("không có phím tắt", "no hotkey");
                    string steps = cmd.Steps.Count == 0 ? Lang.T("chưa có bước nào", "no steps yet") : string.Join("  →  ", cmd.Steps.Select(WfCatalog.Describe).ToArray());
                    SettingCard c = p.Card(t == null ? "" : t.Glyph, cmd.Name, trig + "   ·   " + steps);
                    if (cmd.Hotkey != "") {
                        string err;
                        tool.HotkeyStatus.TryGetValue("WF:" + cmd.Name, out err);
                        if (!string.IsNullOrEmpty(err)) { c.Error = cmd.Hotkey + ": " + err; }
                    }
                }
            }
            SettingCard e = p.Card("", Lang.T("Soạn workflow", "Edit workflows"),
                Lang.T("Tên lệnh, phím tắt và các bước (chụp màn hình, sao chép, chèn Excel, mở cửa sổ...)", "Command names, hotkeys and steps (capture screen, copy, insert into Excel, open a window...)"));
            e.Add(Button(Lang.T("Soạn workflow...", "Edit workflows..."), true, delegate { WorkflowForm.Open(tool, Owner as Form ?? this); }));
            e.Add(Button(Lang.T("Thư mục workflow", "Workflow folder"), false, delegate { Util.OpenFolder(tool.WorkflowDir); }));
        }

        void BuildWorkflow() {
            SettingsPage p = Page(PageWorkflow);
            SettingCard c = p.Card("", Lang.T("Workflow đang dùng", "Active workflow"),
                Lang.T("Mỗi workflow là 1 bộ lệnh + phím tắt riêng (vd theo từng dự án); chỉ 1 workflow được dùng.", "Each workflow is a set of commands + hotkeys (e.g. per project); only one is active."));
            if (tool.Workflows.Count > 0) {
                string[][] ws = tool.Workflows.Select(x => new string[] { x.Id, x.Name }).ToArray();
                Combo(c, ws, tool.ActiveWorkflow == null ? "" : tool.ActiveWorkflow.Id, delegate(string id) {
                    WfDoc d = tool.Workflows.FirstOrDefault(x => x.Id == id);
                    if (d == null) return;
                    applying = true;
                    try { tool.SetActiveWorkflow(d); } finally { applying = false; }
                    BeginInvoke((Action)delegate { if (!IsDisposed) { BuildHotkeys(); BuildWorkflow(); } });
                });
            }
            p.Section(Lang.T("Lệnh", "Commands"));
            AddCommandCards(p, tool.ActiveWorkflow);
            Done(p);
        }

        void BuildAbout() {
            SettingsPage p = Page(PageAbout);
            p.Card("", AppInfo.Name + " " + AppInfo.Version, Lang.T("Chụp màn hình, vẽ chú thích, quay và sửa video, dán ảnh vào Excel theo workflow.",
                "Capture the screen, annotate, record and edit video, paste images into Excel with workflows."));
            SettingCard c = p.Card("", Lang.T("Thư mục dữ liệu", "Data folder"), AppInfo.DataDir);
            c.Add(Button(Lang.T("Mở", "Open"), false, delegate { Util.OpenFolder(AppInfo.DataDir); }));
            c = p.Card("", Lang.T("File cấu hình", "Config file"), tool.EnvPath);
            c.Add(Button(Lang.T("Mở bằng Notepad", "Open in Notepad"), false, delegate { Process.Start("notepad.exe", "\"" + tool.EnvPath + "\""); }));
            c.Add(Button(Lang.T("Đọc lại", "Reload"), false, tool.LoadEnv));
            string notices = Path.Combine(AppInfo.AppDir, "ThirdPartyNotices.txt");
            c = p.Card("", Lang.T("Giấy phép phần mềm bên thứ ba", "Third-party licenses"),
                Lang.T("Quay / sửa video dùng FFmpeg (https://ffmpeg.org), giấy phép LGPL.", "Video recording and editing use FFmpeg (https://ffmpeg.org), licensed under the LGPL."));
            if (File.Exists(notices)) c.Add(Button(Lang.T("Xem", "View"), false, delegate { Process.Start("notepad.exe", "\"" + notices + "\""); }));
            Done(p);
        }

        Control BuildLogPage() {
            Panel p = new Panel();
            p.Dock = DockStyle.Fill;
            p.BackColor = Fluent.Page;
            p.Padding = new Padding(D(36), D(28), D(36), D(28));
            Label head = new Label();
            head.Text = Lang.T("Nhật ký", "Log");
            head.Font = new Font("Segoe UI Semibold", 20f);
            head.AutoSize = true;
            head.ForeColor = Fluent.Text;
            head.UseMnemonic = false;
            FlowLayoutPanel top = new FlowLayoutPanel();
            top.Dock = DockStyle.Top;
            top.AutoSize = true;
            top.WrapContents = false;
            top.Padding = new Padding(0, 0, 0, D(14));
            head.Margin = new Padding(0, 0, D(20), 0);
            top.Controls.Add(head);
            FluentButton clear = Button(Lang.T("Xoá nhật ký", "Clear log"), false, delegate { tool.Lines.Clear(); log.Clear(); });
            FluentButton copy = Button(Lang.T("Sao chép", "Copy"), false, delegate { if (log.Text != "") Clipboard.SetText(log.Text); });
            foreach (FluentButton b in new FluentButton[] { clear, copy }) { b.Margin = new Padding(D(6), D(8), 0, 0); top.Controls.Add(b); }
            Panel frame = new Panel();
            frame.Dock = DockStyle.Fill;
            frame.BackColor = Fluent.Stroke;
            frame.Padding = new Padding(1);
            log.Multiline = true;
            log.ReadOnly = true;
            log.ScrollBars = ScrollBars.Vertical;
            log.Dock = DockStyle.Fill;
            log.Font = new Font("Consolas", 9.5f);
            log.BackColor = Color.White;
            log.BorderStyle = BorderStyle.None;
            frame.Controls.Add(log);
            p.Controls.Add(frame);
            p.Controls.Add(top);
            return p;
        }
    }

    // Trang thiết lập: tiêu đề lớn + ghi chú / nhóm / thẻ xếp dọc, cuộn được, bề ngang tối đa ~1000px
    public class SettingsPage : Panel {
        readonly float dpi;
        readonly Label head = new Label();
        readonly List<Control> items = new List<Control>();
        bool laying;

        public SettingsPage(float dpi, string title) {
            this.dpi = dpi;
            // Chỉ cuộn dọc (thẻ luôn co theo bề ngang)
            HorizontalScroll.Enabled = false;
            HorizontalScroll.Visible = false;
            HorizontalScroll.Maximum = 0;
            AutoScroll = true;
            Dock = DockStyle.Fill;
            BackColor = Fluent.Page;
            head.Text = title;
            head.Font = new Font("Segoe UI Semibold", 20f);
            head.AutoSize = true;
            head.ForeColor = Fluent.Text;
            head.UseMnemonic = false;
            Controls.Add(head);
            Resize += delegate { Relayout(); };
        }

        // Trang dựng lúc hộp thoại chưa hiện (chưa có kích thước) => hiện ra thì xếp lại
        protected override void OnVisibleChanged(EventArgs e) {
            base.OnVisibleChanged(e);
            if (Visible) Relayout();
        }

        int D(float v) { return (int)Math.Round(v * dpi); }

        public void Clear() {
            foreach (Control c in items) { Controls.Remove(c); c.Dispose(); }
            items.Clear();
        }

        Label AddText(string text, bool section) {
            Label l = new Label();
            l.Text = text;
            l.UseMnemonic = false;
            l.ForeColor = section ? Fluent.Text : Fluent.Sub;
            l.Font = new Font(section ? "Segoe UI Semibold" : "Segoe UI", section ? 10.5f : 9.5f);
            l.Tag = section ? "section" : "note";
            items.Add(l);
            Controls.Add(l);
            return l;
        }

        public void Section(string text) { AddText(text, true); }
        public void Note(string text) { AddText(text, false); }

        public SettingCard Card(string glyph, string title, string desc) {
            SettingCard c = new SettingCard(dpi);
            c.Glyph = glyph ?? "";
            c.Title = title ?? "";
            c.Desc = desc ?? "";
            items.Add(c);
            Controls.Add(c);
            return c;
        }

        public void Relayout() {
            if (laying || !Visible) return;
            laying = true;
            try {
                for (int pass = 0; pass < 2; pass++) {
                    int cw = ClientSize.Width;
                    SuspendLayout();
                    int sy = AutoScrollPosition.Y;
                    int x = D(36), w = Math.Max(D(320), Math.Min(D(1000), ClientSize.Width - x - D(36)));
                    int y = D(28) + sy;
                    head.Location = new Point(x - D(2), y);
                    y += head.Height + D(16);
                    bool first = true;
                    foreach (Control c in items) {
                        SettingCard sc = c as SettingCard;
                        if (sc != null) {
                            int h = sc.LayoutFor(w);
                            sc.Location = new Point(x, y);
                            y += h + D(4);
                        } else {
                            Label l = (Label)c;
                            bool section = (string)l.Tag == "section";
                            if (section && !first) y += D(20);
                            Size s = TextRenderer.MeasureText(l.Text, l.Font, new Size(w, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                            l.SetBounds(x + D(2), y, w, s.Height + D(2));
                            y += s.Height + (section ? D(8) : D(14));
                        }
                        first = false;
                    }
                    AutoScrollMinSize = new Size(0, y - sy + D(28));
                    ResumeLayout();
                    if (ClientSize.Width == cw) break; // thanh cuộn dọc hiện / ẩn làm đổi bề ngang => xếp lại 1 lần
                }
            } finally { laying = false; }
        }
    }

    // Danh mục bên trái hộp Thiết lập: tên hộp + các mục (icon + chữ), mục đang chọn nền xám + vạch màu nhấn
    public class SettingsNav : Control {
        readonly float dpi;
        readonly string[][] items;
        readonly Font font = new Font("Segoe UI", 10f), title = new Font("Segoe UI Semibold", 13f);
        int selected, hover = -1;
        public event Action<int> Picked;

        public SettingsNav(float dpi, string[][] items) {
            this.dpi = dpi;
            this.items = items;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Fluent.Page;
        }

        int D(float v) { return (int)Math.Round(v * dpi); }
        int Top0 { get { return D(78); } }
        int RowH { get { return D(40); } }

        public int Selected { get { return selected; } set { selected = value; Invalidate(); } }

        Rectangle Row(int i) { return new Rectangle(D(12), Top0 + i * (RowH + D(2)), Width - D(24), RowH); }

        int Hit(Point p) {
            for (int i = 0; i < items.Length; i++) if (Row(i).Contains(p)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);
            int h = Hit(e.Location);
            if (h == hover) return;
            hover = h;
            Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; Invalidate(); }

        protected override void OnMouseClick(MouseEventArgs e) {
            base.OnMouseClick(e);
            int h = Hit(e.Location);
            if (h < 0 || e.Button != MouseButtons.Left) return;
            selected = h;
            Invalidate();
            if (Picked != null) Picked(h);
        }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            int ip = D(22);
            using (Bitmap logo = Ui.Glyph("", Ui.Accent, ip)) g.DrawImage(logo, D(24), D(28), ip, ip);
            TextRenderer.DrawText(g, Lang.T("Thiết lập", "Settings"), title, new Point(D(24) + ip + D(12), D(26)), Fluent.Text, TextFormatFlags.NoPrefix);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            for (int i = 0; i < items.Length; i++) {
                Rectangle r = Row(i);
                if (i == selected || i == hover) {
                    using (GraphicsPath p = Ui.Round(r, D(5)))
                    using (SolidBrush b = new SolidBrush(i == selected ? Color.FromArgb(234, 234, 234) : Color.FromArgb(238, 238, 238))) g.FillPath(b, p);
                }
                if (i == selected)
                    using (GraphicsPath p = Ui.Round(new Rectangle(r.X, r.Y + (r.Height - D(16)) / 2, D(3), D(16)), D(1)))
                    using (SolidBrush b = new SolidBrush(Ui.Accent)) g.FillPath(b, p);
                int px = D(16);
                using (Bitmap icon = Ui.Glyph(items[i][1], i == selected ? Ui.Accent : Ui.IconColor, px)) g.DrawImage(icon, r.X + D(16), r.Y + (r.Height - px) / 2, px, px);
                TextRenderer.DrawText(g, items[i][0], font, new Rectangle(r.X + D(16) + px + D(14), r.Y, r.Width - D(50), r.Height), Fluent.Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
        }
    }

    // Nút chọn màu: ô màu + mã #RRGGBB, bấm mở hộp chọn màu
    public class ColorPick : Control {
        readonly float dpi;
        Color value = Color.Red;
        bool hover;

        public ColorPick(float dpi) {
            this.dpi = dpi;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Font = new Font("Segoe UI", 9.5f);
            Cursor = Cursors.Hand;
            Size = new Size(D(124), D(32));
        }

        int D(float v) { return (int)Math.Round(v * dpi); }

        public Color Value { get { return value; } set { this.value = value; Invalidate(); } }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Fluent.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = Ui.Round(new Rectangle(0, 0, Width - 1, Height - 1), D(4))) {
                using (SolidBrush b = new SolidBrush(hover ? Color.FromArgb(249, 249, 249) : Color.White)) g.FillPath(b, p);
                using (Pen pen = new Pen(Fluent.Stroke)) g.DrawPath(pen, p);
            }
            Rectangle sw = new Rectangle(D(8), (Height - D(18)) / 2, D(26), D(18));
            using (GraphicsPath p = Ui.Round(sw, D(3))) {
                using (SolidBrush b = new SolidBrush(value)) g.FillPath(b, p);
                using (Pen pen = new Pen(Color.FromArgb(70, 0, 0, 0))) g.DrawPath(pen, p);
            }
            TextRenderer.DrawText(g, Util.ColorText(value).ToUpperInvariant(), Font, new Rectangle(sw.Right + D(10), 0, Width - sw.Right - D(12), Height), Fluent.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }
}
