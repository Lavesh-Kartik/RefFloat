using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RefFloat.Models;

namespace RefFloat.Services;

public static class ColorSampler
{
    public static Color SampleCanvasColor(
        IEnumerable<CanvasImageItem> items,
        Point worldPoint,
        Color backgroundColor)
    {
        byte[] pixelScratch = new byte[4];
        foreach (CanvasImageItem item in items.OrderByDescending(i => i.ZIndex))
        {
            if (TrySampleItem(item, worldPoint.X, worldPoint.Y, backgroundColor, pixelScratch, out Color sampled))
            {
                return sampled;
            }
        }

        return backgroundColor;
    }

    public static Color FillMagnifierPixels(
        IEnumerable<CanvasImageItem> items,
        Point centerWorld,
        double cameraZoom,
        Color backgroundColor,
        byte[] bgraBuffer,
        int gridSize = 9)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(gridSize, 1);
        if (bgraBuffer.Length < gridSize * gridSize * 4)
        {
            throw new ArgumentException("Buffer too small for magnifier grid.", nameof(bgraBuffer));
        }

        double stepWorld = 1.0 / Math.Max(0.25, cameraZoom);
        int half = gridSize / 2;
        double spanHalf = half * stepWorld;
        double minX = centerWorld.X - spanHalf;
        double maxX = centerWorld.X + spanHalf;
        double minY = centerWorld.Y - spanHalf;
        double maxY = centerWorld.Y + spanHalf;

        List<CanvasImageItem> candidates = items
            .Where(i =>
            {
                if (i.DisplayBitmap is null || i.DisplayWidth <= 0 || i.DisplayHeight <= 0)
                {
                    return false;
                }

                if (Math.Abs(i.Rotation) > 0.001)
                {
                    double cx = i.X + i.DisplayWidth / 2.0;
                    double cy = i.Y + i.DisplayHeight / 2.0;
                    double radius = Math.Sqrt(i.DisplayWidth * i.DisplayWidth + i.DisplayHeight * i.DisplayHeight) / 2.0;
                    return cx + radius >= minX && cx - radius <= maxX && cy + radius >= minY && cy - radius <= maxY;
                }

                return i.X <= maxX && i.X + i.DisplayWidth >= minX && i.Y <= maxY && i.Y + i.DisplayHeight >= minY;
            })
            .OrderByDescending(i => i.ZIndex)
            .ToList();

        byte[] pixelScratch = new byte[4];
        Color centerColor = backgroundColor;

        for (int gy = 0; gy < gridSize; gy++)
        {
            double wy = centerWorld.Y + (gy - half) * stepWorld;
            for (int gx = 0; gx < gridSize; gx++)
            {
                double wx = centerWorld.X + (gx - half) * stepWorld;
                Color pixelColor = backgroundColor;

                for (int i = 0; i < candidates.Count; i++)
                {
                    if (TrySampleItem(candidates[i], wx, wy, backgroundColor, pixelScratch, out Color hit))
                    {
                        pixelColor = hit;
                        break;
                    }
                }

                int offset = (gy * gridSize + gx) * 4;
                bgraBuffer[offset] = pixelColor.B;
                bgraBuffer[offset + 1] = pixelColor.G;
                bgraBuffer[offset + 2] = pixelColor.R;
                bgraBuffer[offset + 3] = 255;

                if (gx == half && gy == half)
                {
                    centerColor = pixelColor;
                }
            }
        }

        return centerColor;
    }

    public static Color SampleBitmapPixel(BitmapSource bitmap, double u, double v, Color backgroundColor)
    {
        return SampleBitmapPixel(bitmap, u, v, backgroundColor, new byte[4]);
    }

    private static bool TrySampleItem(
        CanvasImageItem item,
        double worldX,
        double worldY,
        Color backgroundColor,
        byte[] pixelScratch,
        out Color sampled)
    {
        if (item.DisplayBitmap is null || item.DisplayWidth <= 0 || item.DisplayHeight <= 0)
        {
            sampled = backgroundColor;
            return false;
        }

        double localX = worldX;
        double localY = worldY;
        if (Math.Abs(item.Rotation) > 0.001)
        {
            double cx = item.X + item.DisplayWidth / 2.0;
            double cy = item.Y + item.DisplayHeight / 2.0;
            double dx = worldX - cx;
            double dy = worldY - cy;
            double rad = -item.Rotation * Math.PI / 180.0;
            double cos = Math.Cos(rad);
            double sin = Math.Sin(rad);
            localX = cx + dx * cos - dy * sin;
            localY = cy + dx * sin + dy * cos;
        }

        if (localX < item.X || localX > item.X + item.DisplayWidth ||
            localY < item.Y || localY > item.Y + item.DisplayHeight)
        {
            sampled = backgroundColor;
            return false;
        }

        double u = Math.Clamp((localX - item.X) / item.DisplayWidth, 0.0, 0.999999);
        double v = Math.Clamp((localY - item.Y) / item.DisplayHeight, 0.0, 0.999999);
        if (item.IsFlipped)
        {
            u = 1.0 - u;
        }

        sampled = SampleBitmapPixel(item.DisplayBitmap, u, v, backgroundColor, pixelScratch);
        return true;
    }

    private static Color SampleBitmapPixel(
        BitmapSource bitmap,
        double u,
        double v,
        Color backgroundColor,
        byte[] pixelScratch)
    {
        int px = Math.Clamp((int)Math.Floor(u * bitmap.PixelWidth), 0, bitmap.PixelWidth - 1);
        int py = Math.Clamp((int)Math.Floor(v * bitmap.PixelHeight), 0, bitmap.PixelHeight - 1);
        var rect = new Int32Rect(px, py, 1, 1);

        PixelFormat format = bitmap.Format;
        if (format == PixelFormats.Bgra32)
        {
            bitmap.CopyPixels(rect, pixelScratch, 4, 0);
            return BlendOverBackground(pixelScratch[2], pixelScratch[1], pixelScratch[0], pixelScratch[3], backgroundColor);
        }

        if (format == PixelFormats.Bgr32)
        {
            bitmap.CopyPixels(rect, pixelScratch, 4, 0);
            return Color.FromRgb(pixelScratch[2], pixelScratch[1], pixelScratch[0]);
        }

        if (format == PixelFormats.Pbgra32)
        {
            bitmap.CopyPixels(rect, pixelScratch, 4, 0);
            byte a = pixelScratch[3];
            if (a == 255)
            {
                return Color.FromRgb(pixelScratch[2], pixelScratch[1], pixelScratch[0]);
            }

            if (a == 0)
            {
                return backgroundColor;
            }

            int inv = 255 - a;
            byte outR = (byte)Math.Min(255, pixelScratch[2] + (backgroundColor.R * inv + 127) / 255);
            byte outG = (byte)Math.Min(255, pixelScratch[1] + (backgroundColor.G * inv + 127) / 255);
            byte outB = (byte)Math.Min(255, pixelScratch[0] + (backgroundColor.B * inv + 127) / 255);
            return Color.FromRgb(outR, outG, outB);
        }

        var crop = new CroppedBitmap(bitmap, rect);
        BitmapSource bgra = new FormatConvertedBitmap(crop, PixelFormats.Bgra32, null, 0);
        bgra.CopyPixels(pixelScratch, 4, 0);
        return BlendOverBackground(pixelScratch[2], pixelScratch[1], pixelScratch[0], pixelScratch[3], backgroundColor);
    }

    public static Color BlendOverBackground(byte r, byte g, byte b, byte a, Color background)
    {
        if (a == 255)
        {
            return Color.FromRgb(r, g, b);
        }

        if (a == 0)
        {
            return background;
        }

        int inv = 255 - a;
        byte outR = (byte)((r * a + background.R * inv) / 255);
        byte outG = (byte)((g * a + background.G * inv) / 255);
        byte outB = (byte)((b * a + background.B * inv) / 255);
        return Color.FromRgb(outR, outG, outB);
    }

    public static string ToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";
}
