using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using RefFloat.Models;
using RefFloat.Services;

namespace RefFloat;

public partial class MainWindow : Window
{
    private enum WorkspaceTool
    {
        Select,
        Pan,
        Eyedropper
    }

    private const int GhostHotkeyId = 0x5246;
    private const double MinZoom = 0.05;
    private const double MaxZoom = 10.0;
    private const int LoupeGridSize = 9;
    private const int LazyUnloadItemThreshold = 16;
    private static readonly Color CanvasBgColor = Color.FromRgb(0x11, 0x11, 0x13);
    private static readonly CubicEase EaseOut = CreateEaseOut();

    private static CubicEase CreateEaseOut()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    private readonly TempSessionStore _store;
    private readonly ImageDropParser _dropParser = new();
    private readonly TrayIconService _tray;
    private readonly UndoHistory _undoHistory = new();
    private readonly ObservableCollection<BoardSession> _boards = new();
    private readonly ObservableCollection<CanvasImageItem> _activeItems = new();
    private readonly HashSet<CanvasImageItem> _selectedItems = new();
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(2.2) };
    private readonly DispatcherTimer _ctrlEyedropperDelayTimer = new() { Interval = TimeSpan.FromMilliseconds(75) };
    private readonly DispatcherTimer _saveDebounceTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly DispatcherTimer _viewportDecodeTimer = new() { Interval = TimeSpan.FromMilliseconds(140) };
    private bool _hasPendingSave;
    private long _suppressCtrlEyedropperUntilTick;
    private readonly WriteableBitmap _loupeBitmap = new(LoupeGridSize, LoupeGridSize, 96, 96, PixelFormats.Bgra32, null);
    private readonly byte[] _loupePixels = new byte[LoupeGridSize * LoupeGridSize * 4];
    private readonly SolidColorBrush _previewSwatchBrush = new(CanvasBgColor);

    private IntPtr _hwnd;
    private HwndSource? _hwndSource;
    private LockBadgeWindow? _lockBadge;
    private BoardSession? _activeBoard;
    private CanvasImageItem? _selectedItem;
    private int _topZIndex = 1;

    private double _cameraX;
    private double _cameraY;
    private double _cameraZoom = 1.0;

    private WorkspaceTool _activeTool = WorkspaceTool.Select;
    private bool _isAlwaysOnTop = true;
    private bool _isSnapEnabled = true;
    private bool _isLocked;
    private bool _isSwiperVisible = true;
    private bool _isNearTopZone;
    private bool _isNearBottomZone;
    private bool _isControlPillVisible;
    private int _pillAnimVersion;
    private bool _isBottomSwiperVisible;
    private int _swiperAnimVersion;
    private bool _isBoardContextMenuOpen;

    private bool _isPanning;
    private Point _lastPanPoint;

    private CanvasImageItem? _movingItem;
    private Point _moveStartScreenPoint;
    private Point _lastMoveScreenPoint;
    private bool _isDraggingItem;
    private double _moveRawX;
    private double _moveRawY;
    private Dictionary<CanvasImageItem, Point>? _moveGroupStarts;
    private List<CanvasItemSnapshot>? _moveUndoSnapshot;
    private bool _moveMoved;

    private bool _isMarqueeSelecting;
    private Point _marqueeStartScreen;
    private bool _marqueeAdditive;
    private bool _marqueeHasDragged;
    private List<CanvasImageItem> _marqueeInitialSelection = [];

    private CanvasImageItem? _resizingItem;
    private string _resizeCorner = "SE";
    private Point _resizeStartScreen;
    private double _resizeStartX;
    private double _resizeStartY;
    private double _resizeStartW;
    private double _resizeStartH;
    private bool _isRotatingItem;
    private Point _rotateCenterWorld;
    private double _rotateStartMouseAngle;
    private double _rotateStartItemAngle;
    private List<CanvasItemSnapshot>? _resizeUndoSnapshot;
    private bool _resizeChanged;

    private CanvasImageItem? _dragOutArmedItem;
    private Point _dragOutStartPoint;
    private bool _isInternalDragOut;

    public MainWindow()
    {
        InitializeComponent();

        _store = ((App)Application.Current).SessionStore ?? new TempSessionStore();
        BoardList.ItemsSource = _boards;
        WorldItemsControl.ItemsSource = _activeItems;
        LoupeImageBrush.ImageSource = _loupeBitmap;
        ColorPreviewSwatch.Background = _previewSwatchBrush;

        _tray = new TrayIconService(
            onRestore: () => Dispatcher.Invoke(RestoreFromTray),
            onToggleLock: () => Dispatcher.Invoke(() => SetLocked(!_isLocked)),
            onExit: () => Dispatcher.Invoke(Close));

        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            HideToast();
        };

        _ctrlEyedropperDelayTimer.Tick += (_, _) =>
        {
            _ctrlEyedropperDelayTimer.Stop();
            RefreshHoverEyedropper();
        };

        _saveDebounceTimer.Tick += (_, _) =>
        {
            _saveDebounceTimer.Stop();
            if (_hasPendingSave)
            {
                _hasPendingSave = false;
                FlushWorkspaceSave();
            }
        };

        _viewportDecodeTimer.Tick += (_, _) =>
        {
            _viewportDecodeTimer.Stop();
            UpdateViewportBitmaps();
        };

        Loaded += MainWindow_Loaded;
        SourceInitialized += MainWindow_SourceInitialized;
        Deactivated += MainWindow_Deactivated;
        StateChanged += MainWindow_StateChanged;
        LocationChanged += (_, _) => UpdateLockBadgePosition();
        SizeChanged += MainWindow_SizeChanged;
        MouseLeave += MainWindow_MouseLeave;
        PreviewMouseDown += MainWindow_PreviewMouseDown;
        PreviewDragEnter += MainWindow_DragOver;
        PreviewDragOver += MainWindow_DragOver;
        PreviewDragLeave += MainWindow_DragLeave;
        PreviewDrop += MainWindow_Drop;
        PreviewKeyDown += MainWindow_PreviewKeyDown;
        PreviewKeyUp += MainWindow_PreviewKeyUp;
        Closed += MainWindow_Closed;
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        LoadWorkspaceOnStartup();
        UpdateChromeVisibility();
        UpdateToolState();
    }

    private void LoadWorkspaceOnStartup()
    {
        var (activeBoardId, loadedBoards, prefs) = _store.LoadWorkspace();
        if (prefs is not null)
        {
            ApplySavedPrefs(prefs);
        }

        if (loadedBoards.Count == 0)
        {
            loadedBoards.Add(new BoardSession(NewBoardId(), "Board 1"));
        }

        foreach (BoardSession board in loadedBoards)
        {
            board.RefreshSummary(LoadThumbBitmap);
            _boards.Add(board);
        }

        _store.SweepUnusedCacheFiles(_boards);

        BoardSession target = _boards.FirstOrDefault(b => string.Equals(b.Id, activeBoardId, StringComparison.OrdinalIgnoreCase))
            ?? _boards[0];

        ActivateBoard(target);
    }

    private void ApplySavedPrefs(WorkspacePrefsDto prefs)
    {
        _isSnapEnabled = prefs.IsSnapEnabled;
        SnapButton.IsChecked = _isSnapEnabled;
        CtxSnapMenuItem.IsChecked = _isSnapEnabled;

        double virtLeft = SystemParameters.VirtualScreenLeft;
        double virtTop = SystemParameters.VirtualScreenTop;
        double virtWidth = Math.Max(MinWidth, SystemParameters.VirtualScreenWidth);
        double virtHeight = Math.Max(MinHeight, SystemParameters.VirtualScreenHeight);

        if (prefs.WindowWidth is { } w && double.IsFinite(w))
        {
            Width = Math.Clamp(w, MinWidth, virtWidth);
        }

        if (prefs.WindowHeight is { } h && double.IsFinite(h))
        {
            Height = Math.Clamp(h, MinHeight, virtHeight);
        }

        if (prefs.WindowLeft is { } left && double.IsFinite(left))
        {
            double minVisible = Math.Min(Width, 120.0);
            Left = Math.Clamp(left, virtLeft - Width + minVisible, virtLeft + virtWidth - minVisible);
        }

        if (prefs.WindowTop is { } top && double.IsFinite(top))
        {
            Top = Math.Clamp(top, virtTop, virtTop + virtHeight - 48.0);
        }

        if (prefs.IsMaximized)
        {
            WindowState = WindowState.Maximized;
        }
    }

    private void ActivateBoard(BoardSession board)
    {
        bool hadPreviousBitmaps = false;
        if (_activeBoard is not null && !ReferenceEquals(_activeBoard, board))
        {
            if (_hasPendingSave)
            {
                SaveWorkspace(immediate: true);
            }

            _activeBoard.CameraX = _cameraX;
            _activeBoard.CameraY = _cameraY;
            _activeBoard.CameraZoom = _cameraZoom;

            foreach (CanvasImageItem oldItem in _activeBoard.Items)
            {
                if (oldItem.DisplayBitmap is not null)
                {
                    hadPreviousBitmaps = true;
                }

                oldItem.IsSelected = false;
                oldItem.DisplayBitmap = null;
            }
        }

        _viewportDecodeTimer.Stop();

        foreach (BoardSession b in _boards)
        {
            b.IsSelected = ReferenceEquals(b, board);
        }

        _activeBoard = board;
        _selectedItem = null;
        _selectedItems.Clear();
        _activeItems.Clear();
        HideSnapGuides();

        _topZIndex = 1;
        foreach (CanvasImageItem item in board.Items)
        {
            item.IsSelected = false;
            _topZIndex = Math.Max(_topZIndex, item.ZIndex);
            _activeItems.Add(item);
        }

        if (board.HasCameraPosition)
        {
            SetCamera(board.CameraX, board.CameraY, board.CameraZoom);
        }
        else if (_activeItems.Count > 0)
        {
            FitBoardToViewport();
        }
        else
        {
            SetCamera(0, 0, 1.0);
        }

        UpdateViewportBitmaps();
        if (hadPreviousBitmaps)
        {
            Win32Helper.TrimWorkingSet();
        }

        EmptyStatePanel.Visibility = _activeItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateHeaderCounter();
        UpdateChromeVisibility();
        ScrollActiveBoardIntoView(board);
        SaveWorkspace();
    }

    private static BitmapSource? DecodeBoardBitmap(CanvasImageItem item)
    {
        if (!File.Exists(item.ImagePath))
        {
            return null;
        }

        try
        {
            int? decodeWidth = item.PixelWidth > TempSessionStore.MaxBoardDecodeWidth
                ? TempSessionStore.MaxBoardDecodeWidth
                : null;
            return TempSessionStore.LoadFrozenBitmap(item.ImagePath, decodePixelWidth: decodeWidth);
        }
        catch
        {
            return null;
        }
    }

    private void ScheduleViewportBitmapSync()
    {
        if (_activeItems.Count <= LazyUnloadItemThreshold)
        {
            return;
        }

        _viewportDecodeTimer.Stop();
        _viewportDecodeTimer.Start();
    }

    private void UpdateViewportBitmaps()
    {
        if (_activeBoard is null || !IsVisible || WindowState == WindowState.Minimized)
        {
            return;
        }

        bool lazyMode = _activeItems.Count > LazyUnloadItemThreshold;
        bool hasViewport = ViewportGrid.ActualWidth > 10 && ViewportGrid.ActualHeight > 10;
        Rect expandedWorldRect = default;

        if (lazyMode && hasViewport)
        {
            Point tl = ScreenToWorld(new Point(0, 0));
            Point br = ScreenToWorld(new Point(ViewportGrid.ActualWidth, ViewportGrid.ActualHeight));
            double marginW = Math.Max(0.0, (br.X - tl.X) * 0.5);
            double marginH = Math.Max(0.0, (br.Y - tl.Y) * 0.5);
            expandedWorldRect = new Rect(
                tl.X - marginW,
                tl.Y - marginH,
                (br.X - tl.X) + marginW * 2.0,
                (br.Y - tl.Y) + marginH * 2.0);
        }

        foreach (CanvasImageItem item in _activeItems)
        {
            bool shouldBeHighRes = !lazyMode || !hasViewport || GetItemWorldBounds(item).IntersectsWith(expandedWorldRect);
            bool hasLargerOriginal = item.PixelWidth > TempSessionStore.MaxThumbWidth ||
                                     item.PixelHeight > TempSessionStore.MaxThumbHeight;
            bool isCurrentlyThumb = item.DisplayBitmap is not null &&
                                    item.DisplayBitmap.PixelWidth <= TempSessionStore.MaxThumbWidth &&
                                    item.DisplayBitmap.PixelHeight <= TempSessionStore.MaxThumbHeight;

            if (shouldBeHighRes)
            {
                if (item.DisplayBitmap is null || (hasLargerOriginal && isCurrentlyThumb))
                {
                    item.DisplayBitmap = DecodeBoardBitmap(item);
                }
            }
            else if (item.DisplayBitmap is null || (hasLargerOriginal && !isCurrentlyThumb))
            {
                item.DisplayBitmap = LoadThumbBitmap(item.ThumbPath);
            }
        }
    }

    private BitmapSource? LoadThumbBitmap(string thumbPath) =>
        File.Exists(thumbPath)
            ? TempSessionStore.LoadFrozenBitmap(thumbPath, decodePixelHeight: TempSessionStore.MaxThumbHeight)
            : null;

    private void SaveWorkspace(bool immediate = false)
    {
        if (_activeBoard is not null)
        {
            _activeBoard.CameraX = _cameraX;
            _activeBoard.CameraY = _cameraY;
            _activeBoard.CameraZoom = _cameraZoom;
        }

        if (immediate)
        {
            _saveDebounceTimer.Stop();
            _hasPendingSave = false;
            FlushWorkspaceSave();
            return;
        }

        _hasPendingSave = true;
        _saveDebounceTimer.Stop();
        _saveDebounceTimer.Start();
    }

    private void FlushWorkspaceSave()
    {
        if (_activeBoard is not null)
        {
            _activeBoard.CameraX = _cameraX;
            _activeBoard.CameraY = _cameraY;
            _activeBoard.CameraZoom = _cameraZoom;
        }

        bool isMaximized = WindowState == WindowState.Maximized;
        Rect bounds = isMaximized ? RestoreBounds : new Rect(Left, Top, Width, Height);
        var prefs = new WorkspacePrefsDto(
            double.IsFinite(bounds.Left) ? bounds.Left : null,
            double.IsFinite(bounds.Top) ? bounds.Top : null,
            double.IsFinite(bounds.Width) && bounds.Width >= MinWidth ? bounds.Width : null,
            double.IsFinite(bounds.Height) && bounds.Height >= MinHeight ? bounds.Height : null,
            isMaximized,
            _isSnapEnabled);

        _store.SaveBoards(_boards, _activeBoard?.Id, prefs);
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProcHook);

        Win32Helper.ApplyModernWindowChrome(_hwnd);
        Win32Helper.EnsureTopmost(_hwnd, _isAlwaysOnTop);

        if (Win32Helper.TryRegisterGhostHotkey(_hwnd, GhostHotkeyId, out string label))
        {
            LockButton.ToolTip = $"Lock Click-Through ({label})";
            CtxLockMenuItem.Header = $"Lock Click-Through ({label})";
            _tray.UpdateLockLabel(label);
        }
    }

    private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32Helper.WmHotkey && wParam.ToInt32() == GhostHotkeyId)
        {
            SetLocked(!_isLocked);
            handled = true;
        }

        return IntPtr.Zero;
    }

    private void MainWindow_Deactivated(object? sender, EventArgs e)
    {
        if (_isAlwaysOnTop && _hwnd != IntPtr.Zero && IsVisible)
        {
            Topmost = true;
            Win32Helper.EnsureTopmost(_hwnd, true);
        }
    }

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
        {
            MinimizeToTray();
            return;
        }

        RootBorder.Margin = WindowState == WindowState.Maximized
            ? new Thickness(7)
            : new Thickness(0);

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, UpdateLockBadgePosition);
    }

    private void MainWindow_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_activeBoard is { HasCameraPosition: false, Items.Count: > 0 })
        {
            FitBoardToViewport();
        }

        ScheduleViewportBitmapSync();
        UpdateLockBadgePosition();
    }

    private void MinimizeToTray()
    {
        _viewportDecodeTimer.Stop();
        if (_hasPendingSave)
        {
            SaveWorkspace(immediate: true);
        }

        foreach (CanvasImageItem item in _activeItems)
        {
            item.DisplayBitmap = null;
        }

        _lockBadge?.Hide();
        _tray.ShowInTray();
        ShowInTaskbar = false;
        Hide();
        Win32Helper.TrimWorkingSet();
    }

    private void RestoreFromTray()
    {
        _tray.HideFromTray();
        ShowInTaskbar = true;
        Show();
        WindowState = WindowState.Normal;
        Activate();
        UpdateViewportBitmaps();
        if (_hwnd != IntPtr.Zero)
        {
            Win32Helper.EnsureTopmost(_hwnd, _isAlwaysOnTop);
        }

        if (_isLocked)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                UpdateLockBadgePosition();
                _lockBadge?.ShowWithFade();
            });
        }
    }

    private void WorkspaceRow_MouseMove(object sender, MouseEventArgs e)
    {
        if (_isPanning || _isMarqueeSelecting || _isDraggingItem || _resizingItem is not null)
        {
            if (_isNearTopZone || _isNearBottomZone)
            {
                _isNearTopZone = false;
                _isNearBottomZone = false;
                UpdateChromeVisibility();
            }

            if (ColorPreviewPill.Visibility == Visibility.Visible)
            {
                ColorPreviewPill.Visibility = Visibility.Collapsed;
            }

            return;
        }

        Point pos = e.GetPosition(WorkspaceRow);
        double topZone = _isNearTopZone ? 64.0 : 40.0;
        bool nearTop = pos.Y <= topZone || ControlPill.IsMouseOver;

        double bottomZone = _isNearBottomZone ? 86.0 : 40.0;
        bool nearBottom = pos.Y >= WorkspaceRow.ActualHeight - bottomZone || BottomSwiper.IsMouseOver || _isBoardContextMenuOpen;

        if (nearTop != _isNearTopZone || nearBottom != _isNearBottomZone)
        {
            _isNearTopZone = nearTop;
            _isNearBottomZone = nearBottom;
            UpdateChromeVisibility();
        }

        if (IsEyedropperModeActive && !ControlPill.IsMouseOver && !BottomSwiper.IsMouseOver)
        {
            UpdateToolState();
            UpdateColorPreview(e.GetPosition(ViewportGrid));
        }
        else
        {
            UpdateToolState();
            if (ColorPreviewPill.Visibility == Visibility.Visible)
            {
                ColorPreviewPill.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void WorkspaceRow_MouseLeave(object sender, MouseEventArgs e)
    {
        bool changed = _isNearTopZone || (!_isBoardContextMenuOpen && _isNearBottomZone);
        _isNearTopZone = false;
        if (!_isBoardContextMenuOpen)
        {
            _isNearBottomZone = false;
        }

        if (changed)
        {
            UpdateChromeVisibility();
        }

        ColorPreviewPill.Visibility = Visibility.Collapsed;
    }

    private void MainWindow_MouseLeave(object sender, MouseEventArgs e)
    {
        bool changed = _isNearTopZone || (!_isBoardContextMenuOpen && _isNearBottomZone);
        _isNearTopZone = false;
        if (!_isBoardContextMenuOpen)
        {
            _isNearBottomZone = false;
        }

        if (changed)
        {
            UpdateChromeVisibility();
        }

        ColorPreviewPill.Visibility = Visibility.Collapsed;
    }

    private void MainWindow_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!IsKeyboardFocusWithin)
        {
            Focus();
        }
    }

    private void MainWindow_DragOver(object sender, DragEventArgs e)
    {
        if (_isInternalDragOut)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
        if (DropOverlay.Visibility != Visibility.Visible)
        {
            DropOverlay.Visibility = Visibility.Visible;
            DropOverlay.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(120)));
        }
    }

    private void MainWindow_DragLeave(object sender, DragEventArgs e) => HideDropOverlay();

    private void HideDropOverlay()
    {
        if (DropOverlay.Visibility != Visibility.Visible)
        {
            return;
        }

        var anim = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(110));
        anim.Completed += (_, _) => DropOverlay.Visibility = Visibility.Collapsed;
        DropOverlay.BeginAnimation(OpacityProperty, anim);
    }

    private async void MainWindow_Drop(object sender, DragEventArgs e)
    {
        HideDropOverlay();
        if (_isInternalDragOut)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        e.Handled = true;
        Focus();

        Point dropScreen = e.GetPosition(ViewportGrid);
        Point dropWorld = ScreenToWorld(dropScreen);
        ExtractedDropBatch batch = ImageDropParser.ExtractFromDataObject(e.Data);
        await IngestDropBatchAsync(batch, dropWorld);
    }

    private async Task IngestDropBatchAsync(ExtractedDropBatch batch, Point? dropWorld = null)
    {
        if (_activeBoard is null)
        {
            return;
        }

        if (batch.Candidates.Count == 0)
        {
            ShowToast("No supported image found");
            return;
        }

        ShowToast("Loading...");
        List<CanvasItemSnapshot> preAddSnapshot = UndoHistory.Capture(_activeItems);
        int addedCount = 0;
        Point targetWorld = dropWorld ?? ScreenToWorld(new Point(ViewportGrid.ActualWidth / 2.0, ViewportGrid.ActualHeight / 2.0));

        if (batch.IsMultiFileDrop)
        {
            foreach (DropCandidate candidate in batch.Candidates)
            {
                Point offsetWorld = new(targetWorld.X + addedCount * 28, targetWorld.Y + addedCount * 28);
                if (await TryIngestCandidateAsync(candidate, offsetWorld))
                {
                    addedCount++;
                }
            }
        }
        else
        {
            foreach (DropCandidate candidate in batch.Candidates)
            {
                if (await TryIngestCandidateAsync(candidate, targetWorld))
                {
                    addedCount++;
                    break;
                }
            }
        }

        if (addedCount > 0)
        {
            _undoHistory.PushUndoSnapshot(_activeBoard.Id, preAddSnapshot);
            _activeBoard.RefreshSummary(LoadThumbBitmap);
            EmptyStatePanel.Visibility = Visibility.Collapsed;
            UpdateHeaderCounter();
            SaveWorkspace();
            ShowToast(addedCount == 1 ? "Added to board" : $"Added {addedCount} images");
        }
        else
        {
            ShowToast("Could not load dropped image");
        }
    }

    private async Task<bool> TryIngestCandidateAsync(DropCandidate candidate, Point centerWorld)
    {
        if (_activeBoard is null)
        {
            return false;
        }

        try
        {
            IngestedImageResult result;
            switch (candidate.Kind)
            {
                case DropCandidateKind.LocalFile when !string.IsNullOrWhiteSpace(candidate.Value):
                    result = await _store.IngestFileAsync(candidate.Value);
                    break;

                case DropCandidateKind.DataUri when ImageDropParser.TryDecodeDataUri(candidate.Value, out byte[] uriBytes):
                    result = await _store.IngestBytesAsync(uriBytes, candidate.DisplayName);
                    break;

                case DropCandidateKind.RemoteUrl when !string.IsNullOrWhiteSpace(candidate.Value):
                    byte[] downloaded = await _dropParser.DownloadImageBytesAsync(candidate.Value, candidate.Referer);
                    result = await _store.IngestBytesAsync(downloaded, candidate.DisplayName);
                    break;

                case DropCandidateKind.RawBytes when candidate.RawBytes is { Length: > 0 }:
                    result = await _store.IngestBytesAsync(candidate.RawBytes, candidate.DisplayName);
                    break;

                default:
                    return false;
            }

            double displayW = Math.Clamp(result.Width > 0 ? result.Width : 280, 180, 340);
            double ratio = result.Height > 0 ? (double)result.Width / result.Height : 1.0;
            double displayH = displayW / ratio;

            int? decodeWidth = result.Width > TempSessionStore.MaxBoardDecodeWidth
                ? TempSessionStore.MaxBoardDecodeWidth
                : null;
            BitmapSource displayBitmap = TempSessionStore.LoadFrozenBitmap(result.ImagePath, decodePixelWidth: decodeWidth);

            var item = new CanvasImageItem(
                result.Id,
                result.ImagePath,
                result.ThumbPath,
                result.DisplayName,
                result.Width,
                result.Height,
                centerWorld.X - displayW / 2.0,
                centerWorld.Y - displayH / 2.0,
                displayW,
                displayH,
                isFlipped: false,
                ++_topZIndex,
                displayBitmap);

            _activeBoard.Items.Add(item);
            _activeItems.Add(item);
            _activeBoard.HasCameraPosition = true;
            SelectCanvasItem(item, bringToFront: false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void SelectCanvasItem(CanvasImageItem? item, bool bringToFront = true)
    {
        foreach (CanvasImageItem selected in _selectedItems)
        {
            selected.IsSelected = false;
        }

        _selectedItems.Clear();
        _selectedItem = item;
        if (_selectedItem is not null)
        {
            _selectedItem.IsSelected = true;
            _selectedItems.Add(_selectedItem);
            if (bringToFront)
            {
                _selectedItem.ZIndex = ++_topZIndex;
            }
        }

        SyncSelectionToolbarState();
    }

    private void ToggleSelectItem(CanvasImageItem item)
    {
        if (_selectedItems.Remove(item))
        {
            item.IsSelected = false;
            _selectedItem = ReferenceEquals(_selectedItem, item)
                ? _selectedItems.FirstOrDefault()
                : _selectedItem;
        }
        else
        {
            item.IsSelected = true;
            _selectedItems.Add(item);
            _selectedItem = item;
        }

        SyncSelectionToolbarState();
    }

    private void SelectAllItems()
    {
        _selectedItems.Clear();
        foreach (CanvasImageItem item in _activeItems)
        {
            item.IsSelected = true;
            _selectedItems.Add(item);
        }

        _selectedItem = _activeItems.LastOrDefault();
        SyncSelectionToolbarState();
    }

    private void SyncSelectionToolbarState()
    {
        FlipButton.IsChecked = _selectedItem?.IsFlipped == true;
    }

    private Point ScreenToWorld(Point screenPoint) =>
        new((screenPoint.X - _cameraX) / _cameraZoom, (screenPoint.Y - _cameraY) / _cameraZoom);

    private Point WorldToScreen(Point worldPoint) =>
        new(worldPoint.X * _cameraZoom + _cameraX, worldPoint.Y * _cameraZoom + _cameraY);

    private void SetCamera(double x, double y, double zoom)
    {
        _cameraX = x;
        _cameraY = y;
        _cameraZoom = Math.Clamp(zoom, MinZoom, MaxZoom);

        CameraZoom.ScaleX = _cameraZoom;
        CameraZoom.ScaleY = _cameraZoom;
        CameraPan.X = _cameraX;
        CameraPan.Y = _cameraY;
        UpdateDotGrid();
        ScheduleViewportBitmapSync();
    }

    private void UpdateDotGrid()
    {
        double step = 28.0 * _cameraZoom;
        while (step < 14.0)
        {
            step *= 2.0;
        }

        while (step > 56.0)
        {
            step *= 0.5;
        }

        double offsetX = ((_cameraX % step) + step) % step;
        double offsetY = ((_cameraY % step) + step) % step;
        DotGridBrush.Viewport = new Rect(offsetX, offsetY, step, step);
    }

    private void FitBoardToViewport()
    {
        if (_activeItems.Count == 0 || ViewportGrid.ActualWidth < 10 || ViewportGrid.ActualHeight < 10)
        {
            SetCamera(0, 0, 1.0);
            return;
        }

        double minX = _activeItems.Min(i => i.X);
        double minY = _activeItems.Min(i => i.Y);
        double maxX = _activeItems.Max(i => i.X + i.DisplayWidth);
        double maxY = _activeItems.Max(i => i.Y + i.DisplayHeight);

        double contentW = Math.Max(1.0, maxX - minX);
        double contentH = Math.Max(1.0, maxY - minY);
        double pad = 36.0;
        double availW = Math.Max(40.0, ViewportGrid.ActualWidth - pad * 2);
        double availH = Math.Max(40.0, ViewportGrid.ActualHeight - pad * 2);

        double zoom = Math.Clamp(Math.Min(availW / contentW, availH / contentH), MinZoom, 2.0);
        double centerX = (minX + maxX) / 2.0;
        double centerY = (minY + maxY) / 2.0;
        double camX = ViewportGrid.ActualWidth / 2.0 - centerX * zoom;
        double camY = ViewportGrid.ActualHeight / 2.0 - centerY * zoom;

        SetCamera(camX, camY, zoom);
        if (_activeBoard is not null)
        {
            _activeBoard.HasCameraPosition = true;
            SaveWorkspace();
        }
    }

    private void UpdateHeaderCounter()
    {
        if (_activeBoard is null)
        {
            BoardNameText.Text = string.Empty;
            CounterText.Text = string.Empty;
            return;
        }

        BoardNameText.Text = _activeBoard.Name;
        CounterText.Text = _activeItems.Count == 0
            ? string.Empty
            : $"· {_activeItems.Count}";
    }

    private void BeginRenameBoard(BoardSession? board = null)
    {
        BoardSession? target = board ?? _activeBoard;
        if (target is null)
        {
            return;
        }

        if (!ReferenceEquals(target, _activeBoard))
        {
            ActivateBoard(target);
        }

        BoardRenameBox.Text = target.Name;
        BoardNameText.Visibility = Visibility.Collapsed;
        BoardRenameBox.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            BoardRenameBox.Focus();
            BoardRenameBox.SelectAll();
        });
    }

    private void CommitRenameBoard()
    {
        if (BoardRenameBox.Visibility != Visibility.Visible)
        {
            return;
        }

        string trimmed = BoardRenameBox.Text.Trim();
        if (!string.IsNullOrEmpty(trimmed) && _activeBoard is not null)
        {
            _activeBoard.Name = trimmed;
            SaveWorkspace();
        }

        BoardRenameBox.Visibility = Visibility.Collapsed;
        BoardNameText.Visibility = Visibility.Visible;
        UpdateHeaderCounter();
    }

    private void CancelRenameBoard()
    {
        if (BoardRenameBox.Visibility != Visibility.Visible)
        {
            return;
        }

        BoardRenameBox.Visibility = Visibility.Collapsed;
        BoardNameText.Visibility = Visibility.Visible;
        Focus();
    }

    private void UpdateChromeVisibility()
    {
        bool busy = _isPanning || _isMarqueeSelecting || _isDraggingItem || _resizingItem is not null;
        bool showPill = !_isLocked && !busy && (_activeItems.Count == 0 || _isNearTopZone);
        bool showSwiper = !_isLocked && !busy && _isSwiperVisible && (_activeItems.Count == 0 || _isNearBottomZone || _isBoardContextMenuOpen);

        AnimateControlPill(showPill);
        AnimateBottomSwiper(showSwiper);
    }

    private void AnimateControlPill(bool visible)
    {
        Visibility targetVisibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible == _isControlPillVisible && ControlPill.Visibility == targetVisibility)
        {
            return;
        }

        _isControlPillVisible = visible;
        int animId = ++_pillAnimVersion;
        AnimateSlideOverlay(ControlPill, PillTranslate, visible, -8.0, () => _pillAnimVersion == animId && !_isControlPillVisible);
    }

    private void AnimateBottomSwiper(bool visible)
    {
        Visibility targetVisibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible == _isBottomSwiperVisible && BottomSwiper.Visibility == targetVisibility)
        {
            return;
        }

        _isBottomSwiperVisible = visible;
        int animId = ++_swiperAnimVersion;
        AnimateSlideOverlay(BottomSwiper, SwiperTranslate, visible, 10.0, () => _swiperAnimVersion == animId && !_isBottomSwiperVisible);
    }

    private static void AnimateSlideOverlay(
        UIElement element,
        TranslateTransform transform,
        bool visible,
        double hiddenOffsetY,
        Func<bool> shouldCollapse)
    {
        Duration duration = TimeSpan.FromMilliseconds(150);
        if (visible)
        {
            element.Visibility = Visibility.Visible;
            element.IsHitTestVisible = true;
            element.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, duration) { EasingFunction = EaseOut });
            transform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0.0, duration) { EasingFunction = EaseOut });
        }
        else
        {
            element.IsHitTestVisible = false;
            var fadeOut = new DoubleAnimation(0.0, duration) { EasingFunction = EaseOut };
            fadeOut.Completed += (_, _) =>
            {
                if (shouldCollapse())
                {
                    element.Visibility = Visibility.Collapsed;
                }
            };
            element.BeginAnimation(OpacityProperty, fadeOut);
            transform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(hiddenOffsetY, duration) { EasingFunction = EaseOut });
        }
    }

    private void SetActiveTool(WorkspaceTool tool)
    {
        _activeTool = tool;
        SelectButton.IsChecked = tool == WorkspaceTool.Select;
        PanButton.IsChecked = tool == WorkspaceTool.Pan;
        EyedropperButton.IsChecked = tool == WorkspaceTool.Eyedropper;

        CtxSelectMenuItem.IsChecked = tool == WorkspaceTool.Select;
        CtxPanMenuItem.IsChecked = tool == WorkspaceTool.Pan;
        CtxEyedropperMenuItem.IsChecked = tool == WorkspaceTool.Eyedropper;

        if (tool != WorkspaceTool.Eyedropper)
        {
            ColorPreviewPill.Visibility = Visibility.Collapsed;
        }

        UpdateToolState();
    }

    private bool IsCtrlHoverEyedropperActive =>
        !_isLocked &&
        !_isPanning &&
        _movingItem is null &&
        _resizingItem is null &&
        !(BoardRenameBox.IsVisible && BoardRenameBox.IsKeyboardFocusWithin) &&
        !Keyboard.IsKeyDown(Key.Space) &&
        !_ctrlEyedropperDelayTimer.IsEnabled &&
        Environment.TickCount64 >= _suppressCtrlEyedropperUntilTick &&
        Win32Helper.IsControlOnlyPressed();

    private bool IsEyedropperModeActive =>
        !_isLocked &&
        !_isPanning &&
        _movingItem is null &&
        _resizingItem is null &&
        !Keyboard.IsKeyDown(Key.Space) &&
        (_activeTool == WorkspaceTool.Eyedropper || IsCtrlHoverEyedropperActive);

    private void RefreshHoverEyedropper()
    {
        UpdateToolState();
        if (IsEyedropperModeActive && WorkspaceRow.IsMouseOver && !ControlPill.IsMouseOver && !BottomSwiper.IsMouseOver)
        {
            UpdateColorPreview(Mouse.GetPosition(ViewportGrid));
        }
        else if (ColorPreviewPill.Visibility == Visibility.Visible)
        {
            ColorPreviewPill.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateToolState()
    {
        if (_isPanning)
        {
            ViewportGrid.Cursor = Cursors.SizeAll;
            return;
        }

        if (Keyboard.IsKeyDown(Key.Space) || _activeTool == WorkspaceTool.Pan)
        {
            ViewportGrid.Cursor = Cursors.Hand;
            return;
        }

        ViewportGrid.Cursor = IsEyedropperModeActive
            ? Cursors.Cross
            : Cursors.Arrow;
    }

    private void UpdateColorPreview(Point viewportPos)
    {
        Color color = ColorSampler.FillMagnifierPixels(
            _activeItems,
            ScreenToWorld(viewportPos),
            _cameraZoom,
            CanvasBgColor,
            _loupePixels,
            LoupeGridSize);

        _loupeBitmap.WritePixels(
            new Int32Rect(0, 0, LoupeGridSize, LoupeGridSize),
            _loupePixels,
            LoupeGridSize * 4,
            0);

        _previewSwatchBrush.Color = color;
        ColorPreviewText.Text = ColorSampler.ToHex(color);

        const double pillW = 88.0;
        const double pillH = 110.0;
        double targetX = viewportPos.X + 16.0;
        if (targetX + pillW > WorkspaceRow.ActualWidth - 6.0 && viewportPos.X - 16.0 - pillW >= 6.0)
        {
            targetX = viewportPos.X - 16.0 - pillW;
        }

        double targetY = viewportPos.Y + 16.0;
        if (targetY + pillH > WorkspaceRow.ActualHeight - 6.0 && viewportPos.Y - 16.0 - pillH >= 6.0)
        {
            targetY = viewportPos.Y - 16.0 - pillH;
        }

        double maxX = Math.Max(6.0, WorkspaceRow.ActualWidth - pillW - 6.0);
        double maxY = Math.Max(6.0, WorkspaceRow.ActualHeight - pillH - 6.0);
        ColorPreviewTranslate.X = Math.Clamp(targetX, 6.0, maxX);
        ColorPreviewTranslate.Y = Math.Clamp(targetY, 6.0, maxY);
        ColorPreviewPill.Visibility = Visibility.Visible;
    }

    private void SampleAndCopyHex(Point viewportPos)
    {
        Color color = ColorSampler.SampleCanvasColor(_activeItems, ScreenToWorld(viewportPos), CanvasBgColor);
        string hex = ColorSampler.ToHex(color);

        try
        {
            Clipboard.SetText(hex);
            ShowToast($"Copied {hex}", color);
        }
        catch
        {
            ShowToast($"Sampled {hex}", color);
        }
    }

    private void SetLocked(bool locked)
    {
        _isLocked = locked;
        Win32Helper.SetClickThrough(_hwnd, locked);
        LockButton.IsChecked = locked;
        CtxLockMenuItem.IsChecked = locked;
        if (locked)
        {
            ColorPreviewPill.Visibility = Visibility.Collapsed;
        }

        UpdateChromeVisibility();

        if (locked)
        {
            _lockBadge ??= new LockBadgeWindow(() => SetLocked(false)) { Owner = this };
            UpdateLockBadgePosition();
            _lockBadge.ShowWithFade();
        }
        else
        {
            _lockBadge?.Hide();
            Activate();
        }
    }

    private void UpdateLockBadgePosition()
    {
        if (_lockBadge is null || !_isLocked || !IsVisible || !WorkspaceRow.IsLoaded)
        {
            return;
        }

        if (PresentationSource.FromVisual(this)?.CompositionTarget is not { } ct)
        {
            return;
        }

        Point screenPx = WorkspaceRow.PointToScreen(new Point(Math.Max(10.0, WorkspaceRow.ActualWidth - 38.0), 10.0));
        Point dip = ct.TransformFromDevice.Transform(screenPx);
        _lockBadge.Left = dip.X;
        _lockBadge.Top = dip.Y;
    }

    private void ShowToast(string message, Color? swatchColor = null)
    {
        ToastText.Text = message;
        if (swatchColor.HasValue)
        {
            ToastSwatch.Background = new SolidColorBrush(swatchColor.Value);
            ToastSwatch.Visibility = Visibility.Visible;
        }
        else
        {
            ToastSwatch.Visibility = Visibility.Collapsed;
        }

        ToastBanner.Visibility = Visibility.Visible;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ToastBanner.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
        ToastTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-6.0, 0.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });

        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void HideToast()
    {
        var hideAnim = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(140));
        hideAnim.Completed += (_, _) => ToastBanner.Visibility = Visibility.Collapsed;
        ToastBanner.BeginAnimation(OpacityProperty, hideAnim);
    }

    private void TopBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed ||
            e.OriginalSource is not DependencyObject source ||
            IsInsideInteractiveControl(source))
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            ToggleMaximizeRestore();
            return;
        }

        DragMove();
    }

    private void ToggleMaximizeRestore()
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private static bool IsInsideInteractiveControl(DependencyObject source)
    {
        DependencyObject? current = source;
        while (current is not null)
        {
            if (current is System.Windows.Controls.Primitives.ButtonBase ||
                current is TextBox ||
                (current is FrameworkElement fe && fe.Name == "BoardNameText"))
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private void ViewportGrid_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsEyedropperModeActive)
        {
            SampleAndCopyHex(e.GetPosition(ViewportGrid));
            e.Handled = true;
            return;
        }

        if (e.ClickCount == 2 && _activeItems.Count > 0)
        {
            FitBoardToViewport();
            e.Handled = true;
            return;
        }

        if (_activeTool == WorkspaceTool.Pan || Keyboard.IsKeyDown(Key.Space))
        {
            BeginPan(e.GetPosition(ViewportGrid));
            e.Handled = true;
            return;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
        {
            BeginMarqueeSelection(e.GetPosition(ViewportGrid), additive: true);
            e.Handled = true;
            return;
        }

        if (_activeTool == WorkspaceTool.Select)
        {
            SelectCanvasItem(null);
        }

        BeginPan(e.GetPosition(ViewportGrid));
        e.Handled = true;
    }

    private void BeginMarqueeSelection(Point startScreen, bool additive)
    {
        _isMarqueeSelecting = true;
        _marqueeStartScreen = startScreen;
        _marqueeAdditive = additive;
        _marqueeHasDragged = false;
        _marqueeInitialSelection = [.. _selectedItems];

        Canvas.SetLeft(MarqueeRect, startScreen.X);
        Canvas.SetTop(MarqueeRect, startScreen.Y);
        MarqueeRect.Width = 0;
        MarqueeRect.Height = 0;
        MarqueeRect.Visibility = Visibility.Visible;

        ViewportGrid.CaptureMouse();
        UpdateChromeVisibility();
    }

    private void UpdateMarqueeSelection(Point currentScreen)
    {
        double dx = Math.Abs(currentScreen.X - _marqueeStartScreen.X);
        double dy = Math.Abs(currentScreen.Y - _marqueeStartScreen.Y);
        if (dx >= 4.0 || dy >= 4.0)
        {
            _marqueeHasDragged = true;
        }

        double left = Math.Min(_marqueeStartScreen.X, currentScreen.X);
        double top = Math.Min(_marqueeStartScreen.Y, currentScreen.Y);
        Canvas.SetLeft(MarqueeRect, left);
        Canvas.SetTop(MarqueeRect, top);
        MarqueeRect.Width = dx;
        MarqueeRect.Height = dy;

        if (!_marqueeHasDragged)
        {
            return;
        }

        Point w1 = ScreenToWorld(new Point(left, top));
        Point w2 = ScreenToWorld(new Point(left + dx, top + dy));
        var selRect = new Rect(w1, w2);

        _selectedItems.Clear();
        if (_marqueeAdditive)
        {
            foreach (CanvasImageItem initial in _marqueeInitialSelection)
            {
                _selectedItems.Add(initial);
            }
        }

        foreach (CanvasImageItem item in _activeItems)
        {
            if (GetItemWorldBounds(item).IntersectsWith(selRect))
            {
                _selectedItems.Add(item);
            }
        }

        foreach (CanvasImageItem item in _activeItems)
        {
            item.IsSelected = _selectedItems.Contains(item);
        }

        _selectedItem = _selectedItems.FirstOrDefault();
        SyncSelectionToolbarState();
    }

    private static Rect GetItemWorldBounds(CanvasImageItem item)
    {
        if (Math.Abs(item.Rotation) <= 0.001)
        {
            return new Rect(item.X, item.Y, item.DisplayWidth, item.DisplayHeight);
        }

        double rad = item.Rotation * Math.PI / 180.0;
        double cos = Math.Abs(Math.Cos(rad));
        double sin = Math.Abs(Math.Sin(rad));
        double aabbW = item.DisplayWidth * cos + item.DisplayHeight * sin;
        double aabbH = item.DisplayWidth * sin + item.DisplayHeight * cos;
        double cx = item.X + item.DisplayWidth / 2.0;
        double cy = item.Y + item.DisplayHeight / 2.0;
        return new Rect(cx - aabbW / 2.0, cy - aabbH / 2.0, aabbW, aabbH);
    }

    private void EndMarqueeSelection()
    {
        if (!_isMarqueeSelecting)
        {
            return;
        }

        _isMarqueeSelecting = false;
        MarqueeRect.Visibility = Visibility.Collapsed;
        if (ViewportGrid.IsMouseCaptured)
        {
            ViewportGrid.ReleaseMouseCapture();
        }

        if (!_marqueeHasDragged && !_marqueeAdditive)
        {
            SelectCanvasItem(null);
        }

        _marqueeInitialSelection.Clear();
        UpdateChromeVisibility();
    }

    private void ViewportGrid_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle)
        {
            BeginPan(e.GetPosition(ViewportGrid));
            e.Handled = true;
        }
    }

    private void BeginPan(Point start)
    {
        _isPanning = true;
        _lastPanPoint = start;
        ViewportGrid.CaptureMouse();
        UpdateChromeVisibility();
        UpdateToolState();
    }

    private void ViewportGrid_MouseMove(object sender, MouseEventArgs e)
    {
        if (_isMarqueeSelecting)
        {
            UpdateMarqueeSelection(e.GetPosition(ViewportGrid));
            return;
        }

        if (!_isPanning)
        {
            return;
        }

        Point current = e.GetPosition(ViewportGrid);
        Vector delta = current - _lastPanPoint;
        _lastPanPoint = current;

        SetCamera(_cameraX + delta.X, _cameraY + delta.Y, _cameraZoom);
        if (_activeBoard is not null)
        {
            _activeBoard.HasCameraPosition = true;
        }
    }

    private void ViewportGrid_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isMarqueeSelecting)
        {
            EndMarqueeSelection();
        }

        EndPan();
    }

    private void ViewportGrid_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle)
        {
            EndPan();
        }
    }

    private void ViewportGrid_LostMouseCapture(object sender, MouseEventArgs e)
    {
        EndMarqueeSelection();
        EndPan();
    }

    private void EndPan()
    {
        if (!_isPanning)
        {
            return;
        }

        _isPanning = false;
        if (ViewportGrid.IsMouseCaptured)
        {
            ViewportGrid.ReleaseMouseCapture();
        }

        SaveWorkspace();
        UpdateChromeVisibility();
        UpdateToolState();
    }

    private void ViewportGrid_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        _ctrlEyedropperDelayTimer.Stop();
        _suppressCtrlEyedropperUntilTick = Environment.TickCount64 + 450;
        if (ColorPreviewPill.Visibility == Visibility.Visible && _activeTool != WorkspaceTool.Eyedropper)
        {
            ColorPreviewPill.Visibility = Visibility.Collapsed;
        }

        UpdateToolState();

        double factor = e.Delta > 0 ? 1.12 : 1.0 / 1.12;
        double newZoom = Math.Clamp(_cameraZoom * factor, MinZoom, MaxZoom);
        if (Math.Abs(newZoom - _cameraZoom) < 0.0001)
        {
            return;
        }

        Point cursor = e.GetPosition(ViewportGrid);
        Point world = ScreenToWorld(cursor);
        double nextX = cursor.X - world.X * newZoom;
        double nextY = cursor.Y - world.Y * newZoom;

        SetCamera(nextX, nextY, newZoom);
        if (_activeBoard is not null)
        {
            _activeBoard.HasCameraPosition = true;
            SaveWorkspace();
        }

        e.Handled = true;
    }

    private void CanvasItem_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not CanvasImageItem item)
        {
            return;
        }

        if (IsEyedropperModeActive)
        {
            SampleAndCopyHex(e.GetPosition(ViewportGrid));
            e.Handled = true;
            return;
        }

        if (_activeTool == WorkspaceTool.Pan || Keyboard.IsKeyDown(Key.Space))
        {
            BeginPan(e.GetPosition(ViewportGrid));
            e.Handled = true;
            return;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
        {
            ToggleSelectItem(item);
            e.Handled = true;
            return;
        }

        if (!_selectedItems.Contains(item))
        {
            SelectCanvasItem(item, bringToFront: true);
        }
        else
        {
            _selectedItem = item;
            SyncSelectionToolbarState();
        }

        if ((Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt)
        {
            _dragOutArmedItem = item;
            _dragOutStartPoint = e.GetPosition(this);
            element.CaptureMouse();
            e.Handled = true;
            return;
        }

        _movingItem = item;
        _moveStartScreenPoint = e.GetPosition(ViewportGrid);
        _lastMoveScreenPoint = _moveStartScreenPoint;
        _isDraggingItem = false;
        _moveRawX = item.X;
        _moveRawY = item.Y;
        _moveUndoSnapshot = UndoHistory.Capture(_activeItems);
        _moveMoved = false;
        _moveGroupStarts = _selectedItems.ToDictionary(s => s, s => new Point(s.X, s.Y));
        HideSnapGuides();
        element.CaptureMouse();
        e.Handled = true;
    }

    private void CanvasItem_MouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement element)
        {
            return;
        }

        if (_dragOutArmedItem is not null && e.LeftButton == MouseButtonState.Pressed)
        {
            Point current = e.GetPosition(this);
            if (Math.Abs(current.X - _dragOutStartPoint.X) >= SystemParameters.MinimumHorizontalDragDistance ||
                Math.Abs(current.Y - _dragOutStartPoint.Y) >= SystemParameters.MinimumVerticalDragDistance)
            {
                CanvasImageItem itemToDrag = _dragOutArmedItem;
                _dragOutArmedItem = null;
                if (element.IsMouseCaptured)
                {
                    element.ReleaseMouseCapture();
                }

                StartOutboundFileDrag(itemToDrag);
            }

            return;
        }

        if (_movingItem is null || !ReferenceEquals(element.DataContext, _movingItem))
        {
            return;
        }

        Point pos = e.GetPosition(ViewportGrid);
        if (!_isDraggingItem)
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                return;
            }

            if (Math.Abs(pos.X - _moveStartScreenPoint.X) < 3.0 &&
                Math.Abs(pos.Y - _moveStartScreenPoint.Y) < 3.0)
            {
                return;
            }

            _isDraggingItem = true;
            _lastMoveScreenPoint = _moveStartScreenPoint;
            UpdateChromeVisibility();
        }

        Vector screenDelta = pos - _lastMoveScreenPoint;
        _lastMoveScreenPoint = pos;

        _moveRawX += screenDelta.X / _cameraZoom;
        _moveRawY += screenDelta.Y / _cameraZoom;

        bool bypassSnap = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
        SnapResult snap = SnapEngine.ComputeSnap(
            _movingItem,
            _moveRawX,
            _moveRawY,
            _activeItems,
            _cameraZoom,
            _isSnapEnabled && !bypassSnap,
            excludedItems: _selectedItems);

        if (_moveGroupStarts is { Count: > 1 } && _moveGroupStarts.TryGetValue(_movingItem, out Point primaryStart))
        {
            double dx = snap.X - primaryStart.X;
            double dy = snap.Y - primaryStart.Y;
            if (Math.Abs(dx) > 0.1 || Math.Abs(dy) > 0.1)
            {
                _moveMoved = true;
            }

            foreach (var (groupItem, startPos) in _moveGroupStarts)
            {
                groupItem.X = startPos.X + dx;
                groupItem.Y = startPos.Y + dy;
            }
        }
        else
        {
            if (Math.Abs(snap.X - _movingItem.X) > 0.05 || Math.Abs(snap.Y - _movingItem.Y) > 0.05)
            {
                _moveMoved = true;
            }

            _movingItem.X = snap.X;
            _movingItem.Y = snap.Y;
        }

        UpdateSnapGuides(snap);
    }

    private void UpdateSnapGuides(SnapResult snap)
    {
        if (snap.VerticalGuide is { } vGuide)
        {
            Point start = WorldToScreen(new Point(vGuide.WorldPos, vGuide.WorldStart));
            Point end = WorldToScreen(new Point(vGuide.WorldPos, vGuide.WorldEnd));
            SnapVLine.X1 = start.X;
            SnapVLine.Y1 = start.Y;
            SnapVLine.X2 = end.X;
            SnapVLine.Y2 = end.Y;
            SnapVLine.Visibility = Visibility.Visible;
        }
        else
        {
            SnapVLine.Visibility = Visibility.Collapsed;
        }

        if (snap.HorizontalGuide is { } hGuide)
        {
            Point start = WorldToScreen(new Point(hGuide.WorldStart, hGuide.WorldPos));
            Point end = WorldToScreen(new Point(hGuide.WorldEnd, hGuide.WorldPos));
            SnapHLine.X1 = start.X;
            SnapHLine.Y1 = start.Y;
            SnapHLine.X2 = end.X;
            SnapHLine.Y2 = end.Y;
            SnapHLine.Visibility = Visibility.Visible;
        }
        else
        {
            SnapHLine.Visibility = Visibility.Collapsed;
        }
    }

    private void HideSnapGuides()
    {
        SnapVLine.Visibility = Visibility.Collapsed;
        SnapHLine.Visibility = Visibility.Collapsed;
    }

    private void CanvasItem_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) =>
        EndCanvasItemDrag(sender as FrameworkElement);

    private void CanvasItem_LostMouseCapture(object sender, MouseEventArgs e) =>
        EndCanvasItemDrag(sender as FrameworkElement);

    private void EndCanvasItemDrag(FrameworkElement? element)
    {
        _dragOutArmedItem = null;
        HideSnapGuides();
        if (_movingItem is null)
        {
            if (element?.IsMouseCaptured == true)
            {
                element.ReleaseMouseCapture();
            }

            return;
        }

        if (_moveMoved && _activeBoard is not null && _moveUndoSnapshot is not null)
        {
            _undoHistory.PushUndoSnapshot(_activeBoard.Id, _moveUndoSnapshot);
        }

        _movingItem = null;
        _isDraggingItem = false;
        _moveGroupStarts = null;
        _moveUndoSnapshot = null;
        _moveMoved = false;
        if (element?.IsMouseCaptured == true)
        {
            element.ReleaseMouseCapture();
        }

        SaveWorkspace();
        UpdateChromeVisibility();
    }

    private void DragOutHandle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement element && element.DataContext is CanvasImageItem item)
        {
            _dragOutArmedItem = item;
            _dragOutStartPoint = e.GetPosition(this);
            element.CaptureMouse();
            e.Handled = true;
        }
    }

    private void DragOutHandle_MouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement element ||
            _dragOutArmedItem is null ||
            e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        Point current = e.GetPosition(this);
        if (Math.Abs(current.X - _dragOutStartPoint.X) >= SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(current.Y - _dragOutStartPoint.Y) >= SystemParameters.MinimumVerticalDragDistance)
        {
            CanvasImageItem itemToDrag = _dragOutArmedItem;
            _dragOutArmedItem = null;
            if (element.IsMouseCaptured)
            {
                element.ReleaseMouseCapture();
            }

            StartOutboundFileDrag(itemToDrag);
            e.Handled = true;
        }
    }

    private void DragOutHandle_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _dragOutArmedItem = null;
        if (sender is FrameworkElement { IsMouseCaptured: true } element)
        {
            element.ReleaseMouseCapture();
        }

        e.Handled = true;
    }

    private void StartOutboundFileDrag(CanvasImageItem item)
    {
        try
        {
            string exportPath = _store.PrepareExportFile(item.ImagePath, item.DisplayName);
            var data = new DataObject();
            data.SetFileDropList(new StringCollection { exportPath });

            _isInternalDragOut = true;
            try
            {
                DragDrop.DoDragDrop(this, data, DragDropEffects.Copy);
            }
            finally
            {
                _isInternalDragOut = false;
            }
        }
        catch
        {
            ShowToast("Could not prepare file transfer");
        }
    }

    private void ResizeHandle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: CanvasImageItem item, Tag: string corner } handle)
        {
            return;
        }

        _resizingItem = item;
        _resizeCorner = corner;
        _resizeStartScreen = e.GetPosition(ViewportGrid);
        _resizeStartX = item.X;
        _resizeStartY = item.Y;
        _resizeStartW = item.DisplayWidth;
        _resizeStartH = item.DisplayHeight;
        _resizeUndoSnapshot = UndoHistory.Capture(_activeItems);
        _resizeChanged = false;

        _isRotatingItem = (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt;
        if (_isRotatingItem)
        {
            _rotateCenterWorld = new Point(item.X + item.DisplayWidth / 2.0, item.Y + item.DisplayHeight / 2.0);
            Point cursorWorld = ScreenToWorld(_resizeStartScreen);
            _rotateStartMouseAngle = Math.Atan2(cursorWorld.Y - _rotateCenterWorld.Y, cursorWorld.X - _rotateCenterWorld.X) * 180.0 / Math.PI;
            _rotateStartItemAngle = item.Rotation;
        }

        handle.CaptureMouse();
        UpdateChromeVisibility();
        e.Handled = true;
    }

    private void ResizeHandle_MouseMove(object sender, MouseEventArgs e)
    {
        if (_resizingItem is null)
        {
            return;
        }

        Point current = e.GetPosition(ViewportGrid);
        if (_isRotatingItem)
        {
            Point cursorWorld = ScreenToWorld(current);
            double curAngle = Math.Atan2(cursorWorld.Y - _rotateCenterWorld.Y, cursorWorld.X - _rotateCenterWorld.X) * 180.0 / Math.PI;
            double newAngle = CanvasImageItem.NormalizeAngle(_rotateStartItemAngle + (curAngle - _rotateStartMouseAngle));

            bool bypassSnap = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            if (_isSnapEnabled && !bypassSnap)
            {
                double nearestStep = Math.Round(newAngle / 15.0) * 15.0;
                if (Math.Abs(newAngle - nearestStep) <= 4.0)
                {
                    newAngle = CanvasImageItem.NormalizeAngle(nearestStep);
                }
            }

            if (Math.Abs(_resizingItem.Rotation - newAngle) > 0.01)
            {
                _resizingItem.Rotation = newAngle;
                _resizeChanged = true;
            }

            return;
        }

        double dxWorld = (current.X - _resizeStartScreen.X) / _cameraZoom;
        double dyWorld = (current.Y - _resizeStartScreen.Y) / _cameraZoom;
        if (Math.Abs(_resizingItem.Rotation) > 0.001)
        {
            double rad = -_resizingItem.Rotation * Math.PI / 180.0;
            double cos = Math.Cos(rad);
            double sin = Math.Sin(rad);
            double localDx = dxWorld * cos - dyWorld * sin;
            double localDy = dxWorld * sin + dyWorld * cos;
            dxWorld = localDx;
            dyWorld = localDy;
        }

        double aspect = _resizingItem.AspectRatio > 0.01 ? _resizingItem.AspectRatio : 1.0;
        double signX = _resizeCorner.Contains('W', StringComparison.Ordinal) ? -1.0 : 1.0;
        double signY = _resizeCorner.Contains('N', StringComparison.Ordinal) ? -1.0 : 1.0;

        double candidateWFromX = _resizeStartW + signX * dxWorld;
        double candidateWFromY = (_resizeStartH + signY * dyWorld) * aspect;
        double newW = Math.Abs(dxWorld) >= Math.Abs(dyWorld) ? candidateWFromX : candidateWFromY;
        newW = Math.Clamp(newW, 48.0, 8000.0);
        double newH = newW / aspect;

        if (Math.Abs(_resizingItem.DisplayWidth - newW) > 0.1)
        {
            _resizeChanged = true;
        }

        _resizingItem.DisplayWidth = newW;
        _resizingItem.DisplayHeight = newH;
        _resizingItem.X = _resizeCorner.Contains('W', StringComparison.Ordinal)
            ? _resizeStartX + (_resizeStartW - newW)
            : _resizeStartX;
        _resizingItem.Y = _resizeCorner.Contains('N', StringComparison.Ordinal)
            ? _resizeStartY + (_resizeStartH - newH)
            : _resizeStartY;
    }

    private void ResizeHandle_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) =>
        EndResize(sender as FrameworkElement);

    private void ResizeHandle_LostMouseCapture(object sender, MouseEventArgs e) =>
        EndResize(sender as FrameworkElement);

    private void EndResize(FrameworkElement? handle)
    {
        if (_resizingItem is null)
        {
            return;
        }

        bool wasRotating = _isRotatingItem;
        double finalRotation = _resizingItem.Rotation;

        if (_resizeChanged && _activeBoard is not null && _resizeUndoSnapshot is not null)
        {
            _undoHistory.PushUndoSnapshot(_activeBoard.Id, _resizeUndoSnapshot);
        }

        _resizingItem = null;
        _isRotatingItem = false;
        _resizeUndoSnapshot = null;
        _resizeChanged = false;
        if (handle?.IsMouseCaptured == true)
        {
            handle.ReleaseMouseCapture();
        }

        SaveWorkspace();
        UpdateChromeVisibility();
        if (wasRotating)
        {
            ShowToast($"{Math.Round(finalRotation)}°");
        }
    }

    private void BottomSwiper_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        if (_boards.Count <= 1)
        {
            return;
        }

        if (e.Delta < 0)
        {
            StepNextBoard();
        }
        else
        {
            StepPreviousBoard();
        }
    }

    private void StepPreviousBoard()
    {
        if (_boards.Count <= 1 || _activeBoard is null)
        {
            return;
        }

        int current = _boards.IndexOf(_activeBoard);
        int prev = current <= 0 ? _boards.Count - 1 : current - 1;
        ActivateBoard(_boards[prev]);
    }

    private void StepNextBoard()
    {
        if (_boards.Count <= 1 || _activeBoard is null)
        {
            return;
        }

        int current = _boards.IndexOf(_activeBoard);
        int next = (current + 1) % _boards.Count;
        ActivateBoard(_boards[next]);
    }

    private void CreateNewBoard()
    {
        int nextNumber = 1;
        while (_boards.Any(b => string.Equals(b.Name, $"Board {nextNumber}", StringComparison.OrdinalIgnoreCase)))
        {
            nextNumber++;
        }

        var board = new BoardSession(NewBoardId(), $"Board {nextNumber}");
        _boards.Add(board);
        ActivateBoard(board);
        ShowToast($"Created {board.Name}");
    }

    private void DeleteBoard(BoardSession board)
    {
        if (_boards.Count == 1)
        {
            ClearActiveBoard();
            return;
        }

        int idx = _boards.IndexOf(board);
        bool wasActive = ReferenceEquals(board, _activeBoard);
        _undoHistory.ClearBoard(board.Id);
        _store.RemoveBoardFiles(board);
        board.Items.Clear();
        _boards.Remove(board);

        if (wasActive)
        {
            ActivateBoard(_boards[Math.Clamp(idx, 0, _boards.Count - 1)]);
        }
        else
        {
            UpdateHeaderCounter();
            SaveWorkspace();
        }

        ShowToast("Deleted board");
    }

    private void ClearActiveBoard()
    {
        if (_activeBoard is null)
        {
            return;
        }

        _selectedItem = null;
        _selectedItems.Clear();
        _activeItems.Clear();
        _undoHistory.ClearBoard(_activeBoard.Id);
        _store.RemoveBoardFiles(_activeBoard);
        _activeBoard.Items.Clear();
        _activeBoard.HasCameraPosition = false;
        _activeBoard.RefreshSummary(LoadThumbBitmap);
        SetCamera(0, 0, 1.0);
        EmptyStatePanel.Visibility = Visibility.Visible;
        UpdateHeaderCounter();
        SaveWorkspace();
        ShowToast("Cleared board");
    }

    private void ScrollActiveBoardIntoView(BoardSession board)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            int idx = _boards.IndexOf(board);
            if (idx >= 0 && BoardList.ItemContainerGenerator.ContainerFromIndex(idx) is FrameworkElement element)
            {
                element.BringIntoView();
            }
        });
    }

    private void DeleteSelectedImage()
    {
        if (_activeBoard is null || _selectedItems.Count == 0)
        {
            return;
        }

        _undoHistory.PushUndoState(_activeBoard.Id, _activeItems);
        List<CanvasImageItem> targets = [.. _selectedItems];
        SelectCanvasItem(null);

        foreach (CanvasImageItem target in targets)
        {
            target.DisplayBitmap = null;
            _activeItems.Remove(target);
            _activeBoard.Items.Remove(target);
        }

        _activeBoard.RefreshSummary(LoadThumbBitmap);
        if (_activeItems.Count == 0)
        {
            EmptyStatePanel.Visibility = Visibility.Visible;
        }

        UpdateHeaderCounter();
        SaveWorkspace();
        ShowToast(targets.Count == 1 ? "Deleted image (Ctrl+Z to undo)" : $"Deleted {targets.Count} images (Ctrl+Z to undo)");
    }

    private void CopySelectedImageToClipboard()
    {
        if (_selectedItem is null || !File.Exists(_selectedItem.ImagePath))
        {
            return;
        }

        try
        {
            string exportPath = _store.PrepareExportFile(_selectedItem.ImagePath, _selectedItem.DisplayName);
            var data = new DataObject();
            data.SetFileDropList(new StringCollection { exportPath });
            if (_selectedItem.DisplayBitmap is not null)
            {
                data.SetImage(_selectedItem.DisplayBitmap);
            }

            Clipboard.SetDataObject(data, true);
            ShowToast("Copied image");
        }
        catch
        {
            ShowToast("Failed to copy image");
        }
    }

    private void FlipSelectedImage()
    {
        if (_activeBoard is null || _selectedItems.Count == 0)
        {
            FlipButton.IsChecked = false;
            return;
        }

        _undoHistory.PushUndoState(_activeBoard.Id, _activeItems);
        bool targetFlip = _selectedItem is not null ? !_selectedItem.IsFlipped : true;
        foreach (CanvasImageItem item in _selectedItems)
        {
            item.IsFlipped = targetFlip;
        }

        SyncSelectionToolbarState();
        SaveWorkspace();
    }

    private void RotateSelectedImages(double deltaDegrees, bool resetToZero = false)
    {
        if (_activeBoard is null || _selectedItems.Count == 0)
        {
            return;
        }

        _undoHistory.PushUndoState(_activeBoard.Id, _activeItems);
        double lastAngle = 0.0;
        foreach (CanvasImageItem item in _selectedItems)
        {
            item.Rotation = resetToZero ? 0.0 : item.Rotation + deltaDegrees;
            lastAngle = item.Rotation;
        }

        SaveWorkspace();
        ShowToast(resetToZero ? "Rotation 0°" : $"{Math.Round(lastAngle)}°");
    }

    private void UndoLastAction()
    {
        if (_activeBoard is null || !_undoHistory.TryUndo(_activeBoard.Id, _activeItems, out List<CanvasItemSnapshot> restored))
        {
            return;
        }

        ApplySnapshot(restored);
        ShowToast("Undone");
    }

    private void RedoLastAction()
    {
        if (_activeBoard is null || !_undoHistory.TryRedo(_activeBoard.Id, _activeItems, out List<CanvasItemSnapshot> restored))
        {
            return;
        }

        ApplySnapshot(restored);
        ShowToast("Redone");
    }

    private void ApplySnapshot(List<CanvasItemSnapshot> snapshot)
    {
        if (_activeBoard is null)
        {
            return;
        }

        Dictionary<string, CanvasImageItem> existingById = _activeItems.ToDictionary(i => i.Id, StringComparer.Ordinal);
        _activeItems.Clear();
        _activeBoard.Items.Clear();
        _selectedItems.Clear();
        _selectedItem = null;
        _topZIndex = 1;

        foreach (CanvasItemSnapshot s in snapshot)
        {
            if (existingById.TryGetValue(s.Id, out CanvasImageItem? item))
            {
                item.X = s.X;
                item.Y = s.Y;
                item.DisplayWidth = s.DisplayWidth;
                item.DisplayHeight = s.DisplayHeight;
                item.IsFlipped = s.IsFlipped;
                item.Rotation = s.Rotation;
                item.ZIndex = s.ZIndex;
                item.IsSelected = false;
                existingById.Remove(s.Id);
            }
            else
            {
                BitmapSource? bmp = null;
                if (File.Exists(s.ImagePath))
                {
                    try
                    {
                        int? decodeWidth = s.PixelWidth > TempSessionStore.MaxBoardDecodeWidth
                            ? TempSessionStore.MaxBoardDecodeWidth
                            : null;
                        bmp = TempSessionStore.LoadFrozenBitmap(s.ImagePath, decodePixelWidth: decodeWidth);
                    }
                    catch
                    {
                        bmp = null;
                    }
                }

                item = new CanvasImageItem(
                    s.Id,
                    s.ImagePath,
                    s.ThumbPath,
                    s.DisplayName,
                    s.PixelWidth,
                    s.PixelHeight,
                    s.X,
                    s.Y,
                    s.DisplayWidth,
                    s.DisplayHeight,
                    s.IsFlipped,
                    s.ZIndex,
                    bmp,
                    s.Rotation);
            }

            _topZIndex = Math.Max(_topZIndex, item.ZIndex);
            _activeBoard.Items.Add(item);
            _activeItems.Add(item);
        }

        foreach (CanvasImageItem unused in existingById.Values)
        {
            unused.DisplayBitmap = null;
        }

        _activeBoard.RefreshSummary(LoadThumbBitmap);
        EmptyStatePanel.Visibility = _activeItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateHeaderCounter();
        SyncSelectionToolbarState();
        SaveWorkspace();
    }

    private async void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (BoardRenameBox.IsVisible && BoardRenameBox.IsKeyboardFocusWithin)
        {
            return;
        }

        if (e.Key == Key.Space)
        {
            RefreshHoverEyedropper();
            return;
        }

        if (e.Key is Key.LeftCtrl or Key.RightCtrl)
        {
            if (!e.IsRepeat && Environment.TickCount64 >= _suppressCtrlEyedropperUntilTick)
            {
                _ctrlEyedropperDelayTimer.Stop();
                _ctrlEyedropperDelayTimer.Start();
            }

            return;
        }

        if (e.Key is Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift)
        {
            if (!e.IsRepeat)
            {
                _ctrlEyedropperDelayTimer.Stop();
                RefreshHoverEyedropper();
            }

            return;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            bool shiftDown = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
            switch (e.Key)
            {
                case Key.Z when shiftDown:
                    e.Handled = true;
                    RedoLastAction();
                    return;
                case Key.Z:
                    e.Handled = true;
                    UndoLastAction();
                    return;
                case Key.Y:
                    e.Handled = true;
                    RedoLastAction();
                    return;
                case Key.A:
                    e.Handled = true;
                    SelectAllItems();
                    return;
                case Key.V:
                    e.Handled = true;
                    await PasteFromClipboardAsync();
                    return;
                case Key.C:
                    e.Handled = true;
                    CopySelectedImageToClipboard();
                    return;
                case Key.N:
                    e.Handled = true;
                    CreateNewBoard();
                    return;
                case Key.Left:
                    e.Handled = true;
                    StepPreviousBoard();
                    return;
                case Key.Right:
                    e.Handled = true;
                    StepNextBoard();
                    return;
            }
        }

        bool isShift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
        switch (e.Key)
        {
            case Key.V:
                SetActiveTool(WorkspaceTool.Select);
                e.Handled = true;
                break;
            case Key.P:
                SetActiveTool(WorkspaceTool.Pan);
                e.Handled = true;
                break;
            case Key.I:
                SetActiveTool(_activeTool == WorkspaceTool.Eyedropper ? WorkspaceTool.Select : WorkspaceTool.Eyedropper);
                e.Handled = true;
                break;
            case Key.R when isShift:
                RotateSelectedImages(0.0, resetToZero: true);
                e.Handled = true;
                break;
            case Key.R or Key.D0 or Key.NumPad0:
                FitBoardToViewport();
                e.Handled = true;
                break;
            case Key.Q:
                RotateSelectedImages(isShift ? -15.0 : -90.0);
                e.Handled = true;
                break;
            case Key.E:
                RotateSelectedImages(isShift ? 15.0 : 90.0);
                e.Handled = true;
                break;
            case Key.H:
                FlipSelectedImage();
                e.Handled = true;
                break;
            case Key.S when (Keyboard.Modifiers & ModifierKeys.Control) == 0:
                SetSnapEnabled(!_isSnapEnabled);
                e.Handled = true;
                break;
            case Key.T:
                SetAlwaysOnTop(!_isAlwaysOnTop);
                e.Handled = true;
                break;
            case Key.F2:
                BeginRenameBoard();
                e.Handled = true;
                break;
            case Key.B:
                SetSwiperVisible(!_isSwiperVisible);
                e.Handled = true;
                break;
            case Key.Delete:
                DeleteSelectedImage();
                e.Handled = true;
                break;
            case Key.Escape:
                if (_isLocked)
                {
                    SetLocked(false);
                }
                else if (_activeTool != WorkspaceTool.Select)
                {
                    SetActiveTool(WorkspaceTool.Select);
                }

                e.Handled = true;
                break;
        }
    }

    private void MainWindow_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.LeftCtrl or Key.RightCtrl)
        {
            _ctrlEyedropperDelayTimer.Stop();
            RefreshHoverEyedropper();
            return;
        }

        if (e.Key is Key.Space or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift)
        {
            _ctrlEyedropperDelayTimer.Stop();
            RefreshHoverEyedropper();
        }
    }

    private async Task PasteFromClipboardAsync()
    {
        ExtractedDropBatch batch = ImageDropParser.ExtractFromClipboard();
        await IngestDropBatchAsync(batch);
    }

    private void SetAlwaysOnTop(bool onTop)
    {
        _isAlwaysOnTop = onTop;
        Topmost = onTop;
        TopmostButton.IsChecked = onTop;
        CtxTopmostMenuItem.IsChecked = onTop;
        Win32Helper.EnsureTopmost(_hwnd, onTop);
        ShowToast(onTop ? "Pinned on top" : "Always on top off");
    }

    private void SetSnapEnabled(bool enabled)
    {
        _isSnapEnabled = enabled;
        SnapButton.IsChecked = enabled;
        CtxSnapMenuItem.IsChecked = enabled;
        if (!enabled)
        {
            HideSnapGuides();
        }

        SaveWorkspace();
        ShowToast(enabled ? "Smart snap on" : "Smart snap off");
    }

    private void SetSwiperVisible(bool visible)
    {
        _isSwiperVisible = visible;
        CtxSwiperMenuItem.IsChecked = visible;
        UpdateChromeVisibility();
    }

    private async void AddImageMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open Reference Images",
            Multiselect = true,
            Filter = "Image Files|*.png;*.jpg;*.jpeg;*.webp;*.gif;*.bmp;*.tif;*.tiff|All Files|*.*"
        };

        if (dialog.ShowDialog(this) != true || dialog.FileNames.Length == 0)
        {
            return;
        }

        var candidates = dialog.FileNames
            .Where(ImageDropParser.IsSupportedImageExtension)
            .Select(path => new DropCandidate(DropCandidateKind.LocalFile, path, null, null, Path.GetFileName(path)))
            .ToList();

        await IngestDropBatchAsync(new ExtractedDropBatch(true, candidates));
    }

    private void BoardCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BoardSession board })
        {
            ActivateBoard(board);
        }
    }

    private void DeleteBoardButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement { DataContext: BoardSession board })
        {
            DeleteBoard(board);
        }
    }

    private void SelectButton_Click(object sender, RoutedEventArgs e) => SetActiveTool(WorkspaceTool.Select);
    private void CtxSelectMenuItem_Click(object sender, RoutedEventArgs e) => SetActiveTool(WorkspaceTool.Select);
    private void PanButton_Click(object sender, RoutedEventArgs e) => SetActiveTool(WorkspaceTool.Pan);
    private void CtxPanMenuItem_Click(object sender, RoutedEventArgs e) => SetActiveTool(WorkspaceTool.Pan);

    private void EyedropperButton_Click(object sender, RoutedEventArgs e) =>
        SetActiveTool(EyedropperButton.IsChecked == true ? WorkspaceTool.Eyedropper : WorkspaceTool.Select);

    private void CtxEyedropperMenuItem_Click(object sender, RoutedEventArgs e) =>
        SetActiveTool(CtxEyedropperMenuItem.IsChecked ? WorkspaceTool.Eyedropper : WorkspaceTool.Select);

    private void FitBoardButton_Click(object sender, RoutedEventArgs e) => FitBoardToViewport();
    private void FlipButton_Click(object sender, RoutedEventArgs e) => FlipSelectedImage();
    private void SnapButton_Click(object sender, RoutedEventArgs e) => SetSnapEnabled(SnapButton.IsChecked == true);
    private void CtxSnapMenuItem_Click(object sender, RoutedEventArgs e) => SetSnapEnabled(CtxSnapMenuItem.IsChecked);
    private void TopmostButton_Click(object sender, RoutedEventArgs e) => SetAlwaysOnTop(TopmostButton.IsChecked == true);
    private void CtxTopmostMenuItem_Click(object sender, RoutedEventArgs e) => SetAlwaysOnTop(CtxTopmostMenuItem.IsChecked);
    private void CtxSwiperMenuItem_Click(object sender, RoutedEventArgs e) => SetSwiperVisible(CtxSwiperMenuItem.IsChecked);
    private void LockButton_Click(object sender, RoutedEventArgs e) => SetLocked(LockButton.IsChecked == true);
    private void CtxLockMenuItem_Click(object sender, RoutedEventArgs e) => SetLocked(CtxLockMenuItem.IsChecked);
    private void PrevBoardButton_Click(object sender, RoutedEventArgs e) => StepPreviousBoard();
    private void NextBoardButton_Click(object sender, RoutedEventArgs e) => StepNextBoard();
    private void NewBoardButton_Click(object sender, RoutedEventArgs e) => CreateNewBoard();
    private void RenameBoardMenuItem_Click(object sender, RoutedEventArgs e) => BeginRenameBoard();
    private void BoardNameText_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            BeginRenameBoard();
            e.Handled = true;
        }
    }

    private void BoardRenameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitRenameBoard();
            Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CancelRenameBoard();
            e.Handled = true;
        }
    }

    private void BoardRenameBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => CommitRenameBoard();

    private void BoardCardContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        _isBoardContextMenuOpen = true;
        UpdateChromeVisibility();
    }

    private void BoardCardContextMenu_Closed(object sender, RoutedEventArgs e)
    {
        _isBoardContextMenuOpen = false;
        _isNearBottomZone = BottomSwiper.IsMouseOver;
        UpdateChromeVisibility();
    }

    private void RenameBoardCardContext_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BoardSession board })
        {
            BeginRenameBoard(board);
        }
    }

    private void DeleteBoardCardContext_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BoardSession board })
        {
            DeleteBoard(board);
        }
    }

    private void ClearBoardButton_Click(object sender, RoutedEventArgs e) => ClearActiveBoard();
    private void UndoMenuItem_Click(object sender, RoutedEventArgs e) => UndoLastAction();
    private void RedoMenuItem_Click(object sender, RoutedEventArgs e) => RedoLastAction();
    private async void PasteMenuItem_Click(object sender, RoutedEventArgs e) => await PasteFromClipboardAsync();
    private void CopySelectedMenuItem_Click(object sender, RoutedEventArgs e) => CopySelectedImageToClipboard();
    private void FlipSelectedMenuItem_Click(object sender, RoutedEventArgs e) => FlipSelectedImage();
    private void DeleteSelectedMenuItem_Click(object sender, RoutedEventArgs e) => DeleteSelectedImage();
    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => MinimizeToTray();
    private void MaximizeButton_Click(object sender, RoutedEventArgs e) => ToggleMaximizeRestore();
    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void CopyItemContext_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CanvasImageItem item })
        {
            SelectCanvasItem(item);
            CopySelectedImageToClipboard();
        }
    }

    private void EnsureItemSelectedForContext(CanvasImageItem item, bool bringToFront = false)
    {
        if (!_selectedItems.Contains(item))
        {
            SelectCanvasItem(item, bringToFront);
        }
        else
        {
            _selectedItem = item;
        }
    }

    private void FlipItemContext_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CanvasImageItem item })
        {
            EnsureItemSelectedForContext(item);
            FlipSelectedImage();
        }
    }

    private void RotateLeftContext_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CanvasImageItem item })
        {
            EnsureItemSelectedForContext(item);
            RotateSelectedImages(-90.0);
        }
    }

    private void RotateRightContext_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CanvasImageItem item })
        {
            EnsureItemSelectedForContext(item);
            RotateSelectedImages(90.0);
        }
    }

    private void ResetRotationContext_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CanvasImageItem item })
        {
            EnsureItemSelectedForContext(item);
            RotateSelectedImages(0.0, resetToZero: true);
        }
    }

    private void BringToFrontContext_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CanvasImageItem item })
        {
            SelectCanvasItem(item, bringToFront: true);
            SaveWorkspace();
        }
    }

    private void DeleteItemContext_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CanvasImageItem item })
        {
            EnsureItemSelectedForContext(item, bringToFront: false);
            DeleteSelectedImage();
        }
    }

    private static string NewBoardId() => $"board-{Guid.NewGuid().ToString("N")[..8]}";

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        _toastTimer.Stop();
        _ctrlEyedropperDelayTimer.Stop();
        _saveDebounceTimer.Stop();
        _viewportDecodeTimer.Stop();
        SaveWorkspace(immediate: true);

        foreach (BoardSession board in _boards)
        {
            foreach (CanvasImageItem item in board.Items)
            {
                item.DisplayBitmap = null;
            }
        }

        _activeItems.Clear();
        _store.SweepUnusedCacheFiles(_boards);

        if (_hwnd != IntPtr.Zero)
        {
            Win32Helper.UnregisterGhostHotkey(_hwnd, GhostHotkeyId);
        }

        _lockBadge?.Close();
        _lockBadge = null;
        _hwndSource?.RemoveHook(WndProcHook);
        _tray.Dispose();
    }
}
