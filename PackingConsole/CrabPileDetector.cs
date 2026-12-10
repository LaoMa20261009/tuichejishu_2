using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace TuichePacking
{
    internal static class CrabPileDetector
    {
        private sealed class Peak
        {
            internal int X, Y, Radius;
            internal double Score;
        }

        // In a full box several crabs share a connected foreground. Local shell texture
        // gives each visible body a proposal without treating their whole pile as one crab.
        internal static List<CrabCandidate> Find(FoamOpening opening, VideoFrame frame,
            byte[] warm, byte[] texture, byte[] rim, byte[] light, int width, int height)
        {
            Rectangle box = opening.Bounds;
            int stride = box.Width + 1;
            var shell = new int[stride * (box.Height + 1)];
            var edges = new int[shell.Length];
            var brightRim = new int[shell.Length];
            for (int y = 0; y < box.Height; y++)
            for (int x = 0; x < box.Width; x++)
            {
                int px = box.Left + x, py = box.Top + y;
                int p = py * width + px, i = (y + 1) * stride + x + 1;
                bool inside = opening.Contains(px, py);
                shell[i] = (inside && rim[p] == 0 ? warm[p] : 0) + shell[i - 1] + shell[i - stride] - shell[i - stride - 1];
                edges[i] = (inside && rim[p] == 0 ? texture[p] : 0) + edges[i - 1] + edges[i - stride] - edges[i - stride - 1];
                brightRim[i] = (inside ? rim[p] : 1) + brightRim[i - 1] + brightRim[i - stride] - brightRim[i - stride - 1];
            }

            int radius = Math.Max(5, Math.Min(24, (int)(Math.Sqrt(box.Width * box.Height) * .10)));
            var peaks = new List<Peak>();
            foreach (int size in new[] { radius, Math.Max(4, radius * 3 / 4) }.Distinct())
            {
                int area = (2 * size + 1) * (2 * size + 1);
                for (int y = size; y < box.Height - size; y += Math.Max(2, size / 4))
                for (int x = size; x < box.Width - size; x += Math.Max(2, size / 4))
                {
                    int px = box.Left + x, py = box.Top + y, index = py * width + px;
                    if (rim[index] != 0 || light[index] < 40 || !opening.Contains(px, py, size * .52))
                        continue;
                    int shellArea = Sum(shell, stride, x, y, size);
                    int edgeArea = Sum(edges, stride, x, y, size);
                    int wallArea = Sum(brightRim, stride, x, y, size);
                    bool shellSignal = shellArea >= area * .27 && edgeArea >= area * .22;
                    bool shadedShell = shellArea >= area * .13 && edgeArea >= area * .36 && light[index] < 140;
                    if (box.Left > 2 && box.Right < width - 2 && box.Top > 2 && box.Bottom < height - 2)
                        shadedShell |= shellArea >= area * .07 && edgeArea >= area * .40 && light[index] < 145;
                    if ((!shellSignal && !shadedShell) || wallArea > area * .29)
                        continue;
                    int core = Math.Max(2, size / 2);
                    double coreWarm = Sum(shell, stride, x, y, core) / (double)((2 * core + 1) * (2 * core + 1));
                    double score = (shellArea * .65 + edgeArea * .85 - wallArea * .45) / area
                        + coreWarm * .24 + size / (double)radius * .08;
                    peaks.Add(new Peak { X = px, Y = py, Radius = size, Score = score });
                }
            }

            var distinct = new List<Peak>();
            foreach (var peak in peaks.OrderByDescending(p => p.Score))
            {
                if (distinct.Any(p => TooClose(p, peak, radius)))
                    continue;
                distinct.Add(peak);
            }

            var crabs = new List<CrabCandidate>();
            foreach (var peak in distinct)
            {
                int size = peak.Radius;
                var body = Rectangle.FromLTRB((peak.X - size) * frame.Width / width, (peak.Y - size) * frame.Height / height,
                    (peak.X + size + 1) * frame.Width / width, (peak.Y + size + 1) * frame.Height / height);
                Rectangle rope;
                var search = body;
                search.Inflate(Math.Max(2, body.Width / 6), Math.Max(2, body.Height / 6));
                search = Rectangle.Intersect(search, new Rectangle(0, 0, frame.Width, frame.Height));
                RopeColor color = FindStrand(frame, search, body, opening, width, height, out rope);
                if (crabs.Any(existing => !existing.Rope.IsEmpty && existing.Rope.IntersectsWith(rope)))
                {
                    rope = Rectangle.Empty;
                    color = RopeColor.Unknown;
                }
                crabs.Add(new CrabCandidate { Bounds = body, Rope = rope, Color = color });
            }
            return crabs;
        }

        private static bool TooClose(Peak a, Peak b, int radius)
        {
            int dx = a.X - b.X, dy = a.Y - b.Y;
            double separation = Math.Max(radius * 1.58, (a.Radius + b.Radius) * .82);
            return dx * dx + dy * dy < separation * separation;
        }

        private static int Sum(int[] sums, int stride, int x, int y, int radius)
        {
            int top = (y - radius) * stride;
            int bottom = (y + radius + 1) * stride;
            return sums[bottom + x + radius + 1] - sums[bottom + x - radius]
                - sums[top + x + radius + 1] + sums[top + x - radius];
        }

        private static RopeColor FindStrand(VideoFrame frame, Rectangle search, Rectangle body, FoamOpening opening,
            int width, int height, out Rectangle strand)
        {
            strand = Rectangle.Empty;
            var votes = new byte[search.Width * search.Height];
            for (int y = search.Top + 2; y < search.Bottom - 2; y++)
            for (int x = search.Left + 2; x < search.Right - 2; x++)
            {
                if (!opening.Contains(x * width / frame.Width, y * height / frame.Height, 1))
                    continue;
                int i = (y * frame.Width + x) * 4;
                int b = frame.Pixels[i], g = frame.Pixels[i + 1], r = frame.Pixels[i + 2];
                int high = Math.Max(r, Math.Max(g, b)), low = Math.Min(r, Math.Min(g, b));
                RopeColor color = CrabVideoAnalysis.Classify(r, g, b, high, low);
                // Thin red threads in the reference footage are muted by the lighting and
                // mixed with pale fibers. Look for a red ridge above both neighbours.
                int redExcess = r + b - 2 * g;
                int rowOffset = frame.Width * 8;
                if (r >= 58 && r - g >= 8 && redExcess >= 9 && b >= g - 8
                    && (RedContrast(frame, i, 8, redExcess) || RedContrast(frame, i, rowOffset, redExcess)
                        || RedContrast(frame, i, rowOffset - 8, redExcess) || RedContrast(frame, i, rowOffset + 8, redExcess)))
                    color = RopeColor.Red;
                else if (high - low < 52 || (color == RopeColor.Orange || color == RopeColor.Yellow)
                    && (high < 147 || (high - low) * 100 < high * 64))
                    color = RopeColor.Unknown;
                if (color == RopeColor.Pink && r - b >= 7)
                    color = RopeColor.Red;
                votes[(y - search.Top) * search.Width + x - search.Left] = (byte)color;
            }
            var connected = new CrabVideoAnalysis.Components(votes, search.Width);
            var best = connected.Find(new Rectangle(Point.Empty, search.Size), true, 2)
                .Where(region =>
                {
                    int major = Math.Max(region.Bounds.Width, region.Bounds.Height);
                    int minor = Math.Min(region.Bounds.Width, region.Bounds.Height);
                    var source = region.Bounds;
                    source.Offset(search.Location);
                    bool coolColor = region.Value == (byte)RopeColor.Blue || region.Value == (byte)RopeColor.Cyan
                        || region.Value == (byte)RopeColor.Green;
                    return body.IntersectsWith(source)
                        && region.Count >= Math.Max(4, Math.Min(body.Width, body.Height) / 10)
                        && major >= Math.Max(6, Math.Min(body.Width, body.Height) / 6)
                        && region.Count <= major * Math.Max(3, body.Width / 8)
                        && (major >= minor * 2 || region.Count < region.Bounds.Width * region.Bounds.Height * .55)
                        && (!coolColor || region.Count <= major * 2 && region.Count < body.Width * body.Height / 18);
                })
                .OrderByDescending(region => region.Count).FirstOrDefault();
            if (best == null)
                return RopeColor.Unknown;

            strand = best.Bounds;
            strand.Offset(search.Location);
            return (RopeColor)best.Value;
        }

        private static bool RedContrast(VideoFrame frame, int index, int offset, int value)
        {
            var pixels = frame.Pixels;
            int before = pixels[index - offset + 2] + pixels[index - offset] - 2 * pixels[index - offset + 1];
            int after = pixels[index + offset + 2] + pixels[index + offset] - 2 * pixels[index + offset + 1];
            return Math.Min(before, after) <= value - 8 && Math.Max(before, after) <= value - 4;
        }
    }
}
