using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace TuichePacking
{
    internal static class DeviceDiscovery
    {
        internal static readonly int[] BaudRates = { 9600, 19200, 38400, 57600, 115200 };

        internal static List<DeviceSettings> FindScales(string excludedPort, CancellationToken token)
        {
            var matches = new List<DeviceSettings>();
            foreach (var port in SerialPort.GetPortNames().Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name))
            {
                if (String.Equals(port, excludedPort, StringComparison.OrdinalIgnoreCase))
                    continue;
                foreach (var baud in BaudRates)
                {
                    token.ThrowIfCancellationRequested();
                    var candidate = new DeviceSettings { Port = port, Baud = baud };
                    if (SendsWeights(candidate, token))
                    {
                        matches.Add(candidate);
                        break;
                    }
                }
            }
            return matches;
        }

        private static bool SendsWeights(DeviceSettings candidate, CancellationToken token)
        {
            try
            {
                using (var port = candidate.Open())
                {
                    var deadline = DateTime.UtcNow.AddMilliseconds(3300);
                    int samples = 0;
                    while (DateTime.UtcNow < deadline)
                    {
                        token.ThrowIfCancellationRequested();
                        samples += port.Read().Count;
                        if (samples >= (port.LastSample != null && port.LastSample.Format != ScaleFormat.PlainText ? 2 : 3))
                            return true;
                        token.WaitHandle.WaitOne(50);
                    }
                }
            }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
            catch (InvalidOperationException) { }
            catch (ArgumentException) { }
            catch (TimeoutException) { }
            return false;
        }
    }

    internal sealed class UsbCamera
    {
        internal string Id;
        internal string Name;
        internal string PortName;
        internal string Location;
        internal bool Available;

        public override string ToString()
        {
            return String.IsNullOrEmpty(PortName) ? Name : Name + "  ·  " + PortName;
        }

        internal static UsbCamera[] Find()
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT)
                return new UsbCamera[0];
            object deviceEnumerator = null;
            IEnumMoniker enumerator = null;
            IBindCtx context = null;
            var result = new List<UsbCamera>();
            try
            {
                var kind = new Guid("860BB310-5D01-11D0-BD3B-00A0C911CE86");
                var clsid = new Guid("62BE5D10-60EB-11D0-BD3B-00A0C911CE86");
                Marshal.ThrowExceptionForHR(CreateBindCtx(0, out context));
                deviceEnumerator = Activator.CreateInstance(Type.GetTypeFromCLSID(clsid, true));
                int status = ((ICreateDeviceEnum)deviceEnumerator).CreateClassEnumerator(ref kind, out enumerator, 0);
                Marshal.ThrowExceptionForHR(status);
                if (status == 0)
                {
                    var item = new IMoniker[1];
                    while (enumerator.Next(1, item, IntPtr.Zero) == 0)
                    {
                        try
                        {
                            string id;
                            item[0].GetDisplayName(context, null, out id);
                            if (IsUsbPath(id))
                            {
                                var camera = new UsbCamera { Id = id, Name = ReadName(item[0], context), Available = true };
                                camera.ReadUsbLocation();
                                result.Add(camera);
                            }
                        }
                        catch (COMException) { }
                        finally { Marshal.ReleaseComObject(item[0]); }
                    }
                }
            }
            finally
            {
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
                if (context != null) Marshal.ReleaseComObject(context);
                if (deviceEnumerator != null) Marshal.ReleaseComObject(deviceEnumerator);
            }
            return result.GroupBy(camera => camera.Id, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First()).OrderBy(camera => camera.Id, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        internal static bool IsUsbPath(string path)
        {
            return !String.IsNullOrEmpty(path)
                && (path.IndexOf("usb#", StringComparison.OrdinalIgnoreCase) >= 0
                    || path.IndexOf(@"usb\", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static readonly Guid DeviceProperties = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0");
        private static readonly Regex HubPort = new Regex(@"Port_#([0-9]+)\.Hub_#([0-9]+)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex UsbPathPart = new Regex(@"(?:^|#)USB(ROOT)?\(([0-9]+)\)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static string UsbInstanceId(string path)
        {
            if (String.IsNullOrEmpty(path))
                return "";
            var index = path.IndexOf("usb#", StringComparison.OrdinalIgnoreCase);
            if (index >= 0)
            {
                var parts = path.Substring(index).Split('#');
                return parts.Length >= 3 ? String.Join(@"\", parts.Take(3)) : "";
            }
            index = path.IndexOf(@"usb\", StringComparison.OrdinalIgnoreCase);
            return index >= 0 ? path.Substring(index).TrimEnd('\\') : "";
        }

        internal static string FormatUsbPort(string information, string path)
        {
            var match = HubPort.Match(information ?? "");
            if (match.Success)
                return "USB " + TrimZeros(match.Groups[2].Value) + "-" + TrimZeros(match.Groups[1].Value);
            var nodes = UsbPathPart.Matches(path ?? "").Cast<Match>().ToArray();
            var ports = nodes.Where(node => !node.Groups[1].Success)
                .Select(node => TrimZeros(node.Groups[2].Value)).ToArray();
            if (ports.Length == 0)
                return "";
            var root = nodes.FirstOrDefault(node => node.Groups[1].Success);
            return "USB " + (root == null ? "" : TrimZeros(root.Groups[2].Value) + "/") + String.Join(".", ports);
        }

        private static string TrimZeros(string number)
        {
            var trimmed = number.TrimStart('0');
            return trimmed.Length == 0 ? "0" : trimmed;
        }

        private void ReadUsbLocation()
        {
            var instanceId = UsbInstanceId(Id);
            uint node;
            if (instanceId.Length == 0 || CM_Locate_DevNodeW(out node, instanceId, 0) != 0)
                return;
            var information = ReadProperty(node, 15);
            var path = ReadProperty(node, 37);
            PortName = FormatUsbPort(information, path);
            Location = String.Join("  ·  ", new[] { information, path }.Where(value => value.Length > 0));
        }

        private static string ReadProperty(uint node, uint property)
        {
            var key = new DevicePropertyKey { Format = DeviceProperties, Id = property };
            var buffer = new byte[4096];
            uint type;
            uint length = (uint)buffer.Length;
            if (CM_Get_DevNode_PropertyW(node, ref key, out type, buffer, ref length, 0) != 0)
                return "";
            // The first entry of LocationPaths is the preferred physical connection path.
            return Encoding.Unicode.GetString(buffer, 0, (int)length).Split('\0')[0];
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DevicePropertyKey
        {
            internal Guid Format;
            internal uint Id;
        }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint CM_Locate_DevNodeW(out uint node, string deviceId, uint flags);

        [DllImport("cfgmgr32.dll", ExactSpelling = true)]
        private static extern uint CM_Get_DevNode_PropertyW(uint node, ref DevicePropertyKey key, out uint type,
            [Out] byte[] data, ref uint length, uint flags);

        [DllImport("ole32.dll")]
        private static extern int CreateBindCtx(uint reserved, out IBindCtx context);

        private static string ReadName(IMoniker moniker, IBindCtx context)
        {
            object storage = null;
            try
            {
                var iid = typeof(IPropertyBag).GUID;
                moniker.BindToStorage(context, null, ref iid, out storage);
                object value;
                return ((IPropertyBag)storage).Read("FriendlyName", out value, IntPtr.Zero) == 0
                    ? Convert.ToString(value) : "USB 相机";
            }
            catch (COMException) { return "USB 相机"; }
            finally { if (storage != null) Marshal.ReleaseComObject(storage); }
        }

        [ComImport, Guid("29840822-5B84-11D0-BD3B-00A0C911CE86"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICreateDeviceEnum
        {
            [PreserveSig] int CreateClassEnumerator(ref Guid type, out IEnumMoniker enumerator, int flags);
        }

        [ComImport, Guid("55272A00-42CB-11CE-8135-00AA004BB851"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyBag
        {
            [PreserveSig] int Read([MarshalAs(UnmanagedType.LPWStr)] string name,
                [MarshalAs(UnmanagedType.Struct)] out object value, IntPtr errorLog);
            [PreserveSig] int Write([MarshalAs(UnmanagedType.LPWStr)] string name,
                [MarshalAs(UnmanagedType.Struct)] ref object value);
        }
    }
}
