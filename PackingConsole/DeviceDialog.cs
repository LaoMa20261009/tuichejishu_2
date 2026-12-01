using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Windows.Forms;

namespace TuichePacking
{
    internal sealed class DeviceSettings
    {
        internal string Port = "";
        internal int Baud = 9600;
        internal int Frequency = 20;
        internal decimal Tolerance = 0.05m;

        internal static DeviceSettings Read()
        {
            var settings = new DeviceSettings();
            var path = Path.Combine(Path.GetDirectoryName(PackingState.DefaultPath), "scale-settings.txt");
            if (File.Exists(path))
            {
                var lines = File.ReadAllLines(path);
                int baud, frequency;
                decimal tolerance;
                if (lines.Length == 4 && Int32.TryParse(lines[1], out baud)
                    && Int32.TryParse(lines[2], out frequency)
                    && Decimal.TryParse(lines[3], NumberStyles.Number, CultureInfo.InvariantCulture, out tolerance)
                    && new[] { 9600, 19200, 115200 }.Contains(baud)
                    && (frequency == 20 || frequency == 50) && tolerance >= 0.01m && tolerance <= 20m)
                {
                    settings.Port = lines[0];
                    settings.Baud = baud;
                    settings.Frequency = frequency;
                    settings.Tolerance = tolerance;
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
                Tolerance.ToString(CultureInfo.InvariantCulture)
            });
        }

        internal SerialPort Open()
        {
            var connection = new SerialPort(Port, Baud, Parity.None, 8, StopBits.One);
            try { connection.Open(); return connection; }
            catch { connection.Dispose(); throw; }
        }
    }

    internal sealed class DeviceDialog : Form
    {
        private readonly ComboBox ports = List();
        private readonly ComboBox baud = List();
        private readonly ComboBox frequency = List();
        private readonly NumericUpDown tolerance = new NumericUpDown
        {
            DecimalPlaces = 2, Increment = 0.05m, Minimum = 0.01m, Maximum = 20, Dock = DockStyle.Fill
        };
        private readonly Timer timer = new Timer { Interval = 50 };
        private readonly Label feedback = ConsoleUi.Label("选择串口后可测试秤重数据。");
        private readonly Button test = ConsoleUi.Button("测试通讯");
        private readonly Func<DeviceSettings, bool?> activeSample;
        private SerialPort testPort;
        private string testBuffer = "";
        private DateTime testUntil;
        internal DeviceSettings Settings { get; private set; }

        internal DeviceDialog(DeviceSettings settings, Func<DeviceSettings, bool?> activeSample, Action zero, bool canZero)
        {
            this.activeSample = activeSample;
            Text = "硬件参数通讯配置";
            ClientSize = new Size(405, 621);
            StartPosition = FormStartPosition.Manual;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = ConsoleUi.Canvas;

            ports.Items.Add("不连接");
            var names = SerialPort.GetPortNames().OrderBy(name => name).ToList();
            if (settings.Port.Length > 0 && !names.Contains(settings.Port))
                names.Add(settings.Port);
            ports.Items.AddRange(names.Cast<object>().ToArray());
            ports.SelectedIndex = settings.Port.Length == 0 ? 0 : ports.Items.IndexOf(settings.Port);
            baud.Items.AddRange(new object[] { 9600, 19200, 115200 });
            baud.SelectedItem = settings.Baud;
            frequency.Items.AddRange(new object[] { "20 Hz", "50 Hz" });
            frequency.SelectedIndex = settings.Frequency == 20 ? 0 : 1;
            tolerance.Value = settings.Tolerance;

            var layout = ConsoleUi.Table(1, 5);
            layout.Padding = new Padding(12);
            foreach (int height in new[] { 37, 222, 145, 145, 45 })
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            layout.Controls.Add(ConsoleUi.Label("⚙　硬件参数通讯配置", ConsoleUi.Blue, true), 0, 0);
            var scale = ConsoleUi.Table(2, 7);
            scale.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            scale.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            foreach (int height in new[] { 33, 25, 28, 25, 28, 36, 29 })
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
            test.Dock = DockStyle.Fill;
            scale.Controls.Add(test, 0, 5);
            scale.SetColumnSpan(test, 2);
            scale.Controls.Add(feedback, 0, 6);
            scale.SetColumnSpan(feedback, 2);
            layout.Controls.Add(Card(scale), 0, 1);
            layout.Controls.Add(Camera("工业相机 1（顶部主摄）"), 0, 2);
            layout.Controls.Add(Camera("工业相机 2（侧角辅摄）"), 0, 3);
            var cancel = ConsoleUi.Button("取消");
            cancel.DialogResult = DialogResult.Cancel;
            var save = ConsoleUi.Button("保存生效");
            ConsoleUi.Accent(save, ConsoleUi.Blue);
            save.Click += delegate
            {
                EndTest();
                Settings = Current();
                DialogResult = DialogResult.OK;
            };
            var footer = ConsoleUi.Flow(save, cancel);
            footer.FlowDirection = FlowDirection.RightToLeft;
            layout.Controls.Add(footer, 0, 4);
            CancelButton = cancel;
            Controls.Add(layout);
            test.Click += delegate { StartTest(); };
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

        private static ConsoleCard Camera(string name)
        {
            var body = ConsoleUi.Table(2, 5);
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            foreach (int height in new[] { 24, 24, 24, 26, 32 })
                body.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            var heading = ConsoleUi.Label(name + "　·　未接入", ConsoleUi.Ink, true);
            body.Controls.Add(heading, 0, 0);
            body.SetColumnSpan(heading, 2);
            var link = ConsoleUi.Label("相机接口　等待设备 SDK / 协议");
            body.Controls.Add(link, 0, 1);
            body.SetColumnSpan(link, 2);
            body.Controls.Add(ConsoleUi.Label("曝光 (ms)", ConsoleUi.Muted), 0, 2);
            body.Controls.Add(ConsoleUi.Label("增益 (dB)", ConsoleUi.Muted), 1, 2);
            body.Controls.Add(new TextBox { Text = "—", Enabled = false, Dock = DockStyle.Fill }, 0, 3);
            body.Controls.Add(new TextBox { Text = "—", Enabled = false, Dock = DockStyle.Fill }, 1, 3);
            var frame = ConsoleUi.Button("抓取测试帧");
            frame.Enabled = false;
            frame.Dock = DockStyle.Fill;
            body.Controls.Add(frame, 0, 4);
            body.SetColumnSpan(frame, 2);
            return Card(body);
        }

        private DeviceSettings Current()
        {
            return new DeviceSettings
            {
                Port = ports.SelectedIndex <= 0 ? "" : (string)ports.SelectedItem,
                Baud = (int)baud.SelectedItem,
                Frequency = frequency.SelectedIndex == 0 ? 20 : 50,
                Tolerance = tolerance.Value
            };
        }

        private void StartTest()
        {
            var choice = Current();
            if (choice.Port.Length == 0)
            {
                feedback.Text = "请先选择串口。";
                return;
            }
            var active = activeSample(choice);
            if (active.HasValue)
            {
                feedback.Text = active.Value ? "通讯正常，已收到重量数据。" : "当前串口没有有效重量。";
                return;
            }
            try
            {
                testPort = choice.Open();
                testUntil = DateTime.UtcNow.AddSeconds(4);
                feedback.Text = "正在等待秤重数据…";
                test.Enabled = false;
                timer.Start();
            }
            catch (Exception error) { feedback.Text = error.Message; }
        }

        private void PollTest()
        {
            try
            {
                if (ScaleProtocol.Read(ref testBuffer, testPort.ReadExisting()).Any())
                    feedback.Text = "通讯正常，已收到重量数据。";
                else if (DateTime.UtcNow < testUntil)
                    return;
                else
                    feedback.Text = "超时：未收到有效的克数数据。";
            }
            catch (Exception error) { feedback.Text = error.Message; }
            EndTest();
        }

        private void EndTest()
        {
            timer.Stop();
            if (testPort != null)
            {
                testPort.Dispose();
                testPort = null;
            }
            testBuffer = "";
            test.Enabled = true;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            EndTest();
            timer.Dispose();
            base.OnFormClosed(e);
        }
    }
}
