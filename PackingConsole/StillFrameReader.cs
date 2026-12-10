using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace TuichePacking
{
    internal static class StillFrameReader
    {
        internal const string FileFilter = "图片文件|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff";

        internal static bool IsImagePath(string path)
        {
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".jpg": case ".jpeg": case ".png": case ".bmp":
                case ".gif": case ".tif": case ".tiff":
                    return true;
                default:
                    return false;
            }
        }

        internal static VideoFrame Read(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var image = Image.FromStream(stream, true, true))
            {
                var orientation = ReadOrientation(image);
                bool sideways = orientation >= 5;
                int orientedWidth = sideways ? image.Height : image.Width;
                int orientedHeight = sideways ? image.Width : image.Height;
                // Limit the working bitmap while retaining enough pixels for thin rope detail.
                double scale = Math.Min(1.0, 1920.0 / Math.Max(orientedWidth, orientedHeight));
                int width = Math.Max(1, (int)Math.Round(orientedWidth * scale));
                int height = Math.Max(1, (int)Math.Round(orientedHeight * scale));

                using (var bitmap = new Bitmap(sideways ? height : width, sideways ? width : height, PixelFormat.Format32bppRgb))
                {
                    using (var graphics = Graphics.FromImage(bitmap))
                    {
                        graphics.Clear(Color.FromArgb(38, 38, 38));
                        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        graphics.DrawImage(image, new Rectangle(Point.Empty, bitmap.Size),
                            0, 0, image.Width, image.Height, GraphicsUnit.Pixel);
                    }
                    ApplyOrientation(bitmap, orientation);
                    var pixels = new byte[width * height * 4];
                    var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                    try
                    {
                        int rowBytes = width * 4;
                        for (int y = 0; y < height; y++)
                            Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), pixels, y * rowBytes, rowBytes);
                    }
                    finally { bitmap.UnlockBits(data); }
                    return new VideoFrame(width, height, pixels);
                }
            }
        }

        private static int ReadOrientation(Image image)
        {
            const int orientationId = 0x0112;
            if (Array.IndexOf(image.PropertyIdList, orientationId) < 0)
                return 1;
            var value = image.GetPropertyItem(orientationId).Value;
            if (value.Length < 2)
                return 1;
            int orientation = value[0] == 0 ? value[1] : value[0];
            return orientation >= 1 && orientation <= 8 ? orientation : 1;
        }

        private static void ApplyOrientation(Bitmap bitmap, int orientation)
        {
            switch (orientation)
            {
                case 2: bitmap.RotateFlip(RotateFlipType.RotateNoneFlipX); break;
                case 3: bitmap.RotateFlip(RotateFlipType.Rotate180FlipNone); break;
                case 4: bitmap.RotateFlip(RotateFlipType.Rotate180FlipX); break;
                case 5: bitmap.RotateFlip(RotateFlipType.Rotate90FlipX); break;
                case 6: bitmap.RotateFlip(RotateFlipType.Rotate90FlipNone); break;
                case 7: bitmap.RotateFlip(RotateFlipType.Rotate270FlipX); break;
                case 8: bitmap.RotateFlip(RotateFlipType.Rotate270FlipNone); break;
            }
        }
    }
}
