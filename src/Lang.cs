using System;
using System.Globalization;

namespace TusCapture {

    // Ngôn ngữ giao diện: tiếng Việt / tiếng Anh. LANGUAGE trong .env: auto (theo Windows) / vi / en.
    // Đổi ngôn ngữ cần mở lại app (chữ trên giao diện được gán lúc tạo cửa sổ).
    // Cách dùng: Lang.T("Chụp màn hình", "Capture screen") – viết tiếng Việt trước, tiếng Anh sau.
    public static class Lang {
        public static bool En;
        // Giá trị LANGUAGE lúc mở app (auto / vi / en)
        public static string Setting = "auto";
        // Tăng mỗi lần đổi ngôn ngữ => danh sách chữ dựng sẵn (WfCatalog...) biết để dựng lại
        public static int Version;

        public static void Init(string setting) {
            string s = (setting ?? "").Trim().ToLowerInvariant();
            Setting = s == "vi" || s == "en" ? s : "auto";
            if (s == "vi") En = false;
            else if (s == "en") En = true;
            else En = !string.Equals(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName, "vi", StringComparison.OrdinalIgnoreCase);
            Version++;
        }

        // Tên hiển thị của giá trị LANGUAGE
        public static string Name(string setting) {
            switch ((setting ?? "").Trim().ToLowerInvariant()) {
                case "vi": return "Tiếng Việt";
                case "en": return "English";
            }
            return T("Theo Windows", "Same as Windows");
        }

        public static string T(string vi, string en) { return En ? en : vi; }

        // string.Format theo ngôn ngữ đang dùng: Lang.F("Đã chụp {0} ảnh", "Captured {0} images", n)
        public static string F(string vi, string en, params object[] args) { return string.Format(En ? en : vi, args); }
    }
}
