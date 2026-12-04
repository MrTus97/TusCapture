using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace TusCapture {

    // Thông tin ứng dụng: tên, phiên bản, thư mục chương trình / dữ liệu
    public static class AppInfo {
        public const string Name = "TusCapture";
        // Tên cũ của app (trước 2026-12-03): thư mục dữ liệu %LOCALAPPDATA%\CaptureTus được tự chuyển sang tên mới
        const string OldName = "CaptureTus";
        // Phiên bản = phiên bản assembly do packaging\build.ps1 gán (theo store.json); chạy từ mã nguồn = "dev"
        public static string Version {
            get {
                Version v = typeof(AppInfo).Assembly.GetName().Version;
                return v == null || (v.Major == 0 && v.Minor == 0) ? "dev" : v.Major + "." + v.Minor + "." + v.Build;
            }
        }

        // Thư mục chương trình: ffmpeg kèm theo, .env.example, assets. Cài từ Store thì chỉ đọc.
        public static string AppDir = "";
        // Thư mục dữ liệu: .env, workflows\ và đường dẫn tương đối trong .env
        public static string DataDir = "";
        // Chạy từ gói MSIX (cài từ Microsoft Store)
        public static bool Packaged;
        // Có .env cạnh chương trình => chạy từ mã nguồn / bản portable: mọi thứ nằm cạnh chương trình như trước
        public static bool Portable;

        public static string TempDir { get { return Path.Combine(Path.GetTempPath(), Name); } }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int GetCurrentPackageFamilyName(ref int length, StringBuilder name);

        // Tên họ gói MSIX (vd: 12345Tus.TusCapture_abcd1234); null = không chạy từ gói
        public static string PackageFamilyName() {
            try {
                int len = 0;
                if (GetCurrentPackageFamilyName(ref len, null) != 122) return null; // 122 = ERROR_INSUFFICIENT_BUFFER, 15700 = không có gói
                StringBuilder sb = new StringBuilder(len);
                return GetCurrentPackageFamilyName(ref len, sb) == 0 ? sb.ToString() : null;
            } catch { return null; }
        }

        // Chọn thư mục dữ liệu, tạo .env lần đầu, chọn ngôn ngữ. Trả về đường dẫn .env.
        //  - envOverride khác rỗng (TusCapture.ps1 -EnvFile ...) hoặc có .env cạnh chương trình => portable
        //  - chạy từ gói MSIX => %LOCALAPPDATA%\Packages\<gói>\LocalState (thư mục thật của gói, Notepad mở được)
        //  - còn lại => %LOCALAPPDATA%\TusCapture
        public static string Init(string appDir, string envOverride) {
            AppDir = Path.GetFullPath(appDir);
            string pfn = PackageFamilyName();
            Packaged = pfn != null;
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string env;
            if (!string.IsNullOrEmpty(envOverride)) {
                env = Path.GetFullPath(envOverride);
                DataDir = Path.GetDirectoryName(env);
                Portable = true;
            } else if (!Packaged && File.Exists(Path.Combine(AppDir, ".env"))) {
                env = Path.Combine(AppDir, ".env");
                DataDir = AppDir;
                Portable = true;
            } else {
                DataDir = Packaged ? Path.Combine(local, "Packages", pfn, "LocalState") : Path.Combine(local, Name);
                if (!Packaged) MoveOldData(Path.Combine(local, OldName), DataDir);
                env = Path.Combine(DataDir, ".env");
            }
            Directory.CreateDirectory(DataDir);
            if (!File.Exists(env)) CreateEnv(env);
            Lang.Init(ReadKey(env, "LANGUAGE"));
            return env;
        }

        // Mở bản mới lần đầu: thư mục dữ liệu tên cũ còn, tên mới chưa có => chuyển sang (giữ .env, workflow).
        // Không chuyển được (thư mục đang mở ở chỗ khác...) => copy, thư mục cũ để nguyên
        static void MoveOldData(string old, string now) {
            try {
                if (!Directory.Exists(old) || Directory.Exists(now)) return;
                try { Directory.Move(old, now); return; } catch { }
                CopyDir(old, now);
            } catch { }
        }

        static void CopyDir(string from, string to) {
            Directory.CreateDirectory(to);
            foreach (string f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)), false);
            foreach (string d in Directory.GetDirectories(from)) CopyDir(d, Path.Combine(to, Path.GetFileName(d)));
        }

        // .env lần đầu = .env.example; cài đặt cho người dùng (không portable) thì lưu ảnh vào Pictures\TusCapture
        static void CreateEnv(string env) {
            string example = Path.Combine(AppDir, ".env.example");
            if (File.Exists(example)) File.Copy(example, env);
            else File.WriteAllText(env, "", new UTF8Encoding(false));
            if (!Portable) new Env(env, DataDir).Set("SNAP_DIR", DefaultSnapDir());
        }

        public static string DefaultSnapDir() {
            string pics = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            if (string.IsNullOrEmpty(pics)) pics = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Pictures");
            return Path.Combine(pics, Name);
        }

        // Đọc nhanh 1 key trong .env (trước khi có Tool / Env)
        static string ReadKey(string env, string key) {
            try {
                foreach (string l in File.ReadAllLines(env, Encoding.UTF8)) {
                    string t = l.Trim();
                    if (t.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase)) return t.Substring(key.Length + 1).Trim();
                }
            } catch { }
            return "";
        }

        // Icon thương hiệu: icon nhúng trong TusCapture.exe, chạy từ mã nguồn thì lấy assets\TusCapture.ico
        static Icon brand;
        public static Icon BrandIcon() {
            if (brand != null) return brand;
            try {
                string ico = Path.Combine(AppDir, @"assets\TusCapture.ico");
                if (File.Exists(ico)) brand = new Icon(ico);
                else if (Application.ExecutablePath.EndsWith(Name + ".exe", StringComparison.OrdinalIgnoreCase))
                    brand = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            } catch { }
            return brand;
        }
    }
}
