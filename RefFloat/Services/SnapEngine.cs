using RefFloat.Models;

namespace RefFloat.Services;

public sealed record SnapGuideLine(double WorldPos, double WorldStart, double WorldEnd);

public sealed record SnapResult(
    double X,
    double Y,
    SnapGuideLine? VerticalGuide,
    SnapGuideLine? HorizontalGuide);

public static class SnapEngine
{
    public const double GridSpacing = 28.0;
    public const double ObjectSnapScreenThreshold = 8.0;
    public const double GridSnapScreenThreshold = 5.0;
    private const double GuidePaddingScreen = 16.0;

    /// <summary>
    /// Computes object edge/center snapping against sibling canvas items, with a 28px grid fallback per axis.
    /// </summary>
    public static SnapResult ComputeSnap(
        CanvasImageItem movingItem,
        double rawX,
        double rawY,
        IEnumerable<CanvasImageItem> allItems,
        double cameraZoom,
        bool snapEnabled,
        ISet<CanvasImageItem>? excludedItems = null)
    {
        if (!snapEnabled)
        {
            return new SnapResult(rawX, rawY, null, null);
        }

        double safeZoom = Math.Max(0.05, cameraZoom);
        double objThreshold = ObjectSnapScreenThreshold / safeZoom;
        double gridThreshold = GridSnapScreenThreshold / safeZoom;
        double guidePad = GuidePaddingScreen / safeZoom;

        double w = movingItem.DisplayWidth;
        double h = movingItem.DisplayHeight;

        double[] movingXOffsets = [0.0, w / 2.0, w];
        double[] movingYOffsets = [0.0, h / 2.0, h];

        double bestDistX = double.MaxValue;
        double snappedX = rawX;
        double bestGuideX = 0.0;
        CanvasImageItem? bestOtherForX = null;

        double bestDistY = double.MaxValue;
        double snappedY = rawY;
        double bestGuideY = 0.0;
        CanvasImageItem? bestOtherForY = null;

        foreach (CanvasImageItem other in allItems)
        {
            if (ReferenceEquals(other, movingItem) ||
                string.Equals(other.Id, movingItem.Id, StringComparison.Ordinal) ||
                excludedItems?.Contains(other) == true)
            {
                continue;
            }

            double otherW = other.DisplayWidth;
            double otherH = other.DisplayHeight;

            double[] targetXs = [other.X, other.X + otherW / 2.0, other.X + otherW];
            foreach (double offset in movingXOffsets)
            {
                foreach (double targetX in targetXs)
                {
                    double candidateX = targetX - offset;
                    double dist = Math.Abs(candidateX - rawX);
                    if (dist <= objThreshold && dist < bestDistX)
                    {
                        bestDistX = dist;
                        snappedX = candidateX;
                        bestGuideX = targetX;
                        bestOtherForX = other;
                    }
                }
            }

            double[] targetYs = [other.Y, other.Y + otherH / 2.0, other.Y + otherH];
            foreach (double offset in movingYOffsets)
            {
                foreach (double targetY in targetYs)
                {
                    double candidateY = targetY - offset;
                    double dist = Math.Abs(candidateY - rawY);
                    if (dist <= objThreshold && dist < bestDistY)
                    {
                        bestDistY = dist;
                        snappedY = candidateY;
                        bestGuideY = targetY;
                        bestOtherForY = other;
                    }
                }
            }
        }

        if (bestOtherForX is null)
        {
            double nearestGridX = Math.Round(rawX / GridSpacing) * GridSpacing;
            if (Math.Abs(nearestGridX - rawX) <= gridThreshold)
            {
                snappedX = nearestGridX;
            }
        }

        if (bestOtherForY is null)
        {
            double nearestGridY = Math.Round(rawY / GridSpacing) * GridSpacing;
            if (Math.Abs(nearestGridY - rawY) <= gridThreshold)
            {
                snappedY = nearestGridY;
            }
        }

        SnapGuideLine? verticalGuide = bestOtherForX is not null
            ? new SnapGuideLine(
                bestGuideX,
                Math.Min(snappedY, bestOtherForX.Y) - guidePad,
                Math.Max(snappedY + h, bestOtherForX.Y + bestOtherForX.DisplayHeight) + guidePad)
            : null;

        SnapGuideLine? horizontalGuide = bestOtherForY is not null
            ? new SnapGuideLine(
                bestGuideY,
                Math.Min(snappedX, bestOtherForY.X) - guidePad,
                Math.Max(snappedX + w, bestOtherForY.X + bestOtherForY.DisplayWidth) + guidePad)
            : null;

        return new SnapResult(snappedX, snappedY, verticalGuide, horizontalGuide);
    }
}
