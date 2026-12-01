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

        private static readonly Font BoldFont = new Font(SystemFonts.MessageBoxFont, FontStyle.Bold);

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
            var button = new Button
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
            var grid = new DataGridView
            {
                Dock = DockStyle.Fill, ReadOnly = true, MultiSelect = false, RowHeadersVisible = false,
                AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
                BackgroundColor = Color.White, BorderStyle = BorderStyle.None, GridColor = Line,
                CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
                ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
                ColumnHeadersHeight = 33, EnableHeadersVisualStyles = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect
            };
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
    }

    internal sealed class ConsoleCard : Panel
    {
        internal Color Outline = ConsoleUi.Line;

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
