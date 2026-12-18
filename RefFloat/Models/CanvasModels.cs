using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;

namespace RefFloat.Models;

public sealed class CanvasImageItem : INotifyPropertyChanged
{
    private double _x;
    private double _y;
    private double _displayWidth;
    private double _displayHeight;
    private bool _isFlipped;
    private double _rotation;
    private int _zIndex;
    private bool _isSelected;
    private BitmapSource? _displayBitmap;

    public CanvasImageItem(
        string id,
        string imagePath,
        string thumbPath,
        string displayName,
        int pixelWidth,
        int pixelHeight,
        double x,
        double y,
        double displayWidth,
        double displayHeight,
        bool isFlipped,
        int zIndex,
        BitmapSource? displayBitmap = null,
        double rotation = 0.0)
    {
        Id = id;
        ImagePath = imagePath;
        ThumbPath = thumbPath;
        DisplayName = displayName;
        PixelWidth = pixelWidth;
        PixelHeight = pixelHeight;
        _x = x;
        _y = y;
        _displayWidth = displayWidth;
        _displayHeight = displayHeight;
        _isFlipped = isFlipped;
        _rotation = NormalizeAngle(rotation);
        _zIndex = zIndex;
        _displayBitmap = displayBitmap;
    }

    public string Id { get; }
    public string ImagePath { get; }
    public string ThumbPath { get; }
    public string DisplayName { get; }
    public int PixelWidth { get; }
    public int PixelHeight { get; }

    public double AspectRatio => PixelHeight > 0 ? (double)PixelWidth / PixelHeight : 1.0;

    public double X
    {
        get => _x;
        set => SetField(ref _x, value);
    }

    public double Y
    {
        get => _y;
        set => SetField(ref _y, value);
    }

    public double DisplayWidth
    {
        get => _displayWidth;
        set => SetField(ref _displayWidth, value);
    }

    public double DisplayHeight
    {
        get => _displayHeight;
        set => SetField(ref _displayHeight, value);
    }

    public bool IsFlipped
    {
        get => _isFlipped;
        set
        {
            if (SetField(ref _isFlipped, value))
            {
                OnPropertyChanged(nameof(FlipScaleX));
            }
        }
    }

    public double FlipScaleX => _isFlipped ? -1.0 : 1.0;

    public double Rotation
    {
        get => _rotation;
        set => SetField(ref _rotation, NormalizeAngle(value));
    }

    public static double NormalizeAngle(double degrees)
    {
        double normalized = ((degrees % 360.0) + 360.0) % 360.0;
        return Math.Abs(normalized - 360.0) < 0.0001 || Math.Abs(normalized) < 0.0001 ? 0.0 : normalized;
    }

    public int ZIndex
    {
        get => _zIndex;
        set => SetField(ref _zIndex, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetField(ref _isSelected, value);
    }

    public BitmapSource? DisplayBitmap
    {
        get => _displayBitmap;
        set => SetField(ref _displayBitmap, value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class BoardSession : INotifyPropertyChanged
{
    private string _name;
    private BitmapSource? _coverThumbnail;
    private int _itemCount;
    private bool _isSelected;

    public BoardSession(
        string id,
        string name,
        double cameraX = 0,
        double cameraY = 0,
        double cameraZoom = 1.0,
        bool hasCameraPosition = false,
        List<CanvasImageItem>? items = null)
    {
        Id = id;
        _name = name;
        CameraX = cameraX;
        CameraY = cameraY;
        CameraZoom = cameraZoom;
        HasCameraPosition = hasCameraPosition;
        Items = items ?? new List<CanvasImageItem>();
        _itemCount = Items.Count;
    }

    public string Id { get; }

    public string Name
    {
        get => _name;
        set
        {
            if (_name != value)
            {
                _name = value;
                OnPropertyChanged();
            }
        }
    }

    public double CameraX { get; set; }
    public double CameraY { get; set; }
    public double CameraZoom { get; set; }
    public bool HasCameraPosition { get; set; }
    public List<CanvasImageItem> Items { get; }

    public BitmapSource? CoverThumbnail
    {
        get => _coverThumbnail;
        private set
        {
            if (!ReferenceEquals(_coverThumbnail, value))
            {
                _coverThumbnail = value;
                OnPropertyChanged();
            }
        }
    }

    public int ItemCount
    {
        get => _itemCount;
        private set
        {
            if (_itemCount != value)
            {
                _itemCount = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasItems));
            }
        }
    }

    public bool HasItems => _itemCount > 0;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                OnPropertyChanged();
            }
        }
    }

    public void RefreshSummary(Func<string, BitmapSource?> loadThumb)
    {
        ItemCount = Items.Count;
        if (Items.Count == 0)
        {
            CoverThumbnail = null;
            return;
        }

        try
        {
            CoverThumbnail = loadThumb(Items[0].ThumbPath);
        }
        catch
        {
            CoverThumbnail = null;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
