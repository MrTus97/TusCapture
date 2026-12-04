using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace TusCapture {

    // Thu âm bằng WASAPI (có sẵn trong Windows, không cần cài gì): âm thanh máy tính (loopback của loa mặc định) hoặc micro.
    // Chạy ở luồng nền, ghi ra file WAV đúng định dạng của thiết bị (thường 48 kHz, float 32 bit) + mốc thời gian (QPC) của mẫu đầu tiên
    // để ghép khớp với hình. Loa không phát gì thì Windows không đưa dữ liệu => tự chèn khoảng lặng theo mốc thời gian của gói tiếp theo.
    public class AudioCapture : IDisposable {
        // ---------- COM (Core Audio) ----------
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCo { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceCollection {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int Item(int index, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice {
            [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
            [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore props);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetState(out int state);
        }

        [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropertyStore {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int GetAt(int i, out PROPERTYKEY key);
            [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
        }

        [StructLayout(LayoutKind.Sequential)] struct PROPERTYKEY { public Guid fmtid; public int pid; }
        [StructLayout(LayoutKind.Explicit)] struct PROPVARIANT { [FieldOffset(0)] public short vt; [FieldOffset(8)] public IntPtr p; [FieldOffset(16)] public IntPtr p2; }
        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT pv);

        [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioClient {
            [PreserveSig] int Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
            [PreserveSig] int GetBufferSize(out uint frames);
            [PreserveSig] int GetStreamLatency(out long latency);
            [PreserveSig] int GetCurrentPadding(out uint frames);
            [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
            [PreserveSig] int GetMixFormat(out IntPtr format);
            [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minPeriod);
            [PreserveSig] int Start();
            [PreserveSig] int Stop();
            [PreserveSig] int Reset();
            [PreserveSig] int SetEventHandle(IntPtr h);
            [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        }

        [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioCaptureClient {
            [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
            [PreserveSig] int ReleaseBuffer(uint frames);
            [PreserveSig] int GetNextPacketSize(out uint frames);
        }

        const int eRender = 0, eCapture = 1, eConsole = 0, DEVICE_STATE_ACTIVE = 1, CLSCTX_ALL = 0x17;
        const int AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
        const uint AUDCLNT_BUFFERFLAGS_SILENT = 0x2;
        static readonly Guid IID_IAudioClient = new Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
        static readonly Guid IID_IAudioCaptureClient = new Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
        static PROPERTYKEY PKEY_Device_FriendlyName = new PROPERTYKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };

        [DllImport("ole32.dll")] static extern void CoTaskMemFree(IntPtr p);

        // ---------- Danh sách micro ----------
        public class Device {
            public string Id, Name;
            public override string ToString() { return Name; }
        }

        static string FriendlyName(IMMDevice d) {
            IPropertyStore ps;
            if (d.OpenPropertyStore(0, out ps) != 0 || ps == null) return "";
            try {
                PROPVARIANT v;
                if (ps.GetValue(ref PKEY_Device_FriendlyName, out v) != 0) return "";
                try { return v.vt == 31 && v.p != IntPtr.Zero ? Marshal.PtrToStringUni(v.p) : ""; } finally { PropVariantClear(ref v); }
            } finally { Marshal.ReleaseComObject(ps); }
        }

        // Micro đang cắm (đang bật) + tên micro mặc định của Windows
        public static List<Device> Mics(out string defaultId) {
            List<Device> l = new List<Device>();
            defaultId = "";
            try {
                IMMDeviceEnumerator en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCo();
                try {
                    IMMDevice def;
                    if (en.GetDefaultAudioEndpoint(eCapture, eConsole, out def) == 0 && def != null) {
                        string id;
                        if (def.GetId(out id) == 0) defaultId = id ?? "";
                        Marshal.ReleaseComObject(def);
                    }
                    IMMDeviceCollection col;
                    if (en.EnumAudioEndpoints(eCapture, DEVICE_STATE_ACTIVE, out col) != 0 || col == null) return l;
                    int n;
                    col.GetCount(out n);
                    for (int i = 0; i < n; i++) {
                        IMMDevice d;
                        if (col.Item(i, out d) != 0 || d == null) continue;
                        string id;
                        d.GetId(out id);
                        l.Add(new Device { Id = id ?? "", Name = FriendlyName(d) });
                        Marshal.ReleaseComObject(d);
                    }
                    Marshal.ReleaseComObject(col);
                } finally { Marshal.ReleaseComObject(en); }
            } catch { }
            return l;
        }

        // ---------- Thu âm ----------
        public readonly bool Loopback;
        readonly string deviceId;      // "" = thiết bị mặc định
        Thread thread;
        volatile bool stopReq;
        readonly ManualResetEvent ready = new ManualResetEvent(false);
        string wavPath;
        float peak;

        // Lỗi khi mở / đang thu (null = không lỗi)
        public string Error { get; private set; }
        public int SampleRate { get; private set; }
        public int Channels { get; private set; }
        // Mốc thời gian (QPC, đơn vị 100 ns) của mẫu đầu tiên trong file WAV
        public long FirstQpc { get; private set; }
        // Số mẫu (frame) đã ghi + mốc QPC của gói cuối cùng và số mẫu đã ghi trước gói đó (để đo lệch nhịp đồng hồ thiết bị)
        public long Frames { get; private set; }
        long lastPacketQpc, framesAtLastPacket;
        public string DeviceName { get; private set; }
        // File WAV đang ghi (null = chỉ đo mức âm)
        public string WavPath { get { return wavPath; } }

        public AudioCapture(bool loopback, string micId) {
            Loopback = loopback;
            deviceId = loopback ? "" : (micId ?? "");
            DeviceName = "";
        }

        public static long NowQpc() { return (long)(Stopwatch.GetTimestamp() * (10000000.0 / Stopwatch.Frequency)); }

        // Mức âm lớn nhất (0..1) từ lần đọc trước (cho thanh đo mức âm)
        public float TakePeak() { float p = peak; peak = 0; return p; }

        // Nhịp mẫu đo thật theo đồng hồ hệ thống (card âm thanh có thể nhanh / chậm vài phần vạn => video dài sẽ lệch tiếng).
        // 0 = không đủ dữ liệu để đo
        public double MeasuredRate {
            get {
                double span = (lastPacketQpc - FirstQpc) / 1e7;
                if (span < 20 || framesAtLastPacket <= 0 || SampleRate <= 0) return 0;
                double r = framesAtLastPacket / span;
                return Math.Abs(r / SampleRate - 1) < 0.005 ? r : 0; // lệch quá nhiều = đo sai (thiết bị bị ngắt...) => bỏ
            }
        }

        // Bắt đầu thu (wav = null / "": chỉ đo mức âm, không ghi file). Chờ tới khi mở được thiết bị; false = lỗi (xem Error)
        public bool Start(string wav) {
            StartAsync(wav);
            return WaitReady(4000);
        }

        // Bắt đầu thu, không chờ (mở thiết bị lần đầu có thể mất ~1 giây => không làm chậm lúc bắt đầu quay).
        // Mốc thời gian của mẫu đầu tiên vẫn đúng (FirstQpc), phần thiếu ở đầu được bù khoảng lặng khi ghép
        public void StartAsync(string wav) {
            wavPath = string.IsNullOrEmpty(wav) ? null : wav;
            thread = new Thread(Run);
            thread.IsBackground = true;
            thread.Name = Loopback ? "audio-loopback" : "audio-mic";
            thread.Start();
        }

        public bool WaitReady(int ms) {
            if (!ready.WaitOne(ms)) { Error = Error ?? Lang.T("thiết bị âm thanh không phản hồi", "the audio device did not respond"); stopReq = true; return false; }
            return Error == null;
        }

        // Đã mở được thiết bị và đang thu
        public bool Running { get { return ready.WaitOne(0) && Error == null && !stopReq; } }

        public void Stop() {
            stopReq = true;
            if (thread != null && !thread.Join(3000)) { try { thread.Abort(); } catch { } }
            thread = null;
        }

        public void Dispose() { Stop(); ready.Close(); }

        void Run() {
            IMMDeviceEnumerator en = null;
            IMMDevice dev = null;
            IAudioClient client = null;
            IAudioCaptureClient cap = null;
            IntPtr fmt = IntPtr.Zero;
            FileStream fs = null;
            BinaryWriter bw = null;
            try {
                en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCo();
                int hr = deviceId != "" ? en.GetDevice(deviceId, out dev) : -1;
                if (hr != 0 || dev == null) hr = en.GetDefaultAudioEndpoint(Loopback ? eRender : eCapture, eConsole, out dev);
                if (hr != 0 || dev == null) { Error = Loopback ? Lang.T("không có loa / tai nghe", "no speakers / headphones found") : Lang.T("không có micro", "no microphone found"); return; }
                DeviceName = FriendlyName(dev);
                Guid iid = IID_IAudioClient;
                object o;
                hr = dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out o);
                if (hr != 0) { Error = "Activate 0x" + hr.ToString("X8"); return; }
                client = (IAudioClient)o;
                hr = client.GetMixFormat(out fmt);
                if (hr != 0) { Error = "GetMixFormat 0x" + hr.ToString("X8"); return; }
                short tag = Marshal.ReadInt16(fmt, 0), cbSize = Marshal.ReadInt16(fmt, 16), bits = Marshal.ReadInt16(fmt, 14), align = Marshal.ReadInt16(fmt, 12);
                Channels = Marshal.ReadInt16(fmt, 2);
                SampleRate = Marshal.ReadInt32(fmt, 4);
                bool isFloat = tag == 3 || (tag == unchecked((short)0xFFFE) && cbSize >= 22 && Marshal.ReadInt32(fmt, 24) == 3);
                // Bộ đệm 200 ms (đọc mỗi ~10 ms)
                hr = client.Initialize(0, Loopback ? AUDCLNT_STREAMFLAGS_LOOPBACK : 0, 2000000, 0, fmt, IntPtr.Zero);
                if (hr != 0) { Error = "Initialize 0x" + hr.ToString("X8"); return; }
                iid = IID_IAudioCaptureClient;
                hr = client.GetService(ref iid, out o);
                if (hr != 0) { Error = "GetService 0x" + hr.ToString("X8"); return; }
                cap = (IAudioCaptureClient)o;

                byte[] fmtBytes = new byte[18 + Math.Max((short)0, cbSize)];
                Marshal.Copy(fmt, fmtBytes, 0, fmtBytes.Length);
                if (wavPath != null) {
                    fs = new FileStream(wavPath, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16);
                    bw = new BinaryWriter(fs);
                    WriteHeader(bw, fmtBytes, 0);
                }
                hr = client.Start();
                if (hr != 0) { Error = "Start 0x" + hr.ToString("X8"); return; }
                FirstQpc = NowQpc();
                ready.Set();

                byte[] buf = new byte[0];
                long written = 0;
                double perFrame = 1e7 / SampleRate; // 100 ns / mẫu
                while (!stopReq) {
                    Thread.Sleep(8);
                    uint n;
                    hr = cap.GetNextPacketSize(out n);
                    if (hr != 0) { Error = Lang.T("thiết bị âm thanh bị ngắt", "the audio device was disconnected") + " (0x" + hr.ToString("X8") + ")"; break; }
                    while (n > 0 && !stopReq) {
                        IntPtr data;
                        uint frames, flags;
                        ulong devPos, qpc;
                        hr = cap.GetBuffer(out data, out frames, out flags, out devPos, out qpc);
                        if (hr != 0) break;
                        long q = (long)qpc;
                        if (written == 0 && q > 0 && q < FirstQpc) FirstQpc = q; // gói đầu có từ trước lúc Start
                        // Khoảng trống (loa không phát gì / mất gói) > 40 ms => chèn khoảng lặng cho khớp thời gian
                        if (q > 0) {
                            long expect = FirstQpc + (long)(written * perFrame);
                            if (q - expect > 400000) {
                                long gap = (long)((q - expect) / perFrame);
                                if (bw != null) WriteSilence(bw, gap * align);
                                written += gap;
                            }
                            lastPacketQpc = q;
                            framesAtLastPacket = written;
                        }
                        int bytes = (int)frames * align;
                        if (bytes > 0) {
                            if ((flags & AUDCLNT_BUFFERFLAGS_SILENT) != 0) {
                                if (bw != null) WriteSilence(bw, bytes);
                            } else {
                                if (buf.Length < bytes) buf = new byte[bytes];
                                Marshal.Copy(data, buf, 0, bytes);
                                if (bw != null) bw.Write(buf, 0, bytes);
                                Peak(buf, bytes, bits, isFloat);
                            }
                            written += frames;
                        }
                        cap.ReleaseBuffer(frames);
                        Frames = written;
                        if (cap.GetNextPacketSize(out n) != 0) break;
                    }
                }
                client.Stop();
                // Cuối file: loa im lặng từ gói cuối tới lúc dừng => thêm khoảng lặng cho đủ thời gian
                long tail = (long)((NowQpc() - (FirstQpc + (long)(written * perFrame))) / perFrame);
                if (tail > SampleRate / 25) {
                    if (bw != null) WriteSilence(bw, tail * align);
                    written += tail;
                    Frames = written;
                }
                if (bw != null) {
                    bw.Flush();
                    long dataLen = fs.Length - (12 + 8 + fmtBytes.Length + 8);
                    fs.Seek(0, SeekOrigin.Begin);
                    WriteHeader(bw, fmtBytes, dataLen);
                    bw.Flush();
                }
            } catch (Exception ex) {
                Error = ex.Message;
            } finally {
                ready.Set();
                try { if (bw != null) bw.Close(); else if (fs != null) fs.Close(); } catch { }
                if (fmt != IntPtr.Zero) CoTaskMemFree(fmt);
                foreach (object c in new object[] { cap, client, dev, en })
                    if (c != null) try { Marshal.ReleaseComObject(c); } catch { }
            }
        }

        static void WriteHeader(BinaryWriter w, byte[] fmt, long dataLen) {
            uint d = (uint)Math.Min(dataLen, uint.MaxValue - 64);
            w.Write(new char[] { 'R', 'I', 'F', 'F' });
            w.Write((uint)(4 + 8 + fmt.Length + 8 + d));
            w.Write(new char[] { 'W', 'A', 'V', 'E', 'f', 'm', 't', ' ' });
            w.Write((uint)fmt.Length);
            w.Write(fmt);
            w.Write(new char[] { 'd', 'a', 't', 'a' });
            w.Write(d);
        }

        static readonly byte[] zeros = new byte[1 << 16];

        static void WriteSilence(BinaryWriter w, long bytes) {
            while (bytes > 0) {
                int n = (int)Math.Min(bytes, zeros.Length);
                w.Write(zeros, 0, n);
                bytes -= n;
            }
        }

        void Peak(byte[] b, int len, int bits, bool isFloat) {
            float m = peak;
            if (isFloat && bits == 32) {
                for (int i = 0; i + 3 < len; i += 4) { float v = Math.Abs(BitConverter.ToSingle(b, i)); if (v > m) m = v; }
            } else if (bits == 16) {
                for (int i = 0; i + 1 < len; i += 2) { float v = Math.Abs(BitConverter.ToInt16(b, i) / 32768f); if (v > m) m = v; }
            } else if (bits == 32) {
                for (int i = 0; i + 3 < len; i += 4) { float v = Math.Abs(BitConverter.ToInt32(b, i) / 2147483648f); if (v > m) m = v; }
            }
            peak = Math.Min(1f, m);
        }
    }
}
