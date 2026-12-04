using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace TusCapture {

    // ================= Mô hình =================
    // Workflow (1 file .wf trong thư mục workflows\) = nhiều lệnh; lệnh = tên + phím tắt + các bước.
    // Bước = 1 chức năng có sẵn của hệ thống (chụp màn hình, sao chép, chèn ảnh vào Excel, mở cửa sổ...) + tham số.
    // Chỉ workflow đang dùng (WORKFLOW=<tên file> trong .env) mới đăng ký phím tắt.

    public class WfStep {
        public string Kind = "";
        public readonly Dictionary<string, string> Args = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public string Get(string key) {
            string v;
            if (Args.TryGetValue(key, out v) && v != null) return v;
            WfStepType t = WfCatalog.Find(Kind);
            WfParam p = t == null ? null : t.Params.FirstOrDefault(x => string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase));
            return p == null ? "" : p.Default;
        }

        public void Set(string key, string value) { Args[key] = value ?? ""; }

        public WfStep Clone() {
            WfStep s = new WfStep();
            s.Kind = Kind;
            foreach (KeyValuePair<string, string> kv in Args) s.Args[kv.Key] = kv.Value;
            return s;
        }

        public static WfStep Make(string kind, params string[] kv) {
            WfStep s = new WfStep();
            s.Kind = kind;
            for (int i = 0; i + 1 < kv.Length; i += 2) s.Args[kv[i]] = kv[i + 1];
            return s;
        }
    }

    public class WfCmd {
        public string Name = "", Hotkey = "", On = "";
        public List<WfStep> Steps = new List<WfStep>();

        public WfCmd Clone() {
            WfCmd c = new WfCmd();
            c.Name = Name; c.Hotkey = Hotkey; c.On = On;
            c.Steps = Steps.Select(s => s.Clone()).ToList();
            return c;
        }
    }

    public class WfDoc {
        public string Id = "";       // tên file (không đuôi .wf)
        public string Name = "";
        public List<WfCmd> Commands = new List<WfCmd>();

        public WfDoc Clone() {
            WfDoc d = new WfDoc();
            d.Id = Id; d.Name = Name;
            d.Commands = Commands.Select(c => c.Clone()).ToList();
            return d;
        }

        public WfCmd Find(string name) {
            return Commands.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        // ---------- File .wf (dạng chữ, sửa tay được) ----------
        //   name=Test EVD
        //   [Chụp NEW]
        //   hotkey=Alt+A
        //   step=capture | area=mouse | prefix=NEW

        public string Serialize() {
            StringBuilder b = new StringBuilder();
            b.Append("# TusCapture - workflow. Sửa trong app: tab Workflow > Soạn workflow / Edit in the app: Workflow tab > Edit workflows.\r\n");
            b.Append("# [Tên lệnh], hotkey=phím tắt, on=tự chạy khi (copy-image / copy-all), step=<loại bước> | <tham số>=<giá trị> | ... / [Command name], hotkey=hotkey, on=run automatically when (copy-image / copy-all), step=<step type> | <parameter>=<value> | ...\r\n");
            b.Append("name=").Append(Name).Append("\r\n");
            foreach (WfCmd c in Commands) {
                b.Append("\r\n[").Append(c.Name).Append("]\r\n");
                if (c.Hotkey != "") b.Append("hotkey=").Append(c.Hotkey).Append("\r\n");
                if (c.On != "") b.Append("on=").Append(c.On).Append("\r\n");
                foreach (WfStep s in c.Steps) b.Append("step=").Append(StepText(s)).Append("\r\n");
            }
            return b.ToString();
        }

        public static string StepText(WfStep s) {
            StringBuilder b = new StringBuilder(s.Kind);
            WfStepType t = WfCatalog.Find(s.Kind);
            List<string> keys = new List<string>();
            if (t != null) keys.AddRange(t.Params.Select(p => p.Key));
            keys.AddRange(s.Args.Keys.Where(k => !keys.Contains(k, StringComparer.OrdinalIgnoreCase)));
            foreach (string k in keys) {
                string v;
                if (!s.Args.TryGetValue(k, out v) || v == null) continue;
                // Để trống tham số có giá trị mặc định (vd tiền tố) => vẫn ghi "prefix=" để đọc lại không bị đổi thành mặc định
                WfParam p = t == null ? null : t.Params.FirstOrDefault(x => string.Equals(x.Key, k, StringComparison.OrdinalIgnoreCase));
                if (v.Trim() == "" && (p == null || p.Default == "")) continue;
                b.Append(" | ").Append(k).Append('=').Append(v.Replace("|", "").Replace("\r", "").Replace("\n", " ").Trim());
            }
            return b.ToString();
        }

        public static WfStep ParseStep(string text) {
            string[] parts = text.Split('|');
            WfStep s = new WfStep();
            s.Kind = parts[0].Trim().ToLowerInvariant();
            for (int i = 1; i < parts.Length; i++) {
                int e = parts[i].IndexOf('=');
                if (e <= 0) continue;
                s.Args[parts[i].Substring(0, e).Trim()] = parts[i].Substring(e + 1).Trim();
            }
            return s;
        }

        public static WfDoc Parse(string text, string id) {
            WfDoc d = new WfDoc();
            d.Id = id;
            d.Name = id;
            WfCmd cur = null;
            foreach (string raw in text.Split('\n')) {
                string l = raw.Trim();
                if (l == "" || l.StartsWith("#")) continue;
                if (l.StartsWith("[") && l.EndsWith("]")) {
                    cur = new WfCmd();
                    cur.Name = l.Substring(1, l.Length - 2).Trim();
                    d.Commands.Add(cur);
                    continue;
                }
                int e = l.IndexOf('=');
                if (e <= 0) continue;
                string k = l.Substring(0, e).Trim().ToLowerInvariant(), v = l.Substring(e + 1).Trim();
                if (cur == null) { if (k == "name" && v != "") d.Name = v; continue; }
                if (k == "hotkey") cur.Hotkey = v;
                else if (k == "on") cur.On = v.ToLowerInvariant();
                else if (k == "step" && v != "") cur.Steps.Add(ParseStep(v));
            }
            return d;
        }
    }

    // ================= Các loại bước có sẵn =================

    public enum WfParamKind { Text, Choice, Rect, Int, Window, File, Command, Bool }

    public class WfParam {
        public string Key, Label, Hint = "", Default = "";
        public WfParamKind Kind = WfParamKind.Text;
        public int Width = 140;
        public string[][] Choices = new string[0][];   // { giá trị, nhãn }
        public string ShowIf;                           // "area=region": chỉ dùng khi tham số area = region

        public bool Visible(WfStep s) {
            if (string.IsNullOrEmpty(ShowIf)) return true;
            int e = ShowIf.IndexOf('=');
            return string.Equals(s.Get(ShowIf.Substring(0, e)), ShowIf.Substring(e + 1), StringComparison.OrdinalIgnoreCase);
        }

        public string ChoiceLabel(string value) {
            string[] c = Choices.FirstOrDefault(x => string.Equals(x[0], value, StringComparison.OrdinalIgnoreCase));
            return c == null ? value : c[1];
        }
    }

    public class WfStepType {
        public string Id, Label, Group, Glyph, Help = "";
        public WfParam[] Params = new WfParam[0];
    }

    public static class WfCatalog {
        static WfParam P(string key, string label, WfParamKind kind, string def, int width, string hint) {
            WfParam p = new WfParam();
            p.Key = key; p.Label = label; p.Kind = kind; p.Default = def; p.Width = width; p.Hint = hint ?? "";
            return p;
        }

        static WfParam C(string key, string label, string def, params string[][] choices) {
            WfParam p = P(key, label, WfParamKind.Choice, def, 220, "");
            p.Choices = choices;
            return p;
        }

        static WfStepType T(string id, string group, string label, string glyph, string help, params WfParam[] ps) {
            WfStepType t = new WfStepType();
            t.Id = id; t.Group = group; t.Label = label; t.Glyph = glyph; t.Help = help; t.Params = ps;
            return t;
        }

        // Danh sách chữ theo ngôn ngữ đang dùng: dựng lại khi đổi ngôn ngữ (Lang.Version)
        static int builtFor = -1;
        static string[][] areas, tools, events;
        static WfStepType[] types;
        public static string[][] Areas { get { Ensure(); return areas; } }
        public static string[][] Tools { get { Ensure(); return tools; } }
        public static string[][] Events { get { Ensure(); return events; } }
        public static WfStepType[] Types { get { Ensure(); return types; } }

        static void Ensure() {
            if (builtFor == Lang.Version) return;
            builtFor = Lang.Version;
            areas = new string[][] {
                new string[] { "mouse", Lang.T("Màn hình có con trỏ chuột (trừ taskbar)", "Screen under the mouse (without taskbar)") },
                new string[] { "screen", Lang.T("Màn hình có con trỏ chuột (cả taskbar)", "Screen under the mouse (with taskbar)") },
                new string[] { "all", Lang.T("Tất cả màn hình", "All screens") },
                new string[] { "region", Lang.T("Vùng cố định", "Fixed region") },
                new string[] { "window", Lang.T("Cửa sổ đang ở phía trước", "Foreground window") },
            };

            tools = new string[][] {
                new string[] { "Select", Lang.T("Chọn", "Select") }, new string[] { "Rect", Lang.T("Khung", "Rectangle") }, new string[] { "Arrow", Lang.T("Mũi tên", "Arrow") },
                new string[] { "Text", Lang.T("Chữ", "Text") }, new string[] { "Highlight", Lang.T("Tô sáng", "Highlight") },
            };

            // Lệnh tự chạy sau 1 thao tác trong tool (ngoài phím tắt / nút)
            events = new string[][] {
                new string[] { "", Lang.T("Chỉ khi bấm phím tắt / nút", "Only when the hotkey / button is pressed") },
                new string[] { "copy-image", Lang.T("Sau khi bấm nút \"Sao chép\" trên 1 ảnh preview", "After clicking \"Copy\" on a preview image") },
                new string[] { "copy-all", Lang.T("Sau khi sao chép ảnh preview (Ctrl+C / nút trên ribbon)", "After copying preview images (Ctrl+C / ribbon button)") },
            };

            types = new WfStepType[] {
                T("capture", Lang.T("Chụp ảnh", "Capture"), Lang.T("Chụp màn hình", "Capture screen"),"",
                    Lang.T("Lưu vào thư mục ảnh với tên <tiền tố>_<yyyyMMddHHmmss>.png. Tool đang hiện thì tự thu nhỏ trước khi chụp.",
                        "Saved to the image folder as <prefix>_<yyyyMMddHHmmss>.png. If the app is showing, it minimizes itself before capturing."),
                    C("area", Lang.T("Vùng chụp", "Capture area"), "mouse", Areas),
                    P("rect", Lang.T("Vùng (x,y,rộng,cao)", "Region (x,y,width,height)"), WfParamKind.Rect, "", 130, ""),
                    P("prefix", Lang.T("Tiền tố tên file", "File name prefix"), WfParamKind.Text, "IMG", 100, Lang.T("vd: NEW → NEW_20261126154030.png", "e.g. NEW → NEW_20261126154030.png")),
                    P("copy", Lang.T("Copy vào clipboard", "Copy to clipboard"), WfParamKind.Bool, "false", 0,
                        Lang.T("chụp xong ảnh vào clipboard luôn (dán được vào Excel / Word / Teams...), dùng được cho bước Dán / Chèn Excel",
                            "the image goes to the clipboard right away (paste into Excel / Word / Teams...), also used by the Paste / Insert into Excel steps"))),
                T("ocr", Lang.T("Chụp ảnh", "Capture"), Lang.T("Copy chữ (OCR) trong ảnh vừa chụp", "Copy text (OCR) from the new screenshot"), "\uE8C8",
                    Lang.T("Đọc chữ trong ảnh của bước Chụp màn hình ngay trước đó (OCR có sẵn của Windows, offline) rồi copy vào clipboard để dán (Ctrl+V) / bước Gõ phím ^v. Windows chưa có OCR tiếng Việt nên chữ tiếng Việt sẽ không dấu.",
                        "Reads the text in the image of the previous Capture screen step (built-in Windows OCR, offline) and copies it to the clipboard for pasting (Ctrl+V) / a Send keys ^v step.")),
                T("show", Lang.T("Tool", "App"), Lang.T("Hiện tool + mở ảnh vừa chụp", "Show app + open new screenshots"),"", Lang.T("Phóng to tool, mở preview các ảnh vừa chụp (tối đa PREVIEW_MAX ảnh).",
                    "Restores the app and previews the new screenshots (up to PREVIEW_MAX images).")),
                T("hide", Lang.T("Tool", "App"), Lang.T("Thu nhỏ tool", "Minimize app"),"", ""),
                T("tool", Lang.T("Tool", "App"), Lang.T("Chọn công cụ vẽ", "Select drawing tool"),"", Lang.T("Chọn sẵn công cụ vẽ trên ảnh preview.", "Pre-selects a drawing tool for the preview images."),
                    C("tool", Lang.T("Công cụ", "Tool"), "Rect", Tools)),
                T("copy", Lang.T("Sao chép / dán", "Copy / paste"), Lang.T("Sao chép ảnh đang preview", "Copy preview images"),"",
                    Lang.T("Các ảnh đang mở ở preview (kèm hình vẽ) => clipboard + bộ nhớ của tool để dán / chèn Excel.",
                        "Copies the images open in preview (with drawings) to the clipboard and the app's memory, for pasting / inserting into Excel.")),
                T("paste", Lang.T("Sao chép / dán", "Copy / paste"), Lang.T("Dán ảnh (Ctrl+V)", "Paste image (Ctrl+V)"),"",
                    Lang.T("Dán 1 ảnh của lần sao chép gần nhất vào ứng dụng đang mở.", "Pastes one image from the last copy into the active application."),
                    P("prefix", Lang.T("Ảnh có tiền tố", "Image with prefix"), WfParamKind.Text, "", 100, Lang.T("trống = ảnh đầu tiên", "empty = first image"))),
                T("excel", Lang.T("Sao chép / dán", "Copy / paste"), Lang.T("Chèn ảnh vào Excel", "Insert image into Excel"),"",
                    Lang.T("Chèn 1 ảnh của lần sao chép gần nhất vào cột chỉ định, cùng dòng với ô đang chọn trong Excel.",
                        "Inserts one image from the last copy into the given column, on the row of the selected cell in Excel."),
                    P("prefix", Lang.T("Ảnh có tiền tố", "Image with prefix"), WfParamKind.Text, "", 100, Lang.T("trống = ảnh đầu tiên", "empty = first image")),
                    P("col", Lang.T("Cột", "Column"), WfParamKind.Text, "B", 50, Lang.T("vd: B, C, AA", "e.g. B, C, AA"))),
                T("window", Lang.T("Cửa sổ / bàn phím", "Window / keyboard"), Lang.T("Mở cửa sổ", "Activate window"),"",
                    Lang.T("Đưa lên trước cửa sổ đầu tiên có tiêu đề khớp mẫu (* = chuỗi bất kỳ).",
                        "Brings to the front the first window whose title matches the pattern (* = any text)."),
                    P("title", Lang.T("Tiêu đề cửa sổ", "Window title"), WfParamKind.Window, "", 200, Lang.T("vd: EVD_* khớp \"EVD_abc.xlsx - Excel\"", "e.g. EVD_* matches \"EVD_abc.xlsx - Excel\""))),
                T("open", Lang.T("Cửa sổ / bàn phím", "Window / keyboard"), Lang.T("Mở chương trình / file", "Open program / file"),"", "",
                    P("path", Lang.T("Chương trình / file", "Program / file"), WfParamKind.File, "", 260, ""),
                    P("args", Lang.T("Tham số", "Arguments"), WfParamKind.Text, "", 160, "")),
                T("keys", Lang.T("Cửa sổ / bàn phím", "Window / keyboard"), Lang.T("Gõ phím", "Send keys"),"", Lang.T("Gõ phím vào ứng dụng đang mở.", "Sends keystrokes to the active application."),
                    P("keys", Lang.T("Phím", "Keys"), WfParamKind.Text, "^v", 140, Lang.T("^ = Ctrl, % = Alt, + = Shift, {ENTER}, {TAB}; vd ^v = Ctrl+V", "^ = Ctrl, % = Alt, + = Shift, {ENTER}, {TAB}; e.g. ^v = Ctrl+V"))),
                T("wait", Lang.T("Khác", "Other"), Lang.T("Chờ", "Wait"),"", "",
                    P("ms", Lang.T("Thời gian (ms)", "Duration (ms)"), WfParamKind.Int, "300", 80, "")),
                T("record", Lang.T("Khác", "Other"), Lang.T("Bắt đầu / dừng quay video", "Start / stop recording"),"", ""),
                T("cmd", Lang.T("Khác", "Other"), Lang.T("Chạy lệnh khác", "Run another command"),"", Lang.T("Chạy tiếp các bước của 1 lệnh khác trong workflow này.", "Runs the steps of another command in this workflow."),
                    P("name", Lang.T("Lệnh", "Command"), WfParamKind.Command, "", 200, "")),
            };
        }

        // Giá trị tham số bật / tắt (WfParamKind.Bool)
        public static bool IsOn(string v) {
            v = (v ?? "").Trim().ToLowerInvariant();
            return v == "true" || v == "1" || v == "yes" || v == "on";
        }

        public static WfStepType Find(string id) {
            return Types.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        public static string EventLabel(string on) {
            string[] e = Events.FirstOrDefault(x => string.Equals(x[0], on ?? "", StringComparison.OrdinalIgnoreCase));
            return e == null ? on : e[1];
        }

        // Mô tả ngắn 1 bước, vd "Chụp màn hình có chuột → NEW_<giờ>.png"
        public static string Describe(WfStep s) {
            WfStepType t = Find(s.Kind);
            if (t == null) return Lang.T("Bước không rõ: ", "Unknown step: ") + s.Kind;
            switch (t.Id) {
                case "capture": {
                    string a = s.Get("area"), pre = s.Get("prefix").Trim();
                    string where = a == "mouse" ? Lang.T("màn hình có chuột", "screen under the mouse")
                        : a == "screen" ? Lang.T("màn hình có chuột (cả taskbar)", "screen under the mouse (with taskbar)")
                        : a == "all" ? Lang.T("tất cả màn hình", "all screens")
                        : a == "window" ? Lang.T("cửa sổ phía trước", "foreground window") : Lang.T("vùng ", "region ") + s.Get("rect");
                    return Lang.T("Chụp ", "Capture ") + where + " → " + (pre == "" ? "" : pre + "_") + Lang.T("<giờ>.png", "<time>.png")
                        + (IsOn(s.Get("copy")) ? Lang.T(" + copy vào clipboard", " + copy to clipboard") : "");
                }
                case "tool": return Lang.F("Chọn công cụ {0}", "Select tool: {0}", ToolLabel(s.Get("tool")));
                case "ocr": return Lang.T("Copy chữ (OCR) ảnh vừa chụp", "Copy text (OCR) from the new screenshot");
                case "paste":
                    return s.Get("prefix") == "" ? Lang.T("Dán ảnh đầu tiên (Ctrl+V)", "Paste first image (Ctrl+V)")
                        : Lang.F("Dán ảnh {0} (Ctrl+V)", "Paste image {0} (Ctrl+V)", s.Get("prefix") + "_*");
                case "excel":
                    return s.Get("prefix") == "" ? Lang.F("Chèn ảnh đầu tiên vào Excel cột {0}", "Insert first image into Excel column {0}", s.Get("col").ToUpperInvariant())
                        : Lang.F("Chèn ảnh {0} vào Excel cột {1}", "Insert image {0} into Excel column {1}", s.Get("prefix") + "_*", s.Get("col").ToUpperInvariant());
                case "window": return Lang.F("Mở cửa sổ \"{0}\"", "Activate window \"{0}\"", s.Get("title"));
                case "open": return Lang.T("Mở ", "Open ") + Path.GetFileName(s.Get("path")) + (s.Get("args") == "" ? "" : " " + s.Get("args"));
                case "keys": return Lang.T("Gõ phím ", "Send keys ") + s.Get("keys");
                case "wait": return Lang.T("Chờ ", "Wait ") + s.Get("ms") + " ms";
                case "cmd": return Lang.F("Chạy lệnh \"{0}\"", "Run command \"{0}\"", s.Get("name"));
            }
            return t.Label;
        }

        public static string ToolLabel(string v) {
            string[] c = Tools.FirstOrDefault(x => string.Equals(x[0], v, StringComparison.OrdinalIgnoreCase));
            return c == null ? v : c[1];
        }

        // null = hợp lệ
        public static string Validate(WfStep s, WfDoc doc) {
            WfStepType t = Find(s.Kind);
            if (t == null) return Lang.F("không có loại bước \"{0}\"", "unknown step type \"{0}\"", s.Kind);
            int n;
            Rectangle r;
            switch (t.Id) {
                case "capture":
                    if (!Areas.Any(a => a[0] == s.Get("area"))) return Lang.T("vùng chụp không hợp lệ", "invalid capture area");
                    if (s.Get("area") == "region" && !Util.TryRect(s.Get("rect"), out r)) return Lang.T("vùng phải có dạng x,y,rộng,cao (bấm Kéo chọn)", "region must be x,y,width,height (click Drag select)");
                    if (s.Get("prefix").IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return Lang.T("tiền tố có ký tự không dùng được trong tên file", "prefix contains characters not allowed in file names");
                    break;
                case "tool":
                    if (!Tools.Any(x => string.Equals(x[0], s.Get("tool"), StringComparison.OrdinalIgnoreCase))) return Lang.T("công cụ không hợp lệ", "invalid tool");
                    break;
                case "excel":
                    if (!Regex.IsMatch(s.Get("col").Trim().ToUpperInvariant(), "^[A-Z]{1,3}$")) return Lang.T("cột phải là tên cột Excel (vd: B, C, AA)", "column must be an Excel column name (e.g. B, C, AA)");
                    break;
                case "window": if (s.Get("title").Trim() == "") return Lang.T("chưa nhập tiêu đề cửa sổ", "window title is empty"); break;
                case "open": if (s.Get("path").Trim() == "") return Lang.T("chưa chọn chương trình / file", "no program / file selected"); break;
                case "keys": if (s.Get("keys").Trim() == "") return Lang.T("chưa nhập phím", "no keys entered"); break;
                case "wait":
                    if (!int.TryParse(s.Get("ms"), out n) || n < 0 || n > 60000) return Lang.T("thời gian chờ phải là số ms (0 - 60000)", "wait time must be a number of ms (0 - 60000)");
                    break;
                case "cmd":
                    if (s.Get("name").Trim() == "") return Lang.T("chưa chọn lệnh", "no command selected");
                    if (doc != null && doc.Find(s.Get("name")) == null) return Lang.F("không có lệnh \"{0}\"", "command \"{0}\" not found", s.Get("name"));
                    break;
            }
            return null;
        }
    }

    // ================= Tool: lưu / đọc / chạy workflow =================

    public partial class Tool {
        public event Action ShowToolRequested;
        public event Action<ShapeKind> SelectToolRequested;
        public event Action WorkflowChanged;
        // Tool (cửa sổ chính) đang hiện trên màn hình? => bước chụp sẽ thu nhỏ tool trước
        public Func<bool> IsToolShown;

        public readonly List<WfDoc> Workflows = new List<WfDoc>();
        public WfDoc ActiveWorkflow;

        public string WorkflowDir { get { return Path.Combine(BaseDir, "workflows"); } }

        public static string FileIdFor(string name) {
            string s = new string((name ?? "").Trim().Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim('.', ' ');
            return s == "" ? "Workflow" : s;
        }

        public static readonly ShapeKind[] DrawTools = { ShapeKind.Select, ShapeKind.Rect, ShapeKind.Arrow, ShapeKind.Text, ShapeKind.Highlight };

        // Đọc mọi file workflows\*.wf; WORKFLOW=<tên file> trong .env là workflow đang dùng ("" = không dùng)
        public void LoadWorkflows() {
            Workflows.Clear();
            if (Directory.Exists(WorkflowDir)) {
                foreach (string f in Directory.GetFiles(WorkflowDir, "*.wf").OrderBy(x => x, StringComparer.OrdinalIgnoreCase)) {
                    try { Workflows.Add(WfDoc.Parse(File.ReadAllText(f, Encoding.UTF8), Path.GetFileNameWithoutExtension(f))); }
                    catch (Exception ex) { Log(Lang.F("Không đọc được workflow {0}: {1}", "Could not read workflow {0}: {1}", f, ex.Message)); }
                }
            }
            // Luôn có ít nhất 1 workflow: chưa có => tạo workflow "Mặc định"
            if (Workflows.Count == 0) {
                WfDoc d = DefaultWorkflow();
                try { SaveWorkflowFile(d); Log(Lang.T("Chưa có workflow nào -> đã tạo ", "No workflows yet -> created ") + Path.Combine(WorkflowDir, d.Id + ".wf")); }
                catch (Exception ex) { Log(Lang.T("Không tạo được workflow mặc định: ", "Could not create the default workflow: ") + ex.Message); }
                Workflows.Add(d);
            }
            // Luôn có 1 workflow đang dùng: WORKFLOW= trống / sai tên => dùng workflow đầu tiên
            string id = Env == null ? "" : Env.Raw("WORKFLOW").Trim();
            ActiveWorkflow = Workflows.FirstOrDefault(w => string.Equals(w.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Workflows[0];
        }

        // Workflow khởi đầu cho người mới (giống workflows\Default.wf): chụp màn hình có chuột rồi mở ảnh, sao chép ảnh preview, dán
        public static WfDoc DefaultWorkflow() {
            WfDoc d = new WfDoc();
            d.Id = d.Name = "Default";
            WfCmd c = new WfCmd();
            c.Name = Lang.T("Chụp màn hình", "Capture screen");
            c.Hotkey = "Alt+A";
            c.Steps.Add(WfStep.Make("capture", "area", "mouse", "prefix", "IMG"));
            c.Steps.Add(WfStep.Make("show"));
            d.Commands.Add(c);
            c = new WfCmd();
            c.Name = Lang.T("Sao chép ảnh preview", "Copy preview images");
            c.Hotkey = "Alt+S";
            c.Steps.Add(WfStep.Make("copy"));
            d.Commands.Add(c);
            c = new WfCmd();
            c.Name = Lang.T("Dán", "Paste");
            c.Hotkey = "Alt+D";
            c.Steps.Add(WfStep.Make("paste"));
            d.Commands.Add(c);
            return d;
        }

        public void SaveWorkflowFile(WfDoc d) {
            Directory.CreateDirectory(WorkflowDir);
            File.WriteAllText(Path.Combine(WorkflowDir, d.Id + ".wf"), d.Serialize(), new UTF8Encoding(true));
        }

        public void DeleteWorkflowFile(string id) {
            string f = Path.Combine(WorkflowDir, id + ".wf");
            if (!File.Exists(f)) return;
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(f,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }

        // Đổi workflow đang dùng => đăng ký lại phím tắt theo các lệnh của workflow đó (luôn có 1 workflow được dùng)
        public void SetActiveWorkflow(WfDoc d) {
            WfDoc w = d == null ? null : Workflows.FirstOrDefault(x => x.Id == d.Id);
            if (w == null) return;
            Env.Set("WORKFLOW", w.Id);
            ActiveWorkflow = w;
            Log(Lang.T("Đang dùng workflow: ", "Active workflow: ") + w.Name);
            RegisterHotkeys();
            if (WorkflowChanged != null) WorkflowChanged();
        }

        // Cửa sổ Workflow lưu xong => đọc lại file, đăng ký lại phím
        public void ReloadWorkflows() {
            LoadWorkflows();
            RegisterHotkeys();
            if (WorkflowChanged != null) WorkflowChanged();
        }

        public static string ToolText(ShapeKind k) { return WfCatalog.ToolLabel(k.ToString()); }

        // ---------- Chạy lệnh ----------

        readonly List<WfStep> wfQueue = new List<WfStep>();
        readonly Timer wfTimer = new Timer();
        string wfName;
        WfDoc wfDoc;
        bool wfAutoHidden, wfVisibilitySet;
        WfStep wfHideTried;
        int wfCmdDepth;
        readonly List<string> wfShots = new List<string>();
        readonly List<string> wfCopied = new List<string>();   // ảnh đã chụp + copy vào clipboard trong lần chạy lệnh này

        // Bấm phím tắt / nút của 1 lệnh. Đang chạy lệnh khác => dừng lệnh đó.
        public void RunCommand(WfDoc doc, WfCmd c) {
            if (c == null) return;
            if (c.Steps.Count == 0) {
                Log(Lang.F("Lệnh \"{0}\" chưa có bước nào (thêm bước ở tab Workflow > Soạn workflow)",
                    "Command \"{0}\" has no steps (add steps in Workflow tab > Edit workflows)", c.Name));
                return;
            }
            if (wfQueue.Count > 0) Log(Lang.F("Lệnh \"{0}\" chưa chạy xong -> dừng để chạy \"{1}\"", "Command \"{0}\" has not finished -> stopped to run \"{1}\"", wfName, c.Name));
            wfQueue.Clear();
            wfQueue.AddRange(c.Steps.Select(s => s.Clone()));
            wfName = c.Name;
            wfDoc = doc;
            wfAutoHidden = wfVisibilitySet = false;
            wfHideTried = null;
            wfCmdDepth = 0;
            wfShots.Clear();
            wfCopied.Clear();
            Log(Lang.F("Lệnh \"{0}\": {1}", "Command \"{0}\": {1}", c.Name, string.Join("  → ", c.Steps.Select(WfCatalog.Describe).ToArray())));
            wfTimer.Stop();
            wfTimer.Interval = 30;
            wfTimer.Start();
        }

        // Thao tác trong tool (bấm "Sao chép" trên ảnh, Ctrl+C...) => chạy lệnh của workflow đang dùng có "tự chạy khi" tương ứng
        public void RunEvent(string on) {
            if (ActiveWorkflow == null) return;
            WfCmd c = ActiveWorkflow.Commands.FirstOrDefault(x => string.Equals(x.On, on, StringComparison.OrdinalIgnoreCase));
            if (c != null) RunCommand(ActiveWorkflow, c);
        }

        void WfTick() {
            wfTimer.Stop();
            if (wfQueue.Count == 0) return;
            WfStep s = wfQueue[0];
            wfQueue.RemoveAt(0);
            int next;
            try { next = ExecStep(s); }
            catch (Exception ex) {
                Log(Lang.F("Lệnh \"{0}\", bước \"{1}\" lỗi: {2}", "Command \"{0}\", step \"{1}\" failed: {2}", wfName, WfCatalog.Describe(s), ex.Message));
                wfQueue.Clear();
                return;
            }
            if (wfQueue.Count == 0) { WfDone(); return; }
            wfTimer.Interval = Math.Max(1, next);
            wfTimer.Start();
        }

        // Tool bị thu nhỏ để chụp mà lệnh không tự hiện / ẩn tool => hiện lại kèm thông báo (giống bấm nút chụp trên tool)
        void WfDone() {
            if (!wfAutoHidden || wfVisibilitySet || ShowRequested == null) return;
            if (wfShots.Count > 0) ShowRequested(Lang.T("Đã chụp màn hình xong", "Screenshot taken"), string.Join(", ", wfShots.Select(Path.GetFileName).ToArray()), true);
            else ShowRequested(Lang.T("Chụp màn hình không thành công", "Screen capture failed"), Lang.T("Xem Nhật ký để biết lý do.", "See the Log for details."), false);
        }

        // Trả về số ms chờ trước bước tiếp theo
        int ExecStep(WfStep s) {
            switch (s.Kind) {
                case "capture":
                    // Tool đang hiện => thu nhỏ trước, chờ hiệu ứng xong rồi mới chụp
                    if (wfHideTried != s && IsToolShown != null && IsToolShown()) {
                        wfHideTried = s;
                        wfAutoHidden = true;
                        if (HideRequested != null) HideRequested();
                        wfQueue.Insert(0, s);
                        return 450;
                    }
                    string f = Capture(s.Get("area"), s.Get("rect"), s.Get("prefix"), WfCatalog.IsOn(s.Get("copy")));
                    if (f != null) wfShots.Add(f);
                    return 80;
                case "ocr":
                    if (wfShots.Count == 0) { Log(Lang.T("Bước Copy chữ (OCR): chưa có ảnh (cần bước Chụp màn hình trước)", "Copy text (OCR) step: no image yet (needs a Capture screen step first)")); return 0; }
                    using (MemoryStream shot = new MemoryStream(File.ReadAllBytes(wfShots[wfShots.Count - 1])))
                    using (Image img = Image.FromStream(shot)) OcrToClipboard(new List<Image> { img }, Path.GetFileName(wfShots[wfShots.Count - 1]));
                    return 100;
                case "show":
                    wfVisibilitySet = true;
                    if (ShowToolRequested != null) ShowToolRequested();
                    return 250;
                case "hide":
                    wfVisibilitySet = true;
                    if (HideRequested != null) HideRequested();
                    return 300;
                case "tool":
                    ShapeKind k;
                    if (Enum.TryParse(s.Get("tool"), true, out k) && SelectToolRequested != null) SelectToolRequested(k);
                    return 50;
                case "copy":
                    if (CopyAllRequested != null) CopyAllRequested();
                    return 150;
                case "paste":
                    PasteSlot(s.Get("prefix"));
                    return 150;
                case "excel":
                    ExcelInsert(s.Get("prefix"), s.Get("col"));
                    return 100;
                case "window":
                    string title = Win.ActivateByTitle(s.Get("title"));
                    Log(title == null ? Lang.F("Không thấy cửa sổ nào khớp \"{0}\"", "No window matches \"{0}\"", s.Get("title"))
                        : Lang.F("Đã mở cửa sổ \"{0}\"", "Activated window \"{0}\"", title));
                    return 250;
                case "open":
                    string path = Environment.ExpandEnvironmentVariables(s.Get("path").Trim());
                    ProcessStartInfo si = new ProcessStartInfo(path, s.Get("args"));
                    si.UseShellExecute = true;
                    Process.Start(si);
                    Log(Lang.T("Đã mở ", "Opened ") + path);
                    return 500;
                case "keys":
                    Win.WaitModifiersUp(2000); // đang giữ Alt của phím tắt thì Ctrl+V sẽ thành Ctrl+Alt+V
                    SendKeys.SendWait(s.Get("keys"));
                    return 150;
                case "wait":
                    int ms;
                    return int.TryParse(s.Get("ms"), out ms) ? Math.Max(0, Math.Min(60000, ms)) : 300;
                case "record":
                    ToggleRecord();
                    return 300;
                case "cmd":
                    WfCmd c = wfDoc == null ? null : wfDoc.Find(s.Get("name"));
                    if (c == null) { Log(Lang.F("Không có lệnh \"{0}\"", "Command \"{0}\" not found", s.Get("name"))); return 0; }
                    if (++wfCmdDepth > 10) { Log(Lang.T("Lệnh gọi lặp lại nhau quá nhiều lần -> dừng", "Commands call each other too many times -> stopped")); wfQueue.Clear(); return 0; }
                    wfQueue.InsertRange(0, c.Steps.Select(x => x.Clone()));
                    return 0;
            }
            Log(Lang.T("Bỏ qua bước không rõ: ", "Skipped unknown step: ") + s.Kind);
            return 0;
        }
    }
}
