using RefFloat.Models;
using RefFloat.Services;

namespace RefFloat.Tests;

public sealed class SnapEngineTests
{
    private static CanvasImageItem MakeItem(string id, double x, double y, double w, double h) =>
        new(id, $"{id}.png", $"{id}.jpg", $"{id}.png", (int)w, (int)h, x, y, w, h, isFlipped: false, zIndex: 1);

    [Theory]
    [InlineData(105.0, 100.0, 100.0)] // Left-to-Left (anchor left = 100)
    [InlineData(164.0, 160.0, 200.0)] // CenterX-to-CenterX (anchor center = 200, moving center = X + 40)
    [InlineData(215.0, 220.0, 300.0)] // Right-to-Right (anchor right = 300, moving right = X + 80)
    [InlineData(306.0, 300.0, 300.0)] // Left-to-Right flush (anchor right = 300)
    public void ComputeSnap_XAxisObjectEdgesAndCentersSnapWithVerticalGuide(
        double rawX,
        double expectedX,
        double expectedGuideX)
    {
        CanvasImageItem anchor = MakeItem("anchor", 100, 50, 200, 100);
        CanvasImageItem moving = MakeItem("moving", rawX, 300, 80, 80);

        SnapResult result = SnapEngine.ComputeSnap(moving, rawX, 300, [anchor, moving], cameraZoom: 1.0, snapEnabled: true);

        Assert.Equal(expectedX, result.X, precision: 4);
        Assert.Equal(300.0, result.Y, precision: 4);
        Assert.NotNull(result.VerticalGuide);
        Assert.Equal(expectedGuideX, result.VerticalGuide.WorldPos, precision: 4);
        Assert.Equal(34.0, result.VerticalGuide.WorldStart, precision: 4);
        Assert.Equal(396.0, result.VerticalGuide.WorldEnd, precision: 4);
        Assert.Null(result.HorizontalGuide);
    }

    [Theory]
    [InlineData(55.0, 50.0, 50.0)]   // Top-to-Top (anchor top = 50)
    [InlineData(74.0, 70.0, 100.0)]  // CenterY-to-CenterY (anchor center = 100, moving center = Y + 30)
    [InlineData(93.0, 90.0, 150.0)]  // Bottom-to-Bottom (anchor bottom = 150, moving bottom = Y + 60)
    [InlineData(155.0, 150.0, 150.0)] // Top-to-Bottom flush (anchor bottom = 150)
    public void ComputeSnap_YAxisObjectEdgesAndCentersSnapWithHorizontalGuide(
        double rawY,
        double expectedY,
        double expectedGuideY)
    {
        CanvasImageItem anchor = MakeItem("anchor", 100, 50, 200, 100);
        CanvasImageItem moving = MakeItem("moving", 600, rawY, 100, 60);

        SnapResult result = SnapEngine.ComputeSnap(moving, 600, rawY, [anchor, moving], cameraZoom: 1.0, snapEnabled: true);

        Assert.Equal(600.0, result.X, precision: 4);
        Assert.Equal(expectedY, result.Y, precision: 4);
        Assert.Null(result.VerticalGuide);
        Assert.NotNull(result.HorizontalGuide);
        Assert.Equal(expectedGuideY, result.HorizontalGuide.WorldPos, precision: 4);
        Assert.Equal(84.0, result.HorizontalGuide.WorldStart, precision: 4);
        Assert.Equal(716.0, result.HorizontalGuide.WorldEnd, precision: 4);
    }

    [Fact]
    public void ComputeSnap_FallsBackToGridWithoutGuideLines()
    {
        CanvasImageItem moving = MakeItem("moving", 59, 110, 120, 90);

        SnapResult snapped = SnapEngine.ComputeSnap(moving, 59, 110, [moving], cameraZoom: 1.0, snapEnabled: true);
        Assert.Equal(56.0, snapped.X, precision: 4);
        Assert.Equal(112.0, snapped.Y, precision: 4);
        Assert.Null(snapped.VerticalGuide);
        Assert.Null(snapped.HorizontalGuide);

        SnapResult free = SnapEngine.ComputeSnap(moving, 70, 126, [moving], cameraZoom: 1.0, snapEnabled: true);
        Assert.Equal(70.0, free.X, precision: 4);
        Assert.Equal(126.0, free.Y, precision: 4);
        Assert.Null(free.VerticalGuide);
        Assert.Null(free.HorizontalGuide);
    }

    [Fact]
    public void ComputeSnap_ScalesThresholdWithCameraZoom()
    {
        CanvasImageItem anchor = MakeItem("anchor", 100, 50, 200, 100);
        CanvasImageItem moving = MakeItem("moving", 106, 300, 100, 80);

        // At 2.0x zoom, 8 screen px = 4 world px, so +6 world px does not object-snap (106 is also 6px off grid 112).
        SnapResult zoomedIn = SnapEngine.ComputeSnap(moving, 106, 300, [anchor, moving], cameraZoom: 2.0, snapEnabled: true);
        Assert.Equal(106.0, zoomedIn.X, precision: 4);
        Assert.Null(zoomedIn.VerticalGuide);

        // At 0.5x zoom, 8 screen px = 16 world px, so +12 world px snaps to anchor left (100).
        SnapResult zoomedOut = SnapEngine.ComputeSnap(moving, 112, 300, [anchor, moving], cameraZoom: 0.5, snapEnabled: true);
        Assert.Equal(100.0, zoomedOut.X, precision: 4);
        Assert.NotNull(zoomedOut.VerticalGuide);
        Assert.Equal(100.0, zoomedOut.VerticalGuide.WorldPos, precision: 4);
    }

    [Fact]
    public void ComputeSnap_WhenDisabledReturnsRawCoordinatesAndNoGuides()
    {
        CanvasImageItem anchor = MakeItem("anchor", 100, 50, 200, 100);
        CanvasImageItem moving = MakeItem("moving", 102, 52, 100, 80);

        SnapResult result = SnapEngine.ComputeSnap(moving, 102, 52, [anchor, moving], cameraZoom: 1.0, snapEnabled: false);

        Assert.Equal(102.0, result.X, precision: 4);
        Assert.Equal(52.0, result.Y, precision: 4);
        Assert.Null(result.VerticalGuide);
        Assert.Null(result.HorizontalGuide);
    }

    [Fact]
    public void ComputeSnap_SkipsExcludedItemsInGroupDrag()
    {
        CanvasImageItem siblingInSelection = MakeItem("sibling", 100, 300, 200, 100);
        CanvasImageItem moving = MakeItem("moving", 104, 500, 80, 80);
        var selection = new HashSet<CanvasImageItem> { siblingInSelection, moving };

        SnapResult result = SnapEngine.ComputeSnap(
            moving,
            104,
            500,
            [siblingInSelection, moving],
            cameraZoom: 1.0,
            snapEnabled: true,
            excludedItems: selection);

        Assert.Equal(104.0, result.X, precision: 4);
        Assert.Null(result.VerticalGuide);
    }
}
