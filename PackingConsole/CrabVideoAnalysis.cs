using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace TuichePacking
{
    internal enum RopeColor { Unknown, Red, Orange, Yellow, Green, Cyan, Blue, Purple, Pink, White, Black, WhiteGray }

    internal sealed class CrabCandidate
    {
        internal Rectangle Bounds;
        internal Rectangle Rope;
        internal RopeColor Color;
    }

    internal sealed class BoxAnalysis
    {
        internal Rectangle Box;
        internal readonly List<Point[]> Outlines = new List<Point[]>();
        internal readonly List<CrabCandidate> Crabs = new List<CrabCandidate>();
    }

    internal static class CrabVideoAnalysis
    {
        private static readonly string[] Names = {
            "未确认", "红色", "橙色", "黄色", "绿色", "青色", "蓝色", "紫色", "粉色", "白色", "黑色", "白灰色"
        };

        private static readonly Color[] Palette = {
            Color.LightGray, Color.Tomato, Color.DarkOrange, Color.Gold, Color.LimeGreen, Color.Turquoise,
            Color.DeepSkyBlue, Color.MediumOrchid, Color.HotPink, Color.White, Color.DimGray, Color.Gainsboro
        };

        internal static string Name(RopeColor color) { return Names[(int)color]; }
        internal static Color Swatch(RopeColor color) { return Palette[(int)color]; }

        internal static BoxAnalysis Inspect(VideoFrame frame, RectangleF? selectedBox)
        {
            return InspectFrame(frame, selectedBox, false);
        }

        internal static BoxAnalysis InspectImage(VideoFrame frame, RectangleF? selectedBox)
        {
            return InspectFrame(frame, selectedBox, true);
        }

        private static BoxAnalysis InspectFrame(VideoFrame frame, RectangleF? selectedBox, bool allowUnboxed)
        {
            double scale = Math.Min(1.0, 480.0 / Math.Max(frame.Width, frame.Height));
            int width = Math.Max(1, (int)(frame.Width * scale));
            int height = Math.Max(1, (int)(frame.Height * scale));
            var image = new Rectangle(0, 0, width, height);
            var light = new byte[width * height];
            var white = new byte[light.Length];
            var hue = new byte[light.Length];
            var rim = new byte[light.Length];
            var strongRim = new byte[light.Length];
            var warm = new byte[light.Length];
            var cool = new byte[light.Length];
            var neutral = allowUnboxed && !selectedBox.HasValue ? new byte[light.Length] : null;
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int source = ((y * frame.Height / height) * frame.Width + x * frame.Width / width) * 4;
                int blue = frame.Pixels[source], green = frame.Pixels[source + 1], red = frame.Pixels[source + 2];
                int index = y * width + x;
                light[index] = (byte)((red * 54 + green * 183 + blue * 19) / 256);
                int high = Math.Max(red, Math.Max(green, blue)), low = Math.Min(red, Math.Min(green, blue));
                if (low >= 163 && high - low <= 40)
                    white[index] = 1;
                if (low >= 137 && high - low <= 42 && red - blue <= 7)
                    rim[index] = 1;
                if (low >= 152 && high - low <= 35 && red - blue <= 10)
                    strongRim[index] = 1;
                if (red >= 48 && red - blue >= 8 && green > blue && high - low <= 82)
                    warm[index] = 1;
                if (red <= blue + 15 && red + blue <= 2 * green + 15)
                    cool[index] = 1;
                if (neutral != null && high - low <= 24)
                    neutral[index] = 1;
                hue[index] = (byte)Classify(red, green, blue, high, low);
            }

            if (neutral != null)
            {
                var closeup = CloseupCrabDetector.Find(warm, neutral, light, hue, width, height);
                if (closeup != null)
                {
                    closeup.Bounds = ScaleBounds(closeup.Bounds, width, height, frame);
                    closeup.Rope = ScaleBounds(closeup.Rope, width, height, frame);
                    var single = new BoxAnalysis();
                    single.Crabs.Add(closeup);
                    return single;
                }
            }

            Rectangle box = selectedBox.HasValue
                ? Rectangle.Intersect(image, Rectangle.Round(new RectangleF(selectedBox.Value.X * width,
                    selectedBox.Value.Y * height, selectedBox.Value.Width * width, selectedBox.Value.Height * height)))
                : FindBox(white, width, height);
            var result = new BoxAnalysis { Box = ScaleBounds(box, width, height, frame) };
            if (box.IsEmpty)
            {
                var texture = Texture(light, width, height);
                var openings = FoamRimDetector.Find(rim, strongRim, warm, cool, texture, light, width, height);
                foreach (var opening in openings)
                {
                    var candidates = CrabPileDetector.Find(opening, frame, warm, texture, rim, light, width, height);
                    if (result.Box.IsEmpty)
                        result.Box = ScaleBounds(opening.Bounds, width, height, frame);
                    result.Outlines.Add(opening.Outline.Select(p =>
                        new Point(p.X * frame.Width / width, p.Y * frame.Height / height)).ToArray());
                    result.Crabs.AddRange(candidates);
                }
                if (openings.Count > 0 || !allowUnboxed)
                    return result;
            }
            var interior = box.IsEmpty ? image : box;
            if (interior.Width < 20 || interior.Height < 20)
                return result;
            if (!box.IsEmpty && !selectedBox.HasValue)
                interior.Inflate(-Math.Max(2, box.Width / 24), -Math.Max(2, box.Height / 24));
            var shell = new byte[light.Length];
            for (int y = interior.Top; y < interior.Bottom; y++)
            for (int x = interior.Left; x < interior.Right; x++)
            {
                int index = y * width + x;
                if (white[index] == 0 && (light[index] < 167 || hue[index] != 0))
                    shell[index] = 1;
            }

            // Bridge thin white strands and holes between shell segments before collecting candidates.
            var joined = CloseGaps(shell, width, interior);
            var foreground = new Components(joined, width);
            int boxArea = interior.Width * interior.Height;
            foreach (var body in foreground.Find(interior))
            {
                if (body.Count < Math.Max(30, boxArea / 190) || body.Count > boxArea * 3 / 4
                    || body.Bounds.Width < 8 || body.Bounds.Height < 8
                    || body.Count * 100 < body.Bounds.Width * body.Bounds.Height * 17)
                    continue;
                var ropes = FindRopes(body, foreground.Labels, light, white, hue, width);
                if (ropes.Count == 0)
                {
                    result.Crabs.Add(new CrabCandidate { Bounds = ScaleBounds(body.Bounds, width, height, frame) });
                    continue;
                }
                foreach (var rope in ropes)
                {
                    result.Crabs.Add(new CrabCandidate
                    {
                        Bounds = ScaleBounds(ropes.Count == 1 ? body.Bounds : RopeArea(body.Bounds, rope.Bounds), width, height, frame),
                        Rope = ScaleBounds(rope.Bounds, width, height, frame),
                        Color = (RopeColor)rope.Value
                    });
                }
            }
            if (result.Crabs.Count == 0)
            {
                var outline = new[] { interior.Location, new Point(interior.Right - 1, interior.Top),
                    new Point(interior.Right - 1, interior.Bottom - 1), new Point(interior.Left, interior.Bottom - 1) };
                result.Crabs.AddRange(CrabPileDetector.Find(new FoamOpening(outline), frame,
                    warm, Texture(light, width, height), rim, light, width, height));
            }
            return result;
        }

        private static byte[] Texture(byte[] light, int width, int height)
        {
            var texture = new byte[light.Length];
            for (int y = 2; y < height - 2; y++)
            for (int x = 2; x < width - 2; x++)
            {
                int i = y * width + x;
                if (Math.Abs(light[i - 2] - light[i + 2]) >= 25
                    || Math.Abs(light[i - width * 2] - light[i + width * 2]) >= 25)
                    texture[i] = 1;
            }
            return texture;
        }

        private static Rectangle FindBox(byte[] white, int width, int height)
        {
            var components = new Components(white, width);
            Rectangle best = Rectangle.Empty;
            double bestScore = 0;
            foreach (var rim in components.Find(new Rectangle(0, 0, width, height)))
            {
                Rectangle rect = rim.Bounds;
                int area = rect.Width * rect.Height;
                if (rect.Width < width / 5 || rect.Height < height / 5 || rim.Count < area / 16
                    || rim.Count > area * 97 / 100)
                    continue;
                // A light work surface can surround the entire image. Its outer edges
                // are not usable evidence of a foam rim.
                int clipped = (rect.Left == 0 ? 1 : 0) + (rect.Right == width ? 1 : 0)
                    + (rect.Top == 0 ? 1 : 0) + (rect.Bottom == height ? 1 : 0);
                if (clipped >= 3)
                    continue;
                int band = Math.Max(3, Math.Min(rect.Width, rect.Height) / 14);
                double top = Coverage(white, width, new Rectangle(rect.Left, rect.Top, rect.Width, band), true);
                double bottom = Coverage(white, width, new Rectangle(rect.Left, rect.Bottom - band, rect.Width, band), true);
                double left = Coverage(white, width, new Rectangle(rect.Left, rect.Top, band, rect.Height), false);
                double right = Coverage(white, width, new Rectangle(rect.Right - band, rect.Top, band, rect.Height), false);
                int edges = (top >= 0.46 ? 1 : 0) + (bottom >= 0.46 ? 1 : 0) + (left >= 0.46 ? 1 : 0) + (right >= 0.46 ? 1 : 0);
                if (edges < 4)
                    continue;
                double score = area * (top + bottom + left + right);
                if (rect.Width >= width - 2 || rect.Height >= height - 2)
                    score *= 0.65;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = rect;
                }
            }
            return best;
        }

        private static double Coverage(byte[] white, int width, Rectangle band, bool horizontal)
        {
            int samples = horizontal ? band.Width : band.Height;
            int depth = horizontal ? band.Height : band.Width;
            int covered = 0;
            for (int i = 0; i < samples; i++)
            for (int j = 0; j < depth; j++)
            {
                int x = band.Left + (horizontal ? i : j), y = band.Top + (horizontal ? j : i);
                if (white[y * width + x] == 0)
                    continue;
                covered++;
                break;
            }
            return covered / (double)samples;
        }

        private static byte[] CloseGaps(byte[] mask, int width, Rectangle box)
        {
            var dilated = new byte[mask.Length];
            var closed = new byte[mask.Length];
            // A separable cross fills short gaps while keeping neighbouring crabs apart.
            for (int y = box.Top + 1; y < box.Bottom - 1; y++)
            for (int x = box.Left + 1; x < box.Right - 1; x++)
            {
                int i = y * width + x;
                dilated[i] = (byte)(mask[i] | mask[i - 1] | mask[i + 1] | mask[i - width] | mask[i + width]);
            }
            for (int y = box.Top + 1; y < box.Bottom - 1; y++)
            for (int x = box.Left + 1; x < box.Right - 1; x++)
            {
                int i = y * width + x;
                closed[i] = (byte)(mask[i] | (dilated[i] & dilated[i - 1] & dilated[i + 1] & dilated[i - width] & dilated[i + width]));
            }
            return closed;
        }

        private static List<Component> FindRopes(Component body, int[] labels, byte[] light, byte[] white, byte[] hue, int width)
        {
            Rectangle bounds = body.Bounds;
            var colors = new byte[bounds.Width * bounds.Height];
            for (int y = bounds.Top + 2; y < bounds.Bottom - 2; y++)
            for (int x = bounds.Left + 2; x < bounds.Right - 2; x++)
            {
                int i = y * width + x;
                int local = (y - bounds.Top) * bounds.Width + x - bounds.Left;
                if (labels[i] == body.Id && hue[i] != 0)
                    colors[local] = hue[i];
                else if (white[i] != 0 && light[i] > 192 && InsideBody(labels, width, x, y, body))
                    colors[local] = (byte)RopeColor.White;
                else if (labels[i] == body.Id && light[i] < 38 && InsideBody(labels, width, x, y, body)
                    && Math.Max(light[i - 2], light[i + 2]) > 85
                    && Math.Max(light[i - 2 * width], light[i + 2 * width]) > 85)
                    colors[local] = (byte)RopeColor.Black;
            }
            var strands = new Components(colors, bounds.Width);
            var found = strands.Find(new Rectangle(Point.Empty, bounds.Size))
                .Where(rope => IsStrand(rope, body))
                .GroupBy(rope => rope.Value)
                .Select(group => group.OrderByDescending(rope => rope.Count).First())
                .OrderByDescending(rope => rope.Count).ToList();
            var distinct = new List<Component>();
            foreach (var rope in found)
            {
                rope.Bounds.Offset(bounds.Location);
                if (distinct.Count == 0 || (rope.Count >= found[0].Count / 3
                    && distinct.All(prior => Separated(prior.Bounds, rope.Bounds, body.Bounds))))
                    distinct.Add(rope);
            }
            return distinct;
        }

        private static bool InsideBody(int[] labels, int width, int x, int y, Component body)
        {
            const int reach = 7;
            int around = 0;
            for (int distance = 2; distance <= reach; distance++)
            {
                if (x - distance >= body.Bounds.Left && labels[y * width + x - distance] == body.Id) around |= 1;
                if (x + distance < body.Bounds.Right && labels[y * width + x + distance] == body.Id) around |= 2;
                if (y - distance >= body.Bounds.Top && labels[(y - distance) * width + x] == body.Id) around |= 4;
                if (y + distance < body.Bounds.Bottom && labels[(y + distance) * width + x] == body.Id) around |= 8;
            }
            return around == 15;
        }

        private static bool IsStrand(Component rope, Component body)
        {
            int major = Math.Max(rope.Bounds.Width, rope.Bounds.Height);
            int minor = Math.Min(rope.Bounds.Width, rope.Bounds.Height);
            int bodyWidth = Math.Min(body.Bounds.Width, body.Bounds.Height);
            return rope.Count >= Math.Max(7, body.Count / 180) && rope.Count <= body.Count * 35 / 100
                && major >= Math.Max(5, bodyWidth / 7) && rope.Count <= major * Math.Max(4, bodyWidth / 6)
                && (major >= 2 * minor || rope.Count * 100 < rope.Bounds.Width * rope.Bounds.Height * 55);
        }

        private static bool Separated(Rectangle first, Rectangle second, Rectangle body)
        {
            int x = (first.Left + first.Right - second.Left - second.Right) / 2;
            int y = (first.Top + first.Bottom - second.Top - second.Bottom) / 2;
            return !first.IntersectsWith(second) && (Math.Abs(x) >= body.Width * 0.29 || Math.Abs(y) >= body.Height * 0.29);
        }

        private static Rectangle RopeArea(Rectangle body, Rectangle rope)
        {
            rope.Inflate(body.Width / 7, body.Height / 7);
            return Rectangle.Intersect(body, rope);
        }

        private static Rectangle ScaleBounds(Rectangle bounds, int width, int height, VideoFrame frame)
        {
            if (bounds.IsEmpty) return Rectangle.Empty;
            return Rectangle.FromLTRB(bounds.Left * frame.Width / width, bounds.Top * frame.Height / height,
                bounds.Right * frame.Width / width, bounds.Bottom * frame.Height / height);
        }

        internal static RopeColor Classify(int red, int green, int blue, int high, int low)
        {
            int chroma = high - low;
            if (high < 65 || chroma < 31 || chroma * 100 < high * 43)
                return RopeColor.Unknown;
            double degrees = high == red ? 60.0 * (green - blue) / chroma
                : high == green ? 120 + 60.0 * (blue - red) / chroma
                : 240 + 60.0 * (red - green) / chroma;
            if (degrees < 0) degrees += 360;
            if (degrees < 15 || degrees >= 345) return RopeColor.Red;
            if (degrees < 38) return RopeColor.Orange;
            if (degrees < 69) return RopeColor.Yellow;
            if (degrees < 159) return RopeColor.Green;
            if (degrees < 192) return RopeColor.Cyan;
            if (degrees < 259) return RopeColor.Blue;
            if (degrees < 298) return RopeColor.Purple;
            return RopeColor.Pink;
        }

        internal sealed class Component
        {
            internal int Id, Count;
            internal byte Value;
            internal Rectangle Bounds;
        }

        internal sealed class Components
        {
            internal readonly int[] Labels;
            private readonly byte[] map;
            private readonly int[] queue;
            private readonly int width;

            internal Components(byte[] map, int width)
            {
                this.map = map;
                this.width = width;
                Labels = new int[map.Length];
                queue = new int[map.Length];
            }

            internal IEnumerable<Component> Find(Rectangle region, bool diagonal = false, int step = 1)
            {
                int id = 0;
                for (int y = region.Top; y < region.Bottom; y++)
                for (int x = region.Left; x < region.Right; x++)
                {
                    int pixel = y * width + x;
                    byte value = map[pixel];
                    if (value == 0 || Labels[pixel] != 0)
                        continue;
                    id++;
                    int end = 1, left = x, right = x, top = y, bottom = y;
                    queue[0] = pixel;
                    Labels[pixel] = id;
                    for (int start = 0; start < end; start++)
                    {
                        int position = queue[start], py = position / width, px = position % width;
                        left = Math.Min(left, px); right = Math.Max(right, px);
                        top = Math.Min(top, py); bottom = Math.Max(bottom, py);
                        if (px > region.Left) Add(position - 1, value, id, ref end);
                        if (px < region.Right - 1) Add(position + 1, value, id, ref end);
                        if (py > region.Top) Add(position - width, value, id, ref end);
                        if (py < region.Bottom - 1) Add(position + width, value, id, ref end);
                        if (diagonal && py > region.Top)
                        {
                            if (px > region.Left) Add(position - width - 1, value, id, ref end);
                            if (px < region.Right - 1) Add(position - width + 1, value, id, ref end);
                        }
                        if (diagonal && py < region.Bottom - 1)
                        {
                            if (px > region.Left) Add(position + width - 1, value, id, ref end);
                            if (px < region.Right - 1) Add(position + width + 1, value, id, ref end);
                        }
                        if (step == 2)
                        {
                            if (px >= region.Left + 2) Add(position - 2, value, id, ref end);
                            if (px < region.Right - 2) Add(position + 2, value, id, ref end);
                            if (py >= region.Top + 2) Add(position - width * 2, value, id, ref end);
                            if (py < region.Bottom - 2) Add(position + width * 2, value, id, ref end);
                            if (diagonal && py >= region.Top + 2)
                            {
                                if (px >= region.Left + 2) Add(position - width * 2 - 2, value, id, ref end);
                                if (px < region.Right - 2) Add(position - width * 2 + 2, value, id, ref end);
                            }
                            if (diagonal && py < region.Bottom - 2)
                            {
                                if (px >= region.Left + 2) Add(position + width * 2 - 2, value, id, ref end);
                                if (px < region.Right - 2) Add(position + width * 2 + 2, value, id, ref end);
                            }
                        }
                    }
                    yield return new Component { Id = id, Count = end, Value = value,
                        Bounds = Rectangle.FromLTRB(left, top, right + 1, bottom + 1) };
                }
            }

            private void Add(int position, byte value, int id, ref int end)
            {
                if (Labels[position] == 0 && map[position] == value)
                {
                    Labels[position] = id;
                    queue[end++] = position;
                }
            }
        }
    }
}
