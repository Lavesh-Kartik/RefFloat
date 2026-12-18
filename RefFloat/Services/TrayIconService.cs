using System.Windows;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace RefFloat.Services;

public sealed class TrayIconService : IDisposable
{
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ContextMenuStrip _menu;
    private readonly Forms.ToolStripMenuItem _lockItem;
    private readonly Drawing.Icon _appIcon;
    private bool _disposed;

    public TrayIconService(Action onRestore, Action onToggleLock, Action onExit)
    {
        _appIcon = LoadAppIcon();
        _menu = new Forms.ContextMenuStrip();

        var showItem = new Forms.ToolStripMenuItem("Show RefFloat");
        showItem.Click += (_, _) => onRestore();

        _lockItem = new Forms.ToolStripMenuItem("Toggle Lock (Ctrl+Alt+T)");
        _lockItem.Click += (_, _) => onToggleLock();

        var exitItem = new Forms.ToolStripMenuItem("Exit");
        exitItem.Click += (_, _) => onExit();

        _menu.Items.Add(showItem);
        _menu.Items.Add(_lockItem);
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add(exitItem);

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = _appIcon,
            Text = "RefFloat",
            ContextMenuStrip = _menu,
            Visible = false
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
            {
                onRestore();
            }
        };
        _notifyIcon.DoubleClick += (_, _) => onRestore();
    }

    public void ShowInTray()
    {
        if (!_disposed)
        {
            _notifyIcon.Visible = true;
        }
    }

    public void HideFromTray()
    {
        if (!_disposed)
        {
            _notifyIcon.Visible = false;
        }
    }

    public void UpdateLockLabel(string hotkeyLabel)
    {
        if (!_disposed)
        {
            _lockItem.Text = $"Toggle Lock ({hotkeyLabel})";
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _appIcon.Dispose();
    }

    private static Drawing.Icon LoadAppIcon()
    {
        try
        {
            var streamInfo = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/reffloat.ico"));
            if (streamInfo is not null)
            {
                using var stream = streamInfo.Stream;
                return new Drawing.Icon(stream);
            }
        }
        catch
        {
            // Fallback to default application icon
        }

        return (Drawing.Icon)Drawing.SystemIcons.Application.Clone();
    }
}
