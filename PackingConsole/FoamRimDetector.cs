using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace TuichePacking
{
    internal sealed class FoamOpening
    {
        internal readonly Point[] Outline;
        internal readonly Rectangle Bounds;
        private readonly double[] sides;

        internal FoamOpening(Point[] outline)
        {
            Outline = outline;
            Bounds = Rectangle.FromLTRB(outline.Min(p => p.X), outline.Min(p => p.Y),
                outline.Max(p => p.X) + 1, outline.Max(p => p.Y) + 1);
            sides = new double[outline.Length];
            for (int i = 0; i < outline.Length; i++)
            {
                Point a = outline[i], b = outline[(i + 1) % outline.Length];
                int x = b.X - a.X, y = b.Y - a.Y;
                sides[i] = Math.Sqrt(x * x + y * y);
            }
        }

        internal bool Contains(int x, int y)
        {
            return Contains(x, y, 0);
        }

        internal bool Contains(int x, int y, double margin)
        {
            for (int i = 0; i < Outline.Length; i++)
            {
                var start = Outline[i];
                var end = Outline[(i + 1) % Outline.Length];
                int dx = end.X - start.X, dy = end.Y - start.Y;
                if (dx * (y - start.Y) - dy * (x - start.X) < margin * sides[i])
                    return false;
            }
            return true;
        }
    }

    internal static class FoamRimDetector
    {
        internal static List<FoamOpening> Find(byte[] rim, byte[] strongRim, byte[] warm, byte[] cool,
            byte[] texture, byte[] light, int width, int height)
        {
            // A narrow connection across the foam can disappear in a dark corner or under a hand.
            // Close gaps in the neutral mask before measuring the outline.
            var closed = CloseRim(rim, width, height);
            var regions = new CrabVideoAnalysis.Components(closed, width);
            var proposals = new List<KeyValuePair<double, FoamOpening>>();
            var frame = new Rectangle(0, 0, width, height);
            var slots = VentPixels(light, cool, width, height);
            foreach (var region in regions.Find(frame))
            {
                Rectangle bounds = region.Bounds;
                if (bounds.Width < Math.Max(23, width * .135) || bounds.Height < Math.Max(17, height * .035)
                    || region.Count < Math.Max(100, width * height / 335)
                    || Math.Max(bounds.Width, bounds.Height) > 3.2 * Math.Min(bounds.Width, bounds.Height))
                    continue;

                var points = new List<Point>();
                int bright = 0;
                int leftEdge = 0, rightEdge = 0, topEdge = 0, bottomEdge = 0;
                for (int y = bounds.Top; y < bounds.Bottom; y++)
                {
                    int left = bounds.Right, right = -1;
                    for (int x = bounds.Left; x < bounds.Right; x++)
                    {
                        int index = y * width + x;
                        if (regions.Labels[index] != region.Id)
                            continue;
                        bright += strongRim[index];
                        if (x < 2) leftEdge++;
                        if (x >= width - 2) rightEdge++;
                        if (y < 2) topEdge++;
                        if (y >= height - 2) bottomEdge++;
                        left = Math.Min(left, x);
                        right = Math.Max(right, x);
                    }
                    if (right >= left)
                    {
                        points.Add(new Point(left, y));
                        if (right != left) points.Add(new Point(right, y));
                    }
                }
                if (bright < region.Count * .49)
                    continue;
                int borders = (leftEdge > 2 ? 1 : 0) + (rightEdge > 2 ? 1 : 0)
                    + (topEdge > 2 ? 1 : 0) + (bottomEdge > 2 ? 1 : 0);
                if (borders >= 3)
                    continue;

                // Finish a clipped corner only when the same rim reaches both sides of it.
                if (borders == 2 && bounds.Width < width * .8 && bounds.Height < height * .5)
                {
                    if (leftEdge > 2 && topEdge > 2) points.Add(Point.Empty);
                    if (rightEdge > 2 && topEdge > 2) points.Add(new Point(width - 1, 0));
                    if (leftEdge > 2 && bottomEdge > 2) points.Add(new Point(0, height - 1));
                    if (rightEdge > 2 && bottomEdge > 2) points.Add(new Point(width - 1, height - 1));
                }
                var hull = Hull(points);
                Simplify(hull, Math.Max(1.5, Math.Sqrt(bounds.Width * bounds.Width + bounds.Height * bounds.Height) * .016));
                if (hull.Count < 4 || hull.Count > 10 || LongSides(hull, bounds) < 2)
                    continue;

                var opening = new FoamOpening(hull.ToArray());
                int area = 0, textured = 0, shellTexture = 0, surface = 0;
                for (int y = opening.Bounds.Top; y < opening.Bounds.Bottom; y++)
                for (int x = opening.Bounds.Left; x < opening.Bounds.Right; x++)
                {
                    if (!opening.Contains(x, y))
                        continue;
                    area++;
                    int index = y * width + x;
                    surface += strongRim[index];
                    if (rim[index] != 0 || texture[index] == 0)
                        continue;
                    textured++;
                    if (warm[index] != 0)
                        shellTexture++;
                }
                double shellMinimum = borders == 0 ? .008 : surface > area * .55 ? .075 : .027;
                if (area == 0 || surface < area * .09 || surface > area * .73
                    || textured < area * .10 || shellTexture < area * shellMinimum)
                    continue;
                if (surface >= area * .39 && textured >= area * .29 && HasVentRows(opening, slots, rim, light, width))
                    continue;

                // Multiple white objects can be in view. Prefer continuous foam around the
                // textured opening and suppress heavily overlapping copies of the same box.
                double score = Math.Sqrt(area) * (surface / (double)area + shellTexture / (double)area * 3);
                proposals.Add(new KeyValuePair<double, FoamOpening>(score, opening));
            }
            var result = new List<FoamOpening>();
            foreach (var proposal in proposals.OrderByDescending(item => item.Key))
            {
                var bounds = proposal.Value.Bounds;
                if (result.Any(existing => Overlap(bounds, existing.Bounds) > .48))
                    continue;
                result.Add(proposal.Value);
            }
            return result;
        }

        private static double Overlap(Rectangle a, Rectangle b)
        {
            Rectangle both = Rectangle.Intersect(a, b);
            return both.Width * both.Height / (double)Math.Min(a.Width * a.Height, b.Width * b.Height);
        }

        private static byte[] VentPixels(byte[] light, byte[] cool, int width, int height)
        {
            var slots = new byte[light.Length];
            for (int y = 1; y < height - 1; y++)
            for (int x = 4; x < width - 4; x++)
            {
                int p = y * width + x;
                if (cool[p] == 0 || light[p] >= 177)
                    continue;
                int peak = Math.Max(Math.Max(light[p - 4], light[p + 4]), Math.Max(light[p - 2], light[p + 2]));
                peak = Math.Max(peak, Math.Max(light[p - width], light[p + width]));
                if (peak >= light[p] + 34)
                    slots[p] = 1;
            }
            return slots;
        }

        private static bool HasVentRows(FoamOpening opening, byte[] slots, byte[] rim, byte[] light, int width)
        {
            var sequences = new List<Point>();
            var box = Rectangle.Intersect(opening.Bounds,
                new Rectangle(6, 6, width - 12, rim.Length / width - 12));
            for (int y = box.Top; y < box.Bottom; y++)
            {
                int streak = 0, lastGap = -30;
                for (int x = box.Left; x < box.Right; x++)
                {
                    int p = y * width + x;
                    if (slots[p] == 0 || slots[p - 1] != 0 || light[p - 1] < 119 || !opening.Contains(x, y))
                        continue;
                    int end = x;
                    while (end < box.Right && end - x <= 6 && slots[y * width + end] != 0)
                        end++;
                    if (end - x > 6 || light[y * width + end] < 119)
                        continue;
                    int middle = y * width + (x + end) / 2;
                    int neighbouringSlots = 0;
                    for (int dy = -2; dy <= 2; dy++)
                    {
                        if (dy == 0) continue;
                        int near = middle + dy * width;
                        if ((slots[near - 1] | slots[near] | slots[near + 1]) != 0) neighbouringSlots++;
                    }
                    if (neighbouringSlots < 3)
                        continue;
                    int neutral = 0;
                    for (int dy = -6; dy <= 6; dy += 2)
                    for (int dx = -6; dx <= 6; dx += 2)
                        neutral += rim[p + dy * width + dx];
                    if (neutral < 17) continue;
                    streak = x - lastGap <= 10 ? streak + 1 : 1;
                    lastGap = end;
                    if (streak >= 3)
                    {
                        if (sequences.Where(previous => y - previous.Y >= 1 && y - previous.Y <= 12
                            && Math.Abs(x - previous.X) <= 13).Select(previous => previous.Y).Distinct().Count() >= 3)
                            return true;
                        sequences.Add(new Point(x, y));
                    }
                }
            }
            return false;
        }

        private static int LongSides(List<Point> outline, Rectangle bounds)
        {
            int count = 0;
            int min = Math.Max(13, Math.Min(bounds.Width, bounds.Height) / 3);
            for (int i = 0; i < outline.Count; i++)
            {
                Point start = outline[i], end = outline[(i + 1) % outline.Count];
                long dx = end.X - start.X, dy = end.Y - start.Y;
                if (dx * dx + dy * dy >= min * min)
                    count++;
            }
            return count;
        }

        private static List<Point> Hull(List<Point> points)
        {
            var sorted = points.OrderBy(p => p.X).ThenBy(p => p.Y).Distinct().ToArray();
            var hull = new List<Point>();
            foreach (Point p in sorted) AddCorner(hull, p, 2);
            int limit = hull.Count + 1;
            for (int i = sorted.Length - 2; i >= 0; i--) AddCorner(hull, sorted[i], limit);
            if (hull.Count > 1) hull.RemoveAt(hull.Count - 1);
            return hull;
        }

        private static void AddCorner(List<Point> hull, Point p, int limit)
        {
            while (hull.Count >= limit && Cross(hull[hull.Count - 2], hull[hull.Count - 1], p) <= 0)
                hull.RemoveAt(hull.Count - 1);
            hull.Add(p);
        }

        private static int Cross(Point a, Point b, Point c)
        {
            return (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        }

        private static void Simplify(List<Point> hull, double tolerance)
        {
            while (hull.Count > 4)
            {
                int remove = -1;
                double smallest = tolerance;
                for (int i = 0; i < hull.Count; i++)
                {
                    Point a = hull[(i + hull.Count - 1) % hull.Count], b = hull[(i + 1) % hull.Count];
                    double distance = Math.Abs(Cross(a, b, hull[i])) / Math.Sqrt(
                        (a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
                    if (distance >= smallest) continue;
                    smallest = distance;
                    remove = i;
                }
                if (remove < 0) return;
                hull.RemoveAt(remove);
            }
        }

        private static byte[] CloseRim(byte[] mask, int width, int height)
        {
            var first = new byte[mask.Length];
            var second = new byte[mask.Length];
            BoxPass(mask, first, width, height, true, 1);
            BoxPass(first, second, width, height, false, 1);
            BoxPass(second, first, width, height, true, 0);
            BoxPass(first, second, width, height, false, 0);
            return second;
        }

        private static void BoxPass(byte[] source, byte[] target, int width, int height, bool horizontal, byte sought)
        {
            const int radius = 2;
            int limit = horizontal ? width : height;
            int stride = horizontal ? 1 : width;
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int index = y * width + x, position = horizontal ? x : y;
                target[index] = (byte)(1 - sought);
                for (int step = Math.Max(-radius, -position); step <= Math.Min(radius, limit - position - 1); step++)
                {
                    if (source[index + step * stride] != sought)
                        continue;
                    target[index] = sought;
                    break;
                }
            }
        }
    }
}
