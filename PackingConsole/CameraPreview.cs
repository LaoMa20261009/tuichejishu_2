using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TuichePacking
{
    internal sealed class CameraPreview : Panel
    {
        private readonly Timer monitor = new Timer { Interval = 250 };
        private PreviewGraph graph;
        private string message = "选择 USB 相机后开始预览";
        internal string PlayingCamera { get; private set; }
        internal event EventHandler PreviewChanged;

        internal CameraPreview()
        {
            Dock = DockStyle.Fill;
            BackColor = ConsoleUi.Ink;
            DoubleBuffered = false;
            ResizeRedraw = true;
            monitor.Tick += delegate
            {
                if (graph != null && graph.HasStopped())
                    Stop("相机已断开或视频中断");
            };
        }

        internal void Start(UsbCamera camera)
        {
            Stop();
            if (camera == null || !camera.Available)
            {
                Stop("请选择已连接的 USB 相机");
                return;
            }
            if (Environment.OSVersion.Platform != PlatformID.Win32NT)
            {
                Stop("实时预览需要 Windows 视频驱动");
                return;
            }
            try
            {
                message = "正在连接相机…";
                Refresh();
                graph = new PreviewGraph(camera, Handle, ClientSize);
                PlayingCamera = camera.Id;
                monitor.Start();
                Changed();
            }
            catch (Exception error)
            {
                Stop("无法预览：" + error.Message);
            }
        }

        internal void Stop(string caption = "选择 USB 相机后开始预览")
        {
            monitor.Stop();
            if (graph != null)
                graph.Dispose();
            graph = null;
            PlayingCamera = null;
            message = caption;
            Changed();
        }

        private void Changed()
        {
            Invalidate();
            var changed = PreviewChanged;
            if (changed != null)
                changed(this, EventArgs.Empty);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (graph != null)
                graph.Resize(ClientSize);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (graph == null)
                base.OnPaintBackground(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (graph != null)
                graph.Repaint(Handle, e.Graphics);
            else
                TextRenderer.DrawText(e.Graphics, message, ConsoleUi.BodyFont,
                    Rectangle.Inflate(ClientRectangle, -8, -5), Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            base.OnPaint(e);
        }

        protected override void WndProc(ref Message message)
        {
            base.WndProc(ref message);
            if (message.Msg == 0x007E && graph != null) // WM_DISPLAYCHANGE
                graph.DisplayChanged();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (graph != null)
                Stop();
            base.OnHandleDestroyed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (graph != null)
                {
                    graph.Dispose();
                    graph = null;
                }
                monitor.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // One DirectShow filter graph and a windowless VMR9 renderer per camera.
    internal sealed class PreviewGraph : IDisposable
    {
        private const int ModeWindowless = 2;
        private const int AspectLetterbox = 1;
        private const int EventComplete = 0x01, EventErrorAbort = 0x03, EventStreamError = 0x06, EventDeviceLost = 0x1F;
        private object graph, builder, filter, renderer;
        private IMediaControl control;
        private IMediaEvent events;
        private IWindowlessControl window;

        internal PreviewGraph(UsbCamera camera, IntPtr handle, Size size)
        {
            try
            {
                graph = Create("E436EBB3-524F-11CE-9F53-0020AF0BA770");
                builder = Create("BF87B6E1-8C27-11D0-B3F0-00AA003761C5");
                renderer = Create("51B4ABF3-748F-4E3B-A276-C828330E926A");
                filter = Marshal.BindToMoniker(camera.Id);
                var capture = (ICaptureGraphBuilder)builder;
                var filterGraph = (IFilterGraph)graph;
                Check(capture.SetFiltergraph((IGraphBuilder)graph));
                Check(((IRendererConfig)renderer).SetRenderingMode(ModeWindowless));
                window = (IWindowlessControl)renderer;
                Check(window.SetVideoClippingWindow(handle));
                Check(window.SetAspectRatioMode(AspectLetterbox));
                Check(filterGraph.AddFilter((IBaseFilter)filter, camera.Name));
                Check(filterGraph.AddFilter((IBaseFilter)renderer, "Packing preview"));
                var preview = new Guid("FB6C4282-0353-11D1-905F-0000C0CC16BA");
                var video = new Guid("73646976-0000-0010-8000-00AA00389B71");
                Check(capture.RenderStream(ref preview, ref video, filter, null, (IBaseFilter)renderer));
                control = (IMediaControl)graph;
                events = (IMediaEvent)graph;
                Resize(size);
                Check(control.Run());
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private static object Create(string clsid)
        {
            return Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid(clsid), true));
        }

        private static void Check(int result)
        {
            Marshal.ThrowExceptionForHR(result);
        }

        internal void Resize(Size size)
        {
            if (size.Width > 0 && size.Height > 0)
            {
                var target = new VideoRectangle { Right = size.Width, Bottom = size.Height };
                window.SetVideoPosition(IntPtr.Zero, ref target);
            }
        }

        internal void Repaint(IntPtr handle, Graphics graphics)
        {
            var hdc = graphics.GetHdc();
            try { window.RepaintVideo(handle, hdc); }
            finally { graphics.ReleaseHdc(hdc); }
        }

        internal void DisplayChanged() { window.DisplayModeChanged(); }

        internal bool HasStopped()
        {
            int code;
            IntPtr first, second;
            while (events.GetEvent(out code, out first, out second, 0) == 0)
            {
                events.FreeEventParams(code, first, second);
                if (code == EventComplete || code == EventErrorAbort || code == EventStreamError ||
                    (code == EventDeviceLost && second == IntPtr.Zero))
                    return true;
            }
            return false;
        }

        public void Dispose()
        {
            if (control != null)
                control.Stop();
            control = null;
            events = null;
            window = null;
            Release(ref builder);
            Release(ref graph);
            Release(ref filter);
            Release(ref renderer);
        }

        private static void Release(ref object instance)
        {
            if (instance != null)
                Marshal.FinalReleaseComObject(instance);
            instance = null;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct VideoRectangle { internal int Left, Top, Right, Bottom; }

        [ComImport, Guid("56A86895-0AD4-11CE-B03A-0020AF0BA770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IBaseFilter { }

        [ComImport, Guid("56A8689F-0AD4-11CE-B03A-0020AF0BA770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFilterGraph
        {
            [PreserveSig] int AddFilter(IBaseFilter filter, [MarshalAs(UnmanagedType.LPWStr)] string name);
        }

        [ComImport, Guid("56A868A9-0AD4-11CE-B03A-0020AF0BA770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IGraphBuilder { }

        [ComImport, Guid("93E5A4E0-2D50-11D2-ABFA-00A0C9C6E38D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICaptureGraphBuilder
        {
            [PreserveSig] int SetFiltergraph(IGraphBuilder graph);
            [PreserveSig] int GetFiltergraph(out IGraphBuilder graph);
            [PreserveSig] int SetOutputFileName(ref Guid type, [MarshalAs(UnmanagedType.LPWStr)] string file,
                out IBaseFilter filter, out IntPtr sink);
            [PreserveSig] int FindInterface(IntPtr category, IntPtr type, IBaseFilter filter, ref Guid iid, out IntPtr result);
            [PreserveSig] int RenderStream(ref Guid category, ref Guid type, [MarshalAs(UnmanagedType.IUnknown)] object source,
                IBaseFilter compressor, IBaseFilter renderer);
        }

        [ComImport, Guid("5A804648-4F66-4867-9C43-4F5C822CF1B8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IRendererConfig
        {
            [PreserveSig] int SetImageCompositor(IntPtr compositor);
            [PreserveSig] int SetNumberOfStreams(int streams);
            [PreserveSig] int GetNumberOfStreams(out int streams);
            [PreserveSig] int SetRenderingPrefs(int flags);
            [PreserveSig] int GetRenderingPrefs(out int flags);
            [PreserveSig] int SetRenderingMode(int mode);
        }

        [ComImport, Guid("8F537D09-F85E-4414-B23B-502E54C79927"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IWindowlessControl
        {
            [PreserveSig] int GetNativeVideoSize(out int width, out int height, out int aspectWidth, out int aspectHeight);
            [PreserveSig] int GetMinIdealVideoSize(out int width, out int height);
            [PreserveSig] int GetMaxIdealVideoSize(out int width, out int height);
            [PreserveSig] int SetVideoPosition(IntPtr source, ref VideoRectangle destination);
            [PreserveSig] int GetVideoPosition(out VideoRectangle source, out VideoRectangle destination);
            [PreserveSig] int GetAspectRatioMode(out int mode);
            [PreserveSig] int SetAspectRatioMode(int mode);
            [PreserveSig] int SetVideoClippingWindow(IntPtr window);
            [PreserveSig] int RepaintVideo(IntPtr window, IntPtr hdc);
            [PreserveSig] int DisplayModeChanged();
        }

        [ComImport, Guid("56A868B1-0AD4-11CE-B03A-0020AF0BA770"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface IMediaControl
        {
            [PreserveSig] int Run();
            [PreserveSig] int Pause();
            [PreserveSig] int Stop();
        }

        [ComImport, Guid("56A868B6-0AD4-11CE-B03A-0020AF0BA770"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface IMediaEvent
        {
            [PreserveSig] int GetEventHandle(out IntPtr handle);
            [PreserveSig] int GetEvent(out int code, out IntPtr first, out IntPtr second, int timeout);
            [PreserveSig] int WaitForCompletion(int timeout, out int code);
            [PreserveSig] int CancelDefaultHandling(int code);
            [PreserveSig] int RestoreDefaultHandling(int code);
            [PreserveSig] int FreeEventParams(int code, IntPtr first, IntPtr second);
        }
    }
}
