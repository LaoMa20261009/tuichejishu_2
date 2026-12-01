using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace TuichePacking
{
    internal static class ConsoleUi
    {
        internal static readonly Color Canvas = Color.FromArgb(246, 249, 255);
        internal static readonly Color Tint = Color.FromArgb(237, 243, 255);
        internal static readonly Color Line = Color.FromArgb(218, 230, 250);
        internal static readonly Color Ink = Color.FromArgb(11, 28, 48);
        internal static readonly Color Muted = Color.FromArgb(76, 89, 104);
        internal static readonly Color Blue = Color.FromArgb(0, 97, 148);
        internal static readonly Color Green = Color.FromArgb(0, 105, 71);
        internal static readonly Color Mint = Color.FromArgb(223, 246, 237);
        internal static readonly Color Red = Color.FromArgb(168, 25, 30);
        internal static readonly Color Rose = Color.FromArgb(251, 237, 237);

        internal static readonly Font BoldFont = new Font(SystemFonts.MessageBoxFont, FontStyle.Bold);

        internal static Label Label(string text, Color? color = null, bool bold = false)
        {
            return new Label
            {
                Text = text, ForeColor = color ?? Ink, Dock = DockStyle.Fill,
                AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft,
                Font = bold ? BoldFont : SystemFonts.MessageBoxFont
            };
        }

        internal static Button Button(string text)
        {
            var button = new ConsoleButton
            {
                Text = text, Width = 95, Height = 33, FlatStyle = FlatStyle.Flat,
                BackColor = Tint, ForeColor = Ink, UseVisualStyleBackColor = false,
                Cursor = Cursors.Hand
            };
            button.FlatAppearance.BorderColor = Line;
            return button;
        }

        internal static void Accent(Button button, Color color)
        {
            button.BackColor = color;
            button.ForeColor = Color.White;
            button.FlatAppearance.BorderColor = color;
        }

        internal static TableLayoutPanel Table(int columns, int rows)
        {
            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = columns, RowCount = rows,
                Margin = Padding.Empty, BackColor = Color.Transparent
            };
            if (rows == 1)
                layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            return layout;
        }

        internal static FlowLayoutPanel Flow(params Control[] controls)
        {
            var flow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty
            };
            flow.Controls.AddRange(controls);
            return flow;
        }

        internal static DataGridView Grid(params string[] headers)
        {
            return Grid(new ConsoleGrid(), headers);
        }

        internal static DataGridView Grid(DataGridView grid, params string[] headers)
        {
            grid.Dock = DockStyle.Fill;
            grid.ReadOnly = true;
            grid.MultiSelect = false;
            grid.RowHeadersVisible = false;
            grid.AllowUserToAddRows = grid.AllowUserToDeleteRows = grid.AllowUserToResizeRows = false;
            grid.BackgroundColor = Color.White;
            grid.BorderStyle = BorderStyle.None;
            grid.GridColor = Line;
            grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            grid.ColumnHeadersHeight = 33;
            grid.EnableHeadersVisualStyles = false;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;

            grid.RowTemplate.Height = 43;
            grid.DefaultCellStyle.ForeColor = Ink;
            grid.DefaultCellStyle.SelectionBackColor = Tint;
            grid.DefaultCellStyle.SelectionForeColor = Ink;
            grid.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            grid.AlternatingRowsDefaultCellStyle.BackColor = Canvas;
            grid.ColumnHeadersDefaultCellStyle.BackColor = Tint;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Muted;
            grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            foreach (var header in headers)
                grid.Columns.Add(new DataGridViewTextBoxColumn
                {
                    HeaderText = header, SortMode = DataGridViewColumnSortMode.NotSortable
                });
            return grid;
        }
        internal static Color SolidBackground(Control control)
        {
            for (var parent = control.Parent; parent != null; parent = parent.Parent)
                if (parent.BackColor.A == 255)
                    return parent.BackColor;
            return Canvas;
        }

        internal static GraphicsPath Rounded(Rectangle bounds, int radius)
        {
            var shape = new GraphicsPath();
            if (bounds.Width < radius || bounds.Height < radius)
            {
                shape.AddRectangle(bounds);
                return shape;
            }
            shape.AddArc(bounds.Left, bounds.Top, radius, radius, 180, 90);
            shape.AddArc(bounds.Right - radius, bounds.Top, radius, radius, 270, 90);
            shape.AddArc(bounds.Right - radius, bounds.Bottom - radius, radius, radius, 0, 90);
            shape.AddArc(bounds.Left, bounds.Bottom - radius, radius, radius, 90, 90);
            shape.CloseFigure();
            return shape;
        }

    }

    internal class ConsoleGrid : DataGridView
    {
        internal ConsoleGrid() { DoubleBuffered = true; }
    }

    internal sealed class ConsoleFlow : FlowLayoutPanel
    {
        internal ConsoleFlow() { DoubleBuffered = true; }
    }

    internal sealed class ConsoleButton : Button
    {
        internal ConsoleButton() { DoubleBuffered = true; }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(ConsoleUi.SolidBackground(this));
            if (Width < 10 || Height < 6) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var fill = Enabled ? BackColor : ConsoleUi.Tint;
            if (Enabled && ClientRectangle.Contains(PointToClient(Cursor.Position)))
                fill = ControlPaint.Light(fill, 0.16f);
            using (var path = ConsoleUi.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), 6))
            using (var brush = new SolidBrush(fill))
            using (var border = new Pen(Enabled ? FlatAppearance.BorderColor : ConsoleUi.Line))
            {
                e.Graphics.FillPath(brush, path);
                e.Graphics.DrawPath(border, path);
            }
            TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(4, 1, Width - 8, Height - 2),
                Enabled ? ForeColor : ConsoleUi.Muted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -4, -4));
        }
    }

    internal sealed class ConsoleBadge : Label
    {
        internal ConsoleBadge()
        {
            Font = ConsoleUi.BoldFont;
            DoubleBuffered = true;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(ConsoleUi.SolidBackground(this));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < 10 || Height < 6) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var shape = ConsoleUi.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), 9))
            using (var fill = new SolidBrush(BackColor))
                e.Graphics.FillPath(fill, shape);
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }
    }

    internal sealed class LedgerGrid : ConsoleGrid
    {
        protected override void OnCellPainting(DataGridViewCellPaintingEventArgs e)
        {
            base.OnCellPainting(e);
            if (e.RowIndex < 0 || !(e.ColumnIndex == 0 || e.ColumnIndex == 2 || e.ColumnIndex == 3))
                return;
            var value = Convert.ToString(e.FormattedValue);
            if (value.Length == 0)
                return;
            e.Paint(e.CellBounds, DataGridViewPaintParts.Background | DataGridViewPaintParts.Border
                | DataGridViewPaintParts.SelectionBackground);
            bool correction = Convert.ToString(Rows[e.RowIndex].Cells[0].Value) == "调整纠错";
            var text = correction ? ConsoleUi.Red : e.ColumnIndex == 0 ? ConsoleUi.Blue : ConsoleUi.Green;
            var tint = correction ? Color.FromArgb(247, 213, 213)
                : e.ColumnIndex == 0 ? ConsoleUi.Line : ConsoleUi.Mint;
            var size = TextRenderer.MeasureText(value, ConsoleUi.BoldFont);
            var width = Math.Max(1, Math.Min(size.Width + 9, e.CellBounds.Width - 8));
            var height = Math.Min(24, e.CellBounds.Height - 4);
            var chip = new Rectangle(e.CellBounds.X + (e.CellBounds.Width - width) / 2,
                e.CellBounds.Y + (e.CellBounds.Height - height) / 2, width, height);
            using (var path = ConsoleUi.Rounded(chip, 8))
            using (var brush = new SolidBrush(tint))
            {
                var mode = e.Graphics.SmoothingMode;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.FillPath(brush, path);
                e.Graphics.SmoothingMode = mode;
            }
            TextRenderer.DrawText(e.Graphics, value, ConsoleUi.BoldFont, chip, text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            e.Handled = true;
        }
    }

    internal sealed class DeviceTag : Label
    {
        internal string Device { get; set; }

        internal DeviceTag(string device)
        {
            Device = device;
            Dock = DockStyle.Fill;
            AccessibleName = device;
            Font = ConsoleUi.BoldFont;
            DoubleBuffered = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Color.White);
            if (Width < 10 || Height < 13) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var background = ConsoleUi.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), 8))
            using (var fill = new SolidBrush(ConsoleUi.Tint))
            using (var pen = new Pen(ConsoleUi.Line))
            {
                e.Graphics.FillPath(fill, background);
                e.Graphics.DrawPath(pen, background);
            }
            int badgeWidth = TextRenderer.MeasureText(Text, Font).Width + 12;
            var badge = new Rectangle(Math.Max(6, Width - badgeWidth - 7), 6, badgeWidth, Height - 12);
            if (badge.Height <= 0)
                return;
            using (var path = ConsoleUi.Rounded(badge, 6))
            using (var fill = new SolidBrush(ForeColor == ConsoleUi.Green ? ConsoleUi.Mint : ConsoleUi.Line))
                e.Graphics.FillPath(fill, path);
            TextRenderer.DrawText(e.Graphics, Text, Font, badge, ForeColor,
                TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.SingleLine);
            TextRenderer.DrawText(e.Graphics, Device, Font, new Rectangle(7, 0, Math.Max(0, badge.Left - 10), Height), ConsoleUi.Ink,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        }
    }

    internal sealed class ConsoleCard : Panel
    {
        internal Color Outline = ConsoleUi.Line;
        internal Action UpdateContent;

        internal void SetOutline(Color color)
        {
            if (Outline == color)
                return;
            Outline = color;
            Invalidate();
        }

        internal ConsoleCard()
        {
            DoubleBuffered = true;
            BackColor = Color.White;
            Padding = new Padding(10);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Width < 10 || Height < 10)
                return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = new GraphicsPath())
            using (var pen = new Pen(Outline, Outline == ConsoleUi.Line ? 1 : 2))
            {
                int w = Width - 2, h = Height - 2, r = 9;
                path.AddArc(1, 1, r, r, 180, 90);
                path.AddArc(w - r, 1, r, r, 270, 90);
                path.AddArc(w - r, h - r, r, r, 0, 90);
                path.AddArc(1, h - r, r, r, 90, 90);
                path.CloseFigure();
                e.Graphics.DrawPath(pen, path);
            }
        }
    }

    internal sealed class ConsoleProgress : Control
    {
        private long actual, target;

        internal ConsoleProgress()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = 8;
            Dock = DockStyle.Bottom;
        }

        internal void SetProgress(long completed, long total)
        {
            actual = completed;
            target = total;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(ConsoleUi.Line);
            if (target > 0)
                using (var brush = new LinearGradientBrush(ClientRectangle, ConsoleUi.Green, ConsoleUi.Blue, 0f))
                    e.Graphics.FillRectangle(brush, 0, 0, (int)(Width * actual / target), Height);
        }
    }
}
