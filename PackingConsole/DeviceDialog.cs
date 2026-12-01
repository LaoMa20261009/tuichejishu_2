using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Timer = System.Windows.Forms.Timer;
using System.Windows.Forms;

namespace TuichePacking
{
    internal sealed class DeviceSettings
    {
        internal string Port = "";
        internal int Baud = 9600;
        internal string Camera1 = "";
        internal string Camera2 = "";
        internal int Frequency = 20;
        internal decimal Tolerance = 0.05m;
        internal ScaleMode Mode = ScaleMode.Auto;
        // Match the OS2 SDK defaults for the serial modem-control lines.
        internal bool ControlLines = true;

        internal bool SameScale(DeviceSettings other)
        {
            return String.Equals(Port, other.Port, StringComparison.OrdinalIgnoreCase) && Baud == other.Baud
                && Mode == other.Mode && ControlLines == other.ControlLines;
        }

        internal static DeviceSettings Read()
        {
            var settings = new DeviceSettings();
            var path = Path.Combine(Path.GetDirectoryName(PackingState.DefaultPath), "scale-settings.txt");
            if (File.Exists(path))
            {
                var lines = File.ReadAllLines(path);
                int baud, frequency;
                decimal tolerance;
                if (lines.Length >= 4 && Int32.TryParse(lines[1], out baud)
                    && Int32.TryParse(lines[2], out frequency)
                    && Decimal.TryParse(lines[3], NumberStyles.Number, CultureInfo.InvariantCulture, out tolerance)
                    && DeviceDiscovery.BaudRates.Contains(baud)
                    && (frequency == 20 || frequency == 50) && tolerance >= 0.01m && tolerance <= 20m)
                {
                    settings.Port = lines[0];
                    settings.Baud = baud;
                    settings.Frequency = frequency;
                    settings.Tolerance = tolerance;
                    if (lines.Length >= 6)
                    {
                        settings.Camera1 = lines[4];
                        settings.Camera2 = lines[5];
                    }
                    ScaleMode mode;
                    if (lines.Length >= 7 && Enum.TryParse(lines[6], out mode) && Enum.IsDefined(typeof(ScaleMode), mode))
                        settings.Mode = mode;
                    bool controlLines;
                    if (lines.Length >= 8 && Boolean.TryParse(lines[7], out controlLines))
                        settings.ControlLines = controlLines;
                }
            }
            return settings;
        }

        internal void Save()
        {
            var folder = Path.GetDirectoryName(PackingState.DefaultPath);
            Directory.CreateDirectory(folder);
            File.WriteAllLines(Path.Combine(folder, "scale-settings.txt"), new[]
            {
                Port, Baud.ToString(CultureInfo.InvariantCulture), Frequency.ToString(CultureInfo.InvariantCulture),
                Tolerance.ToString(CultureInfo.InvariantCulture), Camera1, Camera2, Mode.ToString(), ControlLines.ToString()
            });
        }

        internal ScaleConnection Open()
        {
            var connection = new SerialPort(Port, Baud, Parity.None, 8, StopBits.One)
            {
                ReadTimeout = 150, WriteTimeout = 150, Handshake = Handshake.None,
                DtrEnable = ControlLines, RtsEnable = ControlLines
            };
            try { connection.Open(); return new ScaleConnection(connection, Mode); }
            catch { connection.Dispose(); throw; }
        }
    }

    internal sealed class DeviceDialog : Form
    {
        private readonly ComboBox ports = List();
        private readonly ComboBox baud = List();
        private readonly ComboBox frequency = List();
        private readonly ComboBox mode = List();
        private readonly CheckBox controlLines = new CheckBox { Text = "启用 DTR / RTS", Dock = DockStyle.Fill };
        private readonly Button copyDiagnostics = ConsoleUi.Button("复制串口诊断");
        private readonly NumericUpDown tolerance = new NumericUpDown
        {
            DecimalPlaces = 2, Increment = 0.05m, Minimum = 0.01m, Maximum = 20, Dock = DockStyle.Fill
        };
        private readonly Timer timer = new Timer { Interval = 50 };
        private readonly Label feedback = ConsoleUi.Label("选择串口后可测试秤重数据。");
        private readonly Button test = ConsoleUi.Button("测试通讯");
        private readonly Button findScale = ConsoleUi.Button("自动查找串口");
        private readonly Button findCameras = ConsoleUi.Button("自动查找 USB 相机");
        private readonly ComboBox cameraOne = List();
        private readonly ComboBox cameraTwo = List();
        private readonly CameraPreview previewOne = new CameraPreview();
        private readonly CameraPreview previewTwo = new CameraPreview();
        private readonly Label cameraFeedback = ConsoleUi.Label("");
        private CancellationTokenSource search;
        private bool closing;
        private readonly Func<DeviceSettings, ScaleConnection> activeConnection;
        private readonly Func<string> livePort;
        private ScaleConnection testPort;
        private DateTime testUntil;
        private bool ownsTestPort;
        private long startFrames, startBytes;
        private string diagnosticText;
        internal DeviceSettings Settings { get; private set; }

        internal DeviceDialog(DeviceSettings settings, Func<DeviceSettings, ScaleConnection> activeConnection, Func<string> livePort, Action zero, bool canZero)
        {
            this.activeConnection = activeConnection;
            this.livePort = livePort;
            SuspendLayout();
            ConsoleUi.ConfigureForm(this);
            Text = "配置";
            ClientSize = new Size(840, 765);
            StartPosition = FormStartPosition.Manual;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;

            UpdatePorts(settings.Port);
            baud.Items.AddRange(DeviceDiscovery.BaudRates.Cast<object>().ToArray());
            baud.SelectedItem = settings.Baud;
            frequency.Items.AddRange(new object[] { "20 Hz", "50 Hz" });
            frequency.SelectedIndex = settings.Frequency == 20 ? 0 : 1;
            tolerance.Value = settings.Tolerance;
            mode.Items.AddRange(new object[] { "自动识别", "CAS 主动上报", "CAS 被动请求", "DigitOpBox" });
            mode.SelectedIndex = (int)settings.Mode;
            controlLines.Checked = settings.ControlLines;

            var layout = ConsoleUi.Table(1, 4);
            layout.Padding = new Padding(12);
            foreach (int height in new[] { 37, 299, 292, 65 })
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            layout.Controls.Add(ConsoleUi.Label("⚙　配置", ConsoleUi.Blue, true), 0, 0);
            var scale = ConsoleUi.Table(2, 10);
            scale.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            scale.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            foreach (int height in new[] { 33, 25, 28, 25, 28, 23, 30, 36, 29, 30 })
                scale.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            scale.Controls.Add(ConsoleUi.Label("工业电子秤配置", ConsoleUi.Ink, true), 0, 0);
            var reset = ConsoleUi.Button("软件置零");
            reset.Height = 28;
            reset.Anchor = AnchorStyles.Right;
            reset.Enabled = canZero;
            reset.Click += delegate { zero(); feedback.Text = "已更新软件零点"; };
            scale.Controls.Add(reset, 1, 0);
            scale.Controls.Add(ConsoleUi.Label("串口端口"), 0, 1);
            scale.Controls.Add(ConsoleUi.Label("波特率"), 1, 1);
            scale.Controls.Add(ports, 0, 2);
            scale.Controls.Add(baud, 1, 2);
            scale.Controls.Add(ConsoleUi.Label("读取频率"), 0, 3);
            scale.Controls.Add(ConsoleUi.Label("漂移容差 (g)"), 1, 3);
            scale.Controls.Add(frequency, 0, 4);
            scale.Controls.Add(tolerance, 1, 4);
            scale.Controls.Add(ConsoleUi.Label("称重协议"), 0, 5);
            scale.Controls.Add(mode, 0, 6);
            scale.Controls.Add(controlLines, 1, 6);
            test.Dock = findScale.Dock = DockStyle.Fill;
            scale.Controls.Add(findScale, 0, 7);
            scale.Controls.Add(test, 1, 7);
            scale.Controls.Add(feedback, 0, 8);
            scale.SetColumnSpan(feedback, 2);
            copyDiagnostics.Dock = DockStyle.Fill;
            copyDiagnostics.Enabled = false;
            scale.Controls.Add(copyDiagnostics, 0, 9);
            scale.SetColumnSpan(copyDiagnostics, 2);
            copyDiagnostics.Click += delegate
            {
                if (!String.IsNullOrEmpty(diagnosticText))
                {
                    try { Clipboard.SetText(diagnosticText); }
                    catch (System.Runtime.InteropServices.ExternalException) { feedback.Text = "剪贴板正忙，请重试。"; }
                }
            };
            layout.Controls.Add(Card(scale), 0, 1);
            var cameras = ConsoleUi.Table(2, 1);
            cameras.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            cameras.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            cameras.Controls.Add(Camera("工业相机 1（顶部主摄）", cameraOne, previewOne, previewTwo), 0, 0);
            cameras.Controls.Add(Camera("工业相机 2（侧角辅摄）", cameraTwo, previewTwo, previewOne), 1, 0);
            layout.Controls.Add(cameras, 0, 2);
            var cameraActions = ConsoleUi.Table(1, 2);
            cameraActions.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            cameraActions.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            findCameras.Dock = DockStyle.Fill;
            cameraActions.Controls.Add(findCameras, 0, 0);
            cameraActions.Controls.Add(cameraFeedback, 0, 1);
            layout.Controls.Add(cameraActions, 0, 3);
            Shown += delegate
            {
                ConsoleUi.FitToDesktop(this);
                RefreshCameras(settings.Camera1, settings.Camera2);
            };
            var cancel = ConsoleUi.Button("取消");
            cancel.DialogResult = DialogResult.Cancel;
            var save = ConsoleUi.Button("保存生效");
            ConsoleUi.Accent(save, ConsoleUi.Blue);
            save.Click += delegate
            {
                var next = Current();
                if (next.Camera1.Length > 0 && next.Camera1 == next.Camera2)
                {
                    cameraFeedback.Text = "两路相机请选择不同设备。";
                    return;
                }
                EndTest();
                Settings = next;
                DialogResult = DialogResult.OK;
            };
            var footer = ConsoleUi.Flow(save, cancel);
            footer.FlowDirection = FlowDirection.RightToLeft;
            footer.Padding = new Padding(0, 0, 12, 0);
            CancelButton = cancel;
            layout.Dock = DockStyle.Top;
            layout.Height = 717;
            var viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            viewport.Controls.Add(layout);
            var shell = ConsoleUi.Table(1, 2);
            shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            shell.Controls.Add(viewport, 0, 0);
            shell.Controls.Add(footer, 0, 1);
            Controls.Add(shell);
            ResumeLayout(true);
            test.Click += delegate { StartTest(); };
            findScale.Click += async delegate { await SearchScales(save); };
            findCameras.Click += delegate { RefreshCameras(CameraId(cameraOne), CameraId(cameraTwo)); };
            timer.Tick += delegate { PollTest(); };
        }

        private static ComboBox List()
        {
            return new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        }

        private static ConsoleCard Card(Control content)
        {
            var card = new ConsoleCard { Dock = DockStyle.Fill, Padding = new Padding(8, 4, 8, 4) };
            card.Controls.Add(content);
            return card;
        }

        private static ConsoleCard Camera(string name, ComboBox selector, CameraPreview preview, CameraPreview other)
        {
            var body = ConsoleUi.Table(1, 4);
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 29));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 41));
            body.Controls.Add(ConsoleUi.Label(name + "  ·  USB", ConsoleUi.Ink, true), 0, 0);
            body.Controls.Add(selector, 0, 1);
            preview.AccessibleName = name + "实时视频预览";
            body.Controls.Add(preview, 0, 2);

            var toggle = ConsoleUi.Button("开始预览");
            toggle.Width = 104;
            toggle.Anchor = AnchorStyles.Left;
            toggle.Enabled = false;
            body.Controls.Add(toggle, 0, 3);
            Action update = delegate
            {
                var selected = selector.SelectedItem as UsbCamera;
                toggle.Enabled = selected != null && selected.Available;
                toggle.Text = preview.PlayingCamera == null ? "开始预览" : "停止预览";
            };
            selector.SelectedIndexChanged += delegate { preview.Stop(); };
            preview.PreviewChanged += delegate { update(); };
            toggle.Click += delegate
            {
                var selected = selector.SelectedItem as UsbCamera;
                if (preview.PlayingCamera != null)
                    preview.Stop();
                else if (selected != null && other.PlayingCamera == selected.Id)
                    preview.Stop("此相机正在另一窗口预览，请选择另一台设备");
                else
                    preview.Start(selected);
            };
            return Card(body);
        }

        private void RefreshCameras(string preferredOne, string preferredTwo)
        {
            UsbCamera[] devices;
            try { devices = UsbCamera.Find(); }
            catch (Exception error)
            {
                cameraFeedback.Text = "无法扫描 USB 相机：" + error.Message;
                return;
            }
            if (preferredOne.Length == 0)
            {
                var first = devices.FirstOrDefault(camera => camera.Id != preferredTwo);
                preferredOne = first == null ? "" : first.Id;
            }
            if (preferredTwo.Length == 0)
            {
                var second = devices.FirstOrDefault(camera => camera.Id != preferredOne);
                preferredTwo = second == null ? "" : second.Id;
            }
            SetCameras(cameraOne, devices, preferredOne);
            SetCameras(cameraTwo, devices, preferredTwo);
            cameraFeedback.Text = devices.Length == 0 ? "未发现由 Windows 识别的 USB 视频设备。"
                : "发现 " + devices.Length + " 台 USB 相机，可核对安装位置。";
        }

        private static void SetCameras(ComboBox selector, UsbCamera[] devices, string preferred)
        {
            selector.Items.Clear();
            selector.Items.Add("未分配");
            selector.Items.AddRange(devices);
            if (preferred.Length > 0 && !devices.Any(camera => camera.Id == preferred))
                selector.Items.Add(new UsbCamera { Id = preferred, Name = "原相机未连接" });
            selector.SelectedItem = selector.Items.OfType<UsbCamera>().FirstOrDefault(camera => camera.Id == preferred);
            if (selector.SelectedIndex < 0)
                selector.SelectedIndex = 0;
        }

        private static string CameraId(ComboBox selector)
        {
            var camera = selector.SelectedItem as UsbCamera;
            return camera == null ? "" : camera.Id;
        }

        private void UpdatePorts(string preferred)
        {
            ports.Items.Clear();
            ports.Items.Add("不连接");
            var names = SerialPort.GetPortNames().OrderBy(name => name).ToList();
            if (preferred.Length > 0 && !names.Contains(preferred))
                names.Add(preferred);
            ports.Items.AddRange(names.Cast<object>().ToArray());
            ports.SelectedIndex = preferred.Length == 0 ? 0 : ports.Items.IndexOf(preferred);
        }

        private async Task SearchScales(Button save)
        {
            EndTest();
            var tokenSource = new CancellationTokenSource();
            search = tokenSource;
            var accepted = Current();
            var alreadyOpen = livePort();
            findScale.Enabled = test.Enabled = save.Enabled = ports.Enabled = baud.Enabled = mode.Enabled = controlLines.Enabled = false;
            feedback.Text = "正在探测串口的顶尖 OS2 称重数据…";
            try
            {
                var matches = await Task.Run(() => DeviceDiscovery.FindScales(alreadyOpen, tokenSource.Token));
                if (closing)
                    return;
                if (matches.Count == 1 && String.IsNullOrEmpty(alreadyOpen))
                {
                    UpdatePorts(matches[0].Port);
                    baud.SelectedItem = matches[0].Baud;
                    mode.SelectedIndex = (int)matches[0].Mode;
                    controlLines.Checked = matches[0].ControlLines;
                    feedback.Text = String.Format("已识别 {0} / {1}，保存后连接。", matches[0].Port, matches[0].Baud);
                }
                else
                {
                    UpdatePorts(accepted.Port);
                    if (matches.Count == 0)
                        feedback.Text = !String.IsNullOrEmpty(alreadyOpen) ? "保留当前连接 " + alreadyOpen + "，未发现其他秤。"
                            : SerialPort.GetPortNames().Length == 0 ? "未检测到 COM 口。请检查 CH341 驱动和 USB 接线。"
                            : "已发现 COM 口，但没有有效称重帧。请检查接线、波特率或秤的通讯模式。";
                    else
                        feedback.Text = "发现 " + String.Join("、", matches.Select(match => match.Port + " / " + match.Baud))
                            + "；请确认选用的电子秤。";
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (!closing) feedback.Text = "查找失败：" + error.Message; }
            finally
            {
                search = null;
                tokenSource.Dispose();
                if (!closing)
                    findScale.Enabled = test.Enabled = save.Enabled = ports.Enabled = baud.Enabled = mode.Enabled = controlLines.Enabled = true;
            }
        }

        private DeviceSettings Current()
        {
            return new DeviceSettings
            {
                Port = ports.SelectedIndex <= 0 ? "" : (string)ports.SelectedItem,
                Baud = (int)baud.SelectedItem,
                Frequency = frequency.SelectedIndex == 0 ? 20 : 50,
                Tolerance = tolerance.Value, Camera1 = CameraId(cameraOne), Camera2 = CameraId(cameraTwo),
                Mode = (ScaleMode)mode.SelectedIndex, ControlLines = controlLines.Checked
            };
        }

        private void StartTest()
        {
            var choice = Current();
            diagnosticText = null;
            copyDiagnostics.Enabled = false;
            if (choice.Port.Length == 0)
            {
                feedback.Text = "请先选择串口。";
                return;
            }
            try
            {
                testPort = activeConnection(choice);
                ownsTestPort = testPort == null;
                if (ownsTestPort)
                {
                    if (String.Equals(livePort(), choice.Port, StringComparison.OrdinalIgnoreCase))
                    {
                        feedback.Text = "主界面正在使用此 COM 口，请保存新配置后再测试。";
                        return;
                    }
                    testPort = choice.Open();
                }
                startFrames = testPort.FrameCount;
                startBytes = testPort.ReceivedBytes;
                testUntil = DateTime.UtcNow.AddSeconds(7);
                feedback.Text = "等待新的称重帧…";
                test.Enabled = false;
                timer.Start();
            }
            catch (Exception error)
            {
                feedback.Text = error.Message;
                EndTest();
            }
        }

        private void PollTest()
        {
            try
            {
                if (!testPort.IsOpen)
                    throw new IOException("测试期间串口已断开。");
                if (ownsTestPort)
                    testPort.Read();
                if (testPort.FrameCount > startFrames)
                    feedback.Text = "收到新数据 · " + testPort.LastSample.Describe();
                else if (DateTime.UtcNow < testUntil)
                {
                    feedback.Text = String.Format("等待新数据 · 本次收到 {0} 字节", testPort.ReceivedBytes - startBytes);
                    return;
                }
                else
                    feedback.Text = testPort.ReceivedBytes == startBytes
                        ? "COM 已打开，本次没有收到秤返回的字节。"
                        : "已收到串口数据，但未识别出新的有效称重帧。";
            }
            catch (Exception error) { feedback.Text = error.Message; }
            var bytes = testPort.ReceivedBytes - startBytes;
            diagnosticText = feedback.Text + Environment.NewLine + "测试期间收到 " + bytes
                + " 字节，识别 " + (testPort.FrameCount - startFrames) + " 帧。" + Environment.NewLine
                + testPort.Diagnostics() + Environment.NewLine
                + "最近收到的字节：" + (bytes == 0 ? "无新字节" : testPort.RecentBytes());
            copyDiagnostics.Enabled = true;
            EndTest();
        }

        private void EndTest()
        {
            timer.Stop();
            var connection = testPort;
            testPort = null;
            if (ownsTestPort && connection != null)
                try { connection.Dispose(); }
                catch (IOException) { }
                catch (InvalidOperationException) { }
            ownsTestPort = false;
            test.Enabled = true;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            closing = true;
            previewOne.Stop();
            previewTwo.Stop();
            if (search != null)
                search.Cancel();
            EndTest();
            timer.Dispose();
            base.OnFormClosed(e);
        }
    }
}
