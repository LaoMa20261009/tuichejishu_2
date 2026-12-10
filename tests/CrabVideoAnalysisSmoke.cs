using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using TuichePacking;

internal static class CrabVideoAnalysisSmoke
{
    private static readonly Rectangle Foam = new Rectangle(25, 22, 410, 270);

    private static void Main(string[] args)
    {
        if (args.Length == 1 && File.Exists(args[0]))
        {
            VerifyDecodedVideo(args[0]);
            return;
        }

        using (var image = MakeScene(true, false, false))
        {
            var frame = ToFrame(image);
            var result = CrabVideoAnalysis.Inspect(frame, null);
            Check(result.Box == Foam, "Locate the foam box and ignore a solid white label outside it");
            ExpectColors(result, RopeColor.Red, RopeColor.Green, RopeColor.White, RopeColor.Red);
            Check(result.Crabs.All(crab => result.Box.Contains(crab.Rope)), "Keep color evidence within the box");
            if (args.Length == 1) image.Save(Path.Combine(args[0], "scene-0.png"), ImageFormat.Png);
        }
        using (var image = MakeScene(true, true, false))
        {
            ExpectColors(CrabVideoAnalysis.Inspect(ToFrame(image), null), RopeColor.Blue, RopeColor.Green, RopeColor.White, RopeColor.Red);
            if (args.Length == 1) image.Save(Path.Combine(args[0], "scene-1.png"), ImageFormat.Png);
        }
        using (var image = MakeScene(false, false, true))
        {
            var frame = ToFrame(image);
            Check(CrabVideoAnalysis.Inspect(frame, null).Box.IsEmpty, "No box with a plain white background");
            var still = CrabVideoAnalysis.InspectImage(frame, null);
            Check(still.Box.IsEmpty, "A close-up without foam keeps the box outline empty");
            ExpectColors(still, RopeColor.Red, RopeColor.Green, RopeColor.White, RopeColor.Unknown);
            var selected = new RectangleF(42f / 480, 42f / 320, 376f / 480, 230f / 320);
            ExpectColors(CrabVideoAnalysis.Inspect(frame, selected), RopeColor.Red, RopeColor.Green, RopeColor.White, RopeColor.Unknown);
        }
        VerifyStillFile();
        VerifyCloseupRope(args.Length == 1 ? args[0] : null);
        VerifyTwoLargeCrabs();
        VerifyObliquePile();
        Console.WriteLine("Still image, single crab, white-gray braid, separate crabs, box, oblique rim and changing colors passed.");
    }

    private static void VerifyStillFile()
    {
        string path = Path.GetTempFileName();
        try
        {
            using (var image = MakeScene(true, true, false))
                image.Save(path, ImageFormat.Png);
            var frame = StillFrameReader.Read(path);
            File.Delete(path);
            var result = CrabVideoAnalysis.InspectImage(frame, null);
            Check(result.Box == Foam, "Preview and analysis retain the foam opening in an uploaded image");
            ExpectColors(result, RopeColor.Blue, RopeColor.Green, RopeColor.White, RopeColor.Red);
        }
        finally { File.Delete(path); }
    }

    private static void VerifyObliquePile()
    {
        using (var image = new Bitmap(400, 440, PixelFormat.Format32bppRgb))
        using (var drawing = Graphics.FromImage(image))
        using (var wall = new SolidBrush(Color.FromArgb(204, 212, 222)))
        using (var inside = new SolidBrush(Color.FromArgb(128, 137, 145)))
        using (var shell = new SolidBrush(Color.FromArgb(104, 85, 64)))
        using (var stripes = new Pen(Color.FromArgb(186, 165, 128), 2))
        {
            drawing.Clear(Color.FromArgb(41, 134, 89));
            drawing.TranslateTransform(215, 228);
            drawing.RotateTransform(29);
            drawing.FillRectangle(wall, -138, -90, 315, 180);
            drawing.FillRectangle(inside, -128, -80, 295, 160);
            for (int i = 0; i < 5; i++)
            {
                int x = -104 + i * 37, y = -25 + i % 2 * 25;
                drawing.FillEllipse(shell, x, y, 62, 55);
                for (int offset = 8; offset < 52; offset += 5)
                    drawing.DrawLine(stripes, x + offset, y + 14, x + offset + 5, y + 45);
            }
            drawing.DrawLine(Pens.Crimson, -93, -8, -66, 21);
            drawing.DrawLine(Pens.Crimson, 14, 14, 51, 38);
            var result = CrabVideoAnalysis.Inspect(ToFrame(image), null);
            Check(result.Outlines.Count == 1 && result.Outlines[0].Any(point => point.X > 355),
                "Find a slanted foam rim that runs past the frame edge");
            Check(result.Crabs.Count >= 2, "A connected pile yields more than one shell candidate");
            Check(result.Crabs.All(crab => result.Box.Contains(new Point(
                crab.Bounds.X + crab.Bounds.Width / 2, crab.Bounds.Y + crab.Bounds.Height / 2))),
                "Keep the proposed crabs inside the opening");
        }
    }

    private static void VerifyCloseupRope(string outputFolder)
    {
        using (var image = new Bitmap(550, 578, PixelFormat.Format32bppRgb))
        using (var drawing = Graphics.FromImage(image))
        using (var shell = new LinearGradientBrush(new Rectangle(0, 30, 550, 450),
            Color.FromArgb(194, 180, 130), Color.FromArgb(70, 64, 43), 90))
        using (var limb = new SolidBrush(Color.FromArgb(121, 102, 69)))
        using (var baseFiber = new Pen(Color.FromArgb(33, 33, 35), 43))
        using (var paleFiber = new Pen(Color.FromArgb(209, 209, 211), 12))
        using (var grayFiber = new Pen(Color.FromArgb(135, 135, 138), 12))
        {
            drawing.SmoothingMode = SmoothingMode.AntiAlias;
            drawing.Clear(Color.FromArgb(114, 160, 142));
            drawing.FillPolygon(Brushes.SteelBlue, new[] { new Point(130, 0), new Point(550, 0),
                new Point(550, 110), new Point(160, 64) });
            drawing.FillEllipse(limb, -15, 120, 255, 276);
            drawing.FillEllipse(limb, -11, 307, 255, 218);
            drawing.FillEllipse(limb, 311, 314, 257, 225);
            drawing.FillEllipse(shell, 23, 36, 497, 452);
            drawing.FillEllipse(Brushes.Beige, 292, 123, 37, 16);
            drawing.DrawLine(baseFiber, 10, 203, 540, 205);
            drawing.DrawLine(baseFiber, 250, 36, 285, 495);
            for (int x = 18; x <= 524; x += 34)
            {
                drawing.DrawLine(paleFiber, x, 192, x + 15, 200);
                drawing.DrawLine(grayFiber, x + 14, 215, x + 29, 209);
            }
            for (int y = 41; y <= 491; y += 29)
            {
                int x = 250 + (y - 36) * 35 / 459;
                drawing.DrawLine(paleFiber, x - 12, y, x - 3, y + 15);
                drawing.DrawLine(grayFiber, x + 11, y + 12, x + 3, y + 26);
            }
            if (outputFolder != null)
                image.Save(Path.Combine(outputFolder, "closeup.png"), ImageFormat.Png);
            var result = CrabVideoAnalysis.InspectImage(ToFrame(image), null);
            Check(result.Box.IsEmpty && result.Outlines.Count == 0, "Braided close-up must not be marked as a foam box");
            ExpectColors(result, RopeColor.WhiteGray);
            Check(result.Crabs[0].Bounds.Width >= image.Width * .7 && !result.Crabs[0].Rope.IsEmpty,
                "Mark one large carapace and the visible rope");

            // Reduce the photo and rotate the tie so it does not sit on a pixel axis.
            using (var angled = new Bitmap(485, 505))
            using (var angledDrawing = Graphics.FromImage(angled))
            {
                angledDrawing.Clear(Color.FromArgb(114, 160, 142));
                angledDrawing.TranslateTransform(242, 252);
                angledDrawing.RotateTransform(12);
                angledDrawing.DrawImage(image, -222, -235, 445, 470);
                var tilted = CrabVideoAnalysis.InspectImage(ToFrame(angled), null);
                Check(tilted.Box.IsEmpty && tilted.Outlines.Count == 0, "Slanted braid remains separate from foam");
                ExpectColors(tilted, RopeColor.WhiteGray);
            }
        }
    }

    private static void VerifyTwoLargeCrabs()
    {
        using (var image = new Bitmap(480, 400, PixelFormat.Format32bppRgb))
        using (var drawing = Graphics.FromImage(image))
        using (var shell = new SolidBrush(Color.FromArgb(137, 115, 76)))
        using (var red = new Pen(Color.Crimson, 12))
        using (var blue = new Pen(Color.RoyalBlue, 12))
        {
            drawing.Clear(Color.White);
            drawing.FillEllipse(shell, 10, 49, 197, 300);
            drawing.FillEllipse(shell, 264, 53, 201, 300);
            drawing.DrawLine(red, 109, 80, 101, 325);
            drawing.DrawLine(blue, 354, 86, 368, 331);
            var result = CrabVideoAnalysis.InspectImage(ToFrame(image), null);
            Check(result.Box.IsEmpty, "White background is not a foam box");
            ExpectColors(result, RopeColor.Red, RopeColor.Blue);
        }
    }

    private static Bitmap MakeScene(bool foamVisible, bool blueRope, bool unknownRope)
    {
        var image = new Bitmap(480, 320, PixelFormat.Format32bppRgb);
        using (var drawing = Graphics.FromImage(image))
        {
            drawing.Clear(foamVisible ? Color.FromArgb(79, 87, 100) : Color.FromArgb(224, 227, 228));
            if (foamVisible)
            {
                using (var foam = new SolidBrush(Color.FromArgb(240, 242, 244)))
                using (var inside = new SolidBrush(Color.FromArgb(197, 203, 205)))
                {
                    drawing.FillRectangle(foam, 443, 24, 31, 180);
                    drawing.FillRectangle(foam, Foam);
                    drawing.FillRectangle(inside, 43, 40, 374, 234);
                }
                drawing.FillRectangle(Brushes.Purple, 449, 52, 14, 85);
            }
            DrawCrab(drawing, 106, 106, blueRope ? Color.RoyalBlue : Color.Crimson);
            DrawCrab(drawing, 268, 106, Color.LawnGreen);
            DrawCrab(drawing, 137, 215, Color.White);
            DrawCrab(drawing, 330, 215, unknownRope ? Color.Empty : Color.Red);
        }
        return image;
    }

    private static void DrawCrab(Graphics drawing, int x, int y, Color rope)
    {
        using (var shell = new SolidBrush(Color.FromArgb(85, 81, 61)))
        using (var carapace = new SolidBrush(Color.FromArgb(113, 102, 73)))
        using (var cord = new Pen(rope, 4))
        {
            drawing.FillEllipse(shell, x - 38, y - 23, 77, 46);
            drawing.FillEllipse(carapace, x - 27, y - 21, 55, 42);
            drawing.FillEllipse(shell, x - 40, y - 26, 20, 14);
            drawing.FillEllipse(shell, x + 21, y - 26, 20, 14);
            if (!rope.IsEmpty)
                drawing.DrawLine(cord, x - 19, y + 14, x + 16, y - 13);
        }
    }

    private static VideoFrame ToFrame(Bitmap bitmap)
    {
        var data = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            var pixels = new byte[bitmap.Width * bitmap.Height * 4];
            for (int y = 0; y < bitmap.Height; y++)
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), pixels, y * bitmap.Width * 4, bitmap.Width * 4);
            return new VideoFrame(bitmap.Width, bitmap.Height, pixels);
        }
        finally { bitmap.UnlockBits(data); }
    }

    private static void VerifyDecodedVideo(string path)
    {
        bool red = false, blue = false;
        using (var video = new LocalVideoReader(path))
        {
            long time;
            VideoFrame frame;
            while (video.Read(Int64.MinValue, out time, out frame))
            {
                var analysis = CrabVideoAnalysis.Inspect(frame, null);
                Check(!analysis.Box.IsEmpty, "Locate a foam box in the decoded video");
                var colors = analysis.Crabs.Select(crab => crab.Color).ToArray();
                if (colors.Count(color => color == RopeColor.Red) == 2)
                {
                    var upperLeft = analysis.Crabs.Single(crab => crab.Color == RopeColor.Red && crab.Bounds.Left < frame.Width / 2);
                    Check(upperLeft.Bounds.Top < frame.Height / 2, "Keep RGB scan lines upright");
                    red = true;
                }
                blue |= colors.Contains(RopeColor.Blue);
            }
        }
        Check(red && blue, "Decode and detect the color change across a real MP4 stream");
        Console.WriteLine("Native video playback and changing rope colors passed.");
    }

    private static void ExpectColors(BoxAnalysis result, params RopeColor[] expected)
    {
        var actual = result.Crabs.Select(crab => crab.Color).OrderBy(color => color).ToArray();
        Check(actual.SequenceEqual(expected.OrderBy(color => color)), "Frame colors: " + String.Join(", ", actual));
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
