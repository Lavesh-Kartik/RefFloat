using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RefFloat.Models;
using RefFloat.Services;

namespace RefFloat.Tests;

public sealed class ColorSamplerTests
{
    [Fact]
    public void ToHex_FormatsUppercaseSixDigitHex()
    {
        Assert.Equal("#FFFFFF", ColorSampler.ToHex(Color.FromRgb(255, 255, 255)));
        Assert.Equal("#111113", ColorSampler.ToHex(Color.FromRgb(0x11, 0x11, 0x13)));
        Assert.Equal("#0A7BFE", ColorSampler.ToHex(Color.FromRgb(0x0A, 0x7B, 0xFE)));
    }

    [Fact]
    public void SampleCanvasColor_SamplesHighestZIndexAndHonorsFlip()
    {
        var bmp = BitmapSource.Create(
            2, 1, 96, 96,
            PixelFormats.Bgra32, null,
            new byte[]
            {
                0, 0, 255, 255,   // Left pixel: Red (BGRA)
                255, 0, 0, 255    // Right pixel: Blue (BGRA)
            },
            8);
        bmp.Freeze();

        var bg = Color.FromRgb(0x11, 0x11, 0x13);
        var item = new CanvasImageItem("1", "a.png", "t.jpg", "a.png", 2, 1, 100, 100, 200, 100, isFlipped: false, zIndex: 2, bmp);

        Color leftSample = ColorSampler.SampleCanvasColor([item], new Point(120, 150), bg);
        Assert.Equal("#FF0000", ColorSampler.ToHex(leftSample));

        item.IsFlipped = true;
        Color flippedLeftSample = ColorSampler.SampleCanvasColor([item], new Point(120, 150), bg);
        Assert.Equal("#0000FF", ColorSampler.ToHex(flippedLeftSample));

        Color emptyAreaSample = ColorSampler.SampleCanvasColor([item], new Point(10, 10), bg);
        Assert.Equal("#111113", ColorSampler.ToHex(emptyAreaSample));
    }

    [Fact]
    public void FillMagnifierPixels_SamplesGridCenterAndRespectsFlip()
    {
        var bmp = BitmapSource.Create(
            2, 1, 96, 96,
            PixelFormats.Bgra32, null,
            new byte[]
            {
                0, 0, 255, 255,   // Left pixel: Red (BGRA)
                0, 255, 0, 255    // Right pixel: Green (BGRA)
            },
            8);
        bmp.Freeze();

        var bg = Color.FromRgb(0x11, 0x11, 0x13);
        var item = new CanvasImageItem("1", "a.png", "t.jpg", "a.png", 2, 1, 10, 10, 10, 10, isFlipped: false, zIndex: 1, bmp);
        byte[] buffer = new byte[3 * 3 * 4];

        // Center right on boundary left half (x=14, y=15) vs boundary edge (x=16): center (14) = Red, x+1 (15) edge -> sample at center 14 vs 15
        Color center = ColorSampler.FillMagnifierPixels([item], new Point(13.0, 15.0), cameraZoom: 1.0, bg, buffer, gridSize: 3);
        Assert.Equal("#FF0000", ColorSampler.ToHex(center));
        Assert.Equal((byte)0, buffer[(1 * 3 + 1) * 4 + 0]);   // B
        Assert.Equal((byte)0, buffer[(1 * 3 + 1) * 4 + 1]);   // G
        Assert.Equal((byte)255, buffer[(1 * 3 + 1) * 4 + 2]); // R
        Assert.Equal((byte)255, buffer[(1 * 3 + 1) * 4 + 3]); // A

        // Rightmost column at x=14 is still left half, step to center near boundary x=15.5 -> Green!
        Color rightCenter = ColorSampler.FillMagnifierPixels([item], new Point(16.0, 15.0), cameraZoom: 1.0, bg, buffer, gridSize: 3);
        Assert.Equal("#00FF00", ColorSampler.ToHex(rightCenter));

        item.IsFlipped = true;
        Color flippedRightCenter = ColorSampler.FillMagnifierPixels([item], new Point(16.0, 15.0), cameraZoom: 1.0, bg, buffer, gridSize: 3);
        Assert.Equal("#FF0000", ColorSampler.ToHex(flippedRightCenter));
    }

    [Fact]
    public void SampleCanvasColor_RespectsRotation()
    {
        var bmp = BitmapSource.Create(
            2, 1, 96, 96,
            PixelFormats.Bgra32, null,
            new byte[]
            {
                0, 0, 255, 255,   // Left pixel: Red
                255, 0, 0, 255    // Right pixel: Blue
            },
            8);
        bmp.Freeze();

        var bg = Color.FromRgb(0x11, 0x11, 0x13);
        var item = new CanvasImageItem("1", "r.png", "t.jpg", "r.png", 2, 1, 100, 100, 200, 100, isFlipped: false, zIndex: 1, bmp, rotation: 90.0);

        // Center (200, 150) rotated 90° clockwise: local left (-50..0 X) moves to top (50..150 Y)
        Color topHalf = ColorSampler.SampleCanvasColor([item], new Point(200, 100), bg);
        Assert.Equal("#FF0000", ColorSampler.ToHex(topHalf));

        Color bottomHalf = ColorSampler.SampleCanvasColor([item], new Point(200, 200), bg);
        Assert.Equal("#0000FF", ColorSampler.ToHex(bottomHalf));
    }
}
