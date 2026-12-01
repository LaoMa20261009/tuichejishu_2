using System;
using System.Drawing;
using System.IO.Ports;
using System.Linq;
using System.Windows.Forms;

namespace TuichePacking
{
    internal sealed class DeviceDialog : Form
    {
        private readonly ComboBox ports = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
        private readonly ComboBox rates = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
        internal string PortName { get { return (string)ports.SelectedItem; } }
        internal int BaudRate { get { return (int)rates.SelectedItem; } }

        internal DeviceDialog()
        {
            Text = "电子秤串口配置";
            ClientSize = new Size(430, 155);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12) };
            var help = new Label
            {
                Text = "电子秤须连续发送带换行的克数，例如 153.2 g。",
                Width = 390, Height = 32
            };
            layout.Controls.Add(help);
            layout.SetFlowBreak(help, true);
            layout.Controls.Add(new Label { Text = "串口", AutoSize = true });
            ports.Items.AddRange(SerialPort.GetPortNames().OrderBy(name => name).Cast<object>().ToArray());
            if (ports.Items.Count > 0)
                ports.SelectedIndex = 0;
            layout.Controls.Add(ports);
            layout.Controls.Add(new Label { Text = "波特率", AutoSize = true });
            rates.Items.AddRange(new object[] { 9600, 19200, 115200 });
            rates.SelectedIndex = 0;
            layout.Controls.Add(rates);
            layout.SetFlowBreak(rates, true);
            var connect = new Button { Text = "连接", DialogResult = DialogResult.OK, Enabled = ports.Items.Count > 0 };
            var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel };
            layout.Controls.Add(connect);
            layout.Controls.Add(cancel);
            AcceptButton = connect;
            CancelButton = cancel;
            Controls.Add(layout);
        }
    }
}
