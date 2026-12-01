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
        private readonly DataGridView preview = ConsoleUi.Grid(new BoxPreviewGrid(), "配货单号", "商品名称", "门店名称", "配货数量", "箱号");
        private readonly DataGridView specs = ConsoleUi.Grid("公母", "几两", "最小克重", "最大克重", "绳色");
        private readonly TextBox totals = new TextBox
        {
            Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.None, BackColor = ConsoleUi.Tint, ForeColor = ConsoleUi.Ink
        };
        private readonly Func<string> allocateNumber;
        private readonly Label feedback = ConsoleUi.Label("等待选择配货单");
        private readonly Button confirm = ConsoleUi.Button("确定导入");
        private readonly Button drop = ConsoleUi.Button("点击选择或拖入配货单文件\n.xlsx / .xls / .csv　·　最大 20 MB");

        internal DispatchImport Batch { get; private set; }

        internal ImportDialog() : this(() => DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)) { }

        internal ImportDialog(Func<string> allocateNumber)
        {
            this.allocateNumber = allocateNumber;
            SuspendLayout();
            ConsoleUi.ConfigureForm(this);
            Text = "导入配货单文件";
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(1180, 610);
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
            var help = ConsoleUi.Label("配货单首行须包含：商品名称、门店名称、配货数量、箱号。订单编号可选。\n同门店的空白箱号续接上一箱，Excel 读取第一张工作表。");
            help.BackColor = ConsoleUi.Tint;
            help.Padding = new Padding(10, 0, 10, 0);
            form.Controls.Add(help, 0, 2);
            form.Controls.Add(feedback, 0, 3);
            preview.Columns[0].MinimumWidth = 126;
            preview.Columns[1].FillWeight = 230;
            preview.Columns[2].FillWeight = 145;
            preview.RowTemplate.Height = 31;
            var panels = ConsoleUi.Table(2, 1);
            panels.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
            panels.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65));
            var rules = ConsoleUi.Table(1, 2);
            rules.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            rules.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            rules.Controls.Add(ConsoleUi.Label("绳色规格配置 · 双击单元格可编辑", ConsoleUi.Blue, true), 0, 0);
            specs.ReadOnly = false;
            specs.EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2;
            specs.RowTemplate.Height = 31;
            rules.Controls.Add(specs, 0, 1);
            panels.Controls.Add(rules, 0, 0);
            panels.Controls.Add(preview, 1, 0);
            form.Controls.Add(panels, 0, 4);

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
            var footer = ConsoleUi.Table(2, 1);
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 225));
            footer.Controls.Add(totals, 0, 0);
            footer.Controls.Add(actions, 1, 0);
            form.Controls.Add(footer, 0, 5);
            AcceptButton = confirm;
            CancelButton = cancel;
            Controls.Add(form);
            ResumeLayout(true);
            Shown += delegate { ConsoleUi.FitToDesktop(this); };
        }

        internal void LoadPreview(string path)
        {
            confirm.Enabled = false;
            Batch = null;
            preview.Rows.Clear();
            specs.Rows.Clear();
            totals.Text = "";
            try
            {
                var batch = DispatchImport.Read(path);
                batch.Number = allocateNumber();
                var rows = batch.Boxes.SelectMany(box => box.Items.Select(item => new
                {
                    Box = box, Item = item
                })).Take(101).ToArray();
                foreach (var row in rows.Take(100))
                {
                    var index = preview.Rows.Add(batch.Number, row.Item.Product, row.Box.Store, row.Item.Target, row.Box.Label);
                    preview.Rows[index].Tag = row.Box;
                }
                LoadSpecs(batch);
                totals.Text = PackingState.BoxTotals(batch.Boxes);
                Batch = batch;
                feedback.ForeColor = ConsoleUi.Green;
                feedback.Text = String.Format("✓ 已通过格式校验　{0}　{1} 箱 / {2} 只{3}",
                    Path.GetFileName(path), batch.Boxes.Count, batch.Boxes.Sum(box => box.Target),
                    rows.Length > 100 ? "　·　显示前 100 条明细" : "");
                confirm.Enabled = true;
            }
            catch (Exception error)
            {
                feedback.ForeColor = ConsoleUi.Red;
                feedback.Text = "无法导入：" + error.Message;
            }
        }

        private void LoadSpecs(DispatchImport batch)
        {
            var entries = batch.Boxes.SelectMany(box => box.Items).Select(item => new { Item = item, Spec = item.Spec });
            var groups = entries.GroupBy(entry => new
            {
                entry.Spec.Sex, entry.Spec.Liang, entry.Spec.Minimum, entry.Spec.Maximum, entry.Spec.Rope,
                Product = entry.Spec.Liang.HasValue || entry.Spec.HasRange ? "" : entry.Item.Product
            });
            foreach (var group in groups)
            {
                var key = group.Key;
                var index = specs.Rows.Add(key.Sex, key.Liang, key.Minimum > 0 ? (decimal?)key.Minimum : null,
                    key.Maximum > 0 ? (decimal?)key.Maximum : null, key.Rope);
                specs.Rows[index].Tag = group.Select(entry => entry.Item).ToArray();
                string products = String.Join("、", group.Select(entry => entry.Item.Product).Distinct());
                foreach (DataGridViewCell cell in specs.Rows[index].Cells)
                    cell.ToolTipText = products;
            }
        }

        private void ApplySpecs()
        {
            if (!specs.EndEdit())
                throw new InvalidOperationException("请先完成规格编辑。");
            var edited = new List<KeyValuePair<PackingItem[], ProductSpec>>();
            foreach (DataGridViewRow row in specs.Rows)
            {
                string sex = CellText(row, 0), rope = CellText(row, 4);
                if (sex == "公") sex = "公蟹";
                if (sex == "母") sex = "母蟹";
                var liang = Number(row, 1);
                var min = Number(row, 2);
                var max = Number(row, 3);
                if (sex != "" && sex != "公蟹" && sex != "母蟹")
                    throw new InvalidOperationException("公母列可填写公蟹或母蟹。");
                if (liang.HasValue && liang.Value <= 0)
                    throw new InvalidOperationException("几两须为正数。");
                var specification = new ProductSpec { Sex = sex, Rope = rope, Liang = liang,
                    Minimum = min ?? 0, Maximum = max ?? 0 };
                if ((min.HasValue || max.HasValue) && !specification.HasRange)
                    throw new InvalidOperationException("请填写有效的最小、最大克重，最大值不得小于最小值。");
                edited.Add(new KeyValuePair<PackingItem[], ProductSpec>((PackingItem[])row.Tag, specification));
            }
            foreach (var group in edited)
                foreach (var item in group.Key)
                    item.ConfiguredSpec = new ProductSpec
                    {
                        Sex = group.Value.Sex, Liang = group.Value.Liang, Rope = group.Value.Rope,
                        Minimum = group.Value.Minimum, Maximum = group.Value.Maximum
                    };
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
        private const int BoxColumn = 4;

        protected override void OnCellPainting(DataGridViewCellPaintingEventArgs e)
        {
            base.OnCellPainting(e);
            if (e.RowIndex < 0 || e.ColumnIndex != BoxColumn || Rows[e.RowIndex].Tag == null)
                return;
            bool end = e.RowIndex + 1 == Rows.Count || Rows[e.RowIndex + 1].Tag != Rows[e.RowIndex].Tag;
            using (var fill = new SolidBrush(ConsoleUi.Tint))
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
            for (int i = first; i < limit;)
            {
                var box = Rows[i].Tag as PackingBox;
                int next = i + 1;
                while (next < limit && Rows[next].Tag == box)
                    next++;
                if (box != null)
                {
                    var region = Rectangle.Union(GetCellDisplayRectangle(BoxColumn, i, true),
                        GetCellDisplayRectangle(BoxColumn, next - 1, true));
                    TextRenderer.DrawText(e.Graphics, box.Label, ConsoleUi.BoldFont, region, ConsoleUi.Blue,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                }
                i = next;
            }
        }

        protected override void OnScroll(ScrollEventArgs e)
        {
            base.OnScroll(e);
            InvalidateColumn(BoxColumn);
        }
    }
}
