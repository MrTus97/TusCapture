using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace TusCapture {

    // Hình vẽ trên ảnh (khung, mũi tên, chữ, tô sáng, làm mờ, số) tự lưu riêng, ảnh gốc không bị sửa:
    //   <thư mục ảnh>\.shapes\<tên ảnh>.shapes   (thư mục ẩn, mỗi dòng 1 hình)
    // Mở lại ảnh => nạp lại từng hình, vẫn chọn / sửa / xoá được. Ctrl+S mới hợp nhất ảnh + hình vẽ thành 1 file ảnh.
    public static class ShapeStore {
        public const string Folder = ".shapes";
        const string Head = "# TusCapture - hinh ve tren anh / shapes drawn on image (Kind, X1, Y1, X2, Y2, Thick, ARGB, Text)";

        public static string PathOf(string image) {
            return Path.Combine(Path.Combine(Path.GetDirectoryName(image), Folder), Path.GetFileName(image) + ".shapes");
        }

        public static bool Has(string image) { return File.Exists(PathOf(image)); }

        // Giờ lưu hình vẽ (UTC ticks) của ảnh; 0 = ảnh không có hình vẽ
        public static long TicksOf(string image) {
            string p = PathOf(image);
            return File.Exists(p) ? File.GetLastWriteTimeUtc(p).Ticks : 0;
        }

        // Tên ảnh -> giờ lưu hình vẽ, cho mọi ảnh trong thư mục dir đang có hình vẽ (quét 1 lần cho cả danh sách)
        public static Dictionary<string, long> Ticks(string dir) {
            Dictionary<string, long> d = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            string sd = Path.Combine(dir, Folder);
            if (!Directory.Exists(sd)) return d;
            foreach (FileInfo f in new DirectoryInfo(sd).GetFiles("*.shapes")) d[Path.GetFileNameWithoutExtension(f.Name)] = f.LastWriteTimeUtc.Ticks;
            return d;
        }

        static string Esc(string s) {
            return (s ?? "").Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\r", "\\r").Replace("\n", "\\n");
        }

        static string Unesc(string s) {
            StringBuilder b = new StringBuilder();
            for (int i = 0; i < s.Length; i++) {
                char c = s[i];
                if (c != '\\' || i + 1 >= s.Length) { b.Append(c); continue; }
                char n = s[++i];
                b.Append(n == 't' ? '\t' : n == 'r' ? '\r' : n == 'n' ? '\n' : n);
            }
            return b.ToString();
        }

        // Nội dung để ghi file; "" = không có hình nào
        public static string Serialize(IEnumerable<Shape> shapes) {
            StringBuilder b = new StringBuilder();
            foreach (Shape s in shapes) {
                b.Append(s.Kind).Append('\t')
                    .Append(s.X1).Append('\t').Append(s.Y1).Append('\t').Append(s.X2).Append('\t').Append(s.Y2).Append('\t')
                    .Append(s.Thick).Append('\t').Append(s.Color.ToArgb().ToString("X8")).Append('\t')
                    .Append(Esc(s.Text)).Append("\r\n");
            }
            return b.ToString();
        }

        public static List<Shape> Parse(string text) {
            List<Shape> list = new List<Shape>();
            foreach (string raw in text.Split('\n')) {
                string line = raw.TrimEnd('\r');
                if (line == "" || line.StartsWith("#")) continue;
                string[] a = line.Split('\t');
                if (a.Length < 7) continue;
                ShapeKind k;
                if (!Enum.TryParse(a[0], true, out k) || k == ShapeKind.Select) continue;
                int[] n = new int[5];
                bool ok = true;
                for (int i = 0; i < 5; i++) ok &= int.TryParse(a[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out n[i]);
                int argb;
                ok &= int.TryParse(a[6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out argb);
                if (!ok) continue;
                Shape s = new Shape();
                s.Kind = k;
                s.X1 = n[0]; s.Y1 = n[1]; s.X2 = n[2]; s.Y2 = n[3];
                s.Thick = Math.Max(1, n[4]);
                s.Color = Color.FromArgb(argb);
                s.Text = a.Length > 7 ? Unesc(a[7]) : "";
                list.Add(s);
            }
            return list;
        }

        public static List<Shape> Load(string image) {
            string p = PathOf(image);
            if (!File.Exists(p)) return new List<Shape>();
            return Parse(File.ReadAllText(p, Encoding.UTF8));
        }

        // Ghi lại hình vẽ của ảnh; body = "" (không còn hình nào) => xoá file
        public static void Save(string image, string body) {
            string p = PathOf(image);
            if (body == "") {
                if (File.Exists(p)) File.Delete(p);
                return;
            }
            string dir = Path.GetDirectoryName(p);
            if (!Directory.Exists(dir)) {
                DirectoryInfo di = Directory.CreateDirectory(dir);
                di.Attributes |= FileAttributes.Hidden;
            }
            File.WriteAllText(p, Head + "\r\n" + body, new UTF8Encoding(false));
        }

        // Xoá ảnh vào Thùng rác => hình vẽ của ảnh đó cũng vào Thùng rác (khôi phục ảnh thì khôi phục được cả hình vẽ)
        public static void Recycle(string image) {
            string p = PathOf(image);
            if (!File.Exists(p)) return;
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(p,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }

        // Ảnh + hình vẽ, đúng kích thước gốc
        public static Bitmap Render(Image img, IEnumerable<Shape> shapes) {
            Bitmap bmp = new Bitmap(img.Width, img.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(bmp)) {
                g.DrawImage(img, new Rectangle(0, 0, img.Width, img.Height));
                foreach (Shape s in shapes) s.Draw(g, img);
            }
            return bmp;
        }
    }
}
