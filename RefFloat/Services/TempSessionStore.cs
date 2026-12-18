using System.IO;
using System.Text.Json;
using System.Windows.Media.Imaging;
using RefFloat.Models;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Processing;

namespace RefFloat.Services;

public sealed record IngestedImageResult(
    string Id,
    string ImagePath,
    string ThumbPath,
    string DisplayName,
    int Width,
    int Height);

public sealed record CachedImageEntry(
    string Id,
    string ImageFileName,
    string ThumbFileName,
    string DisplayName,
    int Width,
    int Height);

public sealed record CacheIndexState(
    string? ActiveId,
    List<CachedImageEntry> Items);

public sealed record CachedBoardItemDto(
    string Id,
    string ImageFileName,
    string ThumbFileName,
    string DisplayName,
    int PixelWidth,
    int PixelHeight,
    double X,
    double Y,
    double DisplayWidth,
    double DisplayHeight,
    bool IsFlipped,
    int ZIndex,
    double Rotation = 0.0);

public sealed record WorkspacePrefsDto(
    double? WindowLeft,
    double? WindowTop,
    double? WindowWidth,
    double? WindowHeight,
    bool IsMaximized,
    bool IsSnapEnabled);

public sealed record CachedBoardDto(
    string Id,
    string Name,
    double CameraX,
    double CameraY,
    double CameraZoom,
    bool HasCameraPosition,
    List<CachedBoardItemDto> Items);

public sealed record BoardsWorkspaceStateDto(
    string? ActiveBoardId,
    List<CachedBoardDto> Boards,
    WorkspacePrefsDto? Prefs = null);

public sealed class TempSessionStore
{
    public const int MaxImageBytes = 35 * 1024 * 1024;
    public const int MaxDisplayDimension = 4096;
    public const int MaxBoardDecodeWidth = 1280;
    public const int MaxThumbWidth = 160;
    public const int MaxThumbHeight = 96;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public TempSessionStore(string? customCacheRoot = null)
    {
        CacheRoot = customCacheRoot ?? Path.Combine(Path.GetTempPath(), "RefFloat", "cache");
        ImagesDir = Path.Combine(CacheRoot, "images");
        ThumbsDir = Path.Combine(CacheRoot, "thumbs");
        ExportDir = Path.Combine(CacheRoot, "export");
        IndexPath = Path.Combine(CacheRoot, "index.json");
        BoardsIndexPath = Path.Combine(CacheRoot, "boards.json");

        Directory.CreateDirectory(ImagesDir);
        Directory.CreateDirectory(ThumbsDir);
        Directory.CreateDirectory(ExportDir);
    }

    public string CacheRoot { get; }
    public string ImagesDir { get; }
    public string ThumbsDir { get; }
    public string ExportDir { get; }
    public string IndexPath { get; }
    public string BoardsIndexPath { get; }

    public (string? ActiveBoardId, List<BoardSession> Boards) LoadBoards()
    {
        var (activeId, boards, _) = LoadWorkspace();
        return (activeId, boards);
    }

    public (string? ActiveBoardId, List<BoardSession> Boards, WorkspacePrefsDto? Prefs) LoadWorkspace()
    {
        if (File.Exists(BoardsIndexPath))
        {
            return LoadFromBoardsJson();
        }

        if (File.Exists(IndexPath))
        {
            var (activeId, boards) = MigrateLegacyIndex();
            return (activeId, boards, null);
        }

        return (null, [], null);
    }

    public void SaveBoards(
        IEnumerable<BoardSession> boards,
        string? activeBoardId,
        WorkspacePrefsDto? prefs = null)
    {
        Directory.CreateDirectory(CacheRoot);

        var boardDtos = boards.Select(board => new CachedBoardDto(
            board.Id,
            board.Name,
            board.CameraX,
            board.CameraY,
            board.CameraZoom,
            board.HasCameraPosition,
            board.Items.Select(item => new CachedBoardItemDto(
                item.Id,
                Path.GetFileName(item.ImagePath),
                Path.GetFileName(item.ThumbPath),
                item.DisplayName,
                item.PixelWidth,
                item.PixelHeight,
                item.X,
                item.Y,
                item.DisplayWidth,
                item.DisplayHeight,
                item.IsFlipped,
                item.ZIndex,
                item.Rotation)).ToList())).ToList();

        var state = new BoardsWorkspaceStateDto(activeBoardId, boardDtos, prefs);
        string json = JsonSerializer.Serialize(state, JsonOptions);
        string tempPath = $"{BoardsIndexPath}.{Guid.NewGuid():N}.tmp";

        try
        {
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, BoardsIndexPath, overwrite: true);
        }
        catch
        {
            TryDeleteFile(tempPath);
        }
    }

    public string PrepareExportFile(string imagePath, string displayName)
    {
        if (!File.Exists(imagePath))
        {
            throw new FileNotFoundException("Cached image not found.", imagePath);
        }

        Directory.CreateDirectory(ExportDir);
        string safeBase = SanitizeExportFileName(displayName);
        string targetPath = Path.Combine(ExportDir, $"{safeBase}.png");

        try
        {
            File.Copy(imagePath, targetPath, overwrite: true);
            return targetPath;
        }
        catch
        {
            string fallback = Path.Combine(ExportDir, $"{safeBase}-{Guid.NewGuid().ToString("N")[..6]}.png");
            File.Copy(imagePath, fallback, overwrite: true);
            return fallback;
        }
    }

    public async Task<IngestedImageResult> IngestFileAsync(string sourcePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
        {
            throw new FileNotFoundException("Image file not found.", sourcePath);
        }

        var info = new FileInfo(sourcePath);
        if (info.Length == 0 || info.Length > MaxImageBytes)
        {
            throw new InvalidOperationException($"Image size must be between 1 byte and {MaxImageBytes / (1024 * 1024)} MB.");
        }

        byte[] rawBytes = await File.ReadAllBytesAsync(sourcePath, ct).ConfigureAwait(false);
        string name = Path.GetFileName(sourcePath);
        return await IngestBytesAsync(rawBytes, name, ct).ConfigureAwait(false);
    }

    public async Task<IngestedImageResult> IngestBytesAsync(
        byte[] rawBytes,
        string displayName,
        CancellationToken ct = default)
    {
        if (rawBytes is null || rawBytes.Length == 0)
        {
            throw new InvalidOperationException("Image payload is empty.");
        }

        if (rawBytes.Length > MaxImageBytes)
        {
            throw new InvalidOperationException($"Image exceeds {MaxImageBytes / (1024 * 1024)} MB limit.");
        }

        Directory.CreateDirectory(ImagesDir);
        Directory.CreateDirectory(ThumbsDir);

        string id = Guid.NewGuid().ToString("N")[..12];
        string imagePath = Path.Combine(ImagesDir, $"{id}.png");
        string thumbPath = Path.Combine(ThumbsDir, $"{id}.jpg");
        string cleanName = SanitizeDisplayName(displayName);

        using var image = Image.Load(rawBytes);
        image.Mutate(ctx => ctx.AutoOrient());

        if (image.Width > MaxDisplayDimension || image.Height > MaxDisplayDimension)
        {
            image.Mutate(ctx => ctx.Resize(new ResizeOptions
            {
                Mode = ResizeMode.Max,
                Size = new Size(MaxDisplayDimension, MaxDisplayDimension)
            }));
        }

        int finalWidth = image.Width;
        int finalHeight = image.Height;
        await image.SaveAsPngAsync(imagePath, ct).ConfigureAwait(false);

        using var thumb = image.Clone(ctx => ctx.Resize(new ResizeOptions
        {
            Mode = ResizeMode.Max,
            Size = new Size(MaxThumbWidth, MaxThumbHeight)
        }));
        await thumb.SaveAsJpegAsync(thumbPath, new JpegEncoder { Quality = 80 }, ct).ConfigureAwait(false);

        return new IngestedImageResult(id, imagePath, thumbPath, cleanName, finalWidth, finalHeight);
    }

    public static BitmapSource LoadFrozenBitmap(
        string filePath,
        int? decodePixelHeight = null,
        int? decodePixelWidth = null)
    {
        byte[] bytes = File.ReadAllBytes(filePath);
        using var stream = new MemoryStream(bytes, writable: false);

        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        if (decodePixelHeight.HasValue && decodePixelHeight.Value > 0)
        {
            bitmap.DecodePixelHeight = decodePixelHeight.Value;
        }
        else if (decodePixelWidth.HasValue && decodePixelWidth.Value > 0)
        {
            bitmap.DecodePixelWidth = decodePixelWidth.Value;
        }
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    public void RemoveImageFiles(CanvasImageItem item)
    {
        TryDeleteFile(item.ImagePath);
        TryDeleteFile(item.ThumbPath);
    }

    public void RemoveBoardFiles(BoardSession board)
    {
        foreach (CanvasImageItem item in board.Items)
        {
            RemoveImageFiles(item);
        }
    }

    public void ClearAllFiles()
    {
        TryDeleteDirectoryContents(ImagesDir);
        TryDeleteDirectoryContents(ThumbsDir);
        TryDeleteDirectoryContents(ExportDir);
        TryDeleteFile(IndexPath);
        TryDeleteFile(BoardsIndexPath);
    }

    public int SweepUnusedCacheFiles(IEnumerable<BoardSession> boards)
    {
        int removed = 0;

        if (Directory.Exists(ExportDir))
        {
            foreach (string file in Directory.EnumerateFiles(ExportDir))
            {
                if (TryDeleteFile(file))
                {
                    removed++;
                }
            }
        }

        var referencedImages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var referencedThumbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (BoardSession board in boards)
        {
            foreach (CanvasImageItem item in board.Items)
            {
                string imgName = Path.GetFileName(item.ImagePath);
                if (!string.IsNullOrWhiteSpace(imgName))
                {
                    referencedImages.Add(imgName);
                }

                string thumbName = Path.GetFileName(item.ThumbPath);
                if (!string.IsNullOrWhiteSpace(thumbName))
                {
                    referencedThumbs.Add(thumbName);
                }
            }
        }

        if (Directory.Exists(ImagesDir))
        {
            foreach (string file in Directory.EnumerateFiles(ImagesDir))
            {
                if (!referencedImages.Contains(Path.GetFileName(file)) && TryDeleteFile(file))
                {
                    removed++;
                }
            }
        }

        if (Directory.Exists(ThumbsDir))
        {
            foreach (string file in Directory.EnumerateFiles(ThumbsDir))
            {
                if (!referencedThumbs.Contains(Path.GetFileName(file)) && TryDeleteFile(file))
                {
                    removed++;
                }
            }
        }

        return removed;
    }

    private (string? ActiveBoardId, List<BoardSession> Boards, WorkspacePrefsDto? Prefs) LoadFromBoardsJson()
    {
        try
        {
            string json = File.ReadAllText(BoardsIndexPath);
            BoardsWorkspaceStateDto? state = JsonSerializer.Deserialize<BoardsWorkspaceStateDto>(json, JsonOptions);
            if (state?.Boards is null || state.Boards.Count == 0)
            {
                return (null, [], state?.Prefs);
            }

            var boards = new List<BoardSession>(state.Boards.Count);
            foreach (CachedBoardDto b in state.Boards)
            {
                if (string.IsNullOrWhiteSpace(b.Id))
                {
                    continue;
                }

                var items = new List<CanvasImageItem>();
                if (b.Items is not null)
                {
                    foreach (CachedBoardItemDto dto in b.Items)
                    {
                        if (string.IsNullOrWhiteSpace(dto.Id) ||
                            string.IsNullOrWhiteSpace(dto.ImageFileName) ||
                            string.IsNullOrWhiteSpace(dto.ThumbFileName))
                        {
                            continue;
                        }

                        string imagePath = Path.Combine(ImagesDir, Path.GetFileName(dto.ImageFileName));
                        string thumbPath = Path.Combine(ThumbsDir, Path.GetFileName(dto.ThumbFileName));
                        if (!File.Exists(imagePath) || !File.Exists(thumbPath))
                        {
                            continue;
                        }

                        double w = dto.DisplayWidth > 10 ? dto.DisplayWidth : Math.Clamp(dto.PixelWidth, 180, 320);
                        double ratio = dto.PixelHeight > 0 ? (double)dto.PixelWidth / dto.PixelHeight : 1.0;
                        double h = dto.DisplayHeight > 10 ? dto.DisplayHeight : w / ratio;

                        items.Add(new CanvasImageItem(
                            dto.Id,
                            imagePath,
                            thumbPath,
                            SanitizeDisplayName(dto.DisplayName),
                            dto.PixelWidth,
                            dto.PixelHeight,
                            dto.X,
                            dto.Y,
                            w,
                            h,
                            dto.IsFlipped,
                            dto.ZIndex,
                            rotation: dto.Rotation));
                    }
                }

                double zoom = b.CameraZoom > 0.01 ? b.CameraZoom : 1.0;
                boards.Add(new BoardSession(
                    b.Id,
                    string.IsNullOrWhiteSpace(b.Name) ? $"Board {boards.Count + 1}" : b.Name,
                    b.CameraX,
                    b.CameraY,
                    zoom,
                    b.HasCameraPosition,
                    items));
            }

            return (state.ActiveBoardId, boards, state.Prefs);
        }
        catch
        {
            return (null, [], null);
        }
    }

    private (string? ActiveBoardId, List<BoardSession> Boards) MigrateLegacyIndex()
    {
        try
        {
            string json = File.ReadAllText(IndexPath);
            CacheIndexState? legacy = JsonSerializer.Deserialize<CacheIndexState>(json, JsonOptions);
            if (legacy?.Items is null || legacy.Items.Count == 0)
            {
                return (null, []);
            }

            var items = new List<CanvasImageItem>();
            double cursorX = 0;
            double cursorY = 0;
            double rowMaxH = 0;
            int col = 0;
            int z = 1;

            foreach (CachedImageEntry entry in legacy.Items)
            {
                string imagePath = Path.Combine(ImagesDir, Path.GetFileName(entry.ImageFileName));
                string thumbPath = Path.Combine(ThumbsDir, Path.GetFileName(entry.ThumbFileName));
                if (!File.Exists(imagePath) || !File.Exists(thumbPath))
                {
                    continue;
                }

                double w = Math.Clamp(entry.Width > 0 ? entry.Width : 280, 180, 300);
                double ratio = entry.Height > 0 ? (double)entry.Width / entry.Height : 1.0;
                double h = w / ratio;

                items.Add(new CanvasImageItem(
                    entry.Id,
                    imagePath,
                    thumbPath,
                    SanitizeDisplayName(entry.DisplayName),
                    entry.Width,
                    entry.Height,
                    cursorX,
                    cursorY,
                    w,
                    h,
                    isFlipped: false,
                    z++));

                rowMaxH = Math.Max(rowMaxH, h);
                col++;
                if (col >= 3)
                {
                    col = 0;
                    cursorX = 0;
                    cursorY += rowMaxH + 24;
                    rowMaxH = 0;
                }
                else
                {
                    cursorX += w + 24;
                }
            }

            if (items.Count == 0)
            {
                return (null, []);
            }

            var board = new BoardSession("board-1", "Board 1", 0, 0, 1.0, false, items);
            return (board.Id, [board]);
        }
        catch
        {
            return (null, []);
        }
    }

    private static string SanitizeDisplayName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "Reference";
        }

        string trimmed = name.Trim();
        return trimmed.Length > 64 ? trimmed[..64] : trimmed;
    }

    private static string SanitizeExportFileName(string? displayName)
    {
        string baseName = Path.GetFileNameWithoutExtension(displayName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(baseName))
        {
            return "reference";
        }

        char[] invalid = Path.GetInvalidFileNameChars();
        char[] cleaned = baseName
            .Select(ch => invalid.Contains(ch) ? '_' : ch)
            .ToArray();

        string result = new string(cleaned).Trim('.', ' ');
        if (string.IsNullOrWhiteSpace(result))
        {
            return "reference";
        }

        return result.Length > 48 ? result[..48] : result;
    }

    private static bool TryDeleteFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return false;
        }

        try
        {
            File.Delete(path);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void TryDeleteDirectoryContents(string dir)
    {
        if (!Directory.Exists(dir))
        {
            return;
        }

        foreach (string file in Directory.EnumerateFiles(dir))
        {
            TryDeleteFile(file);
        }
    }
}
