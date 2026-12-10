using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace TuichePacking
{
    internal static class ConsoleUi
    {
        internal static readonly Color Canvas = Color.FromArgb(244, 248, 253);
        internal static readonly Color Tint = Color.FromArgb(233, 241, 250);
        internal static readonly Color Line = Color.FromArgb(214, 227, 242);
        internal static readonly Color Ink = Color.FromArgb(19, 41, 62);
        internal static readonly Color Muted = Color.FromArgb(65, 83, 102);
        internal static readonly Color Blue = Color.FromArgb(0, 92, 143);
        internal static readonly Color Green = Color.FromArgb(0, 100, 67);
        internal static readonly Color Mint = Color.FromArgb(225, 245, 236);
        internal static readonly Color Red = Color.FromArgb(157, 32, 36);
        internal static readonly Color Rose = Color.FromArgb(251, 237, 238);

        private static readonly FontFamily InterfaceFamily = SelectFontFamily();
        internal static readonly Font BodyFont = new Font(InterfaceFamily, 9f, FontStyle.Regular);
        internal static readonly Font CompactFont = new Font(InterfaceFamily, 8.25f, FontStyle.Regular);
        internal static readonly Font BoldFont = new Font(InterfaceFamily, 9f, FontStyle.Bold);
        internal static readonly Font TitleFont = new Font(InterfaceFamily, 15f, FontStyle.Bold);
        internal static readonly Font WeightFont = new Font(InterfaceFamily, 23f, FontStyle.Bold);

        private static FontFamily SelectFontFamily()
        {
            var installed = FontFamily.Families;
            foreach (var name in new[] { "Microsoft YaHei UI", "Microsoft YaHei", "Noto Sans CJK SC", "Segoe UI" })
            {
                var family = installed.FirstOrDefault(candidate => String.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase));
                if (family != null && family.IsStyleAvailable(FontStyle.Regular) && family.IsStyleAvailable(FontStyle.Bold))
                    return family;
            }
            return FontFamily.GenericSansSerif;
        }

        internal static void ConfigureForm(Form form)
        {
            form.Font = BodyFont;
            form.ForeColor = Ink;
            form.BackColor = Canvas;
            form.AutoScaleDimensions = new SizeF(96f, 96f);
            form.AutoScaleMode = AutoScaleMode.Dpi;
        }

        internal static void FitToDesktop(Form form)
        {
            var area = Screen.FromControl(form).WorkingArea;
            var size = new Size(Math.Min(form.Width, area.Width), Math.Min(form.Height, area.Height));
            form.MinimumSize = new Size(Math.Min(form.MinimumSize.Width, size.Width),
                Math.Min(form.MinimumSize.Height, size.Height));
            var left = Math.Max(area.Left, Math.Min(form.Left, area.Right - size.Width));
            var top = Math.Max(area.Top, Math.Min(form.Top, area.Bottom - size.Height));
            form.SetBounds(left, top, size.Width, size.Height);
        }

        internal static int Px(Graphics drawing, int logical)
        {
            return Math.Max(1, (int)Math.Round(logical * drawing.DpiX / 96f));
        }

        internal static void DrawFittedText(Graphics drawing, string text, Font font, Rectangle bounds, Color color,
            TextFormatFlags flags)
        {
            if (bounds.Width < 1 || bounds.Height < 1 || String.IsNullOrEmpty(text))
                return;
            flags |= TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
            var measured = TextRenderer.MeasureText(drawing, text, font, Size.Empty, flags);
            float factor = Math.Min(bounds.Width / (float)Math.Max(1, measured.Width),
                bounds.Height / (float)Math.Max(1, measured.Height));
            if (factor >= 1)
                TextRenderer.DrawText(drawing, text, font, bounds, color, flags);
            else
                using (var smaller = new Font(font.FontFamily, Math.Max(1, font.Size * factor * 0.96f), font.Style))
                    TextRenderer.DrawText(drawing, text, smaller, bounds, color, flags);
        }

        internal static Label Label(string text, Color? color = null, bool bold = false)
        {
            return new Label
            {
                Text = text, ForeColor = color ?? Ink, Dock = DockStyle.Fill,
                AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft,
                Font = bold ? BoldFont : BodyFont, UseCompatibleTextRendering = false
            };
        }

        internal static ConsoleButton Button(string text)
        {
            var button = new ConsoleButton
            {
                Text = text, Width = 95, Height = 33, FlatStyle = FlatStyle.Flat,
                BackColor = Tint, ForeColor = Ink, UseVisualStyleBackColor = false,
                Cursor = Cursors.Hand, Font = BodyFont, UseCompatibleTextRendering = false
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
            grid.Font = BodyFont;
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
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Ink;
            grid.ColumnHeadersDefaultCellStyle.Font = BoldFont;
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

    internal sealed class FittedReadout : Label
    {
        internal FittedReadout()
        {
            Dock = DockStyle.Fill;
            ForeColor = ConsoleUi.Blue;
            Font = ConsoleUi.WeightFont;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var flags = TextFormatFlags.VerticalCenter;
            if (TextAlign == ContentAlignment.MiddleCenter)
                flags |= TextFormatFlags.HorizontalCenter;
            else if (TextAlign == ContentAlignment.MiddleRight)
                flags |= TextFormatFlags.Right;
            ConsoleUi.DrawFittedText(e.Graphics, Text, Font, ClientRectangle, ForeColor, flags);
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

    internal sealed class TaskViewport : Panel
    {
        internal TaskViewport() { DoubleBuffered = true; }
    }

    internal sealed class ConsoleButton : Button
    {
        internal bool FitText;

        internal ConsoleButton() { DoubleBuffered = true; }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(ConsoleUi.SolidBackground(this));
            if (Width < 10 || Height < 6) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var fill = Enabled ? BackColor : ConsoleUi.Tint;
            if (Enabled && ClientRectangle.Contains(PointToClient(Cursor.Position)))
                fill = ControlPaint.Light(fill, 0.16f);
            using (var path = ConsoleUi.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), ConsoleUi.Px(e.Graphics, 6)))
            using (var brush = new SolidBrush(fill))
            using (var border = new Pen(Enabled ? FlatAppearance.BorderColor : ConsoleUi.Line))
            {
                e.Graphics.FillPath(brush, path);
                e.Graphics.DrawPath(border, path);
            }
            int inset = ConsoleUi.Px(e.Graphics, 4);
            var textBounds = Rectangle.Inflate(ClientRectangle, -inset, 0);
            var textColor = Enabled ? ForeColor : ConsoleUi.Muted;
            const TextFormatFlags centered = TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter;
            if (FitText)
                ConsoleUi.DrawFittedText(e.Graphics, Text, Font, textBounds, textColor, centered);
            else
                TextRenderer.DrawText(e.Graphics, Text, Font, textBounds, textColor, centered | TextFormatFlags.WordBreak);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -4, -4));
        }
    }

    internal sealed class ConsoleBadge : Label
    {
        internal TextFormatFlags Alignment = TextFormatFlags.HorizontalCenter;
        internal bool FitText;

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
            using (var shape = ConsoleUi.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), ConsoleUi.Px(e.Graphics, 8)))
            using (var fill = new SolidBrush(BackColor))
                e.Graphics.FillPath(fill, shape);
            var area = Rectangle.Inflate(ClientRectangle, -ConsoleUi.Px(e.Graphics, 3), 0);
            if (FitText)
                ConsoleUi.DrawFittedText(e.Graphics, Text, Font, area, ForeColor, Alignment | TextFormatFlags.VerticalCenter);
            else
                TextRenderer.DrawText(e.Graphics, Text, Font, area, ForeColor,
                    Alignment | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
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
            bool correction = Equals(Rows[e.RowIndex].Tag, true);
            var text = correction ? ConsoleUi.Red : e.ColumnIndex == 0 ? ConsoleUi.Blue : ConsoleUi.Green;
            var tint = correction ? Color.FromArgb(247, 213, 213)
                : e.ColumnIndex == 0 ? ConsoleUi.Line : ConsoleUi.Mint;
            var size = TextRenderer.MeasureText(e.Graphics, value, ConsoleUi.BoldFont);
            var width = Math.Max(1, Math.Min(size.Width + ConsoleUi.Px(e.Graphics, 9), e.CellBounds.Width - e.CellStyle.Padding.Horizontal));
            var height = Math.Min(ConsoleUi.Px(e.Graphics, 25), e.CellBounds.Height - 4);
            var chip = new Rectangle(e.CellBounds.X + e.CellStyle.Padding.Left,
                e.CellBounds.Y + (e.CellBounds.Height - height) / 2, width, height);
            using (var path = ConsoleUi.Rounded(chip, ConsoleUi.Px(e.Graphics, 8)))
            using (var brush = new SolidBrush(tint))
            {
                var mode = e.Graphics.SmoothingMode;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.FillPath(brush, path);
                e.Graphics.SmoothingMode = mode;
            }
            TextRenderer.DrawText(e.Graphics, value, ConsoleUi.BoldFont, chip, text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            e.Handled = true;
        }
    }

    internal sealed class DeviceTag : Label
    {
        private readonly string device;
        private string endpoint = "";

        internal DeviceTag(string device)
        {
            this.device = device;
            Dock = DockStyle.Fill;
            AccessibleName = device;
            Font = ConsoleUi.BoldFont;
            DoubleBuffered = true;
        }

        internal void SetConnection(string portName, string state, bool ready)
        {
            var color = ready ? ConsoleUi.Green : ConsoleUi.Muted;
            if (endpoint == portName && Text == state && ForeColor == color)
                return;
            endpoint = portName;
            Text = state;
            ForeColor = color;
            AccessibleDescription = state + "，端口 " + (portName.Length == 0 ? "未连接" : portName);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(ConsoleUi.SolidBackground(this));
            if (Width < 10 || Height < 15)
                return;
            var drawing = e.Graphics;
            drawing.SmoothingMode = SmoothingMode.AntiAlias;
            var inset = ConsoleUi.Px(drawing, 9);
            using (var background = ConsoleUi.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), inset))
            using (var fill = new SolidBrush(ConsoleUi.Tint))
            using (var pen = new Pen(ConsoleUi.Line))
            {
                drawing.FillPath(fill, background);
                drawing.DrawPath(pen, background);
            }
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
            var available = Width - 2 * inset;
            var badgeWidth = Math.Min(available / 2, TextRenderer.MeasureText(drawing, Text, Font).Width + inset);
            var upper = Height / 2 + ConsoleUi.Px(drawing, 3);
            var badge = new Rectangle(Width - badgeWidth - inset, ConsoleUi.Px(drawing, 5), badgeWidth,
                upper - ConsoleUi.Px(drawing, 6));
            if (badge.Width < 1 || badge.Height < 1)
                return;
            using (var path = ConsoleUi.Rounded(badge, ConsoleUi.Px(drawing, 6)))
            using (var fill = new SolidBrush(ForeColor == ConsoleUi.Green ? ConsoleUi.Mint : ConsoleUi.Line))
                drawing.FillPath(fill, path);
            TextRenderer.DrawText(drawing, Text, Font, badge, ForeColor, flags | TextFormatFlags.HorizontalCenter);
            TextRenderer.DrawText(drawing, device, Font, new Rectangle(inset, 0, Math.Max(1, badge.Left - inset), upper),
                ConsoleUi.Ink, flags);
            var portText = "端口  " + (endpoint.Length == 0 ? "—" : endpoint);
            TextRenderer.DrawText(drawing, portText, ConsoleUi.BodyFont,
                new Rectangle(inset, upper - 1, available, Height - upper - 2), ConsoleUi.Muted, flags);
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
            using (var path = ConsoleUi.Rounded(new Rectangle(1, 1, Width - 2, Height - 2), ConsoleUi.Px(e.Graphics, 10)))
            using (var pen = new Pen(Outline, ConsoleUi.Px(e.Graphics, Outline == ConsoleUi.Line ? 1 : 2)))
                e.Graphics.DrawPath(pen, path);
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
