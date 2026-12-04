using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace TusCapture {

    // Cửa sổ soạn workflow: trái = các workflow, giữa = các lệnh (tên, phím tắt), phải = các bước của lệnh đang chọn.
    // Sửa trên bản sao; bấm Lưu mới ghi file workflows\*.wf và đăng ký lại phím tắt.
    public class WorkflowForm : Form {
        static WorkflowForm current;

        public static void Open(Tool tool, Form owner) {
            if (current == null || current.IsDisposed) {
                current = new WorkflowForm(tool);
                if (owner != null) current.Owner = owner;
            }
            if (!current.Visible) current.Show();
            if (current.WindowState == FormWindowState.Minimized) current.WindowState = FormWindowState.Normal;
            current.Activate();
        }

        // Cửa sổ Workflow đang mở và còn sửa dở chưa lưu (hỏi trước khi đổi ngôn ngữ / dựng lại cửa sổ chính)
        public static bool HasUnsaved { get { return current != null && !current.IsDisposed && current.Visible && current.Dirty; } }

        static readonly Color PageBg = Color.FromArgb(243, 244, 247);
        static readonly Color Muted = Color.FromArgb(100, 104, 112);
        static readonly Color Bad = Color.FromArgb(196, 43, 28);
        static readonly Color Ok = Color.FromArgb(16, 124, 16);

        readonly Tool tool;
        readonly float dpi;
        readonly List<WfDoc> docs = new List<WfDoc>();
        readonly Dictionary<WfDoc, string> origId = new Dictionary<WfDoc, string>(); // tên file lúc mở (null = mới tạo / nhập)
        readonly List<string> removedIds = new List<string>();
        WfDoc activeDoc;   // workflow được dùng sau khi lưu
        WfDoc doc;         // workflow đang sửa
        WfCmd cmd;         // lệnh đang sửa
        string saved = "";
        bool building;

        readonly ListBox wfList = new ListBox(), cmdList = new ListBox();
        readonly TextBox cmdName = new TextBox();
        readonly HotkeyBox cmdKey = new HotkeyBox();
        readonly ComboBox cmdOn = new ComboBox();
        readonly FlowLayoutPanel steps = new FlowLayoutPanel();
        readonly Label stepsTitle = new Label(), dirtyLabel = new Label(), cmdState = new Label();
        Button useBtn, runBtn, addStepBtn;
        Panel cmdProps;
        Font bold, small;

        int D(int v) { return (int)Math.Round(v * dpi); }

        WorkflowForm(Tool tool) {
            this.tool = tool;
            dpi = Ui.Dpi();
            Text = Lang.T("Workflow – lệnh, phím tắt và các bước", "Workflow – commands, hotkeys and steps");
            Icon = Ui.AppIcon("\uE8AB");
            Font = new Font("Segoe UI", 9.5f);
            bold = new Font("Segoe UI Semibold", 9.5f);
            small = new Font("Segoe UI", 8.5f);
            BackColor = PageBg;
            Size = new Size(D(1320), D(820));
            MinimumSize = new Size(D(1040), D(600));
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview = true;

            TableLayoutPanel main = new TableLayoutPanel();
            main.Dock = DockStyle.Fill;
            main.ColumnCount = 3;
            main.RowCount = 1;
            main.Padding = new Padding(D(10), D(10), D(10), 0);
            main.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, D(250)));
            main.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, D(340)));
            main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            main.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            main.Controls.Add(BuildWorkflowColumn(), 0, 0);
            main.Controls.Add(BuildCommandColumn(), 1, 0);
            main.Controls.Add(BuildStepColumn(), 2, 0);
            Controls.Add(main);
            Controls.Add(BuildFooter());

            FormClosing += OnClosingForm;
            Deactivate += delegate { tool.ResumeHotkeys(); };
            LoadFromTool();
        }

        protected override void Dispose(bool disposing) {
            if (disposing) { bold.Dispose(); small.Dispose(); }
            base.Dispose(disposing);
        }

        // ---------- Khung chung ----------

        Label Head(string text) {
            Label l = new Label();
            l.Text = text;
            l.UseMnemonic = false;
            l.Font = new Font("Segoe UI Semibold", 12f);
            l.Dock = DockStyle.Top;
            l.Height = D(30);
            return l;
        }

        Label Lbl(string text, Color? color) {
            Label l = new Label();
            l.Text = text;
            l.UseMnemonic = false;
            l.AutoSize = true;
            l.Anchor = AnchorStyles.Left;
            l.Margin = new Padding(0, D(5), D(6), D(3));
            if (color.HasValue) l.ForeColor = color.Value;
            return l;
        }

        Button Btn(string text, Action a, bool primary) {
            Button b = new Button();
            b.Text = text;
            b.AutoSize = true;
            b.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            b.Padding = new Padding(D(6), D(1), D(6), D(1));
            b.Margin = new Padding(0, D(2), D(5), D(2));
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = primary ? Ui.Accent : Color.FromArgb(200, 202, 210);
            b.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(16, 110, 190) : Color.FromArgb(238, 240, 245);
            b.BackColor = primary ? Ui.Accent : Color.White;
            b.ForeColor = primary ? Color.White : Color.FromArgb(40, 40, 46);
            b.Cursor = Cursors.Hand;
            b.UseMnemonic = false;
            if (a != null) b.Click += delegate { tool.Safe(a); };
            return b;
        }

        Button IconBtn(string text, string tip, Action a) {
            Button b = Btn(text, a, false);
            b.AutoSize = false;
            b.Padding = new Padding(0);
            b.Size = new Size(D(30), D(28));
            new ToolTip().SetToolTip(b, tip);
            return b;
        }

        static FlowLayoutPanel Flow(bool wrap) {
            FlowLayoutPanel f = new FlowLayoutPanel();
            f.AutoSize = true;
            f.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            f.WrapContents = wrap;
            f.Margin = new Padding(0);
            return f;
        }

        Panel Column() {
            Panel p = new Panel();
            p.Dock = DockStyle.Fill;
            p.Margin = new Padding(0, 0, D(10), D(10));
            return p;
        }

        // ---------- Cột 1: các workflow ----------

        Control BuildWorkflowColumn() {
            Panel p = Column();
            wfList.Dock = DockStyle.Fill;
            wfList.IntegralHeight = false;
            wfList.DrawMode = DrawMode.OwnerDrawFixed;
            wfList.ItemHeight = Math.Min(255, D(46));
            wfList.BorderStyle = BorderStyle.FixedSingle;
            wfList.DrawItem += DrawWorkflowItem;
            wfList.SelectedIndexChanged += delegate {
                if (building || wfList.SelectedIndex < 0) return;
                doc = docs[wfList.SelectedIndex];
                cmd = doc.Commands.FirstOrDefault();
                RefreshAll();
            };
            FlowLayoutPanel b = Flow(true);
            b.Dock = DockStyle.Bottom;
            b.Padding = new Padding(0, D(6), 0, 0);
            b.Controls.Add(Btn(Lang.T("+ Mới", "+ New"), NewWorkflow, true));
            b.Controls.Add(Btn(Lang.T("Đổi tên", "Rename"), RenameWorkflow, false));
            b.Controls.Add(Btn(Lang.T("Nhân bản", "Duplicate"), CopyWorkflow, false));
            b.Controls.Add(Btn(Lang.T("Xoá", "Delete"), DeleteWorkflow, false));
            useBtn = Btn(Lang.T("Dùng workflow này", "Use this workflow"), delegate {
                if (doc == null) return;
                activeDoc = doc; // luôn có đúng 1 workflow đang dùng
                RefreshAll();
            }, false);
            b.Controls.Add(useBtn);
            b.Controls.Add(Btn(Lang.T("Nhập...", "Import..."), ImportWorkflow, false));
            b.Controls.Add(Btn(Lang.T("Xuất...", "Export..."), ExportWorkflow, false));
            b.Controls.Add(Btn(Lang.T("Thư mục", "Folder"), delegate { Util.OpenFolder(tool.WorkflowDir); }, false));
            p.Controls.Add(wfList);
            p.Controls.Add(b);
            p.Controls.Add(Head("Workflow"));
            return p;
        }

        void DrawWorkflowItem(object sender, DrawItemEventArgs e) {
            if (e.Index < 0 || e.Index >= docs.Count) return;
            WfDoc d = docs[e.Index];
            bool sel = (e.State & DrawItemState.Selected) != 0;
            Graphics g = e.Graphics;
            Rectangle r = e.Bounds;
            using (SolidBrush b = new SolidBrush(sel ? Color.FromArgb(214, 234, 250) : Color.White)) g.FillRectangle(b, r);
            if (sel) using (SolidBrush b = new SolidBrush(Ui.Accent)) g.FillRectangle(b, r.X, r.Y, D(3), r.Height);
            int h = r.Height / 2;
            TextRenderer.DrawText(g, d.Name, bold, new Rectangle(r.X + D(10), r.Y + D(3), r.Width - D(14), h), Color.FromArgb(32, 32, 36),
                TextFormatFlags.Bottom | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            string sub = (d == activeDoc ? Lang.T("● Đang dùng   ", "● Active   ") : "")
                + Lang.F("{0} lệnh", d.Commands.Count == 1 ? "{0} command" : "{0} commands", d.Commands.Count);
            TextRenderer.DrawText(g, sub, small, new Rectangle(r.X + D(10), r.Y + h + D(2), r.Width - D(14), h - D(2)), d == activeDoc ? Ok : Muted,
                TextFormatFlags.Top | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            using (Pen p = new Pen(Color.FromArgb(232, 232, 236))) g.DrawLine(p, r.X, r.Bottom - 1, r.Right, r.Bottom - 1);
        }

        string Ask(string title, string prompt, string def) {
            return Microsoft.VisualBasic.Interaction.InputBox(prompt, title, def).Trim();
        }

        string UniqueName(string name) {
            string n = name;
            for (int i = 2; docs.Any(d => string.Equals(Tool.FileIdFor(d.Name), Tool.FileIdFor(n), StringComparison.OrdinalIgnoreCase)); i++) n = name + " (" + i + ")";
            return n;
        }

        void AddDoc(WfDoc d, string fileId) {
            docs.Add(d);
            origId[d] = fileId;
            doc = d;
            cmd = d.Commands.FirstOrDefault();
            RefreshAll();
        }

        void NewWorkflow() {
            string n = Ask(Lang.T("Workflow mới", "New workflow"), Lang.T("Tên workflow (vd: tên dự án):", "Workflow name (e.g. project name):"),
                Lang.T("Workflow mới", "New workflow"));
            if (n == "") return;
            WfDoc d = new WfDoc();
            d.Name = UniqueName(n);
            // Lệnh mẫu để bắt đầu: chụp màn hình có chuột rồi mở ảnh lên
            WfCmd c = new WfCmd();
            c.Name = Lang.T("Chụp màn hình", "Capture screen");
            c.Steps.Add(WfStep.Make("capture", "area", "mouse", "prefix", "IMG"));
            c.Steps.Add(WfStep.Make("show"));
            d.Commands.Add(c);
            if (activeDoc == null) activeDoc = d;
            AddDoc(d, null);
        }

        void RenameWorkflow() {
            if (doc == null) return;
            string n = Ask(Lang.T("Đổi tên workflow", "Rename workflow"), Lang.T("Tên workflow:", "Workflow name:"), doc.Name);
            if (n == "" || n == doc.Name) return;
            string old = doc.Name;
            doc.Name = "";
            doc.Name = UniqueName(n);
            if (doc.Name == "") doc.Name = old;
            RefreshAll();
        }

        void CopyWorkflow() {
            if (doc == null) return;
            WfDoc d = doc.Clone();
            d.Name = UniqueName(doc.Name + Lang.T(" (bản sao)", " (copy)"));
            AddDoc(d, null);
        }

        void DeleteWorkflow() {
            if (doc == null) return;
            if (docs.Count <= 1) {
                MessageBox.Show(this, Lang.T("Phải còn ít nhất 1 workflow (luôn có 1 workflow đang dùng).", "At least 1 workflow must remain (one workflow is always active)."),
                    Lang.T("Xoá workflow", "Delete workflow"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (MessageBox.Show(this, Lang.F("Xoá workflow \"{0}\"? (file .wf vào Thùng rác khi bấm Lưu)",
                    "Delete workflow \"{0}\"? (its .wf file goes to the Recycle Bin when you click Save)", doc.Name), Lang.T("Xoá workflow", "Delete workflow"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            string id;
            if (origId.TryGetValue(doc, out id) && id != null) removedIds.Add(id);
            int i = docs.IndexOf(doc);
            docs.Remove(doc);
            origId.Remove(doc);
            doc = docs.Count == 0 ? null : docs[Math.Min(i, docs.Count - 1)];
            if (!docs.Contains(activeDoc)) activeDoc = doc; // xoá workflow đang dùng => dùng workflow kế bên
            cmd = doc == null ? null : doc.Commands.FirstOrDefault();
            RefreshAll();
        }

        void ImportWorkflow() {
            using (OpenFileDialog d = new OpenFileDialog()) {
                d.Filter = Lang.T("Workflow (*.wf)|*.wf|Tất cả|*.*", "Workflow (*.wf)|*.wf|All files|*.*");
                d.Multiselect = true;
                if (d.ShowDialog(this) != DialogResult.OK) return;
                foreach (string f in d.FileNames) {
                    WfDoc w = WfDoc.Parse(File.ReadAllText(f, Encoding.UTF8), Path.GetFileNameWithoutExtension(f));
                    w.Name = UniqueName(w.Name);
                    AddDoc(w, null);
                    tool.Log(Lang.F("Đã nhập workflow \"{0}\" từ {1} (bấm Lưu để giữ)", "Imported workflow \"{0}\" from {1} (click Save to keep it)", w.Name, f));
                }
            }
        }

        void ExportWorkflow() {
            if (doc == null) return;
            using (SaveFileDialog d = new SaveFileDialog()) {
                d.Filter = "Workflow (*.wf)|*.wf";
                d.FileName = Tool.FileIdFor(doc.Name) + ".wf";
                if (d.ShowDialog(this) != DialogResult.OK) return;
                File.WriteAllText(d.FileName, doc.Serialize(), new UTF8Encoding(true));
                tool.Log(Lang.F("Đã xuất workflow \"{0}\": {1}", "Exported workflow \"{0}\": {1}", doc.Name, d.FileName));
            }
        }

        // ---------- Cột 2: các lệnh ----------

        Control BuildCommandColumn() {
            Panel p = Column();
            cmdList.Dock = DockStyle.Fill;
            cmdList.IntegralHeight = false;
            cmdList.DrawMode = DrawMode.OwnerDrawFixed;
            cmdList.ItemHeight = Math.Min(255, D(46));
            cmdList.BorderStyle = BorderStyle.FixedSingle;
            cmdList.DrawItem += DrawCommandItem;
            cmdList.SelectedIndexChanged += delegate {
                if (building || doc == null || cmdList.SelectedIndex < 0) return;
                cmd = doc.Commands[cmdList.SelectedIndex];
                ShowCommand();
            };

            FlowLayoutPanel b = Flow(true);
            b.Dock = DockStyle.Bottom;
            b.Padding = new Padding(0, D(6), 0, D(4));
            b.Controls.Add(Btn(Lang.T("+ Lệnh", "+ Command"), AddCommand, true));
            b.Controls.Add(Btn(Lang.T("Nhân bản", "Duplicate"), delegate {
                if (cmd == null) return;
                WfCmd c = cmd.Clone();
                c.Name = UniqueCmdName(cmd.Name + Lang.T(" (bản sao)", " (copy)"));
                c.Hotkey = "";
                doc.Commands.Insert(doc.Commands.IndexOf(cmd) + 1, c);
                cmd = c;
                RefreshAll();
            }, false));
            b.Controls.Add(Btn(Lang.T("Xoá", "Delete"), delegate {
                if (cmd == null) return;
                if (cmd.Steps.Count > 0 && MessageBox.Show(this, Lang.F("Xoá lệnh \"{0}\"?", "Delete command \"{0}\"?", cmd.Name), Lang.T("Xoá lệnh", "Delete command"),
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                int i = doc.Commands.IndexOf(cmd);
                doc.Commands.Remove(cmd);
                cmd = doc.Commands.Count == 0 ? null : doc.Commands[Math.Min(i, doc.Commands.Count - 1)];
                RefreshAll();
            }, false));
            b.Controls.Add(IconBtn("↑", Lang.T("Đưa lệnh lên", "Move command up"), delegate { MoveCommand(-1); }));
            b.Controls.Add(IconBtn("↓", Lang.T("Đưa lệnh xuống", "Move command down"), delegate { MoveCommand(1); }));

            // Thuộc tính lệnh đang chọn
            cmdProps = new Panel();
            cmdProps.Dock = DockStyle.Bottom;
            cmdProps.Height = D(150);
            cmdProps.BackColor = Color.White;
            cmdProps.Padding = new Padding(D(10), D(8), D(10), D(6));
            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.ColumnCount = 2;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.Controls.Add(Lbl(Lang.T("Tên lệnh", "Command name"), null), 0, 0);
            cmdName.Dock = DockStyle.Fill;
            cmdName.Margin = new Padding(0, D(3), 0, D(3));
            cmdName.TextChanged += delegate {
                if (building || cmd == null) return;
                string old = cmd.Name;
                cmd.Name = cmdName.Text.Trim();
                // Bước "Chạy lệnh khác" đang trỏ tới tên cũ => đổi theo
                foreach (WfCmd c in doc.Commands)
                    foreach (WfStep s in c.Steps.Where(x => x.Kind == "cmd" && string.Equals(x.Get("name"), old, StringComparison.OrdinalIgnoreCase)))
                        s.Set("name", cmd.Name);
                stepsTitle.Text = Lang.T("Các bước của lệnh: ", "Command steps: ") + cmd.Name;
                cmdList.Invalidate();
                Changed();
            };
            t.Controls.Add(cmdName, 1, 0);
            t.Controls.Add(Lbl(Lang.T("Phím tắt", "Hotkey"), null), 0, 1);
            cmdKey.Width = D(150);
            cmdKey.Margin = new Padding(0, D(3), D(4), D(3));
            cmdKey.Enter += delegate { tool.SuspendHotkeys(); };
            cmdKey.Leave += delegate { tool.ResumeHotkeys(); };
            cmdKey.TextChanged += delegate {
                if (building || cmd == null) return;
                cmd.Hotkey = cmdKey.Text.Trim();
                cmdList.Invalidate();
                Changed();
            };
            Button clr = IconBtn("✕", Lang.T("Bỏ phím tắt", "Clear hotkey"), delegate { cmdKey.Text = ""; });
            FlowLayoutPanel kr = Flow(false);
            kr.Controls.Add(cmdKey);
            kr.Controls.Add(clr);
            t.Controls.Add(kr, 1, 1);
            t.Controls.Add(Lbl(Lang.T("Tự chạy khi", "Auto-run when"), null), 0, 2);
            cmdOn.DropDownStyle = ComboBoxStyle.DropDownList;
            cmdOn.Dock = DockStyle.Fill;
            cmdOn.Margin = new Padding(0, D(3), 0, D(3));
            foreach (string[] ev in WfCatalog.Events) cmdOn.Items.Add(ev[1]);
            cmdOn.SelectedIndexChanged += delegate {
                if (building || cmd == null || cmdOn.SelectedIndex < 0) return;
                cmd.On = WfCatalog.Events[cmdOn.SelectedIndex][0];
                cmdList.Invalidate();
                Changed();
            };
            t.Controls.Add(cmdOn, 1, 2);
            cmdState.AutoSize = true;
            cmdState.Font = small;
            cmdState.ForeColor = Muted;
            cmdState.Margin = new Padding(0, D(4), 0, 0);
            t.Controls.Add(cmdState, 0, 3);
            t.SetColumnSpan(cmdState, 2);
            cmdProps.Controls.Add(t);

            p.Controls.Add(cmdList);
            p.Controls.Add(b);
            p.Controls.Add(cmdProps);
            p.Controls.Add(Head(Lang.T("Lệnh", "Commands")));
            return p;
        }

        void DrawCommandItem(object sender, DrawItemEventArgs e) {
            if (doc == null || e.Index < 0 || e.Index >= doc.Commands.Count) return;
            WfCmd c = doc.Commands[e.Index];
            bool sel = (e.State & DrawItemState.Selected) != 0;
            Graphics g = e.Graphics;
            Rectangle r = e.Bounds;
            using (SolidBrush b = new SolidBrush(sel ? Color.FromArgb(214, 234, 250) : Color.White)) g.FillRectangle(b, r);
            if (sel) using (SolidBrush b = new SolidBrush(Ui.Accent)) g.FillRectangle(b, r.X, r.Y, D(3), r.Height);
            int h = r.Height / 2;
            string key = c.Hotkey != "" ? c.Hotkey : c.On != "" ? Lang.T("tự chạy", "auto-run") : "";
            Size ks = key == "" ? Size.Empty : TextRenderer.MeasureText(g, key, bold);
            if (key != "") {
                Rectangle kr = new Rectangle(r.Right - ks.Width - D(16), r.Y + D(6), ks.Width + D(10), ks.Height + D(2));
                using (SolidBrush b = new SolidBrush(c.Hotkey != "" ? Color.FromArgb(222, 235, 251) : Color.FromArgb(232, 245, 233))) g.FillRectangle(b, kr);
                TextRenderer.DrawText(g, key, bold, kr, c.Hotkey != "" ? Ui.Accent : Ok, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
            TextRenderer.DrawText(g, c.Name == "" ? Lang.T("(chưa đặt tên)", "(unnamed)") : c.Name, bold, new Rectangle(r.X + D(10), r.Y + D(3), r.Width - ks.Width - D(34), h),
                Color.FromArgb(32, 32, 36), TextFormatFlags.Bottom | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            string sub = c.Steps.Count == 0 ? Lang.T("chưa có bước nào", "no steps yet") : string.Join(" → ", c.Steps.Select(WfCatalog.Describe).ToArray());
            TextRenderer.DrawText(g, sub, small, new Rectangle(r.X + D(10), r.Y + h + D(2), r.Width - D(16), h - D(2)), Muted,
                TextFormatFlags.Top | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            using (Pen p = new Pen(Color.FromArgb(232, 232, 236))) g.DrawLine(p, r.X, r.Bottom - 1, r.Right, r.Bottom - 1);
        }

        string UniqueCmdName(string name) {
            string n = name;
            for (int i = 2; doc.Commands.Any(c => string.Equals(c.Name, n, StringComparison.OrdinalIgnoreCase)); i++) n = name + " (" + i + ")";
            return n;
        }

        void AddCommand() {
            if (doc == null) { NewWorkflow(); return; }
            WfCmd c = new WfCmd();
            c.Name = UniqueCmdName(Lang.T("Lệnh ", "Command ") + (doc.Commands.Count + 1));
            doc.Commands.Add(c);
            cmd = c;
            RefreshAll();
            cmdName.Focus();
            cmdName.SelectAll();
        }

        void MoveCommand(int d) {
            if (cmd == null) return;
            int i = doc.Commands.IndexOf(cmd), j = i + d;
            if (j < 0 || j >= doc.Commands.Count) return;
            doc.Commands.RemoveAt(i);
            doc.Commands.Insert(j, cmd);
            RefreshAll();
        }

        // ---------- Cột 3: các bước ----------

        Control BuildStepColumn() {
            Panel p = Column();
            p.Margin = new Padding(0, 0, 0, D(10));
            Panel top = new Panel();
            top.Dock = DockStyle.Top;
            top.Height = D(38);
            stepsTitle.Font = new Font("Segoe UI Semibold", 12f);
            stepsTitle.AutoEllipsis = true;
            stepsTitle.UseMnemonic = false;
            stepsTitle.Dock = DockStyle.Fill;
            FlowLayoutPanel acts = Flow(false);
            acts.Dock = DockStyle.Right;
            addStepBtn = Btn(Lang.T("+ Thêm bước  ▾", "+ Add step  ▾"), null, true);
            addStepBtn.Click += delegate { StepMenu().Show(addStepBtn, new Point(0, addStepBtn.Height)); };
            runBtn = Btn(Lang.T("▶ Chạy thử", "▶ Test run"), RunTest, false);
            new ToolTip().SetToolTip(runBtn, Lang.T("Chạy lệnh này ngay (chưa cần Lưu)", "Run this command now (no need to save first)"));
            acts.Controls.Add(runBtn);
            acts.Controls.Add(addStepBtn);
            top.Controls.Add(stepsTitle);
            top.Controls.Add(acts);

            steps.Dock = DockStyle.Fill;
            steps.FlowDirection = FlowDirection.TopDown;
            steps.WrapContents = false;
            steps.AutoScroll = true;
            steps.BackColor = PageBg;
            steps.Padding = new Padding(0, D(2), 0, D(10));
            steps.Resize += delegate { FitRows(); };

            Label hint = new Label();
            hint.Dock = DockStyle.Bottom;
            hint.Height = D(40);
            hint.ForeColor = Muted;
            hint.UseMnemonic = false;
            hint.Text = Lang.T("Các bước chạy lần lượt từ trên xuống khi bấm phím tắt của lệnh (hoặc nút lệnh trên ribbon / thanh phím). "
                + "Chụp màn hình lúc tool đang hiện thì tool tự thu nhỏ trước khi chụp. Bấm Lưu (Ctrl+S) để áp dụng.",
                "Steps run in order from top to bottom when the command's hotkey (or its button on the ribbon / hotkey bar) is pressed. "
                + "Capturing while the app is showing minimizes the app first. Click Save (Ctrl+S) to apply.");
            p.Controls.Add(steps);
            p.Controls.Add(hint);
            p.Controls.Add(top);
            return p;
        }

        ContextMenuStrip StepMenu() {
            ContextMenuStrip m = new ContextMenuStrip();
            int px = D(16);
            m.ImageScalingSize = new Size(px, px);
            string group = null;
            foreach (WfStepType t in WfCatalog.Types) {
                if (t.Group != group) {
                    if (group != null) m.Items.Add(new ToolStripSeparator());
                    group = t.Group;
                    ToolStripMenuItem h = new ToolStripMenuItem(group);
                    h.Enabled = false;
                    h.Font = new Font(m.Font, FontStyle.Bold);
                    m.Items.Add(h);
                }
                WfStepType tt = t;
                ToolStripMenuItem it = new ToolStripMenuItem(t.Label, Ui.Glyph(t.Glyph, Ui.IconColor, px), delegate { AddStep(tt.Id); });
                if (t.Help != "") it.ToolTipText = t.Help;
                m.Items.Add(it);
            }
            return m;
        }

        void AddStep(string kind) {
            if (cmd == null) return;
            WfStep s = new WfStep();
            s.Kind = kind;
            cmd.Steps.Add(s);
            BuildSteps();
            cmdList.Invalidate();
            Changed();
            steps.ScrollControlIntoView(steps.Controls[steps.Controls.Count - 1]);
        }

        void BuildSteps() {
            steps.SuspendLayout();
            foreach (Control c in steps.Controls.Cast<Control>().ToArray()) c.Dispose();
            steps.Controls.Clear();
            if (cmd == null) {
                steps.Controls.Add(Lbl(doc == null ? Lang.T("Chưa có workflow nào. Bấm \"+ Mới\" ở cột bên trái.", "No workflows yet. Click \"+ New\" in the left column.")
                    : Lang.T("Chọn 1 lệnh ở cột giữa (hoặc bấm \"+ Lệnh\").", "Select a command in the middle column (or click \"+ Command\")."), Muted));
            } else if (cmd.Steps.Count == 0) {
                steps.Controls.Add(Lbl(Lang.T("Lệnh chưa có bước nào. Bấm \"+ Thêm bước\" rồi chọn chức năng có sẵn (chụp màn hình, sao chép, chèn Excel, mở cửa sổ...).",
                    "This command has no steps yet. Click \"+ Add step\" and pick a built-in action (capture screen, copy, insert into Excel, activate window...)."), Muted));
            } else {
                for (int i = 0; i < cmd.Steps.Count; i++) steps.Controls.Add(StepRow(i));
            }
            steps.ResumeLayout(true);
            FitRows();
        }

        void FitRows() {
            int w = Math.Max(D(400), steps.ClientSize.Width - steps.Padding.Horizontal - D(6));
            foreach (Control c in steps.Controls) {
                if (c is Label) { c.MaximumSize = new Size(w, 0); continue; }
                c.Width = w;
            }
        }

        // 1 bước: [số] [loại bước] ........ [↑][↓][✕]  /  tham số  /  mô tả + lỗi
        Control StepRow(int i) {
            WfStep s = cmd.Steps[i];
            WfStepType t = WfCatalog.Find(s.Kind);
            Card card = new Card();
            card.AutoSize = false;
            card.Margin = new Padding(0, 0, 0, D(8));
            card.Padding = new Padding(D(10), D(8), D(8), D(8));
            TableLayoutPanel g = new TableLayoutPanel();
            g.Dock = DockStyle.Top;
            g.AutoSize = true;
            g.ColumnCount = 1;
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            g.Margin = new Padding(0);

            TableLayoutPanel head = new TableLayoutPanel();
            head.AutoSize = true;
            head.Dock = DockStyle.Fill;
            head.ColumnCount = 3;
            head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            head.Margin = new Padding(0);
            Label num = Lbl((i + 1) + ".", Ui.Accent);
            num.Font = bold;
            head.Controls.Add(num, 0, 0);
            ComboBox type = new ComboBox();
            type.DropDownStyle = ComboBoxStyle.DropDownList;
            type.Width = D(260);
            type.Margin = new Padding(0, D(2), D(8), D(2));
            type.Anchor = AnchorStyles.Left;
            foreach (WfStepType x in WfCatalog.Types) type.Items.Add(x.Group + ": " + x.Label);
            type.SelectedIndex = Array.IndexOf(WfCatalog.Types, t);
            type.SelectedIndexChanged += delegate {
                if (type.SelectedIndex < 0 || WfCatalog.Types[type.SelectedIndex] == t) return;
                s.Kind = WfCatalog.Types[type.SelectedIndex].Id;
                s.Args.Clear();
                Changed();
                BeginInvoke((Action)delegate { BuildSteps(); cmdList.Invalidate(); });
            };
            head.Controls.Add(type, 1, 0);
            FlowLayoutPanel tools = Flow(false);
            tools.Controls.Add(IconBtn("↑", Lang.T("Đưa bước lên", "Move step up"), delegate { MoveStep(s, -1); }));
            tools.Controls.Add(IconBtn("↓", Lang.T("Đưa bước xuống", "Move step down"), delegate { MoveStep(s, 1); }));
            tools.Controls.Add(IconBtn("✕", Lang.T("Xoá bước", "Delete step"), delegate { cmd.Steps.Remove(s); Changed(); BeginInvoke((Action)delegate { BuildSteps(); cmdList.Invalidate(); }); }));
            head.Controls.Add(tools, 2, 0);
            g.Controls.Add(head);

            Label desc = new Label();
            desc.AutoSize = true;
            desc.UseMnemonic = false;
            desc.Font = small;
            desc.Margin = new Padding(D(2), D(4), 0, 0);
            Action update = delegate {
                string err = WfCatalog.Validate(s, doc);
                desc.Text = err != null ? "✖ " + err : t == null ? "" : (t.Help != "" ? t.Help : WfCatalog.Describe(s));
                desc.ForeColor = err != null ? Bad : Muted;
            };

            if (t != null && t.Params.Any(p => p.Visible(s))) {
                FlowLayoutPanel ps = Flow(true);
                ps.Dock = DockStyle.Fill;
                ps.Margin = new Padding(D(20), D(2), 0, 0);
                foreach (WfParam p in t.Params) {
                    if (!p.Visible(s)) continue;
                    FlowLayoutPanel one = Flow(false);
                    one.Margin = new Padding(0, 0, D(14), 0);
                    if (p.Kind != WfParamKind.Bool) one.Controls.Add(Lbl(p.Label, Muted)); // ô tick tự ghi tên
                    foreach (Control c in ParamEditor(s, p, delegate { update(); cmdList.Invalidate(); Changed(); })) one.Controls.Add(c);
                    if (p.Hint != "") {
                        Label h = Lbl(p.Hint, Color.FromArgb(140, 140, 148));
                        h.Font = small;
                        one.Controls.Add(h);
                    }
                    ps.Controls.Add(one);
                }
                g.Controls.Add(ps);
            }
            update();
            g.Controls.Add(desc);
            card.Controls.Add(g);
            card.Height = g.PreferredSize.Height + card.Padding.Vertical;
            g.SizeChanged += delegate { card.Height = g.Height + card.Padding.Vertical; };
            // Mô tả dài thì xuống dòng theo bề ngang ô
            card.SizeChanged += delegate { desc.MaximumSize = new Size(Math.Max(D(200), card.Width - card.Padding.Horizontal - D(10)), 0); };
            return card;
        }

        // Ô nhập cho 1 tham số của bước
        IEnumerable<Control> ParamEditor(WfStep s, WfParam p, Action changed) {
            List<Control> l = new List<Control>();
            Func<int, TextBox> box = w => {
                TextBox t = new TextBox();
                t.Text = s.Get(p.Key);
                t.Width = D(w);
                t.Margin = new Padding(0, D(2), D(4), D(2));
                t.TextChanged += delegate { s.Set(p.Key, t.Text.Trim()); changed(); };
                return t;
            };
            switch (p.Kind) {
                case WfParamKind.Choice: {
                    ComboBox c = new ComboBox();
                    c.DropDownStyle = ComboBoxStyle.DropDownList;
                    c.Width = D(p.Width + 40);
                    c.Margin = new Padding(0, D(2), D(4), D(2));
                    foreach (string[] ch in p.Choices) c.Items.Add(ch[1]);
                    c.SelectedIndex = Math.Max(0, Array.FindIndex(p.Choices, x => string.Equals(x[0], s.Get(p.Key), StringComparison.OrdinalIgnoreCase)));
                    c.SelectedIndexChanged += delegate {
                        s.Set(p.Key, p.Choices[c.SelectedIndex][0]);
                        changed();
                        // Tham số khác chỉ hiện theo lựa chọn này (vd Vùng cố định => ô toạ độ)
                        WfStepType t = WfCatalog.Find(s.Kind);
                        if (t != null && t.Params.Any(x => x.ShowIf != null && x.ShowIf.StartsWith(p.Key + "=", StringComparison.OrdinalIgnoreCase)))
                            BeginInvoke((Action)BuildSteps);
                    };
                    l.Add(c);
                    break;
                }
                case WfParamKind.Int: {
                    NumericUpDown n = new NumericUpDown();
                    n.Minimum = 0; n.Maximum = 60000; n.Increment = 50;
                    int v;
                    n.Value = int.TryParse(s.Get(p.Key), out v) ? Math.Max(0, Math.Min(60000, v)) : 0;
                    n.Width = D(p.Width);
                    n.Margin = new Padding(0, D(2), D(4), D(2));
                    n.ValueChanged += delegate { s.Set(p.Key, ((int)n.Value).ToString()); changed(); };
                    l.Add(n);
                    break;
                }
                case WfParamKind.Rect: {
                    TextBox t = box(p.Width);
                    l.Add(t);
                    l.Add(Btn(Lang.T("Kéo chọn", "Drag select"), delegate {
                        Rectangle r = PickRect(Lang.T("Vùng chụp", "Capture area"));
                        if (!r.IsEmpty) t.Text = Util.RectText(r);
                    }, false));
                    l.Add(Btn(Lang.T("Xem", "Show"), delegate {
                        Rectangle r;
                        if (Util.TryRect(t.Text, out r)) RegionFlash.Flash(r, Lang.T("Vùng chụp  ", "Capture area  ") + Util.RectText(r));
                    }, false));
                    break;
                }
                case WfParamKind.Window: {
                    TextBox t = box(p.Width);
                    l.Add(t);
                    Button pick = Btn(Lang.T("Chọn từ cửa sổ đang mở ▾", "Pick from open windows ▾"), null, false);
                    pick.Click += delegate {
                        ContextMenuStrip m = new ContextMenuStrip();
                        foreach (string title in Win.WindowTitles().Take(40)) {
                            string tt = title;
                            m.Items.Add(tt.Length > 90 ? tt.Substring(0, 90) + "…" : tt, null, delegate { t.Text = tt; });
                        }
                        if (m.Items.Count == 0) m.Items.Add(Lang.T("(không có cửa sổ nào)", "(no windows)")).Enabled = false;
                        m.Show(pick, new Point(0, pick.Height));
                    };
                    l.Add(pick);
                    break;
                }
                case WfParamKind.File: {
                    TextBox t = box(p.Width);
                    l.Add(t);
                    l.Add(Btn(Lang.T("Chọn...", "Browse..."), delegate {
                        using (OpenFileDialog d = new OpenFileDialog()) {
                            d.Filter = Lang.T("Chương trình|*.exe;*.bat;*.cmd;*.lnk|Tất cả|*.*", "Programs|*.exe;*.bat;*.cmd;*.lnk|All files|*.*");
                            if (d.ShowDialog(this) == DialogResult.OK) t.Text = d.FileName;
                        }
                    }, false));
                    break;
                }
                case WfParamKind.Bool: {
                    CheckBox c = new CheckBox();
                    c.Text = p.Label;
                    c.AutoSize = true;
                    c.Checked = WfCatalog.IsOn(s.Get(p.Key));
                    c.Margin = new Padding(0, D(5), D(4), D(2));
                    c.CheckedChanged += delegate { s.Set(p.Key, c.Checked ? "true" : "false"); changed(); };
                    l.Add(c);
                    break;
                }
                case WfParamKind.Command: {
                    ComboBox c = new ComboBox();
                    c.DropDownStyle = ComboBoxStyle.DropDownList;
                    c.Width = D(p.Width);
                    c.Margin = new Padding(0, D(2), D(4), D(2));
                    foreach (WfCmd x in doc.Commands.Where(x => x != cmd)) c.Items.Add(x.Name);
                    c.SelectedItem = doc.Commands.Where(x => x != cmd).Select(x => x.Name)
                        .FirstOrDefault(n => string.Equals(n, s.Get(p.Key), StringComparison.OrdinalIgnoreCase));
                    c.SelectedIndexChanged += delegate { s.Set(p.Key, c.SelectedItem == null ? "" : c.SelectedItem.ToString()); changed(); };
                    l.Add(c);
                    break;
                }
                default:
                    l.Add(box(p.Width));
                    break;
            }
            return l;
        }

        // Ẩn cửa sổ (và tool) để kéo chọn vùng trên màn hình thật
        Rectangle PickRect(string title) {
            Form owner = Owner;
            FormWindowState st = owner != null ? owner.WindowState : FormWindowState.Normal;
            Hide();
            if (owner != null) owner.WindowState = FormWindowState.Minimized;
            Application.DoEvents();
            System.Threading.Thread.Sleep(350);
            Rectangle r;
            using (RegionPicker p = new RegionPicker(title)) {
                p.ShowDialog();
                r = p.Result;
            }
            if (owner != null) owner.WindowState = st;
            Show();
            Activate();
            return r;
        }

        void MoveStep(WfStep s, int d) {
            int i = cmd.Steps.IndexOf(s), j = i + d;
            if (i < 0 || j < 0 || j >= cmd.Steps.Count) return;
            cmd.Steps.RemoveAt(i);
            cmd.Steps.Insert(j, s);
            Changed();
            BeginInvoke((Action)delegate { BuildSteps(); cmdList.Invalidate(); });
        }

        void RunTest() {
            if (cmd == null) return;
            string err = cmd.Steps.Select(x => WfCatalog.Validate(x, doc)).FirstOrDefault(x => x != null);
            if (err != null) {
                MessageBox.Show(this, Lang.T("Lệnh còn bước chưa hợp lệ: ", "The command has an invalid step: ") + err, Lang.T("Chạy thử", "Test run"),
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            tool.RunCommand(doc, cmd.Clone());
        }

        // ---------- Hiện dữ liệu ----------

        void LoadFromTool() {
            docs.Clear();
            origId.Clear();
            removedIds.Clear();
            foreach (WfDoc w in tool.Workflows) {
                WfDoc c = w.Clone();
                docs.Add(c);
                origId[c] = w.Id;
            }
            activeDoc = tool.ActiveWorkflow == null ? null : docs.FirstOrDefault(d => d.Id == tool.ActiveWorkflow.Id);
            doc = activeDoc ?? docs.FirstOrDefault();
            cmd = doc == null ? null : doc.Commands.FirstOrDefault();
            saved = Snapshot();
            RefreshAll();
        }

        void RefreshAll() {
            building = true;
            wfList.BeginUpdate();
            wfList.Items.Clear();
            foreach (WfDoc d in docs) wfList.Items.Add(d.Name);
            wfList.SelectedIndex = doc == null ? -1 : docs.IndexOf(doc);
            wfList.EndUpdate();
            useBtn.Text = doc != null && doc == activeDoc ? Lang.T("● Đang dùng", "● Active") : Lang.T("Dùng workflow này", "Use this workflow");
            useBtn.Enabled = doc != null && doc != activeDoc;
            building = false;
            ShowCommand();
            UpdateDirty();
        }

        void ShowCommand() {
            building = true;
            cmdList.BeginUpdate();
            cmdList.Items.Clear();
            if (doc != null) foreach (WfCmd c in doc.Commands) cmdList.Items.Add(c.Name);
            cmdList.SelectedIndex = doc == null || cmd == null ? -1 : doc.Commands.IndexOf(cmd);
            cmdList.EndUpdate();
            bool has = cmd != null;
            cmdProps.Enabled = has;
            runBtn.Enabled = addStepBtn.Enabled = has;
            cmdName.Text = has ? cmd.Name : "";
            cmdKey.Text = cmdKey.Original = has ? cmd.Hotkey : "";
            cmdOn.SelectedIndex = has ? Math.Max(0, Array.FindIndex(WfCatalog.Events, e => e[0] == cmd.On)) : -1;
            stepsTitle.Text = has ? Lang.T("Các bước của lệnh: ", "Command steps: ") + cmd.Name : Lang.T("Các bước", "Steps");
            cmdState.Text = doc == null ? "" : doc == activeDoc ? Lang.T("Workflow đang dùng: phím tắt có hiệu lực sau khi bấm Lưu.", "Active workflow: hotkeys take effect after you click Save.")
                : Lang.T("Workflow này đang không dùng: phím tắt chỉ có hiệu lực khi bấm \"Dùng workflow này\".",
                    "This workflow is not active: its hotkeys only work after \"Use this workflow\".");
            building = false;
            BuildSteps();
        }

        // ---------- Lưu / theo dõi thay đổi ----------

        string Snapshot() {
            return (activeDoc == null ? -1 : docs.IndexOf(activeDoc)) + "|" + string.Join("|", removedIds.ToArray()) + "|"
                + string.Join("§", docs.Select(d => d.Serialize()).ToArray());
        }

        bool Dirty { get { return Snapshot() != saved; } }

        void Changed() { UpdateDirty(); }

        void UpdateDirty() {
            bool d = Dirty;
            dirtyLabel.Text = d ? Lang.T("Có thay đổi chưa lưu", "Unsaved changes") : Lang.T("Không có thay đổi", "No changes");
            dirtyLabel.ForeColor = d ? Color.FromArgb(202, 108, 0) : Muted;
        }

        Control BuildFooter() {
            Panel f = new Panel();
            f.Dock = DockStyle.Bottom;
            f.Height = D(54);
            f.BackColor = Color.White;
            f.Paint += delegate(object s, PaintEventArgs e) {
                using (Pen p = new Pen(Color.FromArgb(226, 228, 234))) e.Graphics.DrawLine(p, 0, 0, f.Width, 0);
            };
            FlowLayoutPanel left = Flow(false);
            left.Dock = DockStyle.Left;
            left.Padding = new Padding(D(12), D(14), 0, 0);
            left.Controls.Add(Lbl(Lang.T("Mỗi workflow lưu thành 1 file trong: ", "Each workflow is saved as a file in: ") + tool.WorkflowDir, Muted));
            FlowLayoutPanel right = Flow(false);
            right.Dock = DockStyle.Right;
            right.Padding = new Padding(0, D(11), D(12), 0);
            dirtyLabel.AutoSize = true;
            dirtyLabel.Margin = new Padding(0, D(7), D(12), 0);
            right.Controls.Add(dirtyLabel);
            right.Controls.Add(Btn(Lang.T("Huỷ thay đổi", "Discard changes"), delegate {
                if (Dirty && MessageBox.Show(this, Lang.T("Bỏ mọi thay đổi chưa lưu?", "Discard all unsaved changes?"), "Workflow",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                LoadFromTool();
            }, false));
            right.Controls.Add(Btn(Lang.T("Lưu  (Ctrl+S)", "Save  (Ctrl+S)"), delegate { Save(); }, true));
            f.Controls.Add(left);
            f.Controls.Add(right);
            return f;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys k) {
            if (k == (Keys.Control | Keys.S)) { tool.Safe(delegate { Save(); }); return true; }
            return base.ProcessCmdKey(ref msg, k);
        }

        List<string> CheckAll() {
            List<string> errs = new List<string>();
            if (docs.Count == 0) errs.Add(Lang.T("Phải có ít nhất 1 workflow (bấm \"+ Mới\")", "There must be at least 1 workflow (click \"+ New\")"));
            Dictionary<string, string> sys = new Dictionary<string, string>();
            foreach (Tool.HotkeyDef h in tool.SystemHotkeyDefs()) {
                uint m, k;
                if (Util.TryHotkey(h.Hotkey, out m, out k)) sys[m + ":" + k] = h.Label;
            }
            foreach (WfDoc d in docs) {
                if (d.Name.Trim() == "") errs.Add(Lang.T("Có workflow chưa đặt tên", "A workflow has no name"));
                if (docs.Count(x => string.Equals(Tool.FileIdFor(x.Name), Tool.FileIdFor(d.Name), StringComparison.OrdinalIgnoreCase)) > 1)
                    errs.Add(Lang.F("Trùng tên workflow \"{0}\"", "Duplicate workflow name \"{0}\"", d.Name));
                Dictionary<string, string> keys = new Dictionary<string, string>();
                foreach (WfCmd c in d.Commands) {
                    string where = d.Name + " › " + (c.Name == "" ? Lang.T("(lệnh chưa đặt tên)", "(unnamed command)") : c.Name);
                    if (c.Name.Trim() == "") errs.Add(d.Name + Lang.T(": có lệnh chưa đặt tên", ": a command has no name"));
                    else if (d.Commands.Count(x => string.Equals(x.Name, c.Name, StringComparison.OrdinalIgnoreCase)) > 1) errs.Add(where + Lang.T(": trùng tên lệnh", ": duplicate command name"));
                    if (c.Hotkey != "") {
                        uint m, k;
                        if (!Util.TryHotkey(c.Hotkey, out m, out k)) errs.Add(where + Lang.F(": phím tắt \"{0}\" không hợp lệ", ": invalid hotkey \"{0}\"", c.Hotkey));
                        else {
                            string id = m + ":" + k, other;
                            if (keys.TryGetValue(id, out other)) errs.Add(where + Lang.F(": trùng phím {0} với lệnh \"{1}\"", ": hotkey {0} is also used by command \"{1}\"", c.Hotkey, other));
                            else keys[id] = c.Name;
                            if (sys.TryGetValue(id, out other))
                                errs.Add(where + Lang.F(": phím {0} đang là phím chung \"{1}\" (đổi ở Thiết lập > Phím tắt)",
                                    ": hotkey {0} is already the global hotkey \"{1}\" (change it in Settings > Hotkeys)", c.Hotkey, other));
                        }
                    }
                    for (int i = 0; i < c.Steps.Count; i++) {
                        string e = WfCatalog.Validate(c.Steps[i], d);
                        if (e != null) errs.Add(where + Lang.F(" › bước {0}: {1}", " › step {0}: {1}", i + 1, e));
                    }
                }
            }
            return errs;
        }

        bool Save() {
            List<string> errs = CheckAll();
            if (errs.Count > 0) {
                MessageBox.Show(this, Lang.T("Chưa lưu được:\n\n• ", "Could not save:\n\n• ") + string.Join("\n• ", errs.Take(15).ToArray()) + (errs.Count > 15 ? "\n• ..." : ""),
                    "Workflow", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            // Xoá file của workflow đã xoá / đổi tên trước, rồi mới ghi (đổi chéo tên 2 workflow vẫn đúng)
            HashSet<string> del = new HashSet<string>(removedIds, StringComparer.OrdinalIgnoreCase);
            foreach (WfDoc d in docs) {
                string old;
                if (origId.TryGetValue(d, out old) && old != null && old != Tool.FileIdFor(d.Name)) del.Add(old);
            }
            foreach (string id in del) {
                try { tool.DeleteWorkflowFile(id); } catch (Exception ex) { tool.Log(Lang.F("Không xoá được workflow {0}: {1}", "Could not delete workflow {0}: {1}", id, ex.Message)); }
            }
            foreach (WfDoc d in docs) {
                d.Id = Tool.FileIdFor(d.Name);
                tool.SaveWorkflowFile(d);
                origId[d] = d.Id;
            }
            removedIds.Clear();
            if (activeDoc == null || !docs.Contains(activeDoc)) activeDoc = docs[0];
            tool.Env.Set("WORKFLOW", activeDoc.Id);
            tool.Log(Lang.F("Đã lưu {0} workflow, đang dùng: {1}", "Saved {0} workflow(s), active: {1}", docs.Count, activeDoc.Name));
            tool.ReloadWorkflows();
            saved = Snapshot();
            RefreshAll();
            dirtyLabel.Text = Lang.T("Đã lưu", "Saved");
            dirtyLabel.ForeColor = Ok;
            return true;
        }

        void OnClosingForm(object sender, FormClosingEventArgs e) {
            tool.ResumeHotkeys();
            if (e.CloseReason != CloseReason.UserClosing || !Dirty) return;
            DialogResult r = MessageBox.Show(this, Lang.T("Workflow có thay đổi chưa lưu. Lưu lại không?", "The workflows have unsaved changes. Save them?"), "Workflow",
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (r == DialogResult.Cancel) e.Cancel = true;
            else if (r == DialogResult.Yes && !Save()) e.Cancel = true;
        }
    }
}
