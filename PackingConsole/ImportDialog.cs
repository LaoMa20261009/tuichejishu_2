using System;
using System.Drawing;
using System.IO;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace TuichePacking
{
    internal sealed class ImportDialog : Form
    {
        private const int DeleteSpecColumn = 5;
        private readonly DataGridView preview = ConsoleUi.Grid(new BoxPreviewGrid(), "配货单号", "商品名称", "门店名称", "绳色", "配货数量", "箱号");
        private readonly DataGridView specs = ConsoleUi.Grid("公母", "几两", "最小克重", "最大克重", "绳色");
        private readonly Label totals = ConsoleUi.Label("", ConsoleUi.Ink, true);
        private readonly PackingState state;
        private readonly Label feedback = ConsoleUi.Label("等待选择配货单");
        private readonly Button confirm = ConsoleUi.Button("确定导入");
        private readonly Button addSpec = ConsoleUi.Button("+ 添加规格");
        private readonly Button drop = ConsoleUi.Button("点击选择或拖入配货单文件\n.xlsx / .xls / .csv　·　最大 20 MB");
        private readonly HashSet<SpecRule> displayedRules = new HashSet<SpecRule>();

        internal DispatchImport Batch { get; private set; }

        internal ImportDialog() : this(null) { }

        internal ImportDialog(PackingState state)
        {
            this.state = state;
            SuspendLayout();
            ConsoleUi.ConfigureForm(this);
            Text = "导入配货单文件";
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(1280, 610);
            MinimumSize = new Size(850, 480);
            ShowInTaskbar = false;
            var form = ConsoleUi.Table(1, 6);
            form.Padding = new Padding(14);
            foreach (var height in new[] { 35, 84, 51, 37 })
                form.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            form.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            form.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));

            form.Controls.Add(ConsoleUi.Label("▤　导入配货单文件　　支持 Excel / CSV 格式", ConsoleUi.Blue, true), 0, 0);
            drop.Dock = DockStyle.Fill;
            drop.AllowDrop = true;
            drop.FlatAppearance.BorderColor = ConsoleUi.Blue;
            drop.Click += delegate
            {
                using (var chooser = new OpenFileDialog { Filter = "配货单 (*.xlsx;*.xls;*.csv)|*.xlsx;*.xls;*.csv" })
                    if (chooser.ShowDialog(this) == DialogResult.OK)
                        LoadPreview(chooser.FileName);
            };
            drop.DragEnter += delegate(object sender, DragEventArgs args)
            {
                var paths = args.Data.GetData(DataFormats.FileDrop) as string[];
                args.Effect = paths != null && paths.Length == 1 ? DragDropEffects.Copy : DragDropEffects.None;
            };
            drop.DragDrop += delegate(object sender, DragEventArgs args)
            {
                var paths = args.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths != null && paths.Length == 1)
                    LoadPreview(paths[0]);
            };
            form.Controls.Add(drop, 0, 1);
            var help = ConsoleUi.Label("配货单首行必须包含商品名称、门店名称、配货数量、箱号、绳色，订单编号可选。\n同门店的空白箱号续接上一箱，Excel 读取第一张工作表。");
            help.BackColor = ConsoleUi.Tint;
            help.Padding = new Padding(10, 0, 10, 0);
            form.Controls.Add(help, 0, 2);
            form.Controls.Add(feedback, 0, 3);
            preview.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
            for (int column = 1; column <= 3; column++)
            {
                preview.Columns[column].DefaultCellStyle.WrapMode = DataGridViewTriState.True;
                preview.Columns[column].DefaultCellStyle.Padding = new Padding(4, 2, 4, 2);
            }
            preview.RowTemplate.Height = 49;
            preview.RowTemplate.MinimumHeight = 49;
            preview.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCellsExceptHeaders;
            var panels = ConsoleUi.Table(2, 2);
            panels.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 27));
            panels.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 73));
            panels.RowStyles.Add(new RowStyle(SizeType.Absolute, 37));
            panels.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var rulesHeader = ConsoleUi.Table(2, 1);
            rulesHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            rulesHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 94));
            rulesHeader.Controls.Add(ConsoleUi.Label("绳色规格配置 · 双击编辑", ConsoleUi.Blue, true), 0, 0);
            addSpec.Dock = DockStyle.Fill;
            addSpec.Enabled = false;
            addSpec.Click += delegate { AddSpec(); };
            rulesHeader.Controls.Add(addSpec, 1, 0);
            panels.Controls.Add(rulesHeader, 0, 0);
            specs.ReadOnly = false;
            specs.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
            specs.SelectionMode = DataGridViewSelectionMode.CellSelect;
            specs.EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2;
            specs.RowTemplate.Height = 49;
            specs.Columns.Add(new DataGridViewButtonColumn
            {
                HeaderText = "", Text = "删除规格", UseColumnTextForButtonValue = true,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 34, ReadOnly = true
            });
            specs.CellPainting += PaintDeleteButton;
            specs.CellContentClick += delegate(object sender, DataGridViewCellEventArgs args)
            {
                if (args.RowIndex >= 0 && args.ColumnIndex == DeleteSpecColumn)
                    DeleteSpec(args.RowIndex);
            };
            panels.Controls.Add(specs, 0, 1);
            panels.Controls.Add(preview, 1, 1);
            form.Controls.Add(panels, 0, 4);
            preview.SizeChanged += delegate { LayoutPreviewColumns(); };
            preview.RowHeightChanged += delegate(object sender, DataGridViewRowEventArgs args)
            {
                int row = args.Row.Index;
                if (row >= 0 && row < specs.Rows.Count)
                    specs.Rows[row].Height = args.Row.Height;
            };

            var cancel = ConsoleUi.Button("取消");
            cancel.DialogResult = DialogResult.Cancel;
            ConsoleUi.Accent(confirm, ConsoleUi.Blue);
            confirm.Click += delegate
            {
                try
                {
                    ApplySpecs();
                    DialogResult = DialogResult.OK;
                }
                catch (InvalidOperationException error)
                {
                    feedback.ForeColor = ConsoleUi.Red;
                    feedback.Text = error.Message;
                }
            };
            confirm.Enabled = false;
            var actions = ConsoleUi.Flow(confirm, cancel);
            actions.FlowDirection = FlowDirection.RightToLeft;
            actions.Padding = new Padding(0, 3, 0, 0);
            var footer = ConsoleUi.Table(2, 1);
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 225));
            footer.Controls.Add(totals, 0, 0);
            totals.BackColor = Color.Transparent;
            footer.Controls.Add(actions, 1, 0);
            form.Controls.Add(footer, 0, 5);
            AcceptButton = confirm;
            CancelButton = cancel;
            Controls.Add(form);
            ResumeLayout(true);
            Shown += delegate
            {
                ConsoleUi.FitToDesktop(this);
                LayoutPreviewColumns();
            };
        }

        private void LayoutPreviewColumns()
        {
            if (!preview.IsHandleCreated || preview.ClientSize.Width < 1)
                return;
            using (var drawing = preview.CreateGraphics())
            {
                int idWidth = ConsoleUi.Px(drawing, 156);
                int ropeWidth = ConsoleUi.Px(drawing, 80);
                int countWidth = ConsoleUi.Px(drawing, 92);
                int boxWidth = ConsoleUi.Px(drawing, 64);
                int available = preview.ClientSize.Width - idWidth - ropeWidth - countWidth - boxWidth
                    - SystemInformation.VerticalScrollBarWidth - 2;
                preview.Columns[0].Width = idWidth;
                preview.Columns[1].Width = Math.Max(ConsoleUi.Px(drawing, 120), available * 55 / 100);
                preview.Columns[2].Width = Math.Max(ConsoleUi.Px(drawing, 100), available - preview.Columns[1].Width);
                preview.Columns[3].Width = ropeWidth;
                preview.Columns[4].Width = countWidth;
                preview.Columns[5].Width = boxWidth;
                int deleteWidth = ConsoleUi.Px(drawing, 34);
                int specWidth = specs.ClientSize.Width - deleteWidth - SystemInformation.VerticalScrollBarWidth - 2;
                specs.Columns[DeleteSpecColumn].Width = deleteWidth;
                for (int index = 0; index < DeleteSpecColumn; index++)
                {
                    var col = specs.Columns[index];
                    int header = TextRenderer.MeasureText(drawing, col.HeaderText, specs.ColumnHeadersDefaultCellStyle.Font).Width;
                    col.Width = Math.Max(header + ConsoleUi.Px(drawing, 6), specWidth / DeleteSpecColumn);
                }
                preview.ColumnHeadersHeight = specs.ColumnHeadersHeight = ConsoleUi.Px(drawing, 32);
                int rowHeight = ConsoleUi.Px(drawing, 49);
                preview.RowTemplate.MinimumHeight = rowHeight;
                specs.RowTemplate.Height = rowHeight;
                foreach (DataGridViewRow row in preview.Rows)
                    row.MinimumHeight = rowHeight;
                for (int row = 0; row < specs.Rows.Count; row++)
                    specs.Rows[row].Height = row < preview.Rows.Count ? preview.Rows[row].Height : rowHeight;
            }
        }

        internal void LoadPreview(string path)
        {
            confirm.Enabled = addSpec.Enabled = false;
            Batch = null;
            specs.CancelEdit();
            if (specs.ContainsFocus)
                drop.Focus();
            preview.Rows.Clear();
            specs.Rows.Clear();
            displayedRules.Clear();
            totals.Text = "";
            try
            {
                var batch = DispatchImport.Read(path);
                PackingState.PrepareNumbers(batch, state);
                var rows = batch.Boxes.SelectMany(box => box.Items.Select(item => new
                {
                    Box = box, Item = item
                })).Take(101).ToArray();
                foreach (var row in rows.Take(100))
                {
                    var index = preview.Rows.Add(row.Box.DispatchNumber, row.Item.Product, row.Box.Store,
                        row.Item.SourceRope, row.Item.Target, row.Box.Label);
                    preview.Rows[index].Tag = row.Box;
                    preview.Rows[index].Cells[1].ToolTipText = row.Item.Product;
                    preview.Rows[index].Cells[2].ToolTipText = row.Box.Store;
                }
                LoadSpecs(batch);
                totals.Text = PackingState.BoxTotals(batch.Boxes);
                Batch = batch;
                feedback.ForeColor = ConsoleUi.Green;
                feedback.Text = String.Format("✓ 已通过格式校验　{0}　{1} 箱 / {2} 只{3}　·　确认后替换当前任务和流水",
                    Path.GetFileName(path), batch.Boxes.Count, batch.Boxes.Sum(box => box.Target),
                    rows.Length > 100 ? "　·　显示前 100 条明细" : "");
                confirm.Enabled = addSpec.Enabled = true;
            }
            catch (Exception error)
            {
                feedback.ForeColor = ConsoleUi.Red;
                feedback.Text = "无法导入：" + error.Message;
            }
        }

        private void LoadSpecs(DispatchImport batch)
        {
            var saved = state == null ? new SpecRule[0] : state.SpecRules.ToArray();
            var sourceRules = saved.Where(rule => rule.SourceKey != null).ToDictionary(rule => rule.SourceKey);
            var addedRules = saved.Where(rule => rule.SourceKey == null).ToDictionary(rule => ColorSpecKey(rule.Spec));
            var entries = batch.Boxes.SelectMany(box => box.Items).Select(item => new { Item = item, Spec = item.Spec });
            var groups = new Dictionary<SpecRule, List<PackingItem>>();
            foreach (var group in entries.GroupBy(entry => entry.Spec.SourceKey))
            {
                var source = group.First().Spec;
                SpecRule rule;
                if (!sourceRules.TryGetValue(group.Key, out rule) && !addedRules.TryGetValue(ColorSpecKey(source), out rule))
                    rule = new SpecRule { SourceKey = group.Key, Spec = source };
                List<PackingItem> items;
                if (!groups.TryGetValue(rule, out items))
                    groups.Add(rule, items = new List<PackingItem>());
                items.AddRange(group.Select(entry => entry.Item));
            }
            foreach (var group in groups)
            {
                displayedRules.Add(group.Key);
                AddSpecRow(group.Key, group.Value, group.Value[0].SourceRope);
            }
            specs.CurrentCell = null;
        }

        private static Tuple<string, string> ColorSpecKey(ProductSpec spec)
        {
            return Tuple.Create(spec.DimensionsKey, spec.Rope ?? "");
        }

        private void AddSpecRow(SpecRule rule, List<PackingItem> items, string sourceRope)
        {
            var spec = rule.Spec;
            int index = specs.Rows.Add(spec.Sex, spec.Liang, spec.Minimum > 0 ? (decimal?)spec.Minimum : null,
                spec.Maximum > 0 ? (decimal?)spec.Maximum : null, sourceRope ?? spec.Rope);
            var row = specs.Rows[index];
            if (index < preview.Rows.Count)
                row.Height = preview.Rows[index].Height;
            row.Tag = new KeyValuePair<SpecRule, List<PackingItem>>(rule, items);
            string products = String.Join("、", items.Select(item => item.Product).Distinct());
            foreach (DataGridViewCell cell in row.Cells)
                cell.ToolTipText = products;
            row.Cells[DeleteSpecColumn].ToolTipText = "删除这条规格配置";
        }

        private void DeleteSpec(int index)
        {
            if (!specs.EndEdit())
                return;
            var rule = (KeyValuePair<SpecRule, List<PackingItem>>)specs.Rows[index].Tag;
            foreach (var item in rule.Value)
                item.ConfiguredSpec = null;
            specs.Rows.RemoveAt(index);
            LayoutPreviewColumns();
        }

        private void PaintDeleteButton(object sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex != DeleteSpecColumn)
                return;
            bool selected = (e.State & DataGridViewElementStates.Selected) != 0;
            using (var brush = new SolidBrush(selected ? e.CellStyle.SelectionBackColor : e.CellStyle.BackColor))
                e.Graphics.FillRectangle(brush, e.CellBounds);
            e.Paint(e.ClipBounds, DataGridViewPaintParts.Border | DataGridViewPaintParts.Focus);
            int size = ConsoleUi.Px(e.Graphics, 12);
            int left = e.CellBounds.Left + (e.CellBounds.Width - size) / 2;
            int lid = e.CellBounds.Top + (e.CellBounds.Height - size) / 2;
            int inset = ConsoleUi.Px(e.Graphics, 2);
            using (var pen = new Pen(ConsoleUi.Muted, ConsoleUi.Px(e.Graphics, 1)))
            {
                e.Graphics.DrawRectangle(pen, left + inset, lid + inset, size - 2 * inset, size - inset);
                e.Graphics.DrawLine(pen, left, lid, left + size, lid);
                e.Graphics.DrawLine(pen, left + size / 3, lid - inset, left + size * 2 / 3, lid - inset);
            }
            e.Handled = true;
        }

        private void AddSpec()
        {
            if (!specs.EndEdit())
                return;
            AddSpecRow(new SpecRule { Spec = new ProductSpec() }, new List<PackingItem>(), null);
            specs.CurrentCell = specs.Rows[specs.Rows.Count - 1].Cells[0];
            specs.Focus();
            specs.BeginEdit(true);
        }

        private void ApplySpecs()
        {
            if (!specs.EndEdit())
                throw new InvalidOperationException("请先完成规格编辑。");
            var edited = new List<KeyValuePair<SpecRule, List<PackingItem>>>();
            var manualKeys = new HashSet<Tuple<string, string>>();
            foreach (DataGridViewRow row in specs.Rows)
            {
                var original = (KeyValuePair<SpecRule, List<PackingItem>>)row.Tag;
                string sex = CellText(row, 0), rope = CellText(row, 4);
                if (sex == "公") sex = "公蟹";
                if (sex == "母") sex = "母蟹";
                var liang = Number(row, 1);
                var min = Number(row, 2);
                var max = Number(row, 3);
                if (original.Key.SourceKey == null && sex == "" && rope == "" && !liang.HasValue && !min.HasValue && !max.HasValue)
                    continue;
                if (rope == "")
                    throw new InvalidOperationException("第 " + (row.Index + 1) + " 条规格须填写绳色。");
                if (sex != "" && sex != "公蟹" && sex != "母蟹")
                    throw new InvalidOperationException("公母列可填写公蟹或母蟹。");
                if (liang.HasValue && liang.Value <= 0)
                    throw new InvalidOperationException("几两须为正数。");
                var specification = new ProductSpec { Sex = sex, Rope = rope, Liang = liang,
                    Minimum = min ?? 0, Maximum = max ?? 0 };
                if ((min.HasValue || max.HasValue) && !specification.HasRange)
                    throw new InvalidOperationException("请填写有效的最小、最大克重，最大值不得小于最小值。");
                if (original.Key.SourceKey == null)
                {
                    if (sex == "" || !liang.HasValue || !specification.HasRange)
                        throw new InvalidOperationException("新增规格须填写公母、几两和克重范围。");
                    if (!manualKeys.Add(ColorSpecKey(specification)))
                        throw new InvalidOperationException("新增规格的公母、几两、克重范围和绳色重复，请修改其中一行。");
                }
                edited.Add(new KeyValuePair<SpecRule, List<PackingItem>>(
                    new SpecRule { SourceKey = original.Key.SourceKey, Spec = specification }, original.Value));
            }
            foreach (var group in edited)
                foreach (var item in group.Value)
                    item.ConfiguredSpec = group.Key.Spec.Copy();
            Batch.SpecRules = edited.Select(group => group.Key).ToList();
            if (state != null)
                Batch.SpecRules.AddRange(state.SpecRules.Where(rule => !displayedRules.Contains(rule)
                    && (rule.SourceKey != null || !manualKeys.Contains(ColorSpecKey(rule.Spec)))));
        }

        private static string CellText(DataGridViewRow row, int column)
        {
            return Convert.ToString(row.Cells[column].Value, CultureInfo.CurrentCulture).Trim();
        }

        private static decimal? Number(DataGridViewRow row, int column)
        {
            var value = CellText(row, column);
            if (value.Length == 0)
                return null;
            decimal number;
            if (!Decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out number)
                && !Decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out number))
                throw new InvalidOperationException("第 " + (row.Index + 1) + " 条规格的数值格式无效。");
            return number;
        }
    }
    internal sealed class BoxPreviewGrid : ConsoleGrid
    {
        private const int DispatchColumn = 0;
        private const int BoxColumn = 5;

        protected override void OnCellPainting(DataGridViewCellPaintingEventArgs e)
        {
            base.OnCellPainting(e);
            if (e.RowIndex < 0 || (e.ColumnIndex != BoxColumn && e.ColumnIndex != DispatchColumn) || Rows[e.RowIndex].Tag == null)
                return;
            bool end = e.RowIndex + 1 == Rows.Count || Rows[e.RowIndex + 1].Tag != Rows[e.RowIndex].Tag;
            using (var fill = new SolidBrush(e.ColumnIndex == BoxColumn ? ConsoleUi.Tint : Color.White))
                e.Graphics.FillRectangle(fill, e.CellBounds);
            using (var border = new Pen(GridColor))
            {
                e.Graphics.DrawLine(border, e.CellBounds.Left, e.CellBounds.Top, e.CellBounds.Left, e.CellBounds.Bottom);
                if (end)
                    e.Graphics.DrawLine(border, e.CellBounds.Left, e.CellBounds.Bottom - 1, e.CellBounds.Right, e.CellBounds.Bottom - 1);
            }
            e.Handled = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int first = FirstDisplayedScrollingRowIndex;
            if (first < 0)
                return;
            int limit = Math.Min(Rows.Count, first + DisplayedRowCount(true));
            DrawGroups(e.Graphics, first, limit, DispatchColumn);
            DrawGroups(e.Graphics, first, limit, BoxColumn);
        }

        private void DrawGroups(Graphics drawing, int first, int limit, int column)
        {
            for (int i = first; i < limit;)
            {
                var group = Rows[i].Tag;
                int next = i + 1;
                while (next < limit && Rows[next].Tag == group)
                    next++;
                if (group != null)
                {
                    var region = Rectangle.Union(GetCellDisplayRectangle(column, i, true),
                        GetCellDisplayRectangle(column, next - 1, true));
                    string label = Convert.ToString(Rows[i].Cells[column].Value);
                    const TextFormatFlags alignment = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;
                    if (column == DispatchColumn)
                        ConsoleUi.DrawFittedText(drawing, label, ConsoleUi.BoldFont, Rectangle.Inflate(region, -4, 0), ConsoleUi.Blue, alignment);
                    else
                        TextRenderer.DrawText(drawing, label, ConsoleUi.BoldFont, region, ConsoleUi.Blue, alignment | TextFormatFlags.EndEllipsis);
                }
                i = next;
            }
        }

        protected override void OnScroll(ScrollEventArgs e)
        {
            base.OnScroll(e);
            InvalidateColumn(DispatchColumn);
            InvalidateColumn(BoxColumn);
        }
    }
}
