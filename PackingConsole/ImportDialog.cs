using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace TuichePacking
{
    internal sealed class ImportDialog : Form
    {
        private readonly DataGridView preview = ConsoleUi.Grid(new BoxPreviewGrid(), "订单编号 / 配货批次", "商品名称", "门店名称", "配货数量", "箱号");
        private readonly Label feedback = ConsoleUi.Label("等待选择配货单");
        private readonly Button confirm = ConsoleUi.Button("确定导入");
        private readonly Button drop = ConsoleUi.Button("点击选择或拖入配货单文件\n.xlsx / .xls / .csv　·　最大 20 MB");

        internal DispatchImport Batch { get; private set; }

        internal ImportDialog()
        {
            SuspendLayout();
            ConsoleUi.ConfigureForm(this);
            Text = "导入配货单文件";
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(850, 510);
            MinimumSize = new Size(690, 445);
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
            preview.Columns[1].FillWeight = 230;
            preview.Columns[2].FillWeight = 145;
            preview.RowTemplate.Height = 31;
            form.Controls.Add(preview, 0, 4);

            var cancel = ConsoleUi.Button("取消");
            cancel.DialogResult = DialogResult.Cancel;
            ConsoleUi.Accent(confirm, ConsoleUi.Blue);
            confirm.DialogResult = DialogResult.OK;
            confirm.Enabled = false;
            var actions = ConsoleUi.Flow(confirm, cancel);
            actions.FlowDirection = FlowDirection.RightToLeft;
            form.Controls.Add(actions, 0, 5);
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
            try
            {
                var batch = DispatchImport.Read(path);
                var rows = batch.Boxes.SelectMany(box => box.Items.Select(item => new
                {
                    Box = box, Item = item
                })).Take(101).ToArray();
                foreach (var row in rows.Take(100))
                {
                    var index = preview.Rows.Add(row.Box.Order, row.Item.Product, row.Box.Store, row.Item.Target, row.Box.Label);
                    preview.Rows[index].Tag = row.Box;
                }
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
