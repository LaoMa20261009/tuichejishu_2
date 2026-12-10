using System;
using System.Drawing;
using System.Linq;

namespace TuichePacking
{
    internal static class CloseupCrabDetector
    {
        private static readonly double[] BandWidths = { .018, .032, .048 };

        private sealed class Strand
        {
            internal Rectangle Bounds;
            internal RopeColor Color;
            internal double Score;
        }

        internal static CrabCandidate Find(byte[] warm, byte[] neutral, byte[] light, byte[] colors, int width, int height)
        {
            int shortestSide = Math.Min(width, height);
            int imageArea = width * height;
            if (shortestSide < 80 || warm.Count(pixel => pixel != 0) < imageArea * .25)
                return null;

            // Join carapace patches separated by the tied rope. Use this larger scale
            // only for a close-up, before bright strands can be mistaken for box rims.
            int radius = Math.Max(3, shortestSide / 19);
            var closed = Close(warm, width, height, radius);
            var regions = new CrabVideoAnalysis.Components(closed, width);
            var shell = regions.Find(new Rectangle(0, 0, width, height)).OrderByDescending(part => part.Count).FirstOrDefault();
            if (shell == null || shell.Count < imageArea * .52
                || shell.Bounds.Width < width * .63 || shell.Bounds.Height < height * .60)
                return null;

            var bounds = shell.Bounds;
            // A wide group of small crabs can join under closing when it occupies one
            // end of the frame. A close-up carapace should surround the central area.
            if (bounds.Top > height * .24 || bounds.Bottom < height * .76
                || bounds.Left > width * .24 || bounds.Right < width * .76)
                return null;
            var center = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
            if (regions.Labels[center.Y * width + center.X] != shell.Id)
                return null;
            var quadrant = new int[4];
            int otherShell = 0;
            for (int i = 0; i < warm.Length; i++)
            {
                if (warm[i] == 0)
                    continue;
                if (regions.Labels[i] != shell.Id)
                    otherShell++;
                else
                    quadrant[(i % width < center.X ? 0 : 1) + (i / width < center.Y ? 0 : 2)]++;
            }
            if (quadrant.Sum() < imageArea * .25 || quadrant.Min() < quadrant.Max() * .34
                || otherShell > quadrant.Sum() * .23)
                return null;

            var rope = FindCrossingStrand(center, bounds, shell.Id, regions.Labels,
                warm, neutral, light, colors, width, height);
            return rope == null ? null : new CrabCandidate { Bounds = bounds, Rope = rope.Bounds, Color = rope.Color };
        }

        private static Strand FindCrossingStrand(Point center, Rectangle bounds, int shell, int[] labels,
            byte[] warm, byte[] neutral, byte[] light, byte[] colors, int width, int height)
        {
            int span = Math.Min(bounds.Width, bounds.Height);
            double halfLength = span * .30;
            Strand best = null;
            for (int angle = 0; angle < 180; angle += 6)
            {
                double direction = angle * Math.PI / 180;
                double dx = Math.Cos(direction), dy = Math.Sin(direction);
                for (double offset = -span * .24; offset <= span * .25; offset += span * .018)
                {
                    double x = center.X - dy * offset, y = center.Y + dx * offset;
                    foreach (double thickness in BandWidths)
                    {
                        var strand = Measure(x, y, dx, dy, halfLength, span * thickness,
                            shell, labels, warm, neutral, light, colors, width, height);
                        if (strand != null && (best == null || strand.Score > best.Score))
                            best = strand;
                    }
                }
            }
            return best;
        }

        private static Strand Measure(double x, double y, double dx, double dy, double halfLength, double halfWidth,
            int shell, int[] labels, byte[] warm, byte[] neutral, byte[] light, byte[] colors, int width, int height)
        {
            const int stations = 27, across = 7;
            int neutralRun = 0, neutralLeft = 0, neutralRight = 0, mixedStations = 0;
            int leftShell = 0, rightShell = 0, bothShell = 0, totalNeutral = 0, bright = 0, medium = 0, dark = 0;
            var bands = new int[(int)RopeColor.Black + 1];
            var flanks = new int[bands.Length];
            for (int i = 0; i < stations; i++)
            {
                double at = halfLength * (2.0 * i / (stations - 1) - 1);
                double px = x + at * dx, py = y + at * dy;
                int center = Index(px, py, width, height);
                if (center < 0 || labels[center] != shell)
                    continue;
                int left = Index(px + dy * halfWidth * 1.65, py - dx * halfWidth * 1.65, width, height);
                int right = Index(px - dy * halfWidth * 1.65, py + dx * halfWidth * 1.65, width, height);
                bool hasLeft = left >= 0 && warm[left] != 0;
                bool hasRight = right >= 0 && warm[right] != 0;
                if (hasLeft) leftShell++;
                if (hasRight) rightShell++;
                if (hasLeft && hasRight) bothShell++;
                if (left >= 0) flanks[colors[left]]++;
                if (right >= 0) flanks[colors[right]]++;
                int segmentNeutral = 0, segmentBright = 0;
                for (int acrossIndex = 0; acrossIndex < across; acrossIndex++)
                {
                    double step = halfWidth * (2.0 * acrossIndex / (across - 1) - 1);
                    int point = Index(px - dy * step, py + dx * step, width, height);
                    if (point < 0 || labels[point] != shell)
                        continue;
                    bands[colors[point]]++;
                    if (neutral[point] == 0)
                        continue;
                    segmentNeutral++;
                    if (light[point] >= 151)
                    {
                        bright++;
                        segmentBright++;
                    }
                    else if (light[point] >= 57) medium++;
                    else dark++;
                }
                totalNeutral += segmentNeutral;
                if (segmentBright > 0 && segmentNeutral - segmentBright >= 2)
                    mixedStations++;
                if (segmentNeutral >= 4)
                {
                    neutralRun++;
                    if (i < stations / 2) neutralLeft++;
                    else neutralRight++;
                }
            }
            if (leftShell < 14 || rightShell < 14 || bothShell < 9)
                return null;

            RopeColor color = RopeColor.Unknown;
            double strength = 0;
            if (neutralRun >= 16 && neutralLeft >= 6 && neutralRight >= 6)
            {
                if (mixedStations >= 7 && bright >= totalNeutral * .14 && medium + dark >= totalNeutral * .19
                    && (medium >= totalNeutral * .08 || dark >= totalNeutral * .20))
                    color = RopeColor.WhiteGray;
                else if (bright >= totalNeutral * .72)
                    color = RopeColor.White;
                else if (dark >= totalNeutral * .65)
                    color = RopeColor.Black;
                if (color != RopeColor.Unknown)
                    strength = neutralRun / (double)stations + totalNeutral / (double)(stations * across);
                if (color == RopeColor.WhiteGray)
                    strength += .24;
            }

            for (int c = (int)RopeColor.Red; c <= (int)RopeColor.Pink; c++)
            {
                double proportion = bands[c] / (double)(stations * across), background = flanks[c] / (double)(stations * 2);
                if (proportion < .64 || background > .20 || proportion * 2 <= strength)
                    continue;
                color = (RopeColor)c;
                strength = proportion * 2;
            }
            if (color == RopeColor.Unknown)
                return null;
            double extentX = Math.Abs(dx) * halfLength + Math.Abs(dy) * halfWidth;
            double extentY = Math.Abs(dy) * halfLength + Math.Abs(dx) * halfWidth;
            var ribbon = Rectangle.Intersect(new Rectangle(0, 0, width, height), Rectangle.FromLTRB(
                (int)Math.Floor(x - extentX), (int)Math.Floor(y - extentY),
                (int)Math.Ceiling(x + extentX), (int)Math.Ceiling(y + extentY)));
            return new Strand { Bounds = ribbon, Color = color, Score = strength + bothShell / (double)(stations * 6) };
        }

        private static int Index(double x, double y, int width, int height)
        {
            int ix = (int)Math.Round(x), iy = (int)Math.Round(y);
            return ix >= 0 && ix < width && iy >= 0 && iy < height ? iy * width + ix : -1;
        }

        private static byte[] Close(byte[] source, int width, int height, int radius)
        {
            var first = new byte[source.Length];
            var second = new byte[source.Length];
            Pass(source, first, height, width, width, 1, radius, false);
            Pass(first, second, width, height, 1, width, radius, false);
            Pass(second, first, height, width, width, 1, radius, true);
            Pass(first, second, width, height, 1, width, radius, true);
            return second;
        }

        private static void Pass(byte[] source, byte[] target, int lines, int length,
            int lineStride, int step, int radius, bool all)
        {
            for (int line = 0; line < lines; line++)
            {
                int start = line * lineStride;
                int count = 0;
                for (int i = 0; i < length && i <= radius; i++)
                    count += source[start + i * step];
                for (int i = 0; i < length; i++)
                {
                    int span = Math.Min(length - 1, i + radius) - Math.Max(0, i - radius) + 1;
                    target[start + i * step] = (byte)((all ? count == span : count > 0) ? 1 : 0);
                    if (i - radius >= 0) count -= source[start + (i - radius) * step];
                    if (i + radius + 1 < length) count += source[start + (i + radius + 1) * step];
                }
            }
        }
    }
}
