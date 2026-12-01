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
        private readonly FlowLayoutPanel tasks = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
            AutoScroll = true, Padding = new Padding(9, 8, 8, 0), BackColor = ConsoleUi.Canvas
        };
        private readonly FlowLayoutPanel specs = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, WrapContents = false, AutoScroll = true, Padding = new Padding(10, 7, 8, 0)
        };
        private readonly DataGridView ledger = ConsoleUi.Grid("计数序号", "记录时间", "操作动作", "变动只数", "重量变动", "累计重量");
        private readonly Button pendingTab = ConsoleUi.Button("待作业");
        private readonly Button doneTab = ConsoleUi.Button("已完成");
        private readonly Label batchTitle = ConsoleUi.Label("");
        private readonly Label specsHelp = ConsoleUi.Label("", ConsoleUi.Muted);
        private readonly Label ledgerTitle = ConsoleUi.Label("", ConsoleUi.Green, true);
        private readonly Label totals = ConsoleUi.Label("");
        private readonly Label progressTitle = ConsoleUi.Label("", ConsoleUi.Ink, true);
        private readonly Label progressLabel = ConsoleUi.Label("", ConsoleUi.Blue, true);
        private readonly Label status = ConsoleUi.Label("", ConsoleUi.Muted);
        private readonly Label scaleChip = ConsoleUi.Label("电子秤  ·  未连接", ConsoleUi.Muted, true);
        private readonly Label sampleStatus = ConsoleUi.Label("等待电子秤数据", ConsoleUi.Muted);
        private readonly Label stableStatus = ConsoleUi.Label("", ConsoleUi.Muted);
        private readonly Label weight = ConsoleUi.Label("— g", ConsoleUi.Blue, true);
        private readonly ConsoleProgress progress = new ConsoleProgress();
        private readonly NumericUpDown quantity = new NumericUpDown { Minimum = 1, Maximum = 999999, Value = 1, Width = 70 };
        private readonly Button add = ConsoleUi.Button("放入");
        private readonly Button remove = ConsoleUi.Button("取出");
        private readonly Button capture = ConsoleUi.Button("称重登记");
        private readonly Button finish = ConsoleUi.Button("完成装箱");
        private readonly Button tare = ConsoleUi.Button("去皮");
        private readonly CheckBox automatic = new CheckBox { Text = "自动计数", Width = 100, Height = 30 };
        private readonly Timer sampler = new Timer();
        private readonly ScaleReading scale = new ScaleReading();
        private DeviceSettings settings = new DeviceSettings();
        private SerialPort port;
        private string buffer = "";
        private decimal? baseline;
        private PackingBox currentBox;
        private PackingItem currentItem;
        private ProductSpec currentSpec;
        private bool showingCompleted;

        internal MainForm(PackingState state)
        {
            this.state = state;
            Text = "螃蟹装箱计数系统";
            Font = new Font("Microsoft YaHei", 9);
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(1000, 620);
            ClientSize = new Size(1280, 820);
            BackColor = ConsoleUi.Canvas;
            AutoScaleMode = AutoScaleMode.Font;

            var shell = ConsoleUi.Table(1, 3);
            shell.Padding = new Padding(11, 0, 11, 10);
            shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));
            shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 78));
            shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            shell.Controls.Add(BuildHeader(), 0, 0);
            shell.Controls.Add(BuildScaleBar(), 0, 1);

            var workspace = ConsoleUi.Table(2, 1);
            workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 355));
            workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            workspace.Controls.Add(BuildTasks(), 0, 0);
            workspace.Controls.Add(BuildWorkbench(), 1, 0);
            shell.Controls.Add(workspace, 0, 2);
            Controls.Add(shell);

            pendingTab.Click += delegate { ShowTasks(false); };
            doneTab.Click += delegate { ShowTasks(true); };
            tasks.SizeChanged += delegate { SizeTaskCards(); };
            specs.SizeChanged += delegate { SizeSpecCards(); };
            add.Click += delegate { Guard(delegate { Record(1, false); }); };
            remove.Click += delegate { Guard(delegate { Record(-1, false); }); };
            capture.Click += delegate { Guard(delegate { Record(0, true); }); };
            finish.Click += delegate { Guard(Finish); };
            tare.Click += delegate { Guard(Tare); };
            automatic.CheckedChanged += delegate
            {
                if (!automatic.Checked)
                    return;
                if (!scale.Stable || !baseline.HasValue || currentSpec == null || !currentSpec.HasRange
                    || Math.Abs(scale.Value - baseline.Value) > scale.Tolerance)
                {
                    automatic.Checked = false;
                    status.Text = "启用前请选择有重量标准的规格，在秤重稳定后重新去皮。";
                }
                else
                    status.Text = "自动计数已启用 · 放入或取出后等重量稳定";
            };
            sampler.Tick += delegate { PollScale(); };
            Shown += delegate
            {
                try
                {
                    var saved = DeviceSettings.Read();
                    ApplySettings(saved, false);
                }
                catch (Exception error) { status.Text = "电子秤未连接：" + error.Message; }
            };
            Render();
        }

        private Control BuildHeader()
        {
            var header = ConsoleUi.Table(6, 1);
            header.Margin = new Padding(0, 0, 0, 8);
            header.BackColor = Color.White;
            foreach (var width in new[] { 330, 158, 158, 158, 111 })
                header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var brand = ConsoleUi.Table(2, 2);
            brand.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 53));
            brand.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            brand.RowStyles.Add(new RowStyle(SizeType.Percent, 57));
            brand.RowStyles.Add(new RowStyle(SizeType.Percent, 43));
            var icon = ConsoleUi.Label("▤", Color.White, true);
            icon.BackColor = ConsoleUi.Blue;
            icon.Font = new Font(SystemFonts.MessageBoxFont.FontFamily, 19, FontStyle.Bold);
            icon.Margin = new Padding(8, 6, 6, 6);
            icon.TextAlign = ContentAlignment.MiddleCenter;
            brand.Controls.Add(icon, 0, 0);
            brand.SetRowSpan(icon, 2);
            var headline = ConsoleUi.Label("螃蟹装箱计数系统", ConsoleUi.Ink, true);
            headline.Font = new Font(Font.FontFamily, 15, FontStyle.Bold);
            brand.Controls.Add(headline, 1, 0);
            brand.Controls.Add(ConsoleUi.Label("工业上位机装箱控制台", ConsoleUi.Muted), 1, 1);
            header.Controls.Add(brand, 0, 0);

            var cameraOne = ConsoleUi.Label("工业相机 1  ·  未接入", ConsoleUi.Muted);
            var cameraTwo = ConsoleUi.Label("工业相机 2  ·  未接入", ConsoleUi.Muted);
            foreach (var chip in new[] { scaleChip, cameraOne, cameraTwo })
            {
                chip.BackColor = ConsoleUi.Tint;
                chip.Margin = new Padding(3, 10, 3, 10);
                chip.Padding = new Padding(7, 0, 3, 0);
            }
            header.Controls.Add(scaleChip, 1, 0);
            header.Controls.Add(cameraOne, 2, 0);
            header.Controls.Add(cameraTwo, 3, 0);
            var hardware = ConsoleUi.Button("⚙  硬件配置");
            hardware.Width = 105;
            hardware.Anchor = AnchorStyles.None;
            hardware.Click += delegate { Guard(Configure); };
            header.Controls.Add(hardware, 4, 0);
            return header;
        }

        private Control BuildScaleBar()
        {
            var layout = ConsoleUi.Table(5, 1);
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (var width in new[] { 110, 100, 145, 95 })
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width));
            sampleStatus.Padding = new Padding(6, 0, 0, 0);
            layout.Controls.Add(sampleStatus, 0, 0);
            layout.Controls.Add(ConsoleUi.Label("实时称重", ConsoleUi.Ink, true), 1, 0);
            layout.Controls.Add(stableStatus, 2, 0);
            weight.TextAlign = ContentAlignment.MiddleCenter;
            weight.Font = new Font(Font.FontFamily, 23, FontStyle.Bold);
            layout.Controls.Add(weight, 3, 0);
            tare.Anchor = AnchorStyles.None;
            tare.Width = 83;
            layout.Controls.Add(tare, 4, 0);
            return Surface(layout, new Padding(0, 2, 0, 10), new Padding(10, 3, 10, 3));
        }

        private Control BuildTasks()
        {
            var layout = ConsoleUi.Table(1, 4);
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));

            var heading = ConsoleUi.Table(2, 1);
            heading.Padding = new Padding(9, 0, 7, 0);
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 114));
            heading.Controls.Add(ConsoleUi.Label("▣  配货单任务列表", ConsoleUi.Ink, true), 0, 0);
            var import = ConsoleUi.Button("＋ 导入配货单");
            ConsoleUi.Accent(import, ConsoleUi.Blue);
            import.Dock = DockStyle.Fill;
            import.Margin = new Padding(0, 5, 0, 5);
            import.Click += delegate { Guard(Import); };
            heading.Controls.Add(import, 1, 0);
            layout.Controls.Add(heading, 0, 0);

            var tabs = ConsoleUi.Table(2, 1);
            tabs.Padding = new Padding(8, 0, 8, 0);
            tabs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            tabs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            pendingTab.Dock = doneTab.Dock = DockStyle.Fill;
            tabs.Controls.Add(pendingTab, 0, 0);
            tabs.Controls.Add(doneTab, 1, 0);
            layout.Controls.Add(tabs, 0, 1);
            layout.Controls.Add(tasks, 0, 2);
            totals.BackColor = ConsoleUi.Tint;
            totals.Padding = new Padding(8, 0, 0, 0);
            layout.Controls.Add(totals, 0, 3);
            return Surface(layout, new Padding(0, 0, 4, 0), new Padding(1));
        }

        private Control BuildWorkbench()
        {
            var layout = ConsoleUi.Table(1, 6);
            foreach (int height in new[] { 43, 102, 35 })
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 57));

            var batch = ConsoleUi.Table(2, 1);
            batch.Padding = new Padding(8, 0, 8, 0);
            batch.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54));
            batch.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));
            batchTitle.BackColor = ConsoleUi.Blue;
            batchTitle.ForeColor = Color.White;
            batchTitle.Padding = new Padding(9, 0, 6, 0);
            batchTitle.Margin = new Padding(3, 7, 8, 7);
            batch.Controls.Add(batchTitle, 0, 0);
            batch.Controls.Add(specsHelp, 1, 0);
            layout.Controls.Add(batch, 0, 0);
            specs.BackColor = ConsoleUi.Canvas;
            layout.Controls.Add(specs, 0, 1);

            ledgerTitle.BackColor = ConsoleUi.Mint;
            ledgerTitle.Padding = new Padding(9, 0, 6, 0);
            ledgerTitle.Margin = Padding.Empty;
            layout.Controls.Add(ledgerTitle, 0, 2);
            ledger.Margin = Padding.Empty;
            layout.Controls.Add(ledger, 0, 3);

            var countBar = ConsoleUi.Table(2, 1);
            countBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 464));
            countBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var countLabel = new Label { Text = "变动只数", ForeColor = ConsoleUi.Muted, Width = 57, Height = 33, TextAlign = ContentAlignment.MiddleLeft };
            quantity.Margin = new Padding(1, 9, 3, 2);
            add.Width = remove.Width = 55;
            capture.Width = 76;
            countBar.Controls.Add(ConsoleUi.Flow(countLabel, quantity, add, remove, capture, automatic), 0, 0);
            countBar.Controls.Add(status, 1, 0);
            status.MouseEnter += delegate { tips.SetToolTip(status, status.Text); };
            layout.Controls.Add(countBar, 0, 4);

            var footer = ConsoleUi.Table(3, 1);
            footer.BackColor = ConsoleUi.Tint;
            footer.Padding = new Padding(8, 3, 8, 3);
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 41));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 59));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 127));
            footer.Controls.Add(progressTitle, 0, 0);
            var meter = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 0, 10, 7) };
            meter.Controls.Add(progressLabel);
            meter.Controls.Add(progress);
            footer.Controls.Add(meter, 1, 0);
            finish.Anchor = AnchorStyles.None;
            finish.Width = 114;
            finish.Height = 37;
            ConsoleUi.Accent(finish, ConsoleUi.Green);
            footer.Controls.Add(finish, 2, 0);
            layout.Controls.Add(footer, 0, 5);
            return Surface(layout, new Padding(0), new Padding(1));
        }

        private static ConsoleCard Surface(Control child, Padding margin, Padding padding)
        {
            var outer = new ConsoleCard { Dock = DockStyle.Fill, Margin = margin, Padding = padding };
            outer.Controls.Add(child);
            return outer;
        }

        private readonly ToolTip tips = new ToolTip();

        private void ShowTasks(bool onlyComplete)
        {
            showingCompleted = onlyComplete;
            Render();
        }

        private void Render()
        {
            tasks.SuspendLayout();
            var visible = state.Boxes.Where(box => box.Completed.HasValue == showingCompleted).ToArray();
            if (!visible.Contains(currentBox))
                Choose(visible.FirstOrDefault(), null);
            ReplaceCards(tasks);
            foreach (var box in visible)
                tasks.Controls.Add(TaskCard(box));
            if (visible.Length == 0)
            {
                var empty = ConsoleUi.Label(showingCompleted ? "暂无已完成箱任务" : "暂无待作业任务，请导入配货单", ConsoleUi.Muted);
                empty.Dock = DockStyle.None;
                empty.Height = 42;
                tasks.Controls.Add(empty);
            }
            SizeTaskCards();
            tasks.ResumeLayout();
            var completed = state.Boxes.Count(box => box.Completed.HasValue);
            StyleTab(pendingTab, "待作业 (" + (state.Boxes.Count() - completed) + ")", !showingCompleted);
            StyleTab(doneTab, "已完成 (" + completed + ")", showingCompleted);
            totals.Text = String.Format("总配货任务  {0} 箱 / {1} 只", state.Boxes.Count(), state.Boxes.Sum(box => box.Target));
            RenderWork();
        }

        private static void StyleTab(Button button, string title, bool active)
        {
            button.Text = title;
            if (active)
                ConsoleUi.Accent(button, ConsoleUi.Blue);
            else
            {
                button.BackColor = ConsoleUi.Tint;
                button.ForeColor = ConsoleUi.Ink;
                button.FlatAppearance.BorderColor = ConsoleUi.Line;
            }
        }

        private static void ReplaceCards(FlowLayoutPanel panel)
        {
            while (panel.Controls.Count > 0)
                panel.Controls[0].Dispose();
        }

        private void SizeTaskCards()
        {
            foreach (Control card in tasks.Controls)
                card.Width = Math.Max(200, tasks.ClientSize.Width - tasks.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth - 3);
        }

        private void SizeSpecCards()
        {
            var count = specs.Controls.Count;
            if (count == 0)
                return;
            var width = (specs.ClientSize.Width - specs.Padding.Horizontal) / Math.Min(count, 3) - 8;
            foreach (Control card in specs.Controls)
                card.Width = Math.Max(185, width);
        }

        private Control TaskCard(PackingBox box)
        {
            var active = box == currentBox;
            var parts = box.Items.Take(5).ToArray();
            var card = new ConsoleCard
            {
                Padding = new Padding(10, 5, 10, 5), Margin = new Padding(0, 0, 0, 8),
                Height = 117 + 25 * parts.Length + (box.Items.Count > parts.Length ? 25 : 0),
                Outline = active ? ConsoleUi.Blue : ConsoleUi.Line
            };
            var layout = ConsoleUi.Table(1, 4 + parts.Length + (box.Items.Count > parts.Length ? 1 : 0));
            foreach (var size in new[] { 32, 24, 25 })
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, size));
            for (var index = 0; index < parts.Length + (box.Items.Count > parts.Length ? 1 : 0); index++)
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
            var top = ConsoleUi.Table(2, 1);
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 63));
            var heading = ConsoleUi.Label("箱号 " + box.Label + "  ·  " + box.Store, active ? ConsoleUi.Blue : ConsoleUi.Ink, true);
            top.Controls.Add(heading, 0, 0);
            var mark = ConsoleUi.Label(box.Completed.HasValue ? "已完成" : active || box.Actual > 0 ? "作业中" : "待装箱",
                box.Completed.HasValue || active ? ConsoleUi.Green : ConsoleUi.Muted, true);
            mark.BackColor = active ? ConsoleUi.Mint : ConsoleUi.Tint;
            mark.TextAlign = ContentAlignment.MiddleCenter;
            top.Controls.Add(mark, 1, 0);
            layout.Controls.Add(top, 0, 0);
            var order = ConsoleUi.Label(box.Order.StartsWith("配货批次 ", StringComparison.Ordinal) ? box.Order : "订单编号  " + box.Order, ConsoleUi.Blue);
            order.BackColor = ConsoleUi.Tint;
            order.Padding = new Padding(5, 0, 0, 0);
            layout.Controls.Add(order, 0, 1);
            layout.Controls.Add(ConsoleUi.Label(String.Format("{0}  {1} 种                       目标总计  {2} 只",
                box.Items.Count == 1 ? "单一规格" : "混装规格", box.Items.Count, box.Target), ConsoleUi.Muted), 0, 2);
            var row = 3;
            foreach (var part in parts)
            {
                var spec = ProductSpec.From(part.Product);
                var pair = ConsoleUi.Table(2, 1);
                pair.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                pair.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 72));
                pair.Controls.Add(ConsoleUi.Label("●  " + spec.ShortName, SpecColor(spec)), 0, 0);
                var count = ConsoleUi.Label(part.Target + " 只");
                count.TextAlign = ContentAlignment.MiddleRight;
                pair.Controls.Add(count, 1, 0);
                layout.Controls.Add(pair, 0, row++);
            }
            if (box.Items.Count > parts.Length)
                layout.Controls.Add(ConsoleUi.Label("另有 " + (box.Items.Count - parts.Length) + " 种规格，请查看右侧"), 0, row++);
            layout.Controls.Add(ConsoleUi.Label(String.Format("已装  {0}/{1} 只  ({2}){3}",
                box.Actual, box.Target, Percent(box.Actual, box.Target), active ? "     当前作业 →" : ""), ConsoleUi.Muted), 0, row);
            card.Controls.Add(layout);
            MakeSelectable(card, "箱号 " + box.Label + " " + box.Store, delegate
            {
                if (box != currentBox)
                {
                    Choose(box, null);
                    Render();
                }
            });
            return card;
        }

        private void RenderWork()
        {
            specs.SuspendLayout();
            ReplaceCards(specs);
            batchTitle.Text = currentBox == null ? "▤  配货单号　—"
                : (currentBox.Order.StartsWith("配货批次 ", StringComparison.Ordinal) ? "▤  " : "▤  配货单号  ") + currentBox.Order;
            specsHelp.Text = currentBox == null ? "导入后选择箱任务" : "点击规格卡切换装箱流水　·　共 " + currentBox.Items.Count + " 规格";
            if (currentBox != null)
                foreach (var item in currentBox.Items)
                    specs.Controls.Add(SpecCard(item));
            SizeSpecCards();
            specs.ResumeLayout();
            RenderLedger();
        }

        private Control SpecCard(PackingItem item)
        {
            var spec = ProductSpec.From(item.Product);
            var active = item == currentItem;
            var color = SpecColor(spec);
            var card = new ConsoleCard
            {
                Height = 73, Margin = new Padding(0, active ? 2 : 7, 8, 0),
                Padding = new Padding(7, 2, 7, 2),
                Outline = active ? color : ConsoleUi.Line,
                BackColor = active ? (color == ConsoleUi.Green ? ConsoleUi.Mint : ConsoleUi.Tint) : Color.White
            };
            var layout = ConsoleUi.Table(3, 2);
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 43));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 85));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 52));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 48));
            var rope = ConsoleUi.Label(spec.Rope.Length == 0 ? "规格" : spec.Rope, color, true);
            rope.TextAlign = ContentAlignment.MiddleCenter;
            rope.BackColor = color == ConsoleUi.Red ? ConsoleUi.Rose : color == ConsoleUi.Green ? ConsoleUi.Mint : ConsoleUi.Tint;
            rope.Margin = new Padding(0, 14, 3, 14);
            layout.Controls.Add(rope, 0, 0);
            layout.SetRowSpan(rope, 2);
            var name = ConsoleUi.Label(spec.RuleName + " · " + spec.Name, active ? color : ConsoleUi.Ink, true);
            layout.Controls.Add(name, 1, 0);
            tips.SetToolTip(name, item.Product);
            name.Disposed += delegate { tips.SetToolTip(name, null); };
            layout.Controls.Add(ConsoleUi.Label(spec.HasRange
                ? String.Format("标准  {0:0.##}–{1:0.##} g", spec.Minimum, spec.Maximum) : "重量标准未填写", ConsoleUi.Muted), 1, 1);
            var count = ConsoleUi.Label(item.Actual + " / " + item.Target + " 只", active ? color : ConsoleUi.Ink, true);
            count.TextAlign = ContentAlignment.MiddleRight;
            layout.Controls.Add(count, 2, 0);
            var left = item.Target - item.Actual;
            var mark = ConsoleUi.Label(left == 0 ? "✓ 已装齐" : item.Actual == 0 ? "待装箱" : "还差 " + left + " 只",
                left == 0 || active ? ConsoleUi.Green : ConsoleUi.Muted);
            mark.TextAlign = ContentAlignment.MiddleRight;
            layout.Controls.Add(mark, 2, 1);
            card.Controls.Add(layout);
            MakeSelectable(card, item.Product, delegate
            {
                if (currentItem != item)
                {
                    Choose(currentBox, item);
                    RenderWork();
                    specs.ScrollControlIntoView(specs.Controls[currentBox.Items.IndexOf(item)]);
                }
            });
            return card;
        }

        private static Color SpecColor(ProductSpec spec)
        {
            return spec.Rope == "绿绳" ? ConsoleUi.Green : spec.Rope == "红绳" ? ConsoleUi.Red : ConsoleUi.Blue;
        }

        private static void MakeSelectable(Control card, string name, Action action)
        {
            card.TabStop = true;
            card.AccessibleRole = AccessibleRole.PushButton;
            card.AccessibleName = name;
            card.KeyDown += delegate(object sender, KeyEventArgs key)
            {
                if (key.KeyCode == Keys.Enter || key.KeyCode == Keys.Space)
                {
                    key.Handled = key.SuppressKeyPress = true;
                    action();
                }
            };
            BindClick(card, action);
        }

        private static void BindClick(Control parent, Action action)
        {
            parent.Cursor = Cursors.Hand;
            parent.Click += delegate { action(); };
            foreach (Control child in parent.Controls)
                BindClick(child, action);
        }

        private void Choose(PackingBox box, PackingItem item)
        {
            item = item ?? (box == null ? null : box.Items.FirstOrDefault());
            if (currentBox != box || currentItem != item)
            {
                automatic.Checked = false;
                baseline = null;
            }
            currentBox = box;
            currentItem = item;
            currentSpec = item == null ? null : ProductSpec.From(item.Product);
        }

        private void RenderLedger()
        {
            ledger.Rows.Clear();
            ledgerTitle.Text = currentItem == null ? "●  当前取放螃蟹装箱流水　·　请选择规格"
                : String.Format("●  当前取放螃蟹装箱流水　　{0} · {1}  （已装 {2}/{3} 只）",
                    currentSpec.RuleName, currentSpec.ShortName, currentItem.Actual, currentItem.Target);
            if (currentItem != null)
            {
                int runningCount = currentItem.Actual;
                decimal runningWeight = currentItem.Ledger.Sum(entry => entry.Grams ?? 0);
                foreach (var entry in currentItem.Ledger.AsEnumerable().Reverse().Take(200))
                {
                    var first = runningCount - entry.Delta + 1;
                    var index = entry.Delta < 0 ? "调整纠错" : entry.Delta == 1
                        ? "第 " + runningCount + " 只" : String.Format("第 {0}–{1} 只", first, runningCount);
                    var row = ledger.Rows[ledger.Rows.Add(index, entry.Time.ToLocalTime().ToString("HH:mm:ss"),
                        entry.Delta > 0 ? "+ 放入装箱" : "− 取出螃蟹", entry.Delta.ToString("+0;-0") + " 只",
                        entry.Grams.HasValue ? entry.Grams.Value.ToString("+0.0#;-0.0#") + " g" : "—",
                        entry.Grams.HasValue ? runningWeight.ToString("0.0#") + " g" : "—")];
                    row.Cells[5].ToolTipText = "累计重量为该规格已登记称重的净重量，手工件数不计入重量。";
                    row.Cells[2].Style.ForeColor = row.Cells[3].Style.ForeColor = entry.Delta < 0 ? ConsoleUi.Red : ConsoleUi.Green;
                    if (entry.Delta < 0)
                        row.DefaultCellStyle.BackColor = ConsoleUi.Rose;
                    runningCount -= entry.Delta;
                    runningWeight -= entry.Grams ?? 0;
                }
                ledger.ClearSelection();
            }
            var active = currentBox != null && !currentBox.Completed.HasValue && currentItem != null;
            add.Enabled = remove.Enabled = quantity.Enabled = active;
            var target = currentBox == null ? 0 : currentBox.Target;
            var actual = currentBox == null ? 0 : currentBox.Actual;
            progress.SetProgress(actual, target);
            progressTitle.Text = currentBox == null ? "▣  当前配货作业进度" : "▣  箱号 " + currentBox.Label + "  当前配货作业进度";
            progressLabel.Text = String.Format("当前整箱总进度  {0} / {1} 只       完成率 {2}", actual, target, Percent(actual, target));
            finish.Enabled = active && target > 0 && actual == target;
            ShowScale();
        }

        private static string Percent(long actual, long target)
        {
            return target == 0 ? "0.0%" : (actual / (decimal)target).ToString("0.0%");
        }

        private void Import()
        {
            using (var dialog = new ImportDialog())
            {
                if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Batch == null)
                    return;
                var imported = state.Import(dialog.Batch);
                status.Text = imported ? "已导入 " + dialog.Batch.Boxes.Count + " 箱" : "此配货单已导入";
                if (imported)
                    Choose(dialog.Batch.Boxes[0], null);
                ShowTasks(false);
            }
        }

        private void Record(int direction, bool useScale)
        {
            if (currentItem == null || currentBox.Completed.HasValue)
                return;
            decimal? grams = null;
            if (useScale)
            {
                if (!scale.Stable || !baseline.HasValue)
                    throw new InvalidOperationException("请先去皮，并在重量稳定后登记。");
                grams = Math.Round(scale.Value - baseline.Value, 2);
                if (Math.Abs(grams.Value) <= scale.Tolerance)
                    throw new InvalidOperationException("未检测到有效重量变化。");
                direction = Math.Sign(grams.Value);
            }
            state.Count(currentBox, currentItem, (int)quantity.Value * direction, grams);
            if (!useScale)
                automatic.Checked = false;
            baseline = useScale ? (decimal?)scale.Value : null;
            status.Text = "已登记";
            RefreshCounts();
        }

        private void RefreshCounts()
        {
            var position = new Point(-tasks.AutoScrollPosition.X, -tasks.AutoScrollPosition.Y);
            var specPosition = new Point(-specs.AutoScrollPosition.X, -specs.AutoScrollPosition.Y);
            Render();
            tasks.AutoScrollPosition = position;
            specs.AutoScrollPosition = specPosition;
        }

        private void Finish()
        {
            state.Complete(currentBox);
            status.Text = "已完成装箱";
            automatic.Checked = false;
            baseline = null;
            ShowTasks(true);
        }

        private void Configure()
        {
            using (var dialog = new DeviceDialog(settings,
                choice => port != null && settings.Port == choice.Port && settings.Baud == choice.Baud
                    ? (bool?)scale.Online : null, Tare, scale.Stable))
            {
                var area = Screen.FromControl(this).WorkingArea;
                dialog.Location = new Point(Math.Max(area.Left, Math.Min(Right - dialog.Width - 12, area.Right - dialog.Width)),
                    Math.Max(area.Top, Math.Min(Top + 79, area.Bottom - dialog.Height)));
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    ApplySettings(dialog.Settings, true);
                    status.Text = "硬件配置已保存。";
                }
            }
        }

        private void ApplySettings(DeviceSettings next, bool save)
        {
            bool reuse = port != null && port.IsOpen && port.PortName == next.Port && port.BaudRate == next.Baud;
            var previous = settings;
            if (!reuse)
                Disconnect();
            try
            {
                if (!reuse && next.Port.Length > 0)
                    port = next.Open();
                if (save)
                    next.Save();
            }
            catch
            {
                if (!reuse)
                    Disconnect();
                try
                {
                    if (!reuse && previous.Port.Length > 0)
                    {
                        port = previous.Open();
                        sampler.Start();
                    }
                }
                catch { Disconnect(); }
                throw;
            }
            settings = next;
            scale.Tolerance = next.Tolerance;
            scale.Reset();
            baseline = null;
            automatic.Checked = false;
            sampler.Interval = 1000 / next.Frequency;
            if (port != null)
                sampler.Start();
            ShowScale();
        }

        private void Tare()
        {
            if (!scale.Stable)
            {
                status.Text = "等待重量稳定后去皮。";
                return;
            }
            baseline = scale.Value;
            status.Text = "已执行软件去皮。";
            ShowScale();
        }

        private void PollScale()
        {
            try
            {
                if (port == null || !port.IsOpen)
                {
                    Disconnect();
                    return;
                }
                var wasOnline = scale.Online;
                foreach (var value in ScaleProtocol.Read(ref buffer, port.ReadExisting()))
                    scale.Accept(value, DateTime.UtcNow);
                if (!wasOnline)
                {
                    baseline = null;
                    automatic.Checked = false;
                }
                if (automatic.Checked && scale.Stable && baseline.HasValue)
                    AutoRecord();
                ShowScale();
            }
            catch (IOException error) { Disconnect(); status.Text = "电子秤断开：" + error.Message; }
            catch (InvalidOperationException error) { Disconnect(); status.Text = "电子秤断开：" + error.Message; }
            catch (UnauthorizedAccessException error) { Disconnect(); status.Text = "电子秤断开：" + error.Message; }
        }

        private void AutoRecord()
        {
            if (currentItem == null || currentBox.Completed.HasValue)
                return;
            var change = Math.Round(scale.Value - baseline.Value, 2);
            if (Math.Abs(change) <= scale.Tolerance)
                return;
            var delta = currentSpec.InferCount(change, scale.Tolerance);
            if (delta == 0 || (long)currentItem.Actual + delta < 0 || (long)currentItem.Actual + delta > currentItem.Target)
            {
                automatic.Checked = false;
                status.Text = delta == 0 ? "件数无法唯一判定，请输入件数并称重登记。"
                    : "推算结果超出本规格范围，请核对后称重登记。";
                return;
            }
            try
            {
                state.Count(currentBox, currentItem, delta, change);
                baseline = scale.Value;
                status.Text = "已自动登记 " + delta.ToString("+0;-0") + " 只";
                RefreshCounts();
            }
            catch (Exception error)
            {
                automatic.Checked = false;
                status.Text = "自动登记失败：" + error.Message;
            }
        }

        private void ShowScale()
        {
            scaleChip.Text = port == null ? "电子秤  ·  未连接" : "电子秤  " + settings.Port + (scale.Online ? "  ·  在线" : "  ·  等待");
            scaleChip.ForeColor = scale.Online ? ConsoleUi.Green : ConsoleUi.Muted;
            scaleChip.BackColor = scale.Online ? ConsoleUi.Mint : ConsoleUi.Tint;
            sampleStatus.Text = port == null ? "○  工业电子秤未连接"
                : "●  工业电子秤联机采集　　读取频率 " + settings.Frequency + " Hz";
            stableStatus.Text = scale.Stable ? "● 称重稳定" : scale.Online ? "○ 重量波动" : "○ 无数据";
            stableStatus.ForeColor = scale.Stable ? ConsoleUi.Green : ConsoleUi.Muted;
            weight.Text = scale.Online ? (scale.Value - (baseline ?? 0)).ToString("0.0#", CultureInfo.CurrentCulture) + " g" : "— g";
            tare.Enabled = scale.Stable;
            capture.Enabled = add.Enabled && scale.Stable && baseline.HasValue;
            automatic.Enabled = capture.Enabled && currentSpec != null && currentSpec.HasRange;
        }

        private void Disconnect()
        {
            sampler.Stop();
            var connection = port;
            port = null;
            buffer = "";
            baseline = null;
            automatic.Checked = false;
            scale.Reset();
            if (connection != null)
                try { connection.Dispose(); }
                catch (IOException) { }
                catch (InvalidOperationException) { }
            ShowScale();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            Disconnect();
            sampler.Dispose();
            ReplaceCards(specs);
            tips.Dispose();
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
