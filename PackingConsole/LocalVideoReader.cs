using System;
using System.IO;
using System.Runtime.InteropServices;

namespace TuichePacking
{
    internal sealed class VideoFrame
    {
        internal readonly int Width, Height;
        internal readonly byte[] Pixels;

        internal VideoFrame(int width, int height, byte[] pixels)
        {
            Width = width;
            Height = height;
            Pixels = pixels;
        }
    }

    // The Source Reader decodes into RGB32 using the codecs installed in Windows.
    // This owns one reader and is used exclusively from the playback worker.
    internal sealed class LocalVideoReader : IDisposable
    {
        private const uint VideoStream = 0xfffffffc;
        private const uint AllStreams = 0xfffffffe;
        private const uint EndOfStream = 2, TypeChanged = 32;

        private static Guid VideoProcessing = new Guid("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");
        private static Guid MajorType = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        private static Guid Subtype = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        private static Guid FrameSize = new Guid("1652c33d-d6b2-4012-b834-72030849a37d");
        private static Guid DefaultStride = new Guid("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
        private static Guid VideoRotation = new Guid("c380465d-2271-428c-9b83-ecea3b4a85c1");
        private static Guid Video = new Guid("73646976-0000-0010-8000-00aa00389b71");
        private static Guid Rgb32 = new Guid("00000016-0000-0010-8000-00aa00389b71");

        private ISourceReader reader;
        private bool started;
        private int width, height, defaultStride, rotation;
        private byte[] sourceRow;

        internal LocalVideoReader(string path)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT)
                throw new PlatformNotSupportedException("本地视频解码需要 Windows Media Foundation。");
            if (!File.Exists(path))
                throw new FileNotFoundException("找不到视频文件，请重新选择。", path);

            IAttributes attributes = null;
            IntPtr outputType = IntPtr.Zero;
            try
            {
                Check(MFStartup(0x00020070, 0));
                started = true;
                Check(MFCreateAttributes(out attributes, 1));
                Check(attributes.SetUInt32(ref VideoProcessing, 1));
                Check(MFCreateSourceReaderFromURL(Path.GetFullPath(path), attributes, out reader));
                Check(reader.SetStreamSelection(AllStreams, false));
                Check(reader.SetStreamSelection(VideoStream, true));
                ReadRotation();
                Check(MFCreateMediaType(out outputType));
                var output = (IAttributes)Marshal.GetObjectForIUnknown(outputType);
                try
                {
                    Check(output.SetGuid(ref MajorType, ref Video));
                    Check(output.SetGuid(ref Subtype, ref Rgb32));
                    Check(reader.SetCurrentMediaType(VideoStream, IntPtr.Zero, outputType));
                }
                finally { Release(output); }
                ReadFormat();
            }
            catch
            {
                Dispose();
                throw;
            }
            finally
            {
                if (outputType != IntPtr.Zero) Marshal.Release(outputType);
                Release(attributes);
            }
        }

        internal bool Read(long earliestTimestamp, out long timestamp, out VideoFrame frame)
        {
            frame = null;
            while (true)
            {
                uint stream, flags;
                IntPtr sample;
                Check(reader.ReadSample(VideoStream, 0, out stream, out flags, out timestamp, out sample));
                try
                {
                    if ((flags & 1) != 0)
                        throw new InvalidDataException("视频解码中断。");
                    if ((flags & TypeChanged) != 0)
                        ReadFormat();
                    if (sample != IntPtr.Zero)
                    {
                        if (timestamp < earliestTimestamp)
                            continue;
                        frame = CopySample(sample);
                        return true;
                    }
                    if ((flags & EndOfStream) != 0)
                        return false;
                }
                finally { if (sample != IntPtr.Zero) Marshal.Release(sample); }
            }
        }

        private void ReadRotation()
        {
            IntPtr type;
            if (reader.GetNativeMediaType(VideoStream, 0, out type) < 0)
                return;
            try
            {
                var attributes = (IAttributes)Marshal.GetObjectForIUnknown(type);
                try
                {
                    int value;
                    if (attributes.GetUInt32(ref VideoRotation, out value) == 0)
                        rotation = value;
                }
                finally { Release(attributes); }
            }
            finally { Marshal.Release(type); }
        }

        private void ReadFormat()
        {
            IntPtr type;
            Check(reader.GetCurrentMediaType(VideoStream, out type));
            try
            {
                var attributes = (IAttributes)Marshal.GetObjectForIUnknown(type);
                try
                {
                    long size;
                    Check(attributes.GetUInt64(ref FrameSize, out size));
                    width = checked((int)(size >> 32));
                    height = unchecked((int)size);
                    if (width < 1 || height < 1 || width > 8192 || height > 8192)
                        throw new InvalidDataException("视频分辨率超出支持范围。");
                    if (attributes.GetUInt32(ref DefaultStride, out defaultStride) < 0)
                        Check(MFGetStrideForBitmapInfoHeader(22, width, out defaultStride));
                    sourceRow = new byte[width * 4];
                }
                finally { Release(attributes); }
            }
            finally { Marshal.Release(type); }
        }

        private VideoFrame CopySample(IntPtr sample)
        {
            // IMFSample follows IUnknown (3 methods) and IMFAttributes (30 methods).
            // ConvertToContiguousBuffer is the ninth method introduced by IMFSample.
            IntPtr function = Marshal.ReadIntPtr(Marshal.ReadIntPtr(sample), (3 + 30 + 8) * IntPtr.Size);
            var convert = (ConvertBuffer)Marshal.GetDelegateForFunctionPointer(function, typeof(ConvertBuffer));
            IMediaBuffer buffer;
            Check(convert(sample, out buffer));
            try
            {
                IntPtr scanline;
                int pitch;
                var twoDimensional = buffer as IBuffer2D;
                if (twoDimensional != null)
                {
                    Check(twoDimensional.Lock2D(out scanline, out pitch));
                    try { return CopyPixels(scanline, pitch); }
                    finally { twoDimensional.Unlock2D(); }
                }

                int capacity, length;
                Check(buffer.Lock(out scanline, out capacity, out length));
                try
                {
                    pitch = defaultStride;
                    // Some color converters retain the source stride attribute even
                    // when they return a tightly packed RGB32 buffer.
                    if (length == width * height * 4)
                        pitch = pitch < 0 ? -width * 4 : width * 4;
                    long bytesPerLine = Math.Abs((long)pitch);
                    long precedingRows = bytesPerLine * (height - 1);
                    if (bytesPerLine < width * 4L || precedingRows + width * 4L > length)
                        throw new InvalidDataException("视频帧数据不完整。");
                    if (pitch < 0)
                        scanline = IntPtr.Add(scanline, (int)precedingRows);
                    return CopyPixels(scanline, pitch);
                }
                finally { buffer.Unlock(); }
            }
            finally { Release(buffer); }
        }

        private VideoFrame CopyPixels(IntPtr scanline, int pitch)
        {
            if (Math.Abs((long)pitch) < width * 4L)
                throw new InvalidDataException("视频帧的像素格式不受支持。");
            double scale = Math.Min(1.0, 960.0 / Math.Max(width, height));
            int columns = Math.Max(1, (int)(width * scale));
            int rows = Math.Max(1, (int)(height * scale));
            bool quarterTurn = rotation == 90 || rotation == 270;
            int outputWidth = quarterTurn ? rows : columns;
            int outputHeight = quarterTurn ? columns : rows;
            var pixels = new byte[outputWidth * outputHeight * 4];
            for (int y = 0; y < rows; y++)
            {
                Marshal.Copy(IntPtr.Add(scanline, checked((y * height / rows) * pitch)), sourceRow, 0, sourceRow.Length);
                if (rotation == 0 && columns == width)
                {
                    Buffer.BlockCopy(sourceRow, 0, pixels, y * width * 4, sourceRow.Length);
                    continue;
                }
                for (int x = 0; x < columns; x++)
                {
                    int index;
                    switch (rotation)
                    {
                        case 90: index = x * rows + rows - 1 - y; break;
                        case 180: index = (rows - 1 - y) * columns + columns - 1 - x; break;
                        case 270: index = (columns - 1 - x) * rows + y; break;
                        default: index = y * columns + x; break;
                    }
                    int source = (x * width / columns) * 4;
                    int destination = index * 4;
                    pixels[destination] = sourceRow[source];
                    pixels[destination + 1] = sourceRow[source + 1];
                    pixels[destination + 2] = sourceRow[source + 2];
                }
            }
            return new VideoFrame(outputWidth, outputHeight, pixels);
        }

        public void Dispose()
        {
            Release(reader);
            reader = null;
            if (started)
            {
                started = false;
                MFShutdown();
            }
        }

        private static void Check(int hr) { Marshal.ThrowExceptionForHR(hr); }
        private static void Release(object value) { if (value != null) Marshal.ReleaseComObject(value); }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int ConvertBuffer(IntPtr sample, [MarshalAs(UnmanagedType.Interface)] out IMediaBuffer buffer);

        [DllImport("mfplat.dll", ExactSpelling = true)] private static extern int MFStartup(int version, int flags);
        [DllImport("mfplat.dll", ExactSpelling = true)] private static extern int MFShutdown();
        [DllImport("mfplat.dll", ExactSpelling = true)] private static extern int MFCreateAttributes(out IAttributes attributes, int capacity);
        [DllImport("mfplat.dll", ExactSpelling = true)] private static extern int MFCreateMediaType(out IntPtr mediaType);
        [DllImport("mfplat.dll", ExactSpelling = true)] private static extern int MFGetStrideForBitmapInfoHeader(int format, int width, out int stride);
        [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int MFCreateSourceReaderFromURL(string path, IAttributes attributes, out ISourceReader reader);

        [ComImport, Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISourceReader
        {
            [PreserveSig] int GetStreamSelection(uint stream, [MarshalAs(UnmanagedType.Bool)] out bool selected);
            [PreserveSig] int SetStreamSelection(uint stream, [MarshalAs(UnmanagedType.Bool)] bool selected);
            [PreserveSig] int GetNativeMediaType(uint stream, int index, out IntPtr mediaType);
            [PreserveSig] int GetCurrentMediaType(uint stream, out IntPtr mediaType);
            [PreserveSig] int SetCurrentMediaType(uint stream, IntPtr reserved, IntPtr mediaType);
            [PreserveSig] int SetCurrentPosition(ref Guid timeFormat, IntPtr position);
            [PreserveSig] int ReadSample(uint stream, int request, out uint actualStream, out uint flags, out long timestamp, out IntPtr sample);
        }

        [ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAttributes
        {
            // Unused members preserve the layout of IMFAttributes.
            void GetItem();
            void GetItemType();
            void CompareItem();
            void Compare();
            [PreserveSig] int GetUInt32(ref Guid key, out int value);
            [PreserveSig] int GetUInt64(ref Guid key, out long value);
            void GetDouble();
            void GetGuid();
            void GetStringLength();
            void GetString();
            void GetAllocatedString();
            void GetBlobSize();
            void GetBlob();
            void GetAllocatedBlob();
            void GetUnknown();
            void SetItem();
            void DeleteItem();
            void DeleteAllItems();
            [PreserveSig] int SetUInt32(ref Guid key, int value);
            void SetUInt64();
            void SetDouble();
            [PreserveSig] int SetGuid(ref Guid key, ref Guid value);
        }

        [ComImport, Guid("045fa593-8799-42b8-bc8d-8968c6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMediaBuffer
        {
            [PreserveSig] int Lock(out IntPtr pixels, out int capacity, out int length);
            [PreserveSig] int Unlock();
        }

        [ComImport, Guid("7dc9d5f9-9ed9-44ec-9bbf-0600bb589fbb"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IBuffer2D
        {
            [PreserveSig] int Lock2D(out IntPtr scanline, out int pitch);
            [PreserveSig] int Unlock2D();
        }
    }
}
