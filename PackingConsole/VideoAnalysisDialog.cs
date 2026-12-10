using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace TuichePacking
{
    internal sealed class VideoAnalysisDialog : Form
    {
        private readonly ConsoleButton open = ConsoleUi.Button("上传视频");
        private readonly ConsoleButton uploadImage = ConsoleUi.Button("上传图片");
        private readonly ConsoleButton pause = ConsoleUi.Button("暂停");
        private readonly ConsoleButton replay = ConsoleUi.Button("从头播放");
        private readonly Label file = ConsoleUi.Label("尚未选择图片或视频", ConsoleUi.Muted);
        private readonly Label boxStatus = new FittedReadout
            { Text = "等待画面", Font = ConsoleUi.BoldFont, ForeColor = ConsoleUi.Ink };
        private readonly Label status = ConsoleUi.Label("选择图片或视频，也可将文件拖到这里。", ConsoleUi.Muted);
        private readonly DataGridView colors = ConsoleUi.Grid("螃蟹", "绳色");
        private readonly AnalysisPreview preview = new AnalysisPreview();
        private readonly Timer timer = new Timer { Interval = 35 };
        private Playback playing;
        private string videoPath;
        private int mediaRequest;
        private RectangleF? selectedBox;
        private VideoFrame shownFrame;
        private string lastColors;

        internal VideoAnalysisDialog()
        {
            ConsoleUi.ConfigureForm(this);
            Text = "算法配置 · 图片与视频绳色识别";
            ClientSize = new Size(1340, 840);
            MinimumSize = new Size(900, 625);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;

            var layout = ConsoleUi.Table(1, 5);
            layout.Padding = new Padding(20, 12, 20, 12);
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            var heading = new FittedReadout { Text = "箱内螃蟹绳色识别", Font = ConsoleUi.TitleFont };
            layout.Controls.Add(heading, 0, 0);

            var toolbar = ConsoleUi.Table(5, 1);
            foreach (int width in new[] { 140, 140, 113, 140 })
                toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var buttons = new[] { open, uploadImage, pause, replay };
            for (int i = 0; i < buttons.Length; i++)
            {
                buttons[i].FitText = true;
                buttons[i].Dock = DockStyle.Fill;
                buttons[i].Margin = new Padding(0, 4, 16, 8);
                toolbar.Controls.Add(buttons[i], i, 0);
            }
            ConsoleUi.Accent(open, ConsoleUi.Blue);
            ConsoleUi.Accent(uploadImage, ConsoleUi.Blue);
            pause.Enabled = replay.Enabled = false;
            layout.Controls.Add(toolbar, 0, 1);
            layout.Controls.Add(file, 0, 2);

            var workspace = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            var sideHost = new Panel { Dock = DockStyle.Right, Width = 335, Padding = new Padding(18, 0, 0, 0) };
            var side = ConsoleUi.Table(1, 6);
            side.BackColor = Color.White;
            side.Padding = new Padding(15, 10, 15, 10);
            side.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            side.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            side.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            side.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            for (int i = 0; i < 3; i++)
                side.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            side.Controls.Add(new FittedReadout { Text = "识别的螃蟹与绳子", Font = ConsoleUi.BoldFont }, 0, 0);
            side.Controls.Add(boxStatus, 0, 1);
            colors.Columns[0].FillWeight = 55;
            colors.Columns[1].FillWeight = 45;
            colors.ColumnHeadersHeight = 40;
            colors.TabStop = false;
            side.Controls.Add(colors, 0, 2);
            side.Controls.Add(GuideLine("白框标记泡沫箱"), 0, 3);
            side.Controls.Add(GuideLine("框上数字对应上方列表"), 0, 4);
            side.Controls.Add(GuideLine("可拖框识别，按 Esc 恢复全图"), 0, 5);
            sideHost.Controls.Add(side);
            workspace.Controls.Add(preview);
            workspace.Controls.Add(sideHost);
            layout.Controls.Add(workspace, 0, 3);
            status.AutoEllipsis = true;
            layout.Controls.Add(status, 0, 4);
            Controls.Add(layout);

            open.Click += delegate
            {
                using (var picker = new OpenFileDialog {
                    Title = "选择待识别的螃蟹视频",
                    Filter = "视频文件|*.mp4;*.mov;*.m4v;*.wmv;*.avi;*.mkv|所有文件|*.*"
                })
                    if (picker.ShowDialog(this) == DialogResult.OK)
                        OpenVideo(picker.FileName, false);
            };
            uploadImage.Click += async delegate
            {
                using (var picker = new OpenFileDialog
                {
                    Title = "选择待识别的螃蟹图片",
                    Filter = StillFrameReader.FileFilter
                })
                    if (picker.ShowDialog(this) == DialogResult.OK)
                        await OpenImage(picker.FileName);
            };
            pause.Click += delegate { SetPaused(playing != null && !playing.IsPaused); };
            replay.Click += delegate { if (videoPath != null) OpenVideo(videoPath, true); };
            preview.BoxSelected += box =>
            {
                SetPaused(true);
                SelectBox(box);
            };
            AllowDrop = preview.AllowDrop = true;
            DragEnter += OnFileDrag;
            preview.DragEnter += OnFileDrag;
            DragDrop += OnFileDrop;
            preview.DragDrop += OnFileDrop;
            timer.Tick += delegate { PollPlayback(); };
            Shown += delegate { ConsoleUi.FitToDesktop(this); timer.Start(); };
        }

        private static Label GuideLine(string text)
        {
            return new FittedReadout { Text = text, Font = ConsoleUi.BodyFont, ForeColor = ConsoleUi.Muted };
        }

        private void OnFileDrag(object sender, DragEventArgs e)
        {
            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            e.Effect = paths != null && paths.Length == 1 && File.Exists(paths[0]) ? DragDropEffects.Copy : DragDropEffects.None;
        }

        private async void OnFileDrop(object sender, DragEventArgs e)
        {
            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (paths == null || paths.Length != 1 || !File.Exists(paths[0]))
                return;
            if (StillFrameReader.IsImagePath(paths[0]))
                await OpenImage(paths[0]);
            else
                OpenVideo(paths[0], false);
        }

        private void BeginMedia(string path, string message, bool keepBox)
        {
            mediaRequest++;
            StopPlayback();
            file.Text = Path.GetFileName(path);
            if (!keepBox)
                selectedBox = null;
            DisplayAnalysis(null, null);
            status.Text = message;
            pause.Text = "暂停";
            pause.Enabled = replay.Enabled = false;
        }

        private void OpenVideo(string path, bool keepBox)
        {
            BeginMedia(path, "正在打开视频…", keepBox);
            videoPath = path;
            var session = new Playback(selectedBox);
            playing = session;
            Task.Run(() => ReadVideo(path, session));
        }

        private async Task OpenImage(string path)
        {
            BeginMedia(path, "正在识别图片…", false);
            videoPath = null;
            int request = mediaRequest;
            Snapshot snapshot;
            try
            {
                snapshot = await Task.Run(() =>
                {
                    var frame = StillFrameReader.Read(path);
                    return new Snapshot(frame, CrabVideoAnalysis.InspectImage(frame, null), 0, null);
                });
            }
            catch (Exception error)
            {
                if (!IsDisposed && request == mediaRequest)
                {
                    if (error is ArgumentException || error is ExternalException || error is OutOfMemoryException)
                        status.Text = "无法读取这张图片，请检查文件或另存为 JPG、PNG 后重试。";
                    else
                        status.Text = "无法处理图片。 " + error.Message;
                }
                return;
            }
            if (IsDisposed || request != mediaRequest)
                return;
            DisplayAnalysis(snapshot.Frame, snapshot.Analysis);
            status.Text = snapshot.Analysis.Crabs.Count > 0 ? "图片识别完成。" : "图片中未标记到螃蟹，可拖框指定识别区域。";
        }

        private static void ReadVideo(string path, Playback session)
        {
            try
            {
                using (var reader = new LocalVideoReader(path))
                {
                    long timestamp, firstTime = 0, earliestTime = Int64.MinValue;
                    VideoFrame frame;
                    bool first = true;
                    while (!session.Stopped && reader.Read(earliestTime, out timestamp, out frame))
                    {
                        if (first)
                        {
                            firstTime = timestamp;
                            session.StartClock();
                            first = false;
                        }
                        long position = Math.Max(0, timestamp - firstTime);
                        while (!session.Stopped && (session.IsPaused || session.ElapsedTicks < position))
                            Thread.Sleep(12);
                        if (session.Stopped)
                            break;
                        var selection = session.Selection;
                        var analysis = CrabVideoAnalysis.Inspect(frame, selection);
                        Interlocked.Exchange(ref session.Pending, new Snapshot(frame, analysis, position, selection));
                        long interval = TimeSpan.TicksPerMillisecond * 100;
                        earliestTime = Math.Max(timestamp + interval, firstTime + session.ElapsedTicks - interval);
                    }
                    if (first && !session.Stopped)
                        session.Error = "视频中没有可读取的画面。";
                }
            }
            catch (DllNotFoundException)
            {
                session.Error = "此 Windows 缺少媒体组件。请安装媒体功能包后重试。";
            }
            catch (COMException error)
            {
                session.Error = "无法解码这个视频（0x" + error.ErrorCode.ToString("X8") + "）。可试用 H.264 编码的 MP4。";
            }
            catch (Exception error)
            {
                session.Error = error.Message;
            }
            finally { session.Finished = true; }
        }

        private void PollPlayback()
        {
            var session = playing;
            if (session == null)
                return;
            bool finished = session.Finished;
            var snapshot = Interlocked.Exchange(ref session.Pending, null);
            if (snapshot != null)
            {
                var analysis = snapshot.Selection == selectedBox ? snapshot.Analysis : CrabVideoAnalysis.Inspect(snapshot.Frame, selectedBox);
                DisplayAnalysis(snapshot.Frame, analysis);
                pause.Enabled = replay.Enabled = true;
                var time = TimeSpan.FromTicks(snapshot.Position);
                status.Text = (session.IsPaused ? "已暂停  " : "识别中  ") + time.ToString(@"hh\:mm\:ss\.f", CultureInfo.InvariantCulture);
            }
            if (finished)
            {
                playing = null;
                pause.Enabled = false;
                replay.Enabled = shownFrame != null;
                status.Text = session.Error ?? "识别结束，保留最后一帧的结果。";
            }
        }

        private void SetPaused(bool value)
        {
            if (playing == null || shownFrame == null)
                return;
            playing.SetPaused(value);
            pause.Text = value ? "继续" : "暂停";
            status.Text = value ? "已暂停。可拖框指定箱内区域。" : "正在继续识别…";
        }

        private void SelectBox(RectangleF? box)
        {
            selectedBox = box;
            if (playing != null)
                playing.Selection = box;
            if (shownFrame != null)
            {
                var analysis = videoPath == null ? CrabVideoAnalysis.InspectImage(shownFrame, selectedBox)
                    : CrabVideoAnalysis.Inspect(shownFrame, selectedBox);
                DisplayAnalysis(shownFrame, analysis);
                if (videoPath == null)
                    status.Text = box.HasValue ? "已识别选定区域。" : "已恢复全图识别。";
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keys)
        {
            if (keys == Keys.Escape && selectedBox.HasValue)
            {
                SelectBox(null);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keys);
        }

        private void DisplayAnalysis(VideoFrame frame, BoxAnalysis analysis)
        {
            if (analysis != null)
                analysis.Crabs.Sort((a, b) => a.Bounds.Top == b.Bounds.Top
                    ? a.Bounds.Left.CompareTo(b.Bounds.Left) : a.Bounds.Top.CompareTo(b.Bounds.Top));
            shownFrame = frame;
            preview.ShowFrame(frame, analysis, selectedBox.HasValue);
            ShowResults(analysis);
        }

        internal static string CrabNumber(int index) { return (index + 1).ToString(CultureInfo.InvariantCulture); }

        private void ShowResults(BoxAnalysis result)
        {
            if (result == null)
                boxStatus.Text = "等待画面";
            else if (selectedBox.HasValue)
                boxStatus.Text = "使用手动框选区域";
            else if (result.Box.IsEmpty)
                boxStatus.Text = result.Crabs.Count > 0 ? "已识别螃蟹 " + result.Crabs.Count + " 只" : "未定位到白色泡沫箱";
            else
                boxStatus.Text = result.Outlines.Count > 1 ? "已定位泡沫箱 " + result.Outlines.Count + " 个" : "已定位白色泡沫箱";
            string key = result == null ? "" : String.Join(",", result.Crabs.Select(crab => crab.Color));
            if (lastColors == key)
                return;
            lastColors = key;
            colors.Rows.Clear();
            if (result == null)
                return;
            for (int i = 0; i < result.Crabs.Count; i++)
            {
                var color = result.Crabs[i].Color;
                int row = colors.Rows.Add("螃蟹" + CrabNumber(i), CrabVideoAnalysis.Name(color));
                colors.Rows[row].Cells[1].Style.BackColor = CrabVideoAnalysis.Swatch(color);
                colors.Rows[row].Cells[1].Style.ForeColor = color == RopeColor.Black ? Color.White : ConsoleUi.Ink;
            }
            colors.ClearSelection();
        }

        private void StopPlayback()
        {
            if (playing == null)
                return;
            playing.Stopped = true;
            playing = null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                mediaRequest++;
                StopPlayback();
                timer.Dispose();
            }
            base.Dispose(disposing);
        }

        private sealed class Snapshot
        {
            internal readonly VideoFrame Frame;
            internal readonly BoxAnalysis Analysis;
            internal readonly long Position;
            internal readonly RectangleF? Selection;

            internal Snapshot(VideoFrame frame, BoxAnalysis analysis, long position, RectangleF? selection)
            {
                Frame = frame;
                Analysis = analysis;
                Position = position;
                Selection = selection;
            }
        }

        private sealed class Playback
        {
            private readonly Stopwatch clock = new Stopwatch();
            private readonly object sync = new object();
            private bool paused;
            private RectangleF? selection;
            internal Snapshot Pending;
            internal string Error;
            internal volatile bool Stopped, Finished;

            internal Playback(RectangleF? box) { selection = box; }
            internal bool IsPaused { get { lock (sync) return paused; } }
            internal long ElapsedTicks { get { lock (sync) return clock.Elapsed.Ticks; } }
            internal RectangleF? Selection
            {
                get { lock (sync) return selection; }
                set { lock (sync) selection = value; }
            }

            internal void StartClock() { lock (sync) clock.Start(); }

            internal void SetPaused(bool value)
            {
                lock (sync)
                {
                    paused = value;
                    if (paused)
                        clock.Stop();
                    else
                        clock.Start();
                }
            }
        }
    }

    internal sealed class AnalysisPreview : Control
    {
        private Bitmap image;
        private VideoFrame source;
        private BoxAnalysis result;
        private bool manualSelection;
        private Point? dragStart;
        private Point dragEnd;

        internal event Action<RectangleF> BoxSelected;

        internal AnalysisPreview()
        {
            BackColor = ConsoleUi.Ink;
            Dock = DockStyle.Fill;
            DoubleBuffered = ResizeRedraw = true;
            AccessibleName = "带识别框的预览画面";
        }

        internal void ShowFrame(VideoFrame frame, BoxAnalysis analysis, bool manual)
        {
            if (frame == null && dragStart.HasValue)
            {
                dragStart = null;
                Capture = false;
            }
            if (source != frame)
            {
                if (image != null) image.Dispose();
                image = frame == null ? null : CreateBitmap(frame);
                source = frame;
            }
            result = analysis;
            manualSelection = manual;
            Invalidate();
        }

        private static Bitmap CreateBitmap(VideoFrame frame)
        {
            var bitmap = new Bitmap(frame.Width, frame.Height, PixelFormat.Format32bppRgb);
            var data = bitmap.LockBits(new Rectangle(0, 0, frame.Width, frame.Height),
                ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            try
            {
                int rowBytes = frame.Width * 4;
                if (data.Stride == rowBytes)
                    Marshal.Copy(frame.Pixels, 0, data.Scan0, frame.Pixels.Length);
                else
                    for (int y = 0; y < frame.Height; y++)
                        Marshal.Copy(frame.Pixels, y * rowBytes, IntPtr.Add(data.Scan0, y * data.Stride), rowBytes);
            }
            finally { bitmap.UnlockBits(data); }
            return bitmap;
        }

        private Rectangle ImageBounds()
        {
            if (image == null) return Rectangle.Empty;
            double ratio = Math.Min(ClientSize.Width / (double)image.Width, ClientSize.Height / (double)image.Height);
            int width = (int)(image.Width * ratio), height = (int)(image.Height * ratio);
            return new Rectangle((ClientSize.Width - width) / 2, (ClientSize.Height - height) / 2, width, height);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (image == null)
            {
                ConsoleUi.DrawFittedText(e.Graphics, "选择或拖入螃蟹图片或视频", ConsoleUi.BodyFont, ClientRectangle,
                    Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }
            var destination = ImageBounds();
            e.Graphics.DrawImage(image, destination);
            if (result != null)
            {
                if (result.Outlines.Count == 0 && !result.Box.IsEmpty)
                {
                    var box = Map(result.Box, destination);
                    DrawBox(e.Graphics, box, Color.White);
                    DrawCaption(e.Graphics, box, destination, Color.White, manualSelection ? "识别范围" : "泡沫箱");
                }
                else
                    foreach (var outline in result.Outlines)
                    {
                        var points = outline.Select(p => new Point(
                            destination.Left + p.X * destination.Width / image.Width,
                            destination.Top + p.Y * destination.Height / image.Height)).ToArray();
                        using (var shadow = new Pen(ConsoleUi.Ink, 4))
                        using (var border = new Pen(Color.White, 2))
                        {
                            e.Graphics.DrawPolygon(shadow, points);
                            e.Graphics.DrawPolygon(border, points);
                        }
                        var corner = points.OrderBy(point => point.Y).ThenBy(point => point.X).First();
                        DrawCaption(e.Graphics, new Rectangle(corner, Size.Empty), destination, Color.White, "泡沫箱");
                    }
                foreach (var crab in result.Crabs)
                {
                    var color = CrabVideoAnalysis.Swatch(crab.Color);
                    DrawBox(e.Graphics, Map(crab.Bounds, destination), color);
                    if (!crab.Rope.IsEmpty)
                        DrawBox(e.Graphics, Map(crab.Rope, destination), color);
                }
                for (int i = 0; i < result.Crabs.Count; i++)
                {
                    var crab = result.Crabs[i];
                    DrawCaption(e.Graphics, Map(crab.Bounds, destination), destination,
                        CrabVideoAnalysis.Swatch(crab.Color), VideoAnalysisDialog.CrabNumber(i));
                }
            }
            if (dragStart.HasValue)
            {
                using (var pen = new Pen(Color.Cyan, 2))
                    e.Graphics.DrawRectangle(pen, Rectangle.Intersect(destination, DragRectangle()));
            }
        }

        private Rectangle Map(Rectangle pixels, Rectangle destination)
        {
            return Rectangle.FromLTRB(destination.Left + pixels.Left * destination.Width / image.Width,
                destination.Top + pixels.Top * destination.Height / image.Height,
                destination.Left + pixels.Right * destination.Width / image.Width,
                destination.Top + pixels.Bottom * destination.Height / image.Height);
        }

        private static void DrawBox(Graphics drawing, Rectangle box, Color color)
        {
            using (var shadow = new Pen(ConsoleUi.Ink, 4))
            using (var border = new Pen(color, 2))
            {
                drawing.DrawRectangle(shadow, box);
                drawing.DrawRectangle(border, box);
            }
        }

        private static void DrawCaption(Graphics drawing, Rectangle box, Rectangle imageArea, Color color, string label)
        {
            var size = TextRenderer.MeasureText(drawing, label, ConsoleUi.BoldFont);
            int width = Math.Min(imageArea.Width, size.Width + 6);
            int height = Math.Min(imageArea.Height, size.Height);
            int left = Math.Max(imageArea.Left, Math.Min(box.Left, imageArea.Right - width));
            int top = Math.Max(imageArea.Top, Math.Min(box.Top - height, imageArea.Bottom - height));
            var caption = new Rectangle(left, top, width, height);
            using (var background = new SolidBrush(ConsoleUi.Ink))
                drawing.FillRectangle(background, caption);
            ConsoleUi.DrawFittedText(drawing, label, ConsoleUi.BoldFont, caption,
                color == Color.DimGray ? Color.White : color, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || !ImageBounds().Contains(e.Location))
                return;
            dragStart = dragEnd = e.Location;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!dragStart.HasValue)
                return;
            dragEnd = e.Location;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!dragStart.HasValue || e.Button != MouseButtons.Left)
                return;
            dragEnd = e.Location;
            var imageArea = ImageBounds();
            var box = Rectangle.Intersect(imageArea, DragRectangle());
            dragStart = null;
            Capture = false;
            Invalidate();
            var handler = BoxSelected;
            if (box.Width >= 12 && box.Height >= 12 && handler != null)
                handler(new RectangleF((box.Left - imageArea.Left) / (float)imageArea.Width,
                    (box.Top - imageArea.Top) / (float)imageArea.Height,
                    box.Width / (float)imageArea.Width, box.Height / (float)imageArea.Height));
        }

        private Rectangle DragRectangle()
        {
            var start = dragStart.Value;
            return Rectangle.FromLTRB(Math.Min(start.X, dragEnd.X), Math.Min(start.Y, dragEnd.Y),
                Math.Max(start.X, dragEnd.X), Math.Max(start.Y, dragEnd.Y));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && image != null)
                image.Dispose();
            base.Dispose(disposing);
        }
    }
}
