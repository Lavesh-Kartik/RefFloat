using RefFloat.Models;

namespace RefFloat.Services;

public sealed record CanvasItemSnapshot(
    string Id,
    string ImagePath,
    string ThumbPath,
    string DisplayName,
    int PixelWidth,
    int PixelHeight,
    double X,
    double Y,
    double DisplayWidth,
    double DisplayHeight,
    bool IsFlipped,
    double Rotation,
    int ZIndex);

public sealed class UndoHistory(int maxEntriesPerBoard = 40)
{
    private readonly int _maxEntriesPerBoard = Math.Max(1, maxEntriesPerBoard);
    private readonly Dictionary<string, List<List<CanvasItemSnapshot>>> _undoStacks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<List<CanvasItemSnapshot>>> _redoStacks = new(StringComparer.Ordinal);

    public static List<CanvasItemSnapshot> Capture(IEnumerable<CanvasImageItem> items) =>
        items.Select(i => new CanvasItemSnapshot(
                i.Id,
                i.ImagePath,
                i.ThumbPath,
                i.DisplayName,
                i.PixelWidth,
                i.PixelHeight,
                i.X,
                i.Y,
                i.DisplayWidth,
                i.DisplayHeight,
                i.IsFlipped,
                i.Rotation,
                i.ZIndex))
            .ToList();

    public void PushUndoState(string boardId, IEnumerable<CanvasImageItem> items) =>
        PushUndoSnapshot(boardId, Capture(items));

    public void PushUndoSnapshot(string boardId, List<CanvasItemSnapshot> snapshot)
    {
        if (string.IsNullOrWhiteSpace(boardId))
        {
            return;
        }

        if (!_undoStacks.TryGetValue(boardId, out List<List<CanvasItemSnapshot>>? stack))
        {
            stack = [];
            _undoStacks[boardId] = stack;
        }

        if (stack.Count > 0 && SnapshotsEqual(stack[^1], snapshot))
        {
            return;
        }

        stack.Add([.. snapshot]);
        while (stack.Count > _maxEntriesPerBoard)
        {
            stack.RemoveAt(0);
        }

        if (_redoStacks.TryGetValue(boardId, out List<List<CanvasItemSnapshot>>? redo))
        {
            redo.Clear();
        }
    }

    public bool TryUndo(
        string boardId,
        IEnumerable<CanvasImageItem> currentItems,
        out List<CanvasItemSnapshot> restored)
    {
        restored = [];
        if (string.IsNullOrWhiteSpace(boardId) ||
            !_undoStacks.TryGetValue(boardId, out List<List<CanvasItemSnapshot>>? undoStack) ||
            undoStack.Count == 0)
        {
            return false;
        }

        restored = undoStack[^1];
        undoStack.RemoveAt(undoStack.Count - 1);

        if (!_redoStacks.TryGetValue(boardId, out List<List<CanvasItemSnapshot>>? redoStack))
        {
            redoStack = [];
            _redoStacks[boardId] = redoStack;
        }

        redoStack.Add(Capture(currentItems));
        while (redoStack.Count > _maxEntriesPerBoard)
        {
            redoStack.RemoveAt(0);
        }

        return true;
    }

    public bool TryRedo(
        string boardId,
        IEnumerable<CanvasImageItem> currentItems,
        out List<CanvasItemSnapshot> restored)
    {
        restored = [];
        if (string.IsNullOrWhiteSpace(boardId) ||
            !_redoStacks.TryGetValue(boardId, out List<List<CanvasItemSnapshot>>? redoStack) ||
            redoStack.Count == 0)
        {
            return false;
        }

        restored = redoStack[^1];
        redoStack.RemoveAt(redoStack.Count - 1);

        if (!_undoStacks.TryGetValue(boardId, out List<List<CanvasItemSnapshot>>? undoStack))
        {
            undoStack = [];
            _undoStacks[boardId] = undoStack;
        }

        undoStack.Add(Capture(currentItems));
        while (undoStack.Count > _maxEntriesPerBoard)
        {
            undoStack.RemoveAt(0);
        }

        return true;
    }

    public void ClearBoard(string boardId)
    {
        if (string.IsNullOrWhiteSpace(boardId))
        {
            return;
        }

        _undoStacks.Remove(boardId);
        _redoStacks.Remove(boardId);
    }

    private static bool SnapshotsEqual(List<CanvasItemSnapshot> a, List<CanvasItemSnapshot> b) =>
        a.Count == b.Count && a.SequenceEqual(b);
}
