using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO.Ports;
using System.Text;

namespace TuichePacking
{
    internal enum ScaleFormat { Unknown, PlainText, Cas, DigitOpBox, VendorSdk }
    internal enum ScaleMode { Auto, CasActive, CasPassive, DigitOpBox, VendorSdk }

    internal sealed class ScaleSample
    {
        internal ScaleFormat Format;
        internal decimal? Grams;
        internal bool? Stable;
        internal string Fault;

        internal string FormatName
        {
            get
            {
                if (Format == ScaleFormat.Cas) return "顶尖 OS2 CAS";
                if (Format == ScaleFormat.DigitOpBox) return "顶尖 OS2 DigitOpBox";
                if (Format == ScaleFormat.VendorSdk) return "顶尖 OS2 SDK";
                return "文本协议";
            }
        }

        internal static string FormatGrams(decimal grams)
        {
            return grams.ToString("0.########", CultureInfo.CurrentCulture) + " 克";
        }

        internal string Describe()
        {
            return FormatName + " · " + (Grams.HasValue
                ? Grams.Value.ToString("0.0##", CultureInfo.CurrentCulture) + " g" : Fault);
        }
    }

    internal sealed class ScaleFrameDecoder
    {
        private readonly List<byte> pending = new List<byte>();
        private string text = "";
        private bool discardText;
        internal bool SawAcknowledge { get; private set; }

        internal List<ScaleSample> Read(byte[] bytes, int length)
        {
            SawAcknowledge = false;
            for (int i = 0; i < length; i++)
                pending.Add(bytes[i]);
            var result = new List<ScaleSample>();
            int cursor = 0;
            while (cursor < pending.Count)
            {
                byte first = pending[cursor];
                if (first == 1 || first == 2 || first == 0xAB)
                {
                    text = "";
                    discardText = false;
                    ScaleSample sample;
                    int consumed = first == 0xAB ? ReadDigitPacket(cursor, out sample) : ReadCasPacket(cursor, out sample);
                    if (consumed == 0)
                        break; // The remaining bytes belong to a partial frame.
                    cursor += consumed;
                    if (sample != null)
                        result.Add(sample);
                    else if (consumed == 1)
                        discardText = true;
                    continue;
                }
                if (first == 6)
                    SawAcknowledge = true;
                if (first == 10 || first == 13)
                {
                    if (!discardText)
                    {
                        decimal grams;
                        if (Decimal.TryParse(text.Trim().TrimEnd('g', 'G').Trim(),
                            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                            CultureInfo.InvariantCulture, out grams) && Math.Abs(grams) <= 10000000)
                            result.Add(new ScaleSample { Format = ScaleFormat.PlainText, Grams = grams });
                    }
                    text = "";
                    discardText = false;
                }
                else if (first >= 32 && first < 127 && text.Length < 64 && !discardText)
                    text += (char)first;
                else if (first != 4 && first != 6)
                    discardText = true;
                cursor++;
            }
            if (cursor > 0)
                pending.RemoveRange(0, cursor);
            return result;
        }

        private int ReadCasPacket(int start, out ScaleSample sample)
        {
            sample = null;
            int available = pending.Count - start;
            if (available < 2)
                return 0;
            int data = start + 1;
            if (pending[start] == 1 || pending[data] == 1)
            {
                if (pending[start] == 1 && pending[data] != 2)
                    return 1;
                data++;
            }
            if (data >= pending.Count)
                return 0;
            byte state = pending[data];
            if (state != 'S' && state != 'U' && state != 'F')
                return 1;
            int end = data + 11;
            if (end >= pending.Count)
                return 0;
            if (pending[end] != 3)
                return 1;
            byte bcc = 0;
            for (int i = data; i < data + 10; i++)
                bcc ^= pending[i];
            if (pending[end - 1] != bcc)
                return 1;

            sample = new ScaleSample { Format = ScaleFormat.Cas, Stable = state == 'S' };
            if (state == 'F')
                sample.Fault = "秤超量程或开机未归零";
            else
            {
                string unit = Ascii(data + 8, 2).Trim().ToLowerInvariant();
                char sign = (char)pending[data + 1];
                decimal number, multiplier;
                if (!TryUnit(unit, out multiplier))
                    sample.Fault = "当前单位 " + unit + " 暂不支持，请在秤上选 kg 或 g";
                else if ((sign == ' ' || sign == '+' || sign == '-') && Decimal.TryParse(Ascii(data + 2, 6).Trim(),
                    NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out number))
                    sample.Grams = (sign == '-' ? -number : number) * multiplier;
                else
                    sample.Fault = "秤返回了无法解析的重量";
            }
            if (pending.Count > end + 1 && pending[end + 1] == 4)
                end++;
            if (pending.Count > end + 1 && (pending[end + 1] & 0x8F) == 0)
            {
                if ((pending[end + 1] & 0x40) != 0)
                {
                    sample.Grams = null;
                    sample.Fault = "秤超量程或开机未归零";
                }
                end++;
            }
            return end - start + 1;
        }

        private int ReadDigitPacket(int start, out ScaleSample sample)
        {
            sample = null;
            if (pending.Count - start < 13)
                return 0;
            int sum = 0;
            for (int i = start; i < start + 12; i++)
                sum += pending[i];
            if ((byte)sum != pending[start + 12])
                return 1;
            int length = pending[start + 10] << 8 | pending[start + 11];
            if (length > 49)
                return 1;
            int size = 13 + (length == 0 ? 0 : length + 2);
            if (pending.Count - start < size)
                return 0;
            if (length == 0)
                return size;
            int data = start + 13;
            int crc = 0;
            for (int i = data; i < data + length; i++)
            {
                crc ^= pending[i] << 8;
                for (int bit = 0; bit < 8; bit++)
                    crc = ((crc << 1) ^ ((crc & 0x8000) != 0 ? 0x1021 : 0)) & 0xFFFF;
            }
            if (crc != (pending[data + length] << 8 | pending[data + length + 1]))
                return 1;
            int command = pending[start + 5] << 8 | pending[start + 6];
            if ((command != 0x8002 && command != 0x8300) || length < 8)
                return size;

            byte flags = pending[data];
            sample = new ScaleSample { Format = ScaleFormat.DigitOpBox, Stable = (flags & 1) != 0 };
            if ((flags & 6) != 0)
                sample.Fault = "秤超量程或开机未归零";
            else
            {
                decimal multiplier;
                if (!TryDigitUnit(pending[data + 2], out multiplier))
                    sample.Fault = "请在秤上选择 kg 或 g";
                else if (pending[data + 1] > 2 || pending[data + 3] > 9)
                    sample.Fault = "秤返回了无法解析的重量";
                else
                {
                    int magnitude = (pending[data + 4] & 0x7F) << 24 | pending[data + 5] << 16
                        | pending[data + 6] << 8 | pending[data + 7];
                    decimal weight = magnitude;
                    for (int i = 0; i < pending[data + 3]; i++)
                        weight /= 10;
                    sample.Grams = ((pending[data + 4] & 0x80) != 0 ? -weight : weight) * multiplier;
                }
            }
            return size;
        }

        private string Ascii(int start, int count)
        {
            return Encoding.ASCII.GetString(pending.GetRange(start, count).ToArray());
        }

        internal static bool TryDigitUnit(int unit, out decimal multiplier)
        {
            switch (unit)
            {
                case 0: return TryUnit("g", out multiplier);
                case 1: return TryUnit("kg", out multiplier);
                case 2: return TryUnit("t", out multiplier);
                case 13: return TryUnit("oz", out multiplier);
                case 14: return TryUnit("lb", out multiplier);
                case 15: multiplier = 453592.37m; return true;
                default: multiplier = 0; return false;
            }
        }

        internal static bool TryUnit(string unit, out decimal multiplier)
        {
            switch (unit)
            {
                case "g": multiplier = 1; return true;
                case "kg": multiplier = 1000; return true;
                case "t": multiplier = 1000000; return true;
                case "lb": multiplier = 453.59237m; return true;
                case "oz": multiplier = 28.349523125m; return true;
                default: multiplier = 0; return false;
            }
        }
    }

    internal sealed class ScalePolling
    {
        private static readonly byte[] Dc1 = { 0x11 };
        private static readonly byte[] Enq = { 0x05 };
        private static readonly byte[] ReadDigitWeight = { 0xAB, 0, 0, 0, 0, 0x80, 2, 0, 0, 0, 0, 0, 0x2D };
        private DateTime nextRequest;
        private readonly ScaleMode mode;
        private ScaleFormat format;
        private int discoveryStep;
        private bool awaitingAck, useHandshake;

        internal ScalePolling(DateTime opened, ScaleMode mode = ScaleMode.Auto)
        {
            this.mode = mode;
            nextRequest = opened.AddMilliseconds(350);
        }

        internal byte[] Next(DateTime now, List<ScaleSample> samples, bool ack)
        {
            if (mode == ScaleMode.CasActive)
                return null;
            if (samples.Count > 0)
            {
                format = samples[samples.Count - 1].Format;
                awaitingAck = false;
                discoveryStep = 0;
                nextRequest = now.AddMilliseconds(250);
                return null;
            }
            if (awaitingAck && ack)
            {
                awaitingAck = false;
                useHandshake = true;
                nextRequest = now.AddMilliseconds(400);
                return Dc1;
            }
            if (now < nextRequest || (mode == ScaleMode.Auto && format == ScaleFormat.PlainText))
                return null;

            if (mode == ScaleMode.DigitOpBox || (mode == ScaleMode.Auto && format == ScaleFormat.DigitOpBox))
            {
                nextRequest = now.AddMilliseconds(250);
                return ReadDigitWeight;
            }

            var step = discoveryStep++;
            bool knownCas = format == ScaleFormat.Cas || mode == ScaleMode.CasPassive;
            if (mode == ScaleMode.Auto && step % 3 == 2 && (!knownCas || step >= 6))
            {
                nextRequest = now.AddMilliseconds(500);
                awaitingAck = false;
                return ReadDigitWeight;
            }
            awaitingAck = knownCas ? (useHandshake ? step % 3 != 2 : step % 3 == 1) : step % 3 == 1;
            nextRequest = now.AddMilliseconds(500);
            return awaitingAck ? Enq : Dc1;
        }
    }

    internal sealed class ScaleConnection : IDisposable
    {
        private readonly SerialPort serial;
        private readonly Os2Sdk sdk;
        private readonly string portName;
        private readonly int baudRate;
        private bool disposed;
        private readonly bool dtrEnabled, rtsEnabled;
        private readonly ScaleMode mode;
        private readonly ScaleFrameDecoder decoder = new ScaleFrameDecoder();
        private readonly ScalePolling polling;
        private readonly byte[] buffer = new byte[4096];
        private readonly Queue<byte> tail = new Queue<byte>();

        internal string PortName { get { return portName; } }
        internal int BaudRate { get { return baudRate; } }
        internal bool UsesSdk { get { return sdk != null; } }
        internal bool OpeningSdk { get { return UsesSdk && !sdk.Opened && !disposed; } }
        internal bool IsOpen { get { return !disposed && (UsesSdk || serial.IsOpen); } }
        internal ScaleSample FreshSample { get { return DateTime.UtcNow - lastFrame <= TimeSpan.FromSeconds(2) ? LastSample : null; } }
        private DateTime lastFrame;
        internal ScaleSample LastSample { get; private set; }
        internal long FrameCount { get; private set; }
        internal long ReceivedBytes { get; private set; }
        internal long RequestCount { get; private set; }

        internal ScaleConnection(SerialPort serial, ScaleMode mode = ScaleMode.Auto)
        {
            this.serial = serial;
            portName = serial.PortName;
            baudRate = serial.BaudRate;
            this.mode = mode;
            dtrEnabled = serial.DtrEnable;
            rtsEnabled = serial.RtsEnable;
            polling = new ScalePolling(DateTime.UtcNow, mode);
        }

        internal ScaleConnection(string port, int baud)
        {
            portName = port;
            baudRate = baud;
            mode = ScaleMode.VendorSdk;
            sdk = new Os2Sdk(port, baud);
        }

        internal string Diagnostics()
        {
            if (UsesSdk)
                return String.Format("{0} / {1} / 顶尖 SDK，收到 {2} 条读数", PortName, BaudRate, FrameCount);
            return String.Format("{0} / {1} / 8N1   {2}   DTR={3} RTS={4}   请求 {5} 次   收到 {6} 字节   识别 {7} 帧",
                PortName, BaudRate, mode, dtrEnabled ? "开" : "关", rtsEnabled ? "开" : "关",
                RequestCount, ReceivedBytes, FrameCount);
        }

        internal string RecentBytes()
        {
            return tail.Count == 0 ? "无" : BitConverter.ToString(tail.ToArray()).Replace('-', ' ');
        }

        internal List<ScaleSample> Read()
        {
            if (UsesSdk)
                return Publish(sdk.Drain());
            int waiting = Math.Min(buffer.Length, serial.BytesToRead);
            int length = waiting > 0 ? serial.Read(buffer, 0, waiting) : 0;
            ReceivedBytes += length;
            for (int i = Math.Max(0, length - 64); i < length; i++)
            {
                if (tail.Count == 64)
                    tail.Dequeue();
                tail.Enqueue(buffer[i]);
            }
            var samples = decoder.Read(buffer, length);
            var request = polling.Next(DateTime.UtcNow, samples, decoder.SawAcknowledge);
            if (request != null)
            {
                serial.Write(request, 0, request.Length);
                RequestCount++;
            }
            return Publish(samples);
        }

        private List<ScaleSample> Publish(List<ScaleSample> samples)
        {
            FrameCount += samples.Count;
            if (samples.Count > 0)
            {
                LastSample = samples[samples.Count - 1];
                lastFrame = DateTime.UtcNow;
            }
            return samples;
        }

        public void Dispose()
        {
            disposed = true;
            if (UsesSdk)
                sdk.Dispose();
            else
                serial.Dispose();
        }
    }
}
