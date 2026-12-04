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

    public class Env {
        public readonly string FilePath, BaseDir;
        readonly Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Giá trị gốc như trong file (chưa thay %LOCALAPPDATA%...), để hiện trong ô nhập
        readonly Dictionary<string, string> raw = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Thứ tự key như trong file (vd: giữ thứ tự các chức năng trong 1 workflow)
        readonly List<string> order = new List<string>();
        static readonly Regex Line = new Regex(@"^\s*([A-Za-z_][A-Za-z0-9_]*)\s*=(.*)$");

        public Env(string filePath, string baseDir) {
            FilePath = filePath;
            BaseDir = baseDir;
            foreach (string l in File.ReadAllLines(filePath, Encoding.UTF8)) {
                Match m = Line.Match(l);
                if (!m.Success) continue;
                string v = m.Groups[2].Value.Trim();
                if (v.Length >= 2 && (v[0] == '"' || v[0] == '\'') && v[v.Length - 1] == v[0]) v = v.Substring(1, v.Length - 2);
                else { int c = v.IndexOf(" #"); if (c >= 0) v = v.Substring(0, c).Trim(); }
                if (!raw.ContainsKey(m.Groups[1].Value)) order.Add(m.Groups[1].Value);
                raw[m.Groups[1].Value] = v;
                values[m.Groups[1].Value] = Environment.ExpandEnvironmentVariables(v);
            }
        }

        public IEnumerable<string> Keys { get { return order; } }

        // Xoá các key thoả điều kiện khỏi file (giữ nguyên các dòng khác)
        public void RemoveKeys(Func<string, bool> match) {
            List<string> lines = File.ReadAllLines(FilePath, Encoding.UTF8).ToList();
            lines.RemoveAll(l => { Match m = Line.Match(l); return m.Success && match(m.Groups[1].Value); });
            File.WriteAllLines(FilePath, lines.ToArray(), new UTF8Encoding(false));
            foreach (string k in order.Where(match).ToList()) { order.Remove(k); raw.Remove(k); values.Remove(k); }
        }

        public bool Has(string k) { return values.ContainsKey(k); }

        public string Raw(string k) {
            string v;
            return raw.TryGetValue(k, out v) ? v : "";
        }

        public string Get(string k, string def) {
            string v;
            return values.TryGetValue(k, out v) && v != "" ? v : def;
        }

        public bool Bool(string k, bool def) {
            string v = Get(k, null);
            if (v == null) return def;
            v = v.ToLowerInvariant();
            return v == "1" || v == "true" || v == "yes" || v == "on";
        }

        public string FullPath(string p) {
            if (string.IsNullOrEmpty(p)) return "";
            return Path.GetFullPath(Path.IsPathRooted(p) ? p : Path.Combine(BaseDir, p));
        }

        // Ghi lại 1 key, giữ nguyên các dòng và ghi chú khác
        public void Set(string key, string value) {
            List<string> lines = File.ReadAllLines(FilePath, Encoding.UTF8).ToList();
            bool found = false;
            for (int i = 0; i < lines.Count && !found; i++) {
                Match m = Line.Match(lines[i]);
                if (m.Success && string.Equals(m.Groups[1].Value, key, StringComparison.OrdinalIgnoreCase)) { lines[i] = key + "=" + value; found = true; }
            }
            if (!found) lines.Add(key + "=" + value);
            File.WriteAllLines(FilePath, lines.ToArray(), new UTF8Encoding(false));
            if (!raw.ContainsKey(key)) order.Add(key);
            raw[key] = value;
            values[key] = Environment.ExpandEnvironmentVariables(value);
        }
    }
    public static class Util {
        public static bool TryRect(string s, out Rectangle r) {
            r = Rectangle.Empty;
            if (string.IsNullOrEmpty(s)) return false;
            string[] a = s.Split(new char[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (a.Length != 4) return false;
            int[] n = new int[4];
            for (int i = 0; i < 4; i++) if (!int.TryParse(a[i], out n[i])) return false;
            if (n[2] <= 0 || n[3] <= 0) return false;
            r = new Rectangle(n[0], n[1], n[2], n[3]);
            return true;
        }

        public static string RectText(Rectangle r) { return r.X + "," + r.Y + "," + r.Width + "," + r.Height; }

        // "#2E7D32" / "46,125,50" / tên màu (Green...)
        public static Color ParseColor(string s, Color def) {
            if (string.IsNullOrEmpty(s)) return def;
            try {
                string[] a = s.Split(',');
                if (a.Length == 3) return Color.FromArgb(int.Parse(a[0].Trim()), int.Parse(a[1].Trim()), int.Parse(a[2].Trim()));
                Color c = ColorTranslator.FromHtml(s.Trim());
                return c.IsEmpty ? def : Color.FromArgb(255, c);
            } catch { return def; }
        }

        public static string ColorText(Color c) { return "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"); }

        // Vùng có nằm trọn trong các màn hình đang cắm không (vd: .env ghi màn hình bên trái nhưng máy chỉ có màn bên phải)
        public static bool OnScreen(Rectangle r) {
            long inside = 0;
            foreach (Screen s in Screen.AllScreens) {
                Rectangle i = Rectangle.Intersect(r, s.Bounds);
                inside += (long)i.Width * i.Height;
            }
            return inside >= (long)r.Width * r.Height * 9 / 10;
        }

        // "left" / "right" / "1", "2"... (đếm từ trái sang phải); null nếu không có
        public static Screen ScreenOf(string v) {
            if (string.IsNullOrEmpty(v)) return null;
            Screen[] all = Screen.AllScreens.OrderBy(x => x.Bounds.X).ThenBy(x => x.Bounds.Y).ToArray();
            string t = v.Trim().ToLowerInvariant();
            if (t == "left" || t == "trai" || t == "trái") return all[0];
            if (t == "right" || t == "phai" || t == "phải") return all[all.Length - 1];
            int n;
            if (int.TryParse(t, out n) && n >= 1 && n <= all.Length) return all[n - 1];
            return null;
        }

        public static string Screens() {
            return string.Join("   ", Screen.AllScreens.Select(s => RectText(s.Bounds) + (s.Primary ? Lang.T(" (chính)", " (primary)") : "")).ToArray());
        }

        public static bool TryHotkey(string text, out uint mod, out uint vk) {
            mod = 0; vk = 0;
            if (string.IsNullOrEmpty(text)) return false;
            foreach (string part in text.Split('+')) {
                string t = part.Trim().ToLowerInvariant();
                if (t == "ctrl" || t == "control") mod |= 2;
                else if (t == "alt") mod |= 1;
                else if (t == "shift") mod |= 4;
                else if (t == "win") mod |= 8;
                else if (t.Length == 1 && char.IsDigit(t[0])) vk = (uint)Keys.D0 + (uint)(t[0] - '0');
                else {
                    try { vk = (uint)(Keys)Enum.Parse(typeof(Keys), t, true); } catch { return false; }
                }
            }
            return vk != 0;
        }

        static readonly Regex Token = new Regex(@"\{(\w+)(?::([^}]+))?\}");

        public static string Fill(string template, string name, DateTime now, int index = 0) {
            return Token.Replace(template, delegate(Match m) {
                string f = m.Groups[2].Value;
                switch (m.Groups[1].Value.ToLowerInvariant()) {
                    case "name": return name;
                    case "index": return index.ToString();
                    case "date": return now.ToString(f != "" ? f : "yyyy-MM-dd");
                    case "time": return now.ToString(f != "" ? f : "HHmmss");
                    case "datetime": return now.ToString(f != "" ? f : "yyyyMMddHHmmss");
                }
                return m.Value;
            });
        }

        public static ImageFormat FormatOf(string f) {
            string ext = Path.GetExtension(f).ToLowerInvariant();
            if (ext == ".jpg" || ext == ".jpeg") return ImageFormat.Jpeg;
            if (ext == ".bmp") return ImageFormat.Bmp;
            return ImageFormat.Png;
        }

        public static string Unique(string path) {
            if (!File.Exists(path)) return path;
            string dir = Path.GetDirectoryName(path), n = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
            for (int i = 2; ; i++) {
                string p = Path.Combine(dir, n + "_" + i + ext);
                if (!File.Exists(p)) return p;
            }
        }

        // Đưa ảnh vào clipboard cả dạng Bitmap lẫn PNG để Excel / Word / Teams đều dán được
        public static void ToClipboard(Bitmap bmp) {
            DataObject d = new DataObject();
            d.SetImage(bmp);
            MemoryStream png = new MemoryStream();
            bmp.Save(png, ImageFormat.Png);
            d.SetData("PNG", false, png);
            Clipboard.SetDataObject(d, true, 10, 50);
        }

        public static void OpenFolder(string dir) {
            Directory.CreateDirectory(dir);
            Process.Start("explorer.exe", "\"" + dir + "\"");
        }
    }
}
