using System;
using System.Drawing;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace TuichePacking
{
    internal sealed class MainForm : Form
    {
        private enum TaskFilter { Pending, Completed, All }
        private const int SpecsPerPage = 5;
        private readonly PackingState state;
        private readonly Panel tasks = new TaskViewport
        {
            Dock = DockStyle.Fill,
            AutoScroll = true, Padding = new Padding(9, 8, 8, 0), BackColor = ConsoleUi.Canvas
        };
        private readonly FlowLayoutPanel specs = new ConsoleFlow
        {
            Dock = DockStyle.Fill, WrapContents = false, AutoScroll = true, Padding = new Padding(10, 7, 8, 0)
        };
        private readonly DataGridView ledger = ConsoleUi.Grid(new LedgerGrid(), "计数序号", "记录时间", "操作动作", "变动只数", "重量变动", "累计重量");
        private readonly Button pendingTab = ConsoleUi.Button("待装箱");
        private readonly Button doneTab = ConsoleUi.Button("已装箱");
        private readonly Button allTab = ConsoleUi.Button("全部");
        private readonly Button previousSpecs = ConsoleUi.Button("‹");
        private readonly Button nextSpecs = ConsoleUi.Button("›");
        private readonly Label batchTitle = ConsoleUi.Label("", ConsoleUi.Ink, true);
        private readonly Label specsHelp = ConsoleUi.Label("", ConsoleUi.Muted);
        private readonly Label ledgerTitle = ConsoleUi.Label("", ConsoleUi.Green, true);
        private readonly Label totals = ConsoleUi.Label("");
        private readonly Label progressTitle = ConsoleUi.Label("", ConsoleUi.Ink, true);
        private readonly Label progressLabel = ConsoleUi.Label("", ConsoleUi.Blue, true);
        private readonly Label status = ConsoleUi.Label("", ConsoleUi.Muted);
        private readonly DeviceTag scaleChip = new DeviceTag("电子秤");
        private readonly DeviceTag cameraOne = new DeviceTag("相机1");
        private readonly DeviceTag cameraTwo = new DeviceTag("相机2");
        private readonly CameraPreview[] cameraPreviews = { new CameraPreview(), new CameraPreview() };
        private readonly UsbCamera[] homeCameras = new UsbCamera[2];
        private bool configuringCameras, closing;
        private bool operatorAction;
        private int expandedCamera = -1;
        private readonly Label sampleRate = ConsoleUi.Label("", ConsoleUi.Muted);
        private readonly Label stableStatus = ConsoleUi.Label("", ConsoleUi.Muted);
        private readonly Label weight = new FittedReadout { Text = "— 克" };
        private readonly ConsoleProgress progress = new ConsoleProgress();
        private readonly ComboBox packingMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly NumericUpDown operationWeight = new NumericUpDown { DecimalPlaces = 2, Maximum = 1000000000m };
        private readonly Button add = ConsoleUi.Button("放入");
        private readonly Button remove = ConsoleUi.Button("取出");
        private readonly Button clearLedger = ConsoleUi.Button("清空装箱流水");
        private readonly Button finish = ConsoleUi.Button("完成装箱");
        private readonly Button tare = ConsoleUi.Button("去皮");
        private readonly Timer sampler = new Timer();
        private readonly Timer cameraTimer = new Timer { Interval = 600 };
        private readonly ScaleReading scale = new ScaleReading();
        private readonly AutomaticPacking automaticPacking = new AutomaticPacking();
        private readonly PackingSpeech speech = new PackingSpeech();
        private SpeechSettings speechSettings = new SpeechSettings();
        private bool speechWarningShown;
        private DeviceSettings settings = new DeviceSettings();
        private ScaleConnection port;
        private decimal? baseline;
        private PackingBox currentBox;
        private PackingItem currentItem;
        private ProductSpec currentSpec;
        private TaskFilter taskFilter;
        private int specPage;
        private int renderedSpecPage = -1;
        private bool layoutScaled;
        private PackingBox specsBox;
        private PackingItem ledgerItem;
        private int ledgerCount;
        private readonly Dictionary<PackingBox, ConsoleCard> taskCards = new Dictionary<PackingBox, ConsoleCard>();
        private PackingBox[] filteredTasks = new PackingBox[0];
        private int[] taskOffsets = { 0 };
        private bool layingOutTasks;
        private readonly Dictionary<PackingItem, ConsoleCard> specCards = new Dictionary<PackingItem, ConsoleCard>();
        private Label emptyTasks;

        internal MainForm(PackingState state)
        {
            this.state = state;
            Text = "螃蟹装箱计数系统 3.6";
            SuspendLayout();
            ConsoleUi.ConfigureForm(this);
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(1000, 620);
            ClientSize = new Size(1280, 820);

            var shell = ConsoleUi.Table(1, 3);
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            shell.Padding = new Padding(11, 0, 11, 10);
            shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 75));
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

            pendingTab.Click += delegate { ShowTasks(TaskFilter.Pending); };
            doneTab.Click += delegate { ShowTasks(TaskFilter.Completed); };
            allTab.Click += delegate { ShowTasks(TaskFilter.All); };
            previousSpecs.Click += delegate { ShowSpecPage(specPage - 1); };
            nextSpecs.Click += delegate { ShowSpecPage(specPage + 1); };
            tasks.SizeChanged += delegate { LayoutTaskViewport(); };
            tasks.Scroll += delegate { LayoutTaskViewport(); };
            tasks.MouseWheel += delegate { LayoutTaskViewport(); };
            add.Click += delegate { Guard(delegate { Record(1); }); };
            remove.Click += delegate { Guard(delegate { Record(-1); }); };
            clearLedger.Click += delegate { Guard(ClearLedger); };
            finish.Click += delegate { Guard(Finish); };
            tare.Click += delegate { Guard(Tare); };
            sampler.Tick += delegate { PollScale(); };
            cameraTimer.Tick += delegate { cameraTimer.Stop(); RefreshCameraTags(); };
            Shown += delegate
            {
                ConsoleUi.FitToDesktop(this);
                layoutScaled = true;
                Render(true);
                try { speechSettings = SpeechSettings.Read(SpeechSettings.PathOnDisk); }
                catch (Exception error) { status.Text = "语音设置读取失败：" + error.Message; }
                try
                {
                    var saved = DeviceSettings.Read();
                    settings.Camera1 = saved.Camera1;
                    settings.Camera2 = saved.Camera2;
                    ApplySettings(saved, false);
                }
                catch (Exception error) { status.Text = "电子秤未连接：" + error.Message; }
                RefreshCameraTags();
            };
            ResumeLayout(true);
        }

        private Control BuildHeader()
        {
            var header = ConsoleUi.Table(8, 1);
            header.Margin = new Padding(0, 0, 0, 8);
            header.BackColor = Color.White;
            foreach (var width in new[] { 256, 146, 146, 146 })
                header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (var width in new[] { 92, 92, 100 })
                header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width));
            var brand = ConsoleUi.Table(2, 2);
            brand.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 53));
            brand.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            brand.RowStyles.Add(new RowStyle(SizeType.Percent, 57));
            brand.RowStyles.Add(new RowStyle(SizeType.Percent, 43));
            var icon = ConsoleUi.Label("▤", Color.White, true);
            icon.BackColor = ConsoleUi.Blue;
            icon.Font = ConsoleUi.TitleFont;
            icon.Margin = new Padding(8, 6, 6, 6);
            icon.TextAlign = ContentAlignment.MiddleCenter;
            brand.Controls.Add(icon, 0, 0);
            brand.SetRowSpan(icon, 2);
            var headline = ConsoleUi.Label("螃蟹装箱计数系统", ConsoleUi.Ink, true);
            headline.Font = ConsoleUi.TitleFont;
            brand.Controls.Add(headline, 1, 0);
            brand.Controls.Add(ConsoleUi.Label("工业上位机装箱控制台", ConsoleUi.Muted), 1, 1);
            header.Controls.Add(brand, 0, 0);

            foreach (var chip in new[] { scaleChip, cameraOne, cameraTwo })
            {
                chip.SetConnection("", "未连接", false);
                chip.Margin = new Padding(3, 6, 3, 6);
            }
            header.Controls.Add(scaleChip, 1, 0);
            header.Controls.Add(cameraOne, 2, 0);
            header.Controls.Add(cameraTwo, 3, 0);
            var business = ConsoleUi.Button("业务配置");
            business.AccessibleName = "业务配置";
            business.Width = 87;
            business.Anchor = AnchorStyles.Right;
            business.Margin = new Padding(0, 0, 0, 0);
            business.Click += delegate { Guard(ConfigureBusiness); };
            header.Controls.Add(business, 5, 0);
            var algorithm = ConsoleUi.Button("算法配置");
            algorithm.Width = 87;
            algorithm.Anchor = AnchorStyles.Right;
            algorithm.Margin = Padding.Empty;
            VideoAnalysisDialog analysis = null;
            algorithm.Click += delegate
            {
                if (analysis == null || analysis.IsDisposed)
                {
                    analysis = new VideoAnalysisDialog();
                    analysis.Show(this);
                }
                else
                {
                    if (analysis.WindowState == FormWindowState.Minimized)
                        analysis.WindowState = FormWindowState.Normal;
                    analysis.Activate();
                }
            };
            header.Controls.Add(algorithm, 6, 0);
            var hardware = ConsoleUi.Button("系统配置");
            hardware.AccessibleName = "系统配置";
            hardware.Width = 87;
            hardware.Anchor = AnchorStyles.Right;
            hardware.Margin = new Padding(0, 0, 10, 0);
            hardware.Click += delegate { Guard(Configure); };
            header.Controls.Add(hardware, 7, 0);
            return header;
        }

        private Control BuildScaleBar()
        {
            var layout = ConsoleUi.Table(6, 1);
            foreach (var width in new[] { 118, 118 })
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (var width in new[] { 94, 168, 91 })
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width));
            layout.Controls.Add(BuildCameraTile(0), 0, 0);
            layout.Controls.Add(BuildCameraTile(1), 1, 0);
            sampleRate.Padding = new Padding(5, 0, 0, 0);
            layout.Controls.Add(sampleRate, 2, 0);
            layout.Controls.Add(stableStatus, 3, 0);
            var reading = ConsoleUi.Table(1, 2);
            reading.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            reading.RowStyles.Add(new RowStyle(SizeType.Absolute, 19));
            weight.TextAlign = ContentAlignment.MiddleCenter;
            weight.Margin = Padding.Empty;
            weight.Font = ConsoleUi.WeightFont;
            reading.Controls.Add(weight, 0, 0);
            var readingLabel = ConsoleUi.Label("实时称重", ConsoleUi.Muted);
            readingLabel.Font = ConsoleUi.CompactFont;
            readingLabel.TextAlign = ContentAlignment.MiddleCenter;
            readingLabel.Margin = Padding.Empty;
            reading.Controls.Add(readingLabel, 0, 1);
            layout.Controls.Add(reading, 4, 0);
            tare.Anchor = AnchorStyles.None;
            tare.Width = 83;
            layout.Controls.Add(tare, 5, 0);
            return Surface(layout, new Padding(0, 2, 0, 10), new Padding(10, 3, 10, 3));
        }

        private Control BuildCameraTile(int lane)
        {
            var tile = ConsoleUi.Table(2, 1);
            tile.Margin = new Padding(0, 0, 6, 0);
            tile.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 48));
            tile.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var title = ConsoleUi.Button(CameraTitle(lane));
            title.AccessibleName = "放大" + CameraTitle(lane);
            title.Dock = DockStyle.Fill;
            title.Font = ConsoleUi.CompactFont;
            title.Margin = Padding.Empty;
            title.Click += delegate { Guard(delegate { ExpandCamera(lane); }); };
            var preview = cameraPreviews[lane];
            preview.AccessibleName = CameraTitle(lane) + "实时视频";
            preview.Margin = Padding.Empty;
            preview.Cursor = Cursors.Hand;
            preview.Stop("未连接");
            preview.Click += delegate { Guard(delegate { ExpandCamera(lane); }); };
            tile.Controls.Add(title, 0, 0);
            tile.Controls.Add(preview, 1, 0);
            return tile;
        }

        private static string CameraTitle(int lane)
        {
            return "相机" + (lane + 1);
        }

        private Control BuildTasks()
        {
            var body = new ConsoleCard { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 4, 0), Padding = new Padding(1) };
            var heading = new Panel { Dock = DockStyle.Top, Height = 46 };
            var title = ConsoleUi.Label("▣  配货单任务列表", ConsoleUi.Ink, true);
            title.Dock = DockStyle.None;
            var import = ConsoleUi.Button("导入");
            import.Name = "ImportDispatch";
            import.AccessibleName = "导入配货单";
            ConsoleUi.Accent(import, ConsoleUi.Blue);
            import.Click += delegate { Guard(Import); };
            tips.SetToolTip(import, "导入配货单（Excel 或 CSV）");
            heading.Controls.Add(title);
            heading.Controls.Add(import);
            heading.Layout += delegate
            {
                int inset = LayoutPixels(9);
                int width = Math.Min(LayoutPixels(82), Math.Max(1, heading.ClientSize.Width / 3));
                heading.SuspendLayout();
                import.SetBounds(Math.Max(0, heading.ClientSize.Width - inset - width), LayoutPixels(6),
                    width, Math.Max(1, heading.ClientSize.Height - 2 * LayoutPixels(6)));
                title.SetBounds(inset, 0, Math.Max(1, import.Left - 2 * inset), heading.ClientSize.Height);
                heading.ResumeLayout(false);
            };

            var tabs = new Panel { Dock = DockStyle.Top, Height = 40 };
            var filters = new[] { pendingTab, doneTab, allTab };
            tabs.Controls.AddRange(filters);
            tabs.Layout += delegate
            {
                int inset = LayoutPixels(8), gap = LayoutPixels(5), top = LayoutPixels(3);
                int available = Math.Max(3, tabs.ClientSize.Width - 2 * (inset + gap));
                tabs.SuspendLayout();
                for (int i = 0; i < filters.Length; i++)
                {
                    int left = available * i / filters.Length;
                    int right = available * (i + 1) / filters.Length;
                    filters[i].SetBounds(inset + gap * i + left, top, right - left, Math.Max(1, tabs.Height - 2 * top));
                }
                tabs.ResumeLayout(false);
            };

            totals.Dock = DockStyle.Bottom;
            totals.Height = 36;
            totals.BackColor = ConsoleUi.Tint;
            totals.Padding = new Padding(8, 0, 0, 0);
            body.Controls.Add(tasks);
            body.Controls.Add(totals);
            body.Controls.Add(tabs);
            body.Controls.Add(heading);
            return body;
        }

        private int LayoutPixels(int logical)
        {
            return Math.Max(1, (int)Math.Round(CurrentAutoScaleDimensions.Width * logical / 96f));
        }

        private Control BuildWorkbench()
        {
            var layout = ConsoleUi.Table(1, 4);
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int height in new[] { 43, 102, 35 })
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var batch = ConsoleUi.Table(4, 1);
            batch.Padding = new Padding(8, 0, 8, 0);
            batch.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 254));
            batch.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            batch.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            batch.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            batchTitle.BackColor = Color.Transparent;
            batchTitle.Padding = new Padding(4, 0, 0, 0);
            specsHelp.TextAlign = ContentAlignment.MiddleRight;
            specsHelp.Padding = new Padding(0, 0, 4, 0);
            batch.Controls.Add(batchTitle, 0, 0);
            batch.Controls.Add(specsHelp, 1, 0);
            previousSpecs.Width = nextSpecs.Width = 29;
            previousSpecs.Height = nextSpecs.Height = 30;
            previousSpecs.Anchor = nextSpecs.Anchor = AnchorStyles.None;
            previousSpecs.AccessibleName = "上一组规格";
            nextSpecs.AccessibleName = "下一组规格";
            batch.Controls.Add(previousSpecs, 2, 0);
            batch.Controls.Add(nextSpecs, 3, 0);
            layout.Controls.Add(batch, 0, 0);
            specs.BackColor = ConsoleUi.Canvas;
            layout.Controls.Add(specs, 0, 1);

            ledgerTitle.BackColor = ConsoleUi.Mint;
            ledgerTitle.Padding = new Padding(9, 0, 6, 0);
            ledgerTitle.Margin = Padding.Empty;
            layout.Controls.Add(ledgerTitle, 0, 2);
            ledger.Margin = Padding.Empty;
            ledger.RowTemplate.Height = 46;
            ledger.ColumnHeadersHeight = 66;
            ledger.ScrollBars = ScrollBars.Vertical;
            ledger.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
            ledger.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
            ledger.DefaultCellStyle.Padding = ledger.ColumnHeadersDefaultCellStyle.Padding = new Padding(9, 0, 3, 0);
            layout.Controls.Add(ledger, 0, 3);

            var footer = ConsoleUi.Table(4, 1);
            footer.BackColor = ConsoleUi.Tint;
            footer.Padding = new Padding(8, 3, 8, 3);
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 129));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 127));
            clearLedger.Width = 122;
            clearLedger.Anchor = AnchorStyles.Left;
            clearLedger.ForeColor = ConsoleUi.Red;
            footer.Controls.Add(clearLedger, 0, 0);
            footer.Controls.Add(progressTitle, 1, 0);
            var meter = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 0, 10, 7) };
            meter.Controls.Add(progressLabel);
            meter.Controls.Add(progress);
            footer.Controls.Add(meter, 2, 0);
            finish.Anchor = AnchorStyles.None;
            finish.Width = 114;
            finish.Height = 37;
            ConsoleUi.Accent(finish, ConsoleUi.Green);
            footer.Controls.Add(finish, 3, 0);
            footer.Dock = DockStyle.Bottom;
            footer.Height = 57;
            var body = new ConsoleCard { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(1) };
            body.Controls.Add(layout);
            body.Controls.Add(BuildSimulationBar());
            body.Controls.Add(footer);
            return body;
        }

        private Control BuildSimulationBar()
        {
            var bar = new Panel { Dock = DockStyle.Bottom, Height = 48, BackColor = ConsoleUi.Canvas };
            var label = ConsoleUi.Label("模拟存放", ConsoleUi.Ink, true);
            var weightLabel = new FittedReadout { Text = "重量（克）", ForeColor = ConsoleUi.Ink,
                Font = ConsoleUi.BoldFont, TextAlign = ContentAlignment.MiddleLeft };
            label.Dock = DockStyle.None;
            weightLabel.Dock = DockStyle.None;
            status.Dock = DockStyle.None;
            packingMode.Items.AddRange(new object[] { "手动存放", "称重自动" });
            packingMode.SelectedIndex = 0;
            packingMode.AccessibleName = "装箱存放模式";
            operationWeight.AccessibleName = "模拟重量（克）";
            tips.SetToolTip(operationWeight, "输入本次放入或取出的总重量（克）。");
            ConsoleUi.Accent(add, ConsoleUi.Blue);
            status.MouseEnter += delegate { tips.SetToolTip(status, status.Text); };
            bar.Controls.AddRange(new Control[] { label, packingMode, weightLabel, operationWeight, add, remove, status });
            bar.Layout += delegate
            {
                int gap = LayoutPixels(6);
                int row = LayoutPixels(44);
                bool compact = bar.ClientSize.Width < LayoutPixels(590) && !AutomaticMode;
                bar.SuspendLayout();
                bar.Height = compact ? 2 * row : row;
                int left = gap, height = row - 2 * gap;
                label.SetBounds(left, gap, LayoutPixels(68), height);
                left = label.Right + gap;
                packingMode.SetBounds(left, (row - packingMode.PreferredHeight) / 2, LayoutPixels(104), packingMode.PreferredHeight);
                left = packingMode.Right + gap;
                if (!AutomaticMode)
                {
                    weightLabel.SetBounds(left, gap, LayoutPixels(79), height);
                    left = weightLabel.Right + gap;
                    operationWeight.SetBounds(left, (row - operationWeight.PreferredHeight) / 2, LayoutPixels(91), operationWeight.PreferredHeight);
                    left = operationWeight.Right + gap;
                    add.SetBounds(left, gap, LayoutPixels(51), height);
                    left = add.Right + gap;
                    remove.SetBounds(left, gap, LayoutPixels(51), height);
                    left = remove.Right + gap;
                }
                if (compact)
                    left = gap;
                status.SetBounds(left, compact ? row + gap : gap, Math.Max(1, bar.ClientSize.Width - left - gap), height);
                bar.ResumeLayout(false);
            };
            packingMode.SelectedIndexChanged += delegate
            {
                weightLabel.Visible = operationWeight.Visible = add.Visible = remove.Visible = !AutomaticMode;
                operationWeight.Value = 0;
                automaticPacking.Reset();
                status.Text = AutomaticMode ? "等待稳定称重，首次稳定重量作为起点。" : "";
                bar.PerformLayout();
                RenderLedger();
            };
            return bar;
        }

        private static ConsoleCard Surface(Control child, Padding margin, Padding padding)
        {
            var outer = new ConsoleCard { Dock = DockStyle.Fill, Margin = margin, Padding = padding };
            outer.Controls.Add(child);
            return outer;
        }

        private readonly ToolTip tips = new ToolTip();

        private void ShowTasks(TaskFilter filter)
        {
            if (taskFilter == filter)
                return;
            taskFilter = filter;
            Render(true);
        }

        private void ShowSpecPage(int page)
        {
            if (currentBox == null || page < 0 || page * SpecsPerPage >= currentBox.Items.Count)
                return;
            Choose(currentBox, currentBox.Items[page * SpecsPerPage]);
            RenderWork();
        }

        private void Render(bool revealCurrent = false)
        {
            filteredTasks = state.Boxes.Where(box => taskFilter == TaskFilter.All ||
                box.Completed.HasValue == (taskFilter == TaskFilter.Completed)).ToArray();
            int selected = Array.IndexOf(filteredTasks, currentBox);
            if (selected < 0)
            {
                Choose(filteredTasks.FirstOrDefault(), null);
                revealCurrent = true;
            }
            taskOffsets = new int[filteredTasks.Length + 1];
            for (int i = 0; i < filteredTasks.Length; i++)
                taskOffsets[i + 1] = taskOffsets[i] + TaskHeight(TaskCardHeight(filteredTasks[i])) + TaskHeight(8);
            tasks.AutoScrollMinSize = new Size(0, taskOffsets[filteredTasks.Length] + tasks.Padding.Vertical);
            if (revealCurrent)
                tasks.AutoScrollPosition = new Point(0, taskOffsets[Math.Max(0, selected)]);
            LayoutTaskViewport();
            StyleTab(pendingTab, taskFilter == TaskFilter.Pending);
            StyleTab(doneTab, taskFilter == TaskFilter.Completed);
            StyleTab(allTab, taskFilter == TaskFilter.All);
            var dispatches = state.DispatchCompletion().ToArray();
            var completed = dispatches.Count(isComplete => isComplete);
            totals.Text = String.Format("总配货任务{0}单，已完成任务{1}单，剩余任务{2}单",
                dispatches.Length, completed, dispatches.Length - completed);
            RenderWork();
        }

        private static void StyleTab(Button button, bool active)
        {
            if (active)
                ConsoleUi.Accent(button, ConsoleUi.Blue);
            else
            {
                button.BackColor = ConsoleUi.Tint;
                button.ForeColor = ConsoleUi.Ink;
                button.FlatAppearance.BorderColor = ConsoleUi.Line;
            }
        }

        private static void ReplaceCards(Control panel)
        {
            while (panel.Controls.Count > 0)
                panel.Controls[0].Dispose();
        }

        private int TaskHeight(int logical)
        {
            return (int)Math.Round(logical * LayoutDpi.Height / 96f);
        }

        private static int TaskCardHeight(PackingBox box)
        {
            return 117 + 26 * Math.Min(box.Items.Count, SpecsPerPage + 1);
        }

        private void LayoutTaskViewport()
        {
            if (!layoutScaled || layingOutTasks || closing || tasks.ClientSize.Height < 1)
                return;
            layingOutTasks = true;
            tasks.SuspendLayout();
            try
            {
                int top = -tasks.AutoScrollPosition.Y;
                int start = Array.BinarySearch(taskOffsets, Math.Max(0, top - tasks.Padding.Top));
                if (start < 0)
                    start = Math.Max(0, ~start - 1);
                int end = start;
                while (end < filteredTasks.Length && taskOffsets[end] < top + tasks.ClientSize.Height)
                    end++;
                var visible = new HashSet<PackingBox>();
                for (int i = start; i < end; i++)
                    visible.Add(filteredTasks[i]);
                foreach (var box in taskCards.Keys.Where(box => !visible.Contains(box)).ToArray())
                {
                    taskCards[box].Dispose();
                    taskCards.Remove(box);
                }

                int width = Math.Max(1, tasks.ClientSize.Width - tasks.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth - 3);
                for (int i = start; i < end; i++)
                {
                    var box = filteredTasks[i];
                    ConsoleCard card;
                    if (!taskCards.TryGetValue(box, out card))
                    {
                        card = TaskCard(box);
                        ScaleNewControl(card);
                        taskCards.Add(box, card);
                        tasks.Controls.Add(card);
                    }
                    card.TabIndex = i;
                    card.SetBounds(tasks.Padding.Left, tasks.Padding.Top + taskOffsets[i] - top,
                        width, TaskHeight(TaskCardHeight(box)));
                    card.UpdateContent();
                }
                if (filteredTasks.Length == 0 && emptyTasks == null)
                {
                    emptyTasks = ConsoleUi.Label("", ConsoleUi.Muted);
                    emptyTasks.Dock = DockStyle.None;
                    tasks.Controls.Add(emptyTasks);
                }
                if (emptyTasks != null)
                {
                    emptyTasks.Visible = filteredTasks.Length == 0;
                    emptyTasks.SetBounds(tasks.Padding.Left, tasks.Padding.Top, width, TaskHeight(42));
                    emptyTasks.Text = taskFilter == TaskFilter.Completed ? "暂无已装箱任务"
                        : taskFilter == TaskFilter.Pending ? "暂无待装箱任务" : "暂无配货任务，请导入配货单";
                }
            }
            finally
            {
                tasks.ResumeLayout();
                layingOutTasks = false;
            }
        }

        private SizeF LayoutDpi
        {
            get { return layoutScaled ? CurrentAutoScaleDimensions : new SizeF(96, 96); }
        }

        private void ScaleNewControl(Control control)
        {
            var dpi = LayoutDpi;
            if (dpi.Width != 96 || dpi.Height != 96)
                control.Scale(new SizeF(dpi.Width / 96, dpi.Height / 96));
        }

        private ConsoleCard TaskCard(PackingBox box)
        {
            var parts = box.Items.Take(SpecsPerPage).ToArray();
            bool more = box.Items.Count > parts.Length;
            var card = new ConsoleCard
            {
                Padding = new Padding(10, 6, 10, 6), Margin = new Padding(0, 0, 0, 8),
                Height = TaskCardHeight(box),
                Outline = box == currentBox ? ConsoleUi.Blue : ConsoleUi.Line
            };
            var body = ConsoleUi.Table(1, 3 + parts.Length + (more ? 1 : 0));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            for (int i = 0; i < parts.Length + (more ? 1 : 0); i++)
                body.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 31));

            var store = new FittedReadout { Text = box.Store, Font = ConsoleUi.BoldFont, ForeColor = ConsoleUi.Ink,
                TextAlign = ContentAlignment.MiddleLeft };
            var batch = new FittedReadout { Text = box.DispatchNumber, Font = ConsoleUi.BodyFont, ForeColor = ConsoleUi.Muted };
            SetCardTooltip(store, box.Store);
            SetCardTooltip(batch, "配货单号 " + box.DispatchNumber);
            body.Controls.Add(TaskLine(store, batch, 123), 0, 0);

            var quantityLabel = ConsoleUi.Label("规格 " + box.Items.Count + " 种", ConsoleUi.Muted);
            var boxBadge = new ConsoleBadge
            {
                Text = "箱号 " + box.Label, ForeColor = ConsoleUi.Blue, BackColor = ConsoleUi.Tint,
                Margin = new Padding(3, 3, 3, 3), Dock = DockStyle.Fill, FitText = true
            };
            SetCardTooltip(boxBadge, boxBadge.Text);
            body.Controls.Add(TaskLine(quantityLabel, boxBadge, 72), 0, 1);

            int row = 2;
            foreach (var item in parts)
            {
                var spec = item.Spec;
                var descriptor = ConsoleUi.Label((spec.Rope.Length == 0 ? "未标绳色" : spec.Rope) + " · " + spec.Details, SpecColor(spec));
                SetCardTooltip(descriptor, item.Product);
                body.Controls.Add(TaskLine(descriptor, ConsoleUi.Label(item.Target + " 只", ConsoleUi.Ink, true), 60), 0, row++);
            }
            if (more)
                body.Controls.Add(ConsoleUi.Label("另有 " + (box.Items.Count - parts.Length) + " 种规格，可在右侧切换查看"), 0, row++);
            var taskProgress = new ConsoleBadge
            {
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Height = 28, BackColor = ConsoleUi.Tint, ForeColor = ConsoleUi.Blue,
                Alignment = TextFormatFlags.Left, Margin = new Padding(0, 3, 0, 0)
            };
            body.Controls.Add(taskProgress, 0, row);
            card.Controls.Add(body);
            card.UpdateContent = delegate
            {
                bool selected = box == currentBox;
                card.SetOutline(selected ? ConsoleUi.Blue : ConsoleUi.Line);
                boxBadge.BackColor = selected ? ConsoleUi.Blue : ConsoleUi.Tint;
                boxBadge.ForeColor = selected ? Color.White : ConsoleUi.Blue;
                taskProgress.BackColor = box.Completed.HasValue ? ConsoleUi.Mint : ConsoleUi.Tint;
                taskProgress.ForeColor = box.Completed.HasValue ? ConsoleUi.Green : ConsoleUi.Blue;
                taskProgress.Text = String.Format("已装  {0} / {1} 只   ({2})", box.Actual, box.Target, Percent(box.Actual, box.Target));
            };
            MakeSelectable(card, "箱号 " + box.Label + " " + box.Store, delegate
            {
                if (box == currentBox) return;
                var previous = currentBox;
                Choose(box, null);
                ConsoleCard previousCard;
                if (previous != null && taskCards.TryGetValue(previous, out previousCard))
                    previousCard.UpdateContent();
                card.UpdateContent();
                RenderWork();
            });
            return card;
        }

        private static Control TaskLine(Control left, Control right, int rightWidth)
        {
            var line = ConsoleUi.Table(2, 1);
            line.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            line.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, rightWidth));
            var rightLabel = right as Label;
            if (rightLabel != null)
                rightLabel.TextAlign = ContentAlignment.MiddleRight;
            line.Controls.Add(left, 0, 0);
            line.Controls.Add(right, 1, 0);
            return line;
        }

        private void RenderWork()
        {
            if (specsBox != currentBox || renderedSpecPage != specPage)
            {
                specs.SuspendLayout();
                try
                {
                    ReplaceCards(specs);
                    specCards.Clear();
                    specsBox = currentBox;
                    renderedSpecPage = specPage;
                    if (currentBox != null)
                        foreach (var item in currentBox.Items.Skip(specPage * SpecsPerPage).Take(SpecsPerPage))
                        {
                            var card = SpecCard(item);
                            ScaleNewControl(card);
                            specCards.Add(item, card);
                            specs.Controls.Add(card);
                        }
                    specs.AutoScrollPosition = Point.Empty;
                }
                finally { specs.ResumeLayout(); }
            }
            foreach (var card in specCards.Values)
                card.UpdateContent();
            batchTitle.Text = currentBox == null ? "▤  配货单号　—"
                : "▤  配货单号 " + currentBox.DispatchNumber;
            int count = currentBox == null ? 0 : currentBox.Items.Count;
            previousSpecs.Visible = nextSpecs.Visible = count > SpecsPerPage;
            previousSpecs.Enabled = specPage > 0;
            nextSpecs.Enabled = (specPage + 1) * SpecsPerPage < count;
            specsHelp.Text = count == 0 ? "导入后选择箱任务" : "共 " + count + " 种规格"
                + (count > SpecsPerPage ? "   ·   第 " + (specPage + 1) + " / "
                + ((count - 1) / SpecsPerPage + 1) + " 组" : "   ·   点击切换装箱流水");
            RenderLedger();
        }

        private ConsoleCard SpecCard(PackingItem item)
        {
            var spec = item.Spec;
            var color = SpecColor(spec);
            var card = new ConsoleCard
            {
                Width = 174, Height = 72, Margin = new Padding(0, 5, 1, 0),
                Padding = new Padding(4, 4, 4, 4)
            };
            var body = ConsoleUi.Table(1, 2);
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            string ropeColor = String.IsNullOrEmpty(spec.Rope) ? "未标绳色" : spec.Rope;
            string caption = String.IsNullOrEmpty(spec.Sex) ? ropeColor : spec.Sex + "·" + ropeColor;
            var rope = new FittedReadout { Text = caption + "·" + item.Target + "只", Font = ConsoleUi.BoldFont,
                ForeColor = color, TextAlign = ContentAlignment.MiddleLeft };
            var detail = new FittedReadout { Text = spec.Details, ForeColor = ConsoleUi.Muted, Font = ConsoleUi.CompactFont,
                TextAlign = ContentAlignment.MiddleLeft };
            SetCardTooltip(detail, item.Product);
            var count = ConsoleUi.Label("", ConsoleUi.Ink, true);
            count.TextAlign = ContentAlignment.MiddleRight;
            var mark = new ConsoleBadge { Dock = DockStyle.Fill, Margin = new Padding(0, 3, 0, 3), FitText = true };
            mark.Font = ConsoleUi.CompactFont;
            body.Controls.Add(TaskLine(rope, count, 54), 0, 0);
            body.Controls.Add(TaskLine(detail, mark, 54), 0, 1);
            card.Controls.Add(body);
            card.UpdateContent = delegate
            {
                bool selected = currentItem == item;
                bool full = currentBox.Completed.HasValue || item.Actual == item.Target;
                card.SetOutline(selected ? color : ConsoleUi.Line);
                card.BackColor = selected ? (color == ConsoleUi.Green ? ConsoleUi.Mint : ConsoleUi.Tint) : Color.White;
                count.ForeColor = selected ? color : ConsoleUi.Ink;
                count.Text = item.Actual + "/" + item.Target;
                mark.Text = full ? "已完成" : item.Actual == 0 ? "待装箱" : "装箱中";
                mark.ForeColor = full ? ConsoleUi.Green : item.Actual > 0 ? ConsoleUi.Blue : ConsoleUi.Muted;
                mark.BackColor = full ? ConsoleUi.Mint : ConsoleUi.Tint;
            };
            MakeSelectable(card, item.Product, delegate
            {
                if (currentItem == item)
                    return;
                Choose(currentBox, item);
                RenderWork();
            });
            return card;
        }

        private void SetCardTooltip(Control label, string text)
        {
            tips.SetToolTip(label, text);
            label.Disposed += delegate { tips.SetToolTip(label, null); };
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
                baseline = null;
                automaticPacking.Reset();
                operationWeight.Value = 0;
                if (AutomaticMode)
                    status.Text = "等待当前规格的稳定称重。";
            }
            currentBox = box;
            currentItem = item;
            specPage = item == null ? 0 : Math.Max(0, box.Items.IndexOf(item)) / SpecsPerPage;
            currentSpec = item == null ? null : item.Spec;
        }

        private void RenderLedger()
        {
            UpdateLedgerRows();
            ledgerTitle.Text = currentItem == null ? "●  当前取放螃蟹装箱流水　·　请选择规格"
                : String.Format("●  当前取放螃蟹装箱流水　　{0}  （已装 {1}/{2} 只）",
                    currentSpec.ShortName, currentItem.Actual, currentItem.Target);
            var active = currentBox != null && !currentBox.Completed.HasValue && currentItem != null;
            add.Enabled = remove.Enabled = operationWeight.Enabled = active && !AutomaticMode;
            var target = currentBox == null ? 0 : currentBox.Target;
            var actual = currentBox == null ? 0 : currentBox.Actual;
            progress.SetProgress(actual, target);
            progressTitle.Text = currentBox == null ? "▣  当前配货作业进度" : "▣  箱号 " + currentBox.Label + "  当前配货作业进度";
            progressLabel.Text = String.Format("当前整箱总进度  {0} / {1} 只       完成率 {2}", actual, target, Percent(actual, target));
            finish.Enabled = active;
            clearLedger.Enabled = currentBox != null && (currentBox.Completed.HasValue || currentBox.Items.Any(item => item.Ledger.Count > 0));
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
            string index = entry.Delta > 1
                ? String.Format("第{0}–{1}只", runningCount - entry.Delta + 1, runningCount)
                : String.Format("第{0}只", runningCount);
            object[] values = { index, entry.Time.ToLocalTime().ToString("HH:mm:ss"),
                entry.Delta > 0 ? "+ 放入装箱" : "− 取出螃蟹", entry.Delta.ToString("+0;-0") + " 只",
                entry.Grams.HasValue ? entry.Grams.Value.ToString("+0.0#;-0.0#") + " g" : "—",
                entry.Grams.HasValue ? (entry.CumulativeGrams ?? runningWeight).ToString("0.0#") + " g" : "—" };
            if (prepend)
                ledger.Rows.Insert(0, values);
            else
                ledger.Rows.Add(values);
            var row = ledger.Rows[prepend ? 0 : ledger.Rows.Count - 1];
            row.Tag = entry.Delta < 0;
            row.Height = Math.Max(ledger.RowTemplate.Height, LayoutPixels(46));
            row.Cells[5].ToolTipText = "按本规格的重量变动累计，取完后归零。";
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
            using (var dialog = new ImportDialog(state))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Batch == null)
                    return;
                state.Import(dialog.Batch);
                speech.Clear();
                Choose(dialog.Batch.Boxes[0], null);
                taskFilter = TaskFilter.Pending;
                Render(true);
                status.Text = "已替换为本次导入的 " + dialog.Batch.Boxes.Count + " 箱";
            }
        }

        private bool AutomaticMode { get { return packingMode.SelectedIndex == 1; } }

        private void Record(int direction)
        {
            if (AutomaticMode || currentItem == null || currentBox.Completed.HasValue)
                return;
            RecordPackingWeight(operationWeight.Value, direction);
            operationWeight.Value = 0;
            RefreshCounts();
        }

        private void RecordPackingWeight(decimal grams, int direction)
        {
            int before = currentItem.Actual;
            status.Text = state.RecordWeight(currentBox, currentItem, grams, direction);
            if (!speechSettings.Enabled)
                return;
            int after = currentItem.Actual;
            bool boxFull = after == currentItem.Target && currentBox.Actual == currentBox.Target;
            Announce(speechSettings.ForMovement(before, after, currentItem.Target,
                currentSpec.Sex, currentSpec.Rope, currentBox.Label, boxFull));
        }

        private void Announce(IEnumerable<string> messages)
        {
            try { speech.Enqueue(speechSettings, messages, ReportSpeechError); }
            catch (Exception error) { ReportSpeechError(error.Message); }
        }

        private void ReportSpeechError(string error)
        {
            if (error == null)
                return;
            try
            {
                if (IsHandleCreated && !IsDisposed)
                    BeginInvoke((Action)(() =>
                    {
                        if (speechWarningShown)
                            return;
                        speechWarningShown = true;
                        status.Text = "语音播报失败：" + error;
                    }));
            }
            catch (InvalidOperationException) { }
        }

        private void ClearLedger()
        {
            var box = currentBox;
            if (box == null)
                return;
            if (MessageBox.Show(this, "清空箱号 " + box.Number + " 中全部规格的流水和装箱数量，并重新开始装箱？",
                "清空装箱流水", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            state.ClearBox(box);
            speech.Clear();
            taskFilter = TaskFilter.Pending;
            Choose(box, currentItem);
            baseline = null;
            automaticPacking.Reset();
            status.Text = "流水已清空，可以重新装箱。";
            if (speechSettings.Enabled && speechSettings.ClearEnabled)
                Announce(speechSettings.ForClear());
            Render();
        }

        private void RefreshCounts()
        {
            ConsoleCard card;
            if (taskCards.TryGetValue(currentBox, out card))
                card.UpdateContent();
            specCards[currentItem].UpdateContent();
            RenderLedger();
        }

        private void Finish()
        {
            var box = currentBox;
            if (box == null || box.Completed.HasValue)
                return;
            var message = String.Format("箱号 {0} · 已装 {1} / {2} 只。", box.Label, box.Actual, box.Target);
            if (box.Actual < box.Target)
                message += String.Format("\n还有 {0} 只未装。", box.Target - box.Actual);
            if (MessageBox.Show(this, message + "\n确认完成装箱？", "完成装箱", MessageBoxButtons.YesNo,
                box.Actual < box.Target ? MessageBoxIcon.Warning : MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            state.Complete(box);
            status.Text = "已完成装箱";
            baseline = null;
            automaticPacking.Reset();
            Render();
        }

        private void ConfigureBusiness()
        {
            using (var dialog = new BusinessDialog(speechSettings, speech))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;
                dialog.Settings.Save(SpeechSettings.PathOnDisk);
                speech.Clear();
                speechSettings = dialog.Settings;
                speechWarningShown = false;
                status.Text = "业务配置已保存。";
            }
        }

        private void Configure()
        {
            configuringCameras = true;
            try
            {
                foreach (var preview in cameraPreviews)
                    preview.Stop("配置中");
                using (var dialog = new DeviceDialog(settings,
                    choice => port != null && port.IsOpen && settings.SameScale(choice) ? port : null,
                    () => port == null ? "" : port.PortName, Tare, scale.Stable))
                {
                    dialog.SharedWeight = grams => grams - (baseline ?? 0);
                    var area = Screen.FromControl(this).WorkingArea;
                    dialog.Location = new Point(Math.Max(area.Left, Math.Min(Right - dialog.Width - 12, area.Right - dialog.Width)),
                        Math.Max(area.Top, Math.Min(Top + 79, area.Bottom - dialog.Height)));
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                    {
                        ApplySettings(dialog.Settings, true);
                        status.Text = "系统配置已保存。";
                    }
                }
            }
            finally
            {
                configuringCameras = false;
                automaticPacking.Reset();
                RefreshCameraTags();
            }
        }

        private void ExpandCamera(int lane)
        {
            expandedCamera = lane;
            try
            {
                cameraPreviews[lane].Stop("正在放大预览");
                using (var dialog = new Form())
                {
                    ConsoleUi.ConfigureForm(dialog);
                    dialog.Text = CameraTitle(lane) + "实时视频";
                    dialog.StartPosition = FormStartPosition.CenterParent;
                    dialog.ShowInTaskbar = false;
                    dialog.ClientSize = new Size(920, 560);
                    var live = new CameraPreview { AccessibleName = dialog.Text };
                    var close = ConsoleUi.Button("关闭");
                    close.Anchor = AnchorStyles.Right;
                    close.DialogResult = DialogResult.Cancel;
                    var layout = ConsoleUi.Table(1, 2);
                    layout.Padding = new Padding(10);
                    layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                    layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
                    layout.Controls.Add(live, 0, 0);
                    layout.Controls.Add(close, 0, 1);
                    dialog.CancelButton = close;
                    dialog.Controls.Add(layout);
                    dialog.Shown += delegate
                    {
                        ConsoleUi.FitToDesktop(dialog);
                        var camera = homeCameras[lane];
                        if (camera != null)
                            live.Start(camera);
                        else
                            live.Stop(CameraIsOff(lane) ? "相机已关闭，可在系统配置中启用"
                                : "相机未连接，请在系统配置中选择 USB 相机");
                    };
                    dialog.ShowDialog(this);
                }
            }
            finally
            {
                expandedCamera = -1;
                UpdateCameraPreview(lane);
            }
        }

        private void RefreshCameraTags()
        {
            try
            {
                var devices = CameraIsOff(0) && CameraIsOff(1) ? new UsbCamera[0] : UsbCamera.Find();
                var assigned = DeviceSettings.ResolveCameras(devices, settings.Camera1, settings.Camera2);
                for (int lane = 0; lane < assigned.Length; lane++)
                {
                    homeCameras[lane] = assigned[lane];
                    SetCameraTag(lane == 0 ? cameraOne : cameraTwo, assigned[lane], CameraIsOff(lane));
                    UpdateCameraPreview(lane);
                }
            }
            catch (Exception)
            {
                for (int lane = 0; lane < cameraPreviews.Length; lane++)
                {
                    homeCameras[lane] = null;
                    var tag = lane == 0 ? cameraOne : cameraTwo;
                    bool disabled = CameraIsOff(lane);
                    if (disabled)
                        SetCameraTag(tag, null, true);
                    else
                        tag.SetConnection("", "检测失败", false);
                    if (lane != expandedCamera && !configuringCameras)
                        cameraPreviews[lane].Stop(disabled ? "已关闭" : "相机检测失败");
                }
            }
        }

        private bool CameraIsOff(int lane)
        {
            return (lane == 0 ? settings.Camera1 : settings.Camera2).Length == 0;
        }

        private void UpdateCameraPreview(int lane)
        {
            if (configuringCameras || lane == expandedCamera || closing || Disposing || IsDisposed)
                return;
            var preview = cameraPreviews[lane];
            var camera = homeCameras[lane];
            if (camera == null)
                preview.Stop(CameraIsOff(lane) ? "已关闭" : "未连接");
            else if (preview.PlayingCamera != camera.Id)
                preview.Start(camera);
        }

        private void SetCameraTag(DeviceTag tag, UsbCamera camera, bool disabled)
        {
            var endpoint = camera == null ? "" : String.IsNullOrEmpty(camera.PortName) ? "USB（位置未知）" : camera.PortName;
            tag.SetConnection(endpoint, disabled ? "已关闭" : camera == null ? "未连接" : "● 已识别", camera != null);
            tips.SetToolTip(tag, disabled ? "可在系统配置中启用相机" : camera == null ? "等待 Windows 识别 USB 相机" :
                String.IsNullOrEmpty(camera.Location) ? camera.Name : camera.Name + Environment.NewLine + camera.Location);
        }

        protected override void WndProc(ref Message message)
        {
            const int deviceChange = 0x0219;
            base.WndProc(ref message);
            if (message.Msg == deviceChange && cameraTimer != null && !closing && !Disposing && !IsDisposed)
            {
                cameraTimer.Stop();
                cameraTimer.Start();
            }
        }

        private void ApplySettings(DeviceSettings next, bool save)
        {
            bool reuse = port != null && port.IsOpen && settings.SameScale(next);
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
                automaticPacking.Reset();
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
            baseline = (scale.Reported == null ? null : scale.Reported.Grams) ?? scale.Value;
            automaticPacking.Reset();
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
                foreach (var sample in port.Read())
                {
                    var now = DateTime.UtcNow;
                    scale.Report(sample, now);
                    if (!sample.Grams.HasValue)
                        baseline = null;
                    CountFromScale(sample, now);
                }
                if (!wasOnline || !scale.Online)
                    baseline = null;
                if (!scale.Online && automaticPacking.HasReference)
                {
                    automaticPacking.Reset();
                    status.Text = "称重数据中断，等待重新建立起点。";
                }
                ShowScale();
            }
            catch (IOException error) { Disconnect(); status.Text = "电子秤断开：" + error.Message; }
            catch (InvalidOperationException error) { Disconnect(); status.Text = "电子秤断开：" + error.Message; }
            catch (UnauthorizedAccessException error) { Disconnect(); status.Text = "电子秤断开：" + error.Message; }
            catch (TimeoutException error) { Disconnect(); status.Text = "串口读写超时：" + error.Message; }
        }

        private void CountFromScale(ScaleSample sample, DateTime now)
        {
            if (!AutomaticMode || operatorAction || currentItem == null || currentBox.Completed.HasValue)
                return;
            if (!currentSpec.HasRange)
            {
                status.Text = "当前规格缺少参考克重，请在导入预览中填写。";
                return;
            }
            bool alreadyStarted = automaticPacking.HasReference;
            var difference = automaticPacking.Observe(sample, now, settings.Tolerance, currentSpec.Midpoint);
            if (!difference.HasValue)
            {
                if (!alreadyStarted && automaticPacking.HasReference)
                    status.Text = "称重起点已记录，可放入或取出。";
                else if (alreadyStarted && !automaticPacking.HasReference)
                    status.Text = "称重数据中断，等待重新建立起点。";
                return;
            }
            try
            {
                RecordPackingWeight(Math.Abs(difference.Value), Math.Sign(difference.Value));
                automaticPacking.Commit(sample.Grams.Value);
                RefreshCounts();
            }
            catch (InvalidOperationException error) { status.Text = error.Message; }
            catch (IOException error) { status.Text = "称重流水未保存：" + error.Message; }
            catch (UnauthorizedAccessException error) { status.Text = "称重流水未保存：" + error.Message; }
        }

        private void ShowScale()
        {
            bool live = scale.Online && port != null;
            scaleChip.SetConnection(port == null ? "" : port.PortName,
                live ? "● 在线" : port == null ? "未连接" : "等待", live);
            sampleRate.Text = port == null ? "" : live && scale.Reported != null
                ? scale.Reported.FormatName + (scale.HasWeight ? "" : "  ·  " + scale.Reported.Fault)
                : port.UsesSdk ? port.PortName + (port.OpeningSdk ? " 正在通过顶尖 SDK 连接" : " 已由顶尖 SDK 打开，等待称重数据")
                    : port.ReceivedBytes == 0 ? port.PortName + " 已打开，等待秤返回数据"
                    : port.PortName + " 已收 " + port.ReceivedBytes + " 字节，等待有效称重帧";
            stableStatus.Text = scale.Stable ? "● 称重稳定" : scale.HasWeight ? "○ 重量波动" : live ? "○ 秤状态异常" : "";
            stableStatus.ForeColor = scale.Stable ? ConsoleUi.Green : live && !scale.HasWeight ? ConsoleUi.Red : ConsoleUi.Muted;
            var grams = (scale.Reported == null ? null : scale.Reported.Grams) ?? scale.Value;
            weight.Text = scale.HasWeight ? ScaleSample.FormatGrams(grams - (baseline ?? 0)) : "— 克";
            tare.Enabled = scale.Stable;
        }

        private void Disconnect()
        {
            sampler.Stop();
            var connection = port;
            port = null;
            baseline = null;
            scale.Reset();
            automaticPacking.Reset();
            if (connection != null)
                try { connection.Dispose(); }
                catch (IOException) { }
                catch (InvalidOperationException) { }
            ShowScale();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            closing = true;
            speech.Dispose();
            cameraTimer.Dispose();
            foreach (var preview in cameraPreviews)
                preview.Stop();
            Disconnect();
            sampler.Dispose();
            ReplaceCards(specs);
            ReplaceCards(tasks);
            tips.Dispose();
            base.OnFormClosed(e);
        }

        private void Guard(Action action)
        {
            bool wasOperating = operatorAction;
            operatorAction = true;
            try { action(); }
            catch (Exception error)
            {
                MessageBox.Show(this, error.Message, "操作未完成", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { operatorAction = wasOperating; }
        }
    }
}
