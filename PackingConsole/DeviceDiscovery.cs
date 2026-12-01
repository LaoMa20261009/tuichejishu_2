using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;

namespace TuichePacking
{
    internal static class DeviceDiscovery
    {
        internal static readonly int[] BaudRates = { 9600, 19200, 115200 };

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
                    var deadline = DateTime.UtcNow.AddMilliseconds(1400);
                    string buffer = "";
                    int samples = 0;
                    while (DateTime.UtcNow < deadline)
                    {
                        token.ThrowIfCancellationRequested();
                        samples += ScaleProtocol.Read(ref buffer, port.ReadExisting()).Count();
                        if (samples >= 3)
                            return true;
                        token.WaitHandle.WaitOne(50);
                    }
                }
            }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
            catch (InvalidOperationException) { }
            catch (ArgumentException) { }
            return false;
        }
    }

    internal sealed class UsbCamera
    {
        internal string Id;
        internal string Name;

        public override string ToString() { return Name; }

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
                                result.Add(new UsbCamera { Id = id, Name = ReadName(item[0], context) });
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
