using RefFloat.Models;
using RefFloat.Services;

namespace RefFloat.Tests;

public sealed class UndoHistoryTests
{
    private static CanvasImageItem MakeItem(string id, double x, double y, double rotation = 0.0) =>
        new(id, $"{id}.png", $"{id}.jpg", $"{id}.png", 100, 100, x, y, 100, 100, isFlipped: false, zIndex: 1, rotation: rotation);

    [Fact]
    public void PushUndoRedo_RestoresAndClearsRedoOnNewEdit()
    {
        var history = new UndoHistory(maxEntriesPerBoard: 10);
        CanvasImageItem item = MakeItem("a", 10, 20, rotation: 0);

        history.PushUndoState("b1", [item]);
        item.X = 120;
        item.Rotation = 90;

        Assert.True(history.TryUndo("b1", [item], out List<CanvasItemSnapshot> undone));
        Assert.Single(undone);
        Assert.Equal(10, undone[0].X);
        Assert.Equal(0, undone[0].Rotation);

        item.X = undone[0].X;
        item.Rotation = undone[0].Rotation;

        Assert.True(history.TryRedo("b1", [item], out List<CanvasItemSnapshot> redone));
        Assert.Single(redone);
        Assert.Equal(120, redone[0].X);
        Assert.Equal(90, redone[0].Rotation);

        // New edit after undo clears redo stack
        Assert.True(history.TryUndo("b1", [MakeItem("a", 120, 20, 90)], out _));
        history.PushUndoState("b1", [MakeItem("a", 10, 20, 0)]);
        Assert.False(history.TryRedo("b1", [item], out _));
    }

    [Fact]
    public void PushUndoState_RespectsMaxCapacityAndClearsPerBoard()
    {
        var history = new UndoHistory(maxEntriesPerBoard: 2);
        history.PushUndoState("b1", [MakeItem("a", 1, 1)]);
        history.PushUndoState("b1", [MakeItem("a", 2, 2)]);
        history.PushUndoState("b1", [MakeItem("a", 3, 3)]);

        Assert.True(history.TryUndo("b1", [MakeItem("a", 4, 4)], out List<CanvasItemSnapshot> s1));
        Assert.Equal(3, s1[0].X);
        Assert.True(history.TryUndo("b1", [MakeItem("a", 3, 3)], out List<CanvasItemSnapshot> s2));
        Assert.Equal(2, s2[0].X);
        Assert.False(history.TryUndo("b1", [MakeItem("a", 2, 2)], out _));

        history.PushUndoState("b1", [MakeItem("a", 5, 5)]);
        history.ClearBoard("b1");
        Assert.False(history.TryUndo("b1", [MakeItem("a", 6, 6)], out _));
    }
}
