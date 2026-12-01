using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Windows.Forms;

namespace TuichePacking
{
    internal sealed class MainForm : Form
    {
        private readonly PackingState state;
        private readonly DataGridView boxes = Grid("箱号", "门店", "件数");
        private readonly DataGridView items = Grid("规格", "已装 / 目标");
        private readonly DataGridView ledger = Grid("时间", "操作", "变动只数", "重量变化");
        private readonly CheckBox completed = new CheckBox { Text = "显示已完成", AutoSize = true };
        private readonly Label title = new Label { AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        private readonly Label status = new Label { AutoSize = true };
        private readonly Label progressLabel = new Label { AutoSize = true };
        private readonly Label weight = new Label { AutoSize = true };
        private readonly ProgressBar progress = new ProgressBar { Maximum = 1000, Width = 152 };
        private readonly NumericUpDown quantity = new NumericUpDown { Minimum = 1, Maximum = 999999, Value = 1, Width = 80 };
        private readonly Button add = Button("放入");
        private readonly Button remove = Button("取出");
        private readonly Button capture = Button("称重登记");
        private readonly Button finish = Button("完成装箱");
        private readonly Button tare = Button("去皮");
        private readonly Button device = Button("连接电子秤");
        private readonly Timer sampler = new Timer { Interval = 200 };
        private SerialPort port;
        private string buffer = "";
        private decimal? reading;
        private decimal? baseline;
        private DateTime lastSample;
        private PackingBox currentBox;
        private bool updating;

        internal MainForm(PackingState state)
        {
            this.state = state;
            Text = "螃蟹装箱计数系统";
            Font = new Font("Microsoft YaHei", 9);
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(930, 550);
            ClientSize = new Size(1210, 675);
            BackColor = Color.FromArgb(239, 245, 251);

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 4 };
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 45));

            var import = Button("导入配货单");
            var top = Bar(import, completed, device, tare, weight);
            root.Controls.Add(top, 0, 0);
            var header = new Label { Text = "螃蟹装箱计数系统", AutoSize = true, Font = new Font(Font.FontFamily, 16, FontStyle.Bold) };
            var headings = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
            headings.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 320));
            headings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            headings.Controls.Add(header, 0, 0);
            headings.Controls.Add(title, 1, 0);
            root.Controls.Add(headings, 0, 1);

            var columns = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1 };
            columns.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 320));
            columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
            columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
            columns.Controls.Add(Panel("箱任务", boxes), 0, 0);
            columns.Controls.Add(Panel("配货规格", items), 1, 0);
            columns.Controls.Add(Panel("装箱流水", ledger), 2, 0);
            root.Controls.Add(columns, 0, 2);
            root.Controls.Add(Bar(new Label { Text = "变动只数", AutoSize = true }, quantity, add, remove,
                capture, progressLabel, progress, finish, status), 0, 3);
            Controls.Add(root);
            boxes.Columns[1].FillWeight = 160;
            items.Columns[0].FillWeight = 220;
            ledger.Columns[0].FillWeight = 160;

            import.Click += delegate { Guard(Import); };
            completed.CheckedChanged += delegate { RenderBoxes(); };
            boxes.SelectionChanged += delegate { if (!updating) RenderItems(null); };
            items.SelectionChanged += delegate { if (!updating) RenderLedger(); };
            add.Click += delegate { Guard(delegate { Record(1, false); }); };
            remove.Click += delegate { Guard(delegate { Record(-1, false); }); };
            capture.Click += delegate { Guard(delegate { Record(0, true); }); };
            finish.Click += delegate { Guard(Finish); };
            device.Click += delegate { Guard(Connect); };
            tare.Click += delegate { baseline = reading; ShowScale(); };
            sampler.Tick += delegate { PollScale(); };
            sampler.Start();
            RenderBoxes();
        }

        private static FlowLayoutPanel Bar(params Control[] controls)
        {
            var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            foreach (var control in controls)
            {
                control.Margin = new Padding(4, control is Button ? 4 : 10, 4, 4);
                bar.Controls.Add(control);
            }
            return bar;
        }

        private static GroupBox Panel(string title, Control content)
        {
            var panel = new GroupBox { Text = title, Dock = DockStyle.Fill, Padding = new Padding(7), BackColor = Color.White };
            panel.Controls.Add(content);
            return panel;
        }

        private static Button Button(string text)
        {
            return new Button { Text = text, AutoSize = true, Height = 32, MinimumSize = new Size(66, 30) };
        }

        private static DataGridView Grid(params string[] headers)
        {
            var grid = new DataGridView
            {
                Dock = DockStyle.Fill, ReadOnly = true, MultiSelect = false, RowHeadersVisible = false,
                AllowUserToAddRows = false, AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false, BackgroundColor = Color.White,
                BorderStyle = BorderStyle.None, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect
            };
            grid.RowTemplate.Height = 32;
            foreach (var header in headers)
            {
                var column = new DataGridViewTextBoxColumn
                {
                    HeaderText = header, SortMode = DataGridViewColumnSortMode.NotSortable
                };
                grid.Columns.Add(column);
            }
            return grid;
        }

        private static object Selected(DataGridView grid)
        {
            return grid.CurrentRow == null ? null : grid.CurrentRow.Tag;
        }

        private void RenderBoxes()
        {
            var previous = currentBox;
            var previousItem = Selected(items) as PackingItem;
            updating = true;
            try
            {
                boxes.Rows.Clear();
                foreach (var box in state.Boxes.Where(entry => entry.Completed.HasValue == completed.Checked))
                {
                    var row = boxes.Rows[boxes.Rows.Add(box.Label, box.Store, box.Actual + " / " + box.Target)];
                    row.Tag = box;
                    if (box == previous)
                        boxes.CurrentCell = row.Cells[0];
                }
                if (boxes.CurrentCell == null && boxes.Rows.Count > 0)
                    boxes.CurrentCell = boxes.Rows[0].Cells[0];
            }
            finally { updating = false; }
            RenderItems(previousItem);
        }

        private void RenderItems(PackingItem selected)
        {
            var box = Selected(boxes) as PackingBox;
            if (box != currentBox)
                baseline = null;
            currentBox = box;
            title.Text = box == null ? "导入配货单后选择箱任务" : "箱号 " + box.Label + "   ·   " + box.Order + "   ·   " + box.Store;
            updating = true;
            try
            {
                items.Rows.Clear();
                if (box != null)
                    foreach (var item in box.Items)
                    {
                        var row = items.Rows[items.Rows.Add(item.Product, item.Actual + " / " + item.Target)];
                        row.Tag = item;
                        if (item == selected)
                            items.CurrentCell = row.Cells[0];
                    }
                if (items.CurrentCell == null && items.Rows.Count > 0)
                    items.CurrentCell = items.Rows[0].Cells[0];
            }
            finally { updating = false; }
            RenderLedger();
        }

        private void RenderLedger()
        {
            var item = Selected(items) as PackingItem;
            ledger.Rows.Clear();
            if (item != null)
                foreach (var entry in item.Ledger.AsEnumerable().Reverse().Take(200))
                    ledger.Rows.Add(entry.Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
                        (entry.Delta > 0 ? "放入" : "取出") + (entry.Grams.HasValue ? " · 称重" : " · 手工"),
                        entry.Delta.ToString("+0;-0"), entry.Grams.HasValue ? entry.Grams.Value.ToString("0.00") + " g" : "—");
            var target = currentBox == null ? 0 : currentBox.Target;
            var actual = currentBox == null ? 0 : currentBox.Actual;
            progress.Value = target == 0 ? 0 : (int)(actual * 1000 / target);
            progressLabel.Text = actual + " / " + target + " 只";
            add.Enabled = remove.Enabled = quantity.Enabled = item != null && !currentBox.Completed.HasValue;
            finish.Enabled = currentBox != null && !currentBox.Completed.HasValue && actual == target;
            ShowScale();
        }

        private void Import()
        {
            using (var file = new OpenFileDialog { Filter = "配货单 (*.xlsx;*.xls;*.csv)|*.xlsx;*.xls;*.csv" })
            {
                if (file.ShowDialog(this) != DialogResult.OK)
                    return;
                var batch = DispatchImport.Read(file.FileName);
                using (var preview = new Form
                {
                    Text = Path.GetFileName(file.FileName) + " — 导入预览", StartPosition = FormStartPosition.CenterParent,
                    ClientSize = new Size(960, 435), Font = Font, MinimizeBox = false
                })
                {
                    var table = Grid("订单编号 / 批次", "门店", "箱号", "商品", "配货数量");
                    table.Columns[3].FillWeight = 255;
                    foreach (var box in batch.Boxes)
                        foreach (var item in box.Items)
                            table.Rows.Add(box.Order, box.Store, box.Label, item.Product, item.Target);
                    var summary = new Label
                    {
                        AutoSize = true, Text = String.Format("{0} 箱 / {1} 只", batch.Boxes.Count, batch.Boxes.Sum(box => box.Target))
                    };
                    var accept = Button("确定导入");
                    accept.DialogResult = DialogResult.OK;
                    var cancel = Button("取消");
                    cancel.DialogResult = DialogResult.Cancel;
                    var actions = Bar(summary, accept, cancel);
                    actions.Dock = DockStyle.Bottom;
                    actions.Height = 40;
                    preview.Controls.Add(table);
                    preview.Controls.Add(actions);
                    preview.AcceptButton = accept;
                    preview.CancelButton = cancel;
                    if (preview.ShowDialog(this) != DialogResult.OK)
                        return;
                }
                status.Text = state.Import(batch) ? "已导入 " + batch.Boxes.Count + " 箱" : "此配货单已导入";
                completed.Checked = false;
                RenderBoxes();
            }
        }

        private void Record(int direction, bool useScale)
        {
            var item = Selected(items) as PackingItem;
            if (currentBox == null || item == null)
                return;
            decimal? grams = null;
            if (useScale)
            {
                if (!ScaleOnline || !baseline.HasValue)
                    throw new InvalidOperationException("请连接电子秤并对当前箱去皮。");
                grams = Math.Round(reading.Value - baseline.Value, 2);
                direction = Math.Sign(grams.Value);
                if (direction == 0)
                    throw new InvalidOperationException("未检测到重量变化。");
            }
            state.Count(currentBox, item, (int)quantity.Value * direction, grams);
            baseline = useScale ? reading : null;
            status.Text = "已登记";
            RenderBoxes();
        }

        private void Finish()
        {
            state.Complete(currentBox);
            status.Text = "已完成装箱";
            completed.Checked = true;
        }

        private void Connect()
        {
            if (port != null)
            {
                Disconnect();
                return;
            }
            using (var dialog = new DeviceDialog())
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;
                var connection = new SerialPort(dialog.PortName, dialog.BaudRate, Parity.None, 8, StopBits.One);
                try { connection.Open(); }
                catch { connection.Dispose(); throw; }
                port = connection;
                device.Text = "断开电子秤";
                ShowScale();
            }
        }

        private bool ScaleOnline
        {
            get { return reading.HasValue && DateTime.UtcNow - lastSample < TimeSpan.FromSeconds(3); }
        }

        private void PollScale()
        {
            if (port == null)
                return;
            try
            {
                if (!port.IsOpen)
                {
                    Disconnect();
                    return;
                }
                buffer += port.ReadExisting();
                var parts = buffer.Split('\r', '\n');
                buffer = parts.Last();
                if (buffer.Length > 128)
                    buffer = "";
                foreach (var part in parts.Take(parts.Length - 1))
                {
                    decimal sample;
                    if (Decimal.TryParse(part.Trim().TrimEnd('g', 'G').Trim(),
                        NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture, out sample) && sample >= -10000000 && sample <= 10000000)
                    {
                        reading = sample;
                        lastSample = DateTime.UtcNow;
                    }
                }
                ShowScale();
            }
            catch (Exception error)
            {
                Disconnect();
                status.Text = "电子秤断开：" + error.Message;
            }
        }

        private void ShowScale()
        {
            var online = ScaleOnline;
            weight.Text = online ? "实时重量  " + (reading.Value - (baseline ?? 0)).ToString("0.00") + " g"
                : port == null ? "电子秤未连接" : "等待称重数据";
            tare.Enabled = add.Enabled && online;
            capture.Enabled = tare.Enabled && baseline.HasValue;
        }

        private void Disconnect()
        {
            var connection = port;
            port = null;
            reading = baseline = null;
            buffer = "";
            device.Text = "连接电子秤";
            if (connection != null)
                try { connection.Dispose(); }
                catch (IOException) { }
                catch (InvalidOperationException) { }
            ShowScale();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            sampler.Dispose();
            Disconnect();
            base.OnFormClosed(e);
        }

        private void Guard(Action action)
        {
            try { action(); }
            catch (Exception error)
            {
                MessageBox.Show(this, error.Message, "操作未完成", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}
