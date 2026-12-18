using System.IO;
using System.Text.Json;
using RefFloat.Models;
using RefFloat.Services;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace RefFloat.Tests;

public sealed class TempSessionStoreTests : IDisposable
{
    private readonly string _testCacheRoot = Path.Combine(
        Path.GetTempPath(),
        $"RefFloatCacheTests-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_testCacheRoot))
        {
            Directory.Delete(_testCacheRoot, recursive: true);
        }
    }

    [Fact]
    public async Task IngestBytesAsync_SupportsPngAndWebpAndCreatesCompactThumbnails()
    {
        var store = new TempSessionStore(_testCacheRoot);

        byte[] pngBytes = CreateSampleImageBytes(300, 150, asWebp: false);
        byte[] webpBytes = CreateSampleImageBytes(400, 200, asWebp: true);

        IngestedImageResult pngResult = await store.IngestBytesAsync(pngBytes, "pose.png");
        IngestedImageResult webpResult = await store.IngestBytesAsync(webpBytes, "char.webp");

        Assert.True(File.Exists(pngResult.ImagePath));
        Assert.True(File.Exists(pngResult.ThumbPath));
        Assert.True(File.Exists(webpResult.ImagePath));
        Assert.True(File.Exists(webpResult.ThumbPath));

        using Image thumbInfo = await Image.LoadAsync(webpResult.ThumbPath);
        Assert.True(thumbInfo.Height <= TempSessionStore.MaxThumbHeight);
        Assert.True(thumbInfo.Width <= TempSessionStore.MaxThumbWidth);
    }

    [Fact]
    public async Task IngestBytesAsync_DownscalesImagesLargerThan4096()
    {
        var store = new TempSessionStore(_testCacheRoot);
        byte[] oversizedPng = CreateSampleImageBytes(4400, 2200, asWebp: false);

        IngestedImageResult result = await store.IngestBytesAsync(oversizedPng, "huge.png");

        Assert.Equal(4096, result.Width);
        Assert.Equal(2048, result.Height);
    }

    [Fact]
    public async Task SaveBoardsAndLoadBoards_PersistsMultiBoardCanvasStateAcrossInstances()
    {
        var writerStore = new TempSessionStore(_testCacheRoot);
        IngestedImageResult img1 = await writerStore.IngestBytesAsync(CreateSampleImageBytes(200, 100, false), "ref1.png");
        IngestedImageResult img2 = await writerStore.IngestBytesAsync(CreateSampleImageBytes(160, 160, true), "ref2.webp");

        var board1 = new BoardSession("b1", "Board 1", cameraX: 42.5, cameraY: -18.0, cameraZoom: 1.5, hasCameraPosition: true);
        board1.Items.Add(new CanvasImageItem(img1.Id, img1.ImagePath, img1.ThumbPath, img1.DisplayName, img1.Width, img1.Height, 10, 20, 300, 150, true, 5));

        var board2 = new BoardSession("b2", "Board 2", cameraX: -120, cameraY: 85, cameraZoom: 0.75, hasCameraPosition: true);
        board2.Items.Add(new CanvasImageItem(img2.Id, img2.ImagePath, img2.ThumbPath, img2.DisplayName, img2.Width, img2.Height, -50, 60, 220, 220, false, 2));

        writerStore.SaveBoards([board1, board2], board2.Id);

        var reloadedStore = new TempSessionStore(_testCacheRoot);
        var (activeBoardId, loadedBoards) = reloadedStore.LoadBoards();

        Assert.Equal("b2", activeBoardId);
        Assert.Equal(2, loadedBoards.Count);
        Assert.Equal(1.5, loadedBoards[0].CameraZoom);
        Assert.Single(loadedBoards[0].Items);
        Assert.True(loadedBoards[0].Items[0].IsFlipped);
        Assert.Equal(300, loadedBoards[0].Items[0].DisplayWidth);
        Assert.Equal(-50, loadedBoards[1].Items[0].X);
    }

    [Fact]
    public async Task LoadBoards_MigratesLegacyIndexJsonIntoBoard1()
    {
        var store = new TempSessionStore(_testCacheRoot);
        IngestedImageResult img = await store.IngestBytesAsync(CreateSampleImageBytes(240, 120, false), "legacy.png");

        var legacyState = new CacheIndexState(img.Id,
        [
            new CachedImageEntry(img.Id, Path.GetFileName(img.ImagePath), Path.GetFileName(img.ThumbPath), img.DisplayName, img.Width, img.Height)
        ]);
        File.WriteAllText(store.IndexPath, JsonSerializer.Serialize(legacyState));

        var (activeBoardId, boards) = new TempSessionStore(_testCacheRoot).LoadBoards();

        Assert.Single(boards);
        Assert.Equal(boards[0].Id, activeBoardId);
        Assert.Single(boards[0].Items);
        Assert.Equal(img.Id, boards[0].Items[0].Id);
    }

    [Fact]
    public async Task LoadBoards_SkipsMissingFilesGracefully()
    {
        var store = new TempSessionStore(_testCacheRoot);
        IngestedImageResult first = await store.IngestBytesAsync(CreateSampleImageBytes(120, 120, false), "first.png");
        IngestedImageResult second = await store.IngestBytesAsync(CreateSampleImageBytes(120, 120, false), "second.png");

        var board = new BoardSession("b1", "Board 1");
        board.Items.Add(new CanvasImageItem(first.Id, first.ImagePath, first.ThumbPath, first.DisplayName, first.Width, first.Height, 0, 0, 120, 120, false, 1));
        board.Items.Add(new CanvasImageItem(second.Id, second.ImagePath, second.ThumbPath, second.DisplayName, second.Width, second.Height, 150, 0, 120, 120, false, 2));
        store.SaveBoards([board], board.Id);

        File.Delete(first.ImagePath);

        var (_, loadedBoards) = new TempSessionStore(_testCacheRoot).LoadBoards();

        Assert.Single(loadedBoards);
        Assert.Single(loadedBoards[0].Items);
        Assert.Equal(second.Id, loadedBoards[0].Items[0].Id);
    }

    [Fact]
    public async Task PrepareExportFile_CreatesCleanNamedPngForExternalDrop()
    {
        var store = new TempSessionStore(_testCacheRoot);
        IngestedImageResult result = await store.IngestBytesAsync(CreateSampleImageBytes(180, 90, true), "pose:study/01?.webp");

        string exportPath = store.PrepareExportFile(result.ImagePath, result.DisplayName);

        Assert.True(File.Exists(exportPath));
        Assert.EndsWith(".png", exportPath, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(store.ExportDir, exportPath, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task LoadWorkspace_RestoresWindowPrefsSnapAndItemRotation()
    {
        var store = new TempSessionStore(_testCacheRoot);
        IngestedImageResult img = await store.IngestBytesAsync(CreateSampleImageBytes(200, 100, false), "rot.png");

        var board = new BoardSession("b1", "Pose");
        board.Items.Add(new CanvasImageItem(img.Id, img.ImagePath, img.ThumbPath, img.DisplayName, img.Width, img.Height, 10, 20, 200, 100, false, 1, rotation: 45.0));
        var prefs = new WorkspacePrefsDto(120, 80, 640, 720, IsMaximized: false, IsSnapEnabled: false);
        store.SaveBoards([board], board.Id, prefs);

        var (activeId, loadedBoards, loadedPrefs) = new TempSessionStore(_testCacheRoot).LoadWorkspace();

        Assert.Equal("b1", activeId);
        Assert.Single(loadedBoards);
        Assert.Equal(45.0, loadedBoards[0].Items[0].Rotation);
        Assert.NotNull(loadedPrefs);
        Assert.Equal(120, loadedPrefs.WindowLeft);
        Assert.Equal(640, loadedPrefs.WindowWidth);
        Assert.False(loadedPrefs.IsSnapEnabled);
    }

    [Fact]
    public async Task SweepUnusedCacheFiles_RemovesExportsAndOrphansPreservingReferenced()
    {
        var store = new TempSessionStore(_testCacheRoot);
        IngestedImageResult kept = await store.IngestBytesAsync(CreateSampleImageBytes(120, 120, false), "kept.png");
        IngestedImageResult orphan = await store.IngestBytesAsync(CreateSampleImageBytes(120, 120, false), "orphan.png");
        string exported = store.PrepareExportFile(kept.ImagePath, kept.DisplayName);

        var board = new BoardSession("b1", "Board 1");
        board.Items.Add(new CanvasImageItem(kept.Id, kept.ImagePath, kept.ThumbPath, kept.DisplayName, kept.Width, kept.Height, 0, 0, 120, 120, false, 1));
        store.SaveBoards([board], board.Id);

        int removed = store.SweepUnusedCacheFiles([board]);

        Assert.Equal(3, removed); // 1 export + 1 orphan png + 1 orphan thumb
        Assert.False(File.Exists(exported));
        Assert.False(File.Exists(orphan.ImagePath));
        Assert.False(File.Exists(orphan.ThumbPath));
        Assert.True(File.Exists(kept.ImagePath));
        Assert.True(File.Exists(kept.ThumbPath));
    }

    private static byte[] CreateSampleImageBytes(int width, int height, bool asWebp)
    {
        using var img = new Image<Rgba32>(width, height, new Rgba32(56, 189, 248, 255));
        using var ms = new MemoryStream();
        if (asWebp)
        {
            img.SaveAsWebp(ms);
        }
        else
        {
            img.SaveAsPng(ms);
        }

        return ms.ToArray();
    }
}
