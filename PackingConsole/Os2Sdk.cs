using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace TuichePacking
{
    internal sealed class Os2Sdk : IDisposable
    {
        private static int inUse;
        private readonly string port, library;
        private readonly int baud;
        private readonly Queue<ScaleSample> samples = new Queue<ScaleSample>();
        private readonly Thread worker;
        private volatile bool stopping, opened;
        private volatile Exception failure;
        private long lastCallbackTicks;

        internal bool Opened { get { return opened; } }

        internal Os2Sdk(string port, int baud)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT || IntPtr.Size != 4)
                throw new InvalidOperationException("顶尖 SDK 需要 Windows 32 位版上位机。");
            library = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SensorDll.dll");
            if (!File.Exists(library))
                throw new InvalidOperationException("请从附件 OS2_SDK_V1.017 复制 SensorDll.dll 到上位机 EXE 同一目录。");
            if (Interlocked.CompareExchange(ref inUse, 1, 0) != 0)
                throw new InvalidOperationException("已有顶尖 SDK 连接尚未释放，请停止原连接后重试。");
            this.port = port;
            this.baud = baud;
            worker = new Thread(Collect) { IsBackground = true, Name = "OS2 SDK" };
            try
            {
                worker.SetApartmentState(ApartmentState.STA);
                worker.Start();
            }
            catch
            {
                Interlocked.Exchange(ref inUse, 0);
                throw;
            }
        }

        internal List<ScaleSample> Drain()
        {
            if (failure != null)
                throw new IOException("顶尖 SDK：" + failure.Message, failure);
            lock (samples)
            {
                var batch = new List<ScaleSample>(samples);
                samples.Clear();
                return batch;
            }
        }

        private void Collect()
        {
            IntPtr module = IntPtr.Zero;
            CloseDevice close = null;
            SensorCallback sensor = delegate(double net, double tare, double gross, int mode, int digits,
                int unit, int oldAd, int filterAd, int zeroAd, int weightAd, int flags)
            {
                Enqueue(FromSensor(net, unit, flags));
            };
            CasCallback cas = delegate(IntPtr status, IntPtr sign, IntPtr weight, IntPtr unit, int flags)
            {
                Enqueue(FromCas(Marshal.PtrToStringAnsi(status), Marshal.PtrToStringAnsi(sign),
                    Marshal.PtrToStringAnsi(weight), Marshal.PtrToStringAnsi(unit)));
            };

            try
            {
                // Resolve the vendor library only from the application's directory; resolve OS imports in System32.
                module = LoadLibraryEx(library, IntPtr.Zero, 0x00000100 | 0x00000800);
                if (module == IntPtr.Zero)
                    throw new IOException("无法加载 SensorDll.dll，Windows 错误 " + Marshal.GetLastWin32Error() + "。请使用附件中的 32 位库。");

                var register = Export<SetCallback>(module, "__SetCallBackFunc");
                var configure = Export<ConfigureDevice>(module, "__Config");
                var mode = Export<SetTransport>(module, "__SetCommMode");
                var open = Export<OpenDevice>(module, "__Open");
                close = Export<CloseDevice>(module, "__Close");
                var pollCas = Export<PollCas>(module, "__udeWeight");
                var pollDigit = Export<PollDigit>(module, "__Weight");
                var pump = Export<Pump>(module, "__DoEvents");

                configure(1, 350, false, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                register("SENSORINFO", Marshal.GetFunctionPointerForDelegate(sensor));
                register("IS1INFO", Marshal.GetFunctionPointerForDelegate(cas));
                mode(3); // Serial transport, without changing the scale's measurement protocol.
                if (stopping)
                    return;
                if (!open(port, baud))
                    throw new IOException("厂商 SDK 无法打开 " + port + "。请关闭厂商调试工具及其他占用串口的软件。");
                opened = true;
                DateTime nextRequest = DateTime.UtcNow.AddMilliseconds(800);
                bool digit = false;
                while (!stopping)
                {
                    pump();
                    var now = DateTime.UtcNow;
                    var last = Interlocked.Read(ref lastCallbackTicks);
                    if (now >= nextRequest && now.Ticks - last >= TimeSpan.FromMilliseconds(800).Ticks)
                    {
                        if (digit)
                            pollDigit("1234");
                        else
                        {
                            var result = pollCas();
                            if (result != IntPtr.Zero && Interlocked.Read(ref lastCallbackTicks) == last)
                            {
                                var fields = (Marshal.PtrToStringAnsi(result) ?? "").Split(',');
                                if (fields.Length >= 4)
                                    Enqueue(FromCas(fields[0], fields[1], fields[2], fields[3]));
                            }
                        }
                        digit = !digit;
                        nextRequest = DateTime.UtcNow.AddMilliseconds(250);
                    }
                    Thread.Sleep(35);
                }
            }
            catch (Exception error)
            {
                failure = error;
            }
            finally
            {
                try
                {
                    if (opened && close != null)
                        close();
                }
                catch (Exception error)
                {
                    if (failure == null)
                        failure = error;
                }
                finally
                {
                    opened = false;
                    if (module != IntPtr.Zero)
                        FreeLibrary(module);
                    GC.KeepAlive(sensor);
                    GC.KeepAlive(cas);
                    Interlocked.Exchange(ref inUse, 0);
                }
            }
        }

        internal static ScaleSample FromCas(string status, string sign, string weight, string unit)
        {
            status = (status ?? "").Trim().ToUpperInvariant();
            if (status != "S" && status != "U" && status != "F")
                return null;
            var sample = new ScaleSample { Format = ScaleFormat.VendorSdk, Stable = status == "S" };
            if (status == "F")
                sample.Fault = "秤超量程或开机未归零";
            else
            {
                decimal value, multiplier;
                string units = (unit ?? "").Trim().ToLowerInvariant();
                if (units == "公斤" || units == "千克") units = "kg";
                if (units == "克" || units == "公克") units = "g";
                if (!ScaleFrameDecoder.TryUnit(units, out multiplier))
                    sample.Fault = "请在秤上选择 kg 或 g";
                else if (Decimal.TryParse((weight ?? "").Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out value) && Math.Abs(value) <= 10000000)
                    sample.Grams = ((sign ?? "").Trim() == "-" ? -Math.Abs(value) : value) * multiplier;
                else
                    sample.Fault = "厂商接口返回了无效重量";
            }
            return sample;
        }

        internal static ScaleSample FromSensor(double value, int unit, int flags)
        {
            var sample = new ScaleSample { Format = ScaleFormat.VendorSdk, Stable = (flags & 1) != 0 };
            decimal multiplier;
            if ((flags & 6) != 0)
                sample.Fault = "秤超量程或开机未归零";
            else if (!ScaleFrameDecoder.TryDigitUnit(unit, out multiplier))
                sample.Fault = "请在秤上选择 kg 或 g";
            else if (Double.IsNaN(value) || Double.IsInfinity(value) || Math.Abs(value) > 10000000)
                sample.Fault = "厂商接口返回了无效重量";
            else
                sample.Grams = (decimal)value * multiplier;
            return sample;
        }

        private void Enqueue(ScaleSample sample)
        {
            if (sample == null || stopping)
                return;
            Interlocked.Exchange(ref lastCallbackTicks, DateTime.UtcNow.Ticks);
            lock (samples)
            {
                if (samples.Count == 64)
                    samples.Dequeue();
                samples.Enqueue(sample);
            }
        }

        public void Dispose()
        {
            stopping = true;
            worker.Join(1500);
        }

        private static T Export<T>(IntPtr module, string name) where T : class
        {
            var address = GetProcAddress(module, name);
            if (address == IntPtr.Zero)
                throw new IOException("SensorDll.dll 缺少 " + name + "，请使用 OS2 SDK V1.017。");
            return (T)(object)Marshal.GetDelegateForFunctionPointer(address, typeof(T));
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
        private static extern IntPtr GetProcAddress(IntPtr module, string name);
        [DllImport("kernel32.dll")]
        private static extern bool FreeLibrary(IntPtr module);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void ConfigureDevice(int retries, int timeout, [MarshalAs(UnmanagedType.I1)] bool debug,
            IntPtr error, IntPtr record, IntPtr opbox, IntPtr lead, IntPtr is1, IntPtr pot);
        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        private delegate void SetCallback(string name, IntPtr callback);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void SetTransport(ushort mode);
        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        [return: MarshalAs(UnmanagedType.I1)]
        private delegate bool OpenDevice(string port, int baud);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        [return: MarshalAs(UnmanagedType.I1)]
        private delegate bool CloseDevice();
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void Pump();
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr PollCas();
        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        private delegate int PollDigit(string id);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void CasCallback(IntPtr status, IntPtr sign, IntPtr weight, IntPtr unit, int flags);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void SensorCallback(double net, double tare, double gross, int mode, int digits,
            int unit, int oldAd, int filterAd, int zeroAd, int weightAd, int flags);
    }
}
