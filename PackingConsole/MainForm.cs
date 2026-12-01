using System;
using System.Drawing;
using System.Collections.Generic;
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
        private readonly FlowLayoutPanel tasks = new ConsoleFlow
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
            AutoScroll = true, Padding = new Padding(9, 8, 8, 0), BackColor = ConsoleUi.Canvas
        };
        private readonly FlowLayoutPanel specs = new ConsoleFlow
        {
            Dock = DockStyle.Fill, WrapContents = false, AutoScroll = true, Padding = new Padding(10, 7, 8, 0)
        };
        private readonly DataGridView ledger = ConsoleUi.Grid(new LedgerGrid(), "计数序号", "记录时间", "操作动作", "变动只数", "重量变动", "累计重量");
        private readonly Button pendingTab = ConsoleUi.Button("待作业");
        private readonly Button doneTab = ConsoleUi.Button("已完成");
        private readonly Label batchTitle = ConsoleUi.Label("");
        private readonly Label specsHelp = ConsoleUi.Label("", ConsoleUi.Muted);
        private readonly Label ledgerTitle = ConsoleUi.Label("", ConsoleUi.Green, true);
        private readonly Label totals = ConsoleUi.Label("");
        private readonly Label progressTitle = ConsoleUi.Label("", ConsoleUi.Ink, true);
        private readonly Label progressLabel = ConsoleUi.Label("", ConsoleUi.Blue, true);
        private readonly Label status = ConsoleUi.Label("", ConsoleUi.Muted);
        private readonly DeviceTag scaleChip = new DeviceTag("电子秤");
        private readonly DeviceTag cameraOne = new DeviceTag("工业相机 1");
        private readonly DeviceTag cameraTwo = new DeviceTag("工业相机 2");
        private readonly Label sampleStatus = new ConsoleBadge { Text = "工业电子秤未连接", ForeColor = ConsoleUi.Blue, BackColor = ConsoleUi.Tint };
        private readonly Label sampleRate = ConsoleUi.Label("", ConsoleUi.Muted);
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
        private readonly Timer cameraTimer = new Timer { Interval = 600 };
        private readonly ScaleReading scale = new ScaleReading();
        private DeviceSettings settings = new DeviceSettings();
        private SerialPort port;
        private string buffer = "";
        private decimal? baseline;
        private PackingBox currentBox;
        private PackingItem currentItem;
        private ProductSpec currentSpec;
        private bool showingCompleted;
        private PackingBox specsBox;
        private PackingItem ledgerItem;
        private int ledgerCount;
        private readonly Dictionary<PackingBox, ConsoleCard> taskCards = new Dictionary<PackingBox, ConsoleCard>();
        private readonly Dictionary<PackingItem, ConsoleCard> specCards = new Dictionary<PackingItem, ConsoleCard>();
        private Label emptyTasks;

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
            cameraTimer.Tick += delegate { cameraTimer.Stop(); RefreshCameraTags(); };
            Shown += delegate
            {
                try
                {
                    var saved = DeviceSettings.Read();
                    ApplySettings(saved, false);
                }
                catch (Exception error) { status.Text = "电子秤未连接：" + error.Message; }
                RefreshCameraTags();
            };
            Render();
        }

        private Control BuildHeader()
        {
            var header = ConsoleUi.Table(6, 1);
            header.Margin = new Padding(0, 0, 0, 8);
            header.BackColor = Color.White;
            foreach (var width in new[] { 330, 167, 167, 167 })
                header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 123));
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

            foreach (var chip in new[] { scaleChip, cameraOne, cameraTwo })
            {
                chip.Text = "未连接";
                chip.ForeColor = ConsoleUi.Muted;
                chip.Margin = new Padding(3, 12, 3, 12);
            }
            header.Controls.Add(scaleChip, 1, 0);
            header.Controls.Add(cameraOne, 2, 0);
            header.Controls.Add(cameraTwo, 3, 0);
            var hardware = ConsoleUi.Button("⚙  硬件配置");
            hardware.Width = 105;
            hardware.Anchor = AnchorStyles.Right;
            hardware.Margin = new Padding(0, 0, 10, 0);
            hardware.Click += delegate { Guard(Configure); };
            header.Controls.Add(hardware, 5, 0);
            return header;
        }

        private Control BuildScaleBar()
        {
            var layout = ConsoleUi.Table(6, 1);
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 187));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (var width in new[] { 103, 98, 139, 95 })
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width));
            sampleStatus.Dock = DockStyle.Fill;
            sampleStatus.Margin = new Padding(11, 12, 4, 12);
            layout.Controls.Add(sampleStatus, 0, 0);
            layout.Controls.Add(sampleRate, 1, 0);
            layout.Controls.Add(ConsoleUi.Label("实时称重", ConsoleUi.Ink, true), 2, 0);
            layout.Controls.Add(stableStatus, 3, 0);
            weight.TextAlign = ContentAlignment.MiddleCenter;
            weight.Font = new Font(Font.FontFamily, 23, FontStyle.Bold);
            layout.Controls.Add(weight, 4, 0);
            tare.Anchor = AnchorStyles.None;
            tare.Width = 83;
            layout.Controls.Add(tare, 5, 0);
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
            batch.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 254));
            batch.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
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
            if (showingCompleted != onlyComplete)
            {
                showingCompleted = onlyComplete;
                Render();
            }
        }

        private void Render()
        {
            var visible = state.Boxes.Where(box => box.Completed.HasValue == showingCompleted).ToArray();
            if (!visible.Contains(currentBox))
                Choose(visible.FirstOrDefault(), null);
            tasks.SuspendLayout();
            try
            {
                var membership = new HashSet<PackingBox>(visible);
                foreach (var box in taskCards.Keys.Where(box => !membership.Contains(box)).ToArray())
                {
                    taskCards[box].Dispose();
                    taskCards.Remove(box);
                }
                foreach (var box in visible)
                {
                    if (!taskCards.ContainsKey(box))
                    {
                        var card = TaskCard(box);
                        taskCards.Add(box, card);
                        tasks.Controls.Add(card);
                    }
                    taskCards[box].UpdateContent();
                }
                if (visible.Length == 0 && emptyTasks == null)
                {
                    emptyTasks = ConsoleUi.Label("", ConsoleUi.Muted);
                    emptyTasks.Dock = DockStyle.None;
                    emptyTasks.Height = 42;
                    tasks.Controls.Add(emptyTasks);
                }
                if (emptyTasks != null)
                {
                    emptyTasks.Visible = visible.Length == 0;
                    emptyTasks.Text = showingCompleted ? "暂无已完成箱任务" : "暂无待作业任务，请导入配货单";
                }
                SizeTaskCards();
            }
            finally { tasks.ResumeLayout(); }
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

        private ConsoleCard TaskCard(PackingBox box)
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
            var heading = ConsoleUi.Label(box.Store, ConsoleUi.Ink, true);
            var boxBadge = new ConsoleBadge
            {
                Text = "箱号 " + box.Label, ForeColor = ConsoleUi.Blue, BackColor = ConsoleUi.Tint,
                Margin = new Padding(1, 4, 6, 4), Dock = DockStyle.Fill
            };
            var nameRow = ConsoleUi.Table(2, 1);
            nameRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, box.Occurrence > 1 ? 106 : 68));
            nameRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            nameRow.Controls.Add(boxBadge, 0, 0);
            nameRow.Controls.Add(heading, 1, 0);
            top.Controls.Add(nameRow, 0, 0);
            var mark = new ConsoleBadge { Dock = DockStyle.Fill, Margin = new Padding(1, 5, 1, 5) };
            top.Controls.Add(mark, 1, 0);
            layout.Controls.Add(top, 0, 0);
            var order = ConsoleUi.Label(box.Order.StartsWith("配货批次 ", StringComparison.Ordinal) ? box.Order : "订单编号  " + box.Order, ConsoleUi.Blue);
            order.BackColor = ConsoleUi.Tint;
            order.Padding = new Padding(5, 0, 0, 0);
            layout.Controls.Add(order, 0, 1);
            var targetRow = ConsoleUi.Table(2, 1);
            targetRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            targetRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            targetRow.Controls.Add(ConsoleUi.Label((box.Items.Count == 1 ? "单一规格" : "混装规格")
                + "  " + box.Items.Count + " 种", ConsoleUi.Muted), 0, 0);
            var target = ConsoleUi.Label("目标总计  " + box.Target + " 只", ConsoleUi.Ink, true);
            target.TextAlign = ContentAlignment.MiddleRight;
            targetRow.Controls.Add(target, 1, 0);
            layout.Controls.Add(targetRow, 0, 2);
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
            var taskProgress = ConsoleUi.Label("", ConsoleUi.Muted);
            layout.Controls.Add(taskProgress, 0, row);
            card.Controls.Add(layout);
            card.UpdateContent = delegate
            {
                bool selected = box == currentBox;
                card.SetOutline(selected ? ConsoleUi.Blue : ConsoleUi.Line);
                boxBadge.BackColor = selected ? ConsoleUi.Blue : ConsoleUi.Tint;
                boxBadge.ForeColor = selected ? Color.White : ConsoleUi.Blue;
                mark.Text = box.Completed.HasValue ? "已完成" : selected || box.Actual > 0 ? "作业中" : "待装箱";
                mark.ForeColor = box.Completed.HasValue || selected ? ConsoleUi.Green : ConsoleUi.Muted;
                mark.BackColor = selected ? ConsoleUi.Mint : ConsoleUi.Tint;
                taskProgress.Text = String.Format("已装  {0}/{1} 只  ({2}){3}", box.Actual, box.Target,
                    Percent(box.Actual, box.Target), selected ? "     当前作业 →" : "");
            };
            MakeSelectable(card, "箱号 " + box.Label + " " + box.Store, delegate
            {
                if (box == currentBox) return;
                var previous = currentBox;
                Choose(box, null);
                if (previous != null) taskCards[previous].UpdateContent();
                card.UpdateContent();
                RenderWork();
            });
            return card;
        }

        private void RenderWork()
        {
            if (specsBox != currentBox)
            {
                specs.SuspendLayout();
                try
                {
                    ReplaceCards(specs);
                    specCards.Clear();
                    specsBox = currentBox;
                    if (currentBox != null)
                        foreach (var item in currentBox.Items)
                        {
                            var card = SpecCard(item);
                            specCards.Add(item, card);
                            specs.Controls.Add(card);
                        }
                    SizeSpecCards();
                }
                finally { specs.ResumeLayout(); }
            }
            foreach (var card in specCards.Values)
                card.UpdateContent();
            batchTitle.Text = currentBox == null ? "▤  配货单号　—"
                : (currentBox.Order.StartsWith("配货批次 ", StringComparison.Ordinal) ? "▤  " : "▤  配货单号  ") + currentBox.Order;
            specsHelp.Text = currentBox == null ? "导入后选择箱任务" : "点击规格卡切换装箱流水　·　共 " + currentBox.Items.Count + " 规格";
            RenderLedger();
        }

        private ConsoleCard SpecCard(PackingItem item)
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
            card.UpdateContent = delegate
            {
                bool selected = currentItem == item;
                card.SetOutline(selected ? color : ConsoleUi.Line);
                card.BackColor = selected ? (color == ConsoleUi.Green ? ConsoleUi.Mint : ConsoleUi.Tint) : Color.White;
                name.ForeColor = count.ForeColor = selected ? color : ConsoleUi.Ink;
                count.Text = item.Actual + " / " + item.Target + " 只";
                int remaining = item.Target - item.Actual;
                mark.Text = remaining == 0 ? "✓ 已装齐" : item.Actual == 0 ? "待装箱" : "还差 " + remaining + " 只";
                mark.ForeColor = remaining == 0 || selected ? ConsoleUi.Green : ConsoleUi.Muted;
            };
            MakeSelectable(card, item.Product, delegate
            {
                if (currentItem != item)
                {
                    Choose(currentBox, item);
                    RenderWork();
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
            UpdateLedgerRows();
            ledgerTitle.Text = currentItem == null ? "●  当前取放螃蟹装箱流水　·　请选择规格"
                : String.Format("●  当前取放螃蟹装箱流水　　{0} · {1}  （已装 {2}/{3} 只）",
                    currentSpec.RuleName, currentSpec.ShortName, currentItem.Actual, currentItem.Target);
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

        private void UpdateLedgerRows()
        {
            int count = currentItem == null ? 0 : currentItem.Ledger.Count;
            if (ledgerItem == currentItem && ledgerCount == count)
                return;
            if (ledgerItem == currentItem && count == ledgerCount + 1)
            {
                int top = ledger.FirstDisplayedScrollingRowIndex;
                InsertLedgerEntry(currentItem.Ledger[count - 1], currentItem.Actual,
                    currentItem.Ledger.Sum(entry => entry.Grams ?? 0), true);
                if (ledger.Rows.Count > 200)
                    ledger.Rows.RemoveAt(200);
                if (top > 0)
                    ledger.FirstDisplayedScrollingRowIndex = Math.Min(top + 1, ledger.Rows.Count - 1);
            }
            else
            {
                ledger.Rows.Clear();
                if (currentItem != null)
                {
                    int runningCount = currentItem.Actual;
                    decimal runningWeight = currentItem.Ledger.Sum(entry => entry.Grams ?? 0);
                    foreach (var entry in currentItem.Ledger.AsEnumerable().Reverse().Take(200))
                    {
                        InsertLedgerEntry(entry, runningCount, runningWeight, false);
                        runningCount -= entry.Delta;
                        runningWeight -= entry.Grams ?? 0;
                    }
                }
            }
            ledgerItem = currentItem;
            ledgerCount = count;
            ledger.ClearSelection();
        }

        private void InsertLedgerEntry(CountEntry entry, int runningCount, decimal runningWeight, bool prepend)
        {
            var first = runningCount - entry.Delta + 1;
            var index = entry.Delta < 0 ? "调整纠错" : entry.Delta == 1
                ? "第 " + runningCount + " 只" : String.Format("第 {0}–{1} 只", first, runningCount);
            object[] values = { index, entry.Time.ToLocalTime().ToString("HH:mm:ss"),
                entry.Delta > 0 ? "+ 放入装箱" : "− 取出螃蟹", entry.Delta.ToString("+0;-0") + " 只",
                entry.Grams.HasValue ? entry.Grams.Value.ToString("+0.0#;-0.0#") + " g" : "—",
                entry.Grams.HasValue ? runningWeight.ToString("0.0#") + " g" : "—" };
            if (prepend)
                ledger.Rows.Insert(0, values);
            else
                ledger.Rows.Add(values);
            var row = ledger.Rows[prepend ? 0 : ledger.Rows.Count - 1];
            row.Cells[5].ToolTipText = "累计重量为该规格已登记称重的净重量，手工件数不计入重量。";
            row.Cells[2].Style.ForeColor = row.Cells[3].Style.ForeColor = entry.Delta < 0 ? ConsoleUi.Red : ConsoleUi.Green;
            if (entry.Delta < 0)
                row.DefaultCellStyle.BackColor = ConsoleUi.Rose;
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
                if (imported)
                {
                    showingCompleted = false;
                    Render();
                }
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
            taskCards[currentBox].UpdateContent();
            specCards[currentItem].UpdateContent();
            RenderLedger();
        }

        private void Finish()
        {
            state.Complete(currentBox);
            status.Text = "已完成装箱";
            automatic.Checked = false;
            baseline = null;
            Render();
        }

        private void Configure()
        {
            using (var dialog = new DeviceDialog(settings,
                choice => port != null && settings.Port == choice.Port && settings.Baud == choice.Baud
                    ? (bool?)scale.Online : null, () => port == null ? "" : port.PortName, Tare, scale.Stable))
            {
                var area = Screen.FromControl(this).WorkingArea;
                dialog.Location = new Point(Math.Max(area.Left, Math.Min(Right - dialog.Width - 12, area.Right - dialog.Width)),
                    Math.Max(area.Top, Math.Min(Top + 79, area.Bottom - dialog.Height)));
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    ApplySettings(dialog.Settings, true);
                    status.Text = "硬件配置已保存。";
                }
                RefreshCameraTags();
            }
        }

        private void RefreshCameraTags()
        {
            try
            {
                var devices = UsbCamera.Find();
                var first = devices.FirstOrDefault(camera => camera.Id == settings.Camera1);
                var second = devices.FirstOrDefault(camera => camera.Id == settings.Camera2);
                if (settings.Camera1.Length == 0)
                    first = devices.FirstOrDefault(camera => camera != second);
                if (settings.Camera2.Length == 0)
                    second = devices.FirstOrDefault(camera => camera != first);
                SetCameraTag(cameraOne, first);
                SetCameraTag(cameraTwo, second);
            }
            catch (Exception)
            {
                cameraOne.Text = cameraTwo.Text = "检测失败";
                cameraOne.ForeColor = cameraTwo.ForeColor = ConsoleUi.Muted;
            }
        }

        private void SetCameraTag(DeviceTag tag, UsbCamera camera)
        {
            tag.Text = camera == null ? "未连接" : "● 已识别";
            tag.ForeColor = camera == null ? ConsoleUi.Muted : ConsoleUi.Green;
            tips.SetToolTip(tag, camera == null ? "等待 Windows 识别 USB 相机" : camera.Name);
        }

        protected override void WndProc(ref Message message)
        {
            const int deviceChange = 0x0219;
            base.WndProc(ref message);
            if (message.Msg == deviceChange && cameraTimer != null && !Disposing && !IsDisposed)
            {
                cameraTimer.Stop();
                cameraTimer.Start();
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
            if (!reuse || previous.Tolerance != next.Tolerance || previous.Frequency != next.Frequency)
            {
                scale.Reset();
                baseline = null;
                automatic.Checked = false;
            }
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
            scaleChip.Device = port == null ? "电子秤" : "电子秤 " + settings.Port;
            scaleChip.Text = scale.Online && port != null ? "● 在线" : port == null ? "未连接" : "等待";
            scaleChip.ForeColor = scale.Online && port != null ? ConsoleUi.Green : ConsoleUi.Muted;
            sampleStatus.Text = port == null ? "○  工业电子秤未连接" : "●  工业电子秤联机采集";
            sampleRate.Text = port == null ? "" : "读取频率  " + settings.Frequency + " Hz";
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
            cameraTimer.Dispose();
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
