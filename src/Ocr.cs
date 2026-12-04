using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TusCapture {

    // Đọc chữ trong ảnh (OCR) bằng bộ OCR có sẵn của Windows (Windows.Media.Ocr, chạy offline, không cần cài thêm).
    // Gọi WinRT qua reflection => biên dịch như cũ (không cần Windows SDK / .winmd lúc build).
    // Ngôn ngữ đọc được = các gói OCR đã cài trong Windows (Settings > Time & language > Language). Windows chưa có OCR tiếng Việt:
    // chữ tiếng Việt đọc bằng OCR tiếng Anh sẽ mất dấu.
    // Tự động (không chọn ngôn ngữ): đọc bằng mọi ngôn ngữ OCR đã cài rồi ghép theo dòng: dòng có chữ Nhật / Trung / Hàn lấy của bộ đọc
    // ngôn ngữ đó, dòng chỉ có chữ Latin lấy của bộ tiếng Anh (bộ tiếng Nhật đọc chữ Latin kém hơn, bộ tiếng Anh không đọc được chữ Nhật).
    public static class Ocr {
        const string WinRt = ", Windows.Foundation, ContentType=WindowsRuntime";
        static bool tried;
        static string loadError;
        static Type tEngine, tLanguage, tDecoder, tSoftBitmap, tResult, tLine, tWord;
        static MethodInfo asTaskOp, asStream;

        public class Lang2 {
            public string Tag, Name;
            public override string ToString() { return Name; }
        }

        static bool Load() {
            if (tried) return loadError == null;
            tried = true;
            try {
                tEngine = Type.GetType("Windows.Media.Ocr.OcrEngine" + WinRt, true);
                tLanguage = Type.GetType("Windows.Globalization.Language" + WinRt, true);
                tDecoder = Type.GetType("Windows.Graphics.Imaging.BitmapDecoder" + WinRt, true);
                tSoftBitmap = Type.GetType("Windows.Graphics.Imaging.SoftwareBitmap" + WinRt, true);
                tResult = Type.GetType("Windows.Media.Ocr.OcrResult" + WinRt, true);
                tLine = Type.GetType("Windows.Media.Ocr.OcrLine" + WinRt, true);
                tWord = Type.GetType("Windows.Media.Ocr.OcrWord" + WinRt, true);
                Assembly rt = Assembly.Load("System.Runtime.WindowsRuntime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089");
                asTaskOp = rt.GetType("System.WindowsRuntimeSystemExtensions", true).GetMethods()
                    .First(m => m.Name == "AsTask" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType.Name == "IAsyncOperation`1");
                asStream = rt.GetType("System.IO.WindowsRuntimeStreamExtensions", true).GetMethod("AsRandomAccessStream", new Type[] { typeof(Stream) });
            } catch (Exception ex) {
                loadError = ex.Message;
            }
            return loadError == null;
        }

        // Chờ IAsyncOperation<T> của WinRT xong, trả về kết quả (T phải ghi rõ: đối tượng WinRT không cho biết kiểu qua reflection)
        static object Await(object op, Type result) {
            Task t = (Task)asTaskOp.MakeGenericMethod(result).Invoke(null, new object[] { op });
            t.Wait();
            return t.GetType().GetProperty("Result").GetValue(t, null);
        }

        static object Prop(Type t, object o, string name) { return t.GetProperty(name).GetValue(o, null); }

        // Máy có OCR của Windows không (Windows 10 trở lên)
        public static bool Supported { get { return Load(); } }

        public static string Error { get { Load(); return loadError; } }

        // Các ngôn ngữ OCR đã cài trong Windows
        public static List<Lang2> Languages() {
            List<Lang2> l = new List<Lang2>();
            if (!Load()) return l;
            try {
                foreach (object lang in (IEnumerable)tEngine.GetProperty("AvailableRecognizerLanguages").GetValue(null, null))
                    l.Add(new Lang2 { Tag = (string)Prop(tLanguage, lang, "LanguageTag"), Name = (string)Prop(tLanguage, lang, "DisplayName") });
            } catch { }
            return l;
        }

        static object EngineFor(string tag) {
            try { return tEngine.GetMethod("TryCreateFromLanguage").Invoke(null, new object[] { Activator.CreateInstance(tLanguage, tag) }); } catch { return null; }
        }

        // Bộ đọc chữ Nhật / Trung / Hàn
        static bool IsCjk(string tag) {
            string t = (tag ?? "").ToLowerInvariant();
            return t.StartsWith("ja") || t.StartsWith("zh") || t.StartsWith("ko");
        }

        // 1 dòng chữ đọc được + khung của dòng (toạ độ ảnh)
        class Line {
            public string Text;
            public RectangleF R;
            public bool Cjk;
        }

        const string CjkClass = @"\p{IsCJKUnifiedIdeographs}\p{IsHiragana}\p{IsKatakana}\p{IsCJKSymbolsandPunctuation}\p{IsHalfwidthandFullwidthForms}";
        static readonly Regex CjkChar = new Regex(@"[\p{IsCJKUnifiedIdeographs}\p{IsHiragana}\p{IsKatakana}\p{IsHangulSyllables}]");
        // OCR chèn dấu cách giữa từng chữ Nhật / Trung ("翻 訳 チ ェ ッ ク") => bỏ (2 ngôn ngữ này không dùng dấu cách)
        static readonly Regex CjkGap = new Regex("(?<=[" + CjkClass + "])\\s+(?=[" + CjkClass + "])");

        // Đọc chữ trong ảnh => các dòng chữ (rỗng = không thấy chữ). tag = "" => tự động (mọi ngôn ngữ OCR đã cài). Lỗi => exception
        public static string Read(Image img, string tag) {
            if (!Load()) throw new InvalidOperationException(Lang.T("Windows trên máy này không có OCR (cần Windows 10 trở lên)", "Windows OCR is not available on this PC (needs Windows 10 or later)"));
            List<KeyValuePair<string, object>> engines = new List<KeyValuePair<string, object>>();
            if (!string.IsNullOrEmpty(tag)) {
                object e = EngineFor(tag);
                if (e != null) engines.Add(new KeyValuePair<string, object>(tag, e));
            }
            if (engines.Count == 0)
                foreach (Lang2 l in Languages().Take(4)) {
                    object e = EngineFor(l.Tag);
                    if (e != null) engines.Add(new KeyValuePair<string, object>(l.Tag, e));
                }
            if (engines.Count == 0) throw new InvalidOperationException(Lang.T("Windows chưa cài ngôn ngữ OCR nào (Settings > Time & language > Language: thêm ngôn ngữ có \"Optical character recognition\")",
                "No OCR language is installed in Windows (Settings > Time & language > Language: add a language with \"Optical character recognition\")"));
            List<KeyValuePair<string, List<Line>>> res = new List<KeyValuePair<string, List<Line>>>();
            using (Bitmap b = Prepare(img))
            using (MemoryStream ms = new MemoryStream()) {
                b.Save(ms, ImageFormat.Bmp);
                ms.Position = 0;
                object stream = asStream.Invoke(null, new object[] { ms });
                object decoder = Await(tDecoder.GetMethod("CreateAsync", new Type[] { asStream.ReturnType }).Invoke(null, new object[] { stream }), tDecoder);
                object sb = Await(tDecoder.GetMethod("GetSoftwareBitmapAsync", Type.EmptyTypes).Invoke(decoder, null), tSoftBitmap);
                try {
                    foreach (KeyValuePair<string, object> e in engines) res.Add(new KeyValuePair<string, List<Line>>(e.Key, Recognize(e.Value, sb)));
                } finally {
                    IDisposable d = sb as IDisposable;
                    if (d != null) d.Dispose();
                }
            }
            return Merge(res);
        }

        static List<Line> Recognize(object engine, object bitmap) {
            object result = Await(tEngine.GetMethod("RecognizeAsync").Invoke(engine, new object[] { bitmap }), tResult);
            List<Line> lines = new List<Line>();
            foreach (object line in (IEnumerable)Prop(tResult, result, "Lines")) {
                string text = CjkGap.Replace((string)Prop(tLine, line, "Text") ?? "", "").Trim();
                if (text == "") continue;
                RectangleF r = RectangleF.Empty;
                bool any = false;
                foreach (object w in (IEnumerable)Prop(tLine, line, "Words")) {
                    object br = Prop(tWord, w, "BoundingRect");
                    Type bt = br.GetType();
                    RectangleF wr = new RectangleF(Convert.ToSingle(bt.GetProperty("X").GetValue(br, null)), Convert.ToSingle(bt.GetProperty("Y").GetValue(br, null)),
                        Convert.ToSingle(bt.GetProperty("Width").GetValue(br, null)), Convert.ToSingle(bt.GetProperty("Height").GetValue(br, null)));
                    r = any ? RectangleF.Union(r, wr) : wr;
                    any = true;
                }
                lines.Add(new Line { Text = text, R = r, Cjk = CjkChar.IsMatch(text) });
            }
            return lines;
        }

        // Phần chồng lên nhau / khung nhỏ hơn (1 = trùng hẳn)
        static float Overlap(RectangleF a, RectangleF b) {
            RectangleF i = RectangleF.Intersect(a, b);
            float m = Math.Min(a.Width * a.Height, b.Width * b.Height);
            return i.IsEmpty || m <= 0 ? 0 : i.Width * i.Height / m;
        }

        static string Merge(List<KeyValuePair<string, List<Line>>> res) {
            List<Line> latin = res.Where(r => r.Key.StartsWith("en", StringComparison.OrdinalIgnoreCase)).Select(r => r.Value).FirstOrDefault()
                ?? res.Where(r => !IsCjk(r.Key)).Select(r => r.Value).FirstOrDefault();
            List<Line> cjk = res.Where(r => IsCjk(r.Key)).OrderByDescending(r => r.Value.Count(l => l.Cjk)).Select(r => r.Value).FirstOrDefault();
            List<Line> outL;
            if (cjk != null && cjk.Any(l => l.Cjk)) {
                // Có chữ Nhật / Trung / Hàn: lấy dòng của bộ đọc đó làm gốc; dòng chỉ có chữ Latin thay bằng dòng trùng chỗ của bộ tiếng Anh;
                // dòng bộ tiếng Anh đọc được mà bộ kia bỏ sót thì thêm vào
                outL = new List<Line>();
                foreach (Line j in cjk) {
                    Line e = j.Cjk || latin == null ? null : latin.Where(x => !x.Cjk).OrderByDescending(x => Overlap(x.R, j.R)).FirstOrDefault();
                    outL.Add(e != null && Overlap(e.R, j.R) > 0.5f ? e : j);
                }
                if (latin != null)
                    foreach (Line e in latin)
                        if (!e.Cjk && !outL.Contains(e) && !cjk.Any(j => Overlap(e.R, j.R) > 0.3f)) outL.Add(e);
                outL = ReadingOrder(outL.Distinct().ToList());
            } else outL = latin ?? res[0].Value;
            string text = string.Join("\r\n", outL.Select(l => l.Text).ToArray()).Trim();
            // Chỉ đọc bằng tiếng Anh / Nhật / Trung / Hàn => dấu trên chữ Latin là đọc sai chữ tiếng Việt => bỏ cho gọn
            return res.All(r => r.Key.StartsWith("en", StringComparison.OrdinalIgnoreCase) || IsCjk(r.Key)) ? FoldLatin(text) : text;
        }

        // Thứ tự đọc: từ trên xuống theo hàng, trong 1 hàng từ trái sang phải
        static List<Line> ReadingOrder(List<Line> lines) {
            List<Line> sorted = lines.OrderBy(l => l.R.Y + l.R.Height / 2).ToList();
            List<Line> result = new List<Line>();
            int i = 0;
            while (i < sorted.Count) {
                Line first = sorted[i];
                float cy = first.R.Y + first.R.Height / 2;
                List<Line> row = new List<Line>();
                while (i < sorted.Count && Math.Abs(sorted[i].R.Y + sorted[i].R.Height / 2 - cy) < Math.Min(first.R.Height, sorted[i].R.Height) / 2) row.Add(sorted[i++]);
                if (row.Count == 0) row.Add(sorted[i++]);
                result.AddRange(row.OrderBy(l => l.R.X));
            }
            return result;
        }

        // Chữ trên màn hình thường nhỏ (9-11pt) => phóng ảnh lên cho OCR đọc chuẩn hơn; ảnh quá to thì thu về giới hạn của OCR
        static Bitmap Prepare(Image img) {
            int max = 4000;
            try { max = Math.Max(1000, Convert.ToInt32(tEngine.GetProperty("MaxImageDimension").GetValue(null, null))); } catch { }
            double s = Scale;
            if (Math.Max(img.Width, img.Height) * s > max) s = max / (double)Math.Max(img.Width, img.Height);
            int w = Math.Max(1, (int)Math.Round(img.Width * s)), h = Math.Max(1, (int)Math.Round(img.Height * s));
            Bitmap b = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(b)) {
                g.Clear(Color.White);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(img, new Rectangle(0, 0, w, h));
            }
            return b;
        }

        // Hệ số phóng ảnh trước khi đọc. Đo trên chữ giao diện 12-15 px (ClearType): 1x đọc chuẩn nhất,
        // phóng 2-3x làm viền màu ClearType to ra => đọc sai nhiều hơn
        public static double Scale = 1;

        // OCR tiếng Anh / Nhật đọc chữ tiếng Việt => dấu sai kiểu "Dä Idu", "Kiém" => bỏ dấu trên chữ Latin cho gọn ("Da Idu").
        // Chỉ bỏ dấu của chữ Latin: dấu ゛ ゜ của chữ Nhật (ガ, パ...) giữ nguyên
        static string FoldLatin(string s) {
            string d = s.Normalize(NormalizationForm.FormD);
            StringBuilder b = new StringBuilder(d.Length);
            char baseCh = ' ';
            foreach (char c in d) {
                if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) {
                    if (baseCh < 0x0250 || (baseCh >= 0x1E00 && baseCh <= 0x1EFF)) continue;
                } else baseCh = c;
                b.Append(c);
            }
            return b.ToString().Normalize(NormalizationForm.FormC);
        }
    }

    public partial class Tool {
        // Ngôn ngữ OCR (vd en-US, ja), "" = tự động (mọi ngôn ngữ OCR đã cài)
        public string OcrLanguage { get { return Env == null ? "" : Env.Get("OCR_LANGUAGE", "").Trim(); } }

        // Đọc chữ trong các ảnh (nối bằng 1 dòng trống) => clipboard + thông báo nhỏ. what = "vùng chọn", tên ảnh...
        // Trả về chữ đã copy, null = lỗi / không thấy chữ
        public string OcrToClipboard(List<Image> imgs, string what) {
            List<string> parts = new List<string>();
            Cursor old = Cursor.Current;
            Cursor.Current = Cursors.WaitCursor;
            try {
                foreach (Image img in imgs) {
                    string t = Ocr.Read(img, OcrLanguage);
                    if (t != "") parts.Add(t);
                }
            } catch (Exception ex) {
                Exception e = ex is System.Reflection.TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                Log(Lang.T("Không đọc được chữ (OCR): ", "Could not read the text (OCR): ") + e.Message);
                Toast.ShowAt(Cursor.Position, Lang.T("Không đọc được chữ", "Could not read the text"), e.Message, false);
                return null;
            } finally { Cursor.Current = old; }
            if (parts.Count == 0) {
                Log(Lang.F("OCR: không thấy chữ nào trong {0}", "OCR: no text found in {0}", what));
                Toast.ShowAt(Cursor.Position, Lang.T("Không thấy chữ", "No text found"), Lang.F("Không đọc được chữ nào trong {0}.", "No text could be read in {0}.", what), false);
                return null;
            }
            string text = string.Join("\r\n\r\n", parts.ToArray());
            try { Clipboard.SetDataObject(text, true, 10, 50); } catch (Exception ex) {
                Log(Lang.T("Không copy được chữ vào clipboard (clipboard đang bị app khác giữ?): ", "Could not copy the text to the clipboard (is another app holding it?): ") + ex.Message);
                return null;
            }
            int lines = text.Split('\n').Length;
            Log(Lang.F("Đã copy chữ (OCR) trong {0}: {1} dòng, {2} ký tự", "Copied text (OCR) from {0}: {1} lines, {2} characters", what, lines, text.Length));
            string preview = text.Length > 220 ? text.Substring(0, 220).TrimEnd() + "…" : text;
            Toast.ShowAt(Cursor.Position, Lang.F("Đã copy chữ ({0} dòng)", "Text copied ({0} lines)", lines), preview, true);
            if (BeepOn) { try { Console.Beep(1500, 60); } catch { } }
            return text;
        }

        // Phím tắt OCR_HOTKEY: kéo chọn 1 vùng trên màn hình => chữ trong vùng đó vào clipboard
        public void OcrRegion() {
            Win.MaskMenuKey();
            Rectangle r;
            using (RegionPicker p = new RegionPicker(Lang.T("Copy chữ (OCR)", "Copy text (OCR)"))) {
                p.ShowDialog();
                r = p.Result;
            }
            if (r.IsEmpty) return;
            // Chờ màn phủ mờ biến mất hẳn rồi mới chụp vùng đó để đọc
            After(120, delegate {
                ImageFx.FlushScreen();
                using (Bitmap b = ImageFx.CaptureScreen(r)) OcrToClipboard(new List<Image> { b }, Lang.T("vùng chọn", "the selected area"));
            });
        }
    }
}
