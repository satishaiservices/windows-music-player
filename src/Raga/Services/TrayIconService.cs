using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace Raga.Services;

public sealed class TrayIconService : IDisposable
{
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ContextMenuStrip _contextMenu;
    private readonly Forms.ToolStripMenuItem _playPauseItem;
    private readonly Icon _trayIcon;
    private readonly IntPtr _iconHandle;
    private bool _disposed;

    public TrayIconService()
    {
        (_trayIcon, _iconHandle) = CreateRagaIcon();

        _contextMenu = new Forms.ContextMenuStrip();

        var openItem = new Forms.ToolStripMenuItem("Open Raga");
        openItem.Font = new Font(openItem.Font, FontStyle.Bold);
        openItem.Click += (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty);

        _playPauseItem = new Forms.ToolStripMenuItem("Play");
        _playPauseItem.Click += (_, _) => PlayPauseRequested?.Invoke(this, EventArgs.Empty);

        var nextItem = new Forms.ToolStripMenuItem("Next");
        nextItem.Click += (_, _) => NextRequested?.Invoke(this, EventArgs.Empty);

        var prevItem = new Forms.ToolStripMenuItem("Previous");
        prevItem.Click += (_, _) => PreviousRequested?.Invoke(this, EventArgs.Empty);

        var exitItem = new Forms.ToolStripMenuItem("Exit");
        exitItem.Click += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);

        _contextMenu.Items.Add(openItem);
        _contextMenu.Items.Add(new Forms.ToolStripSeparator());
        _contextMenu.Items.Add(_playPauseItem);
        _contextMenu.Items.Add(prevItem);
        _contextMenu.Items.Add(nextItem);
        _contextMenu.Items.Add(new Forms.ToolStripSeparator());
        _contextMenu.Items.Add(exitItem);

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = _trayIcon,
            Text = "Raga — Offline Music Player",
            ContextMenuStrip = _contextMenu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty);
    }

    public event EventHandler? OpenRequested;
    public event EventHandler? PlayPauseRequested;
    public event EventHandler? NextRequested;
    public event EventHandler? PreviousRequested;
    public event EventHandler? ExitRequested;

    public void UpdatePlaybackState(bool isPlaying, string? nowPlayingTitle)
    {
        if (_disposed)
        {
            return;
        }

        _playPauseItem.Text = isPlaying ? "Pause" : "Play";

        string tooltip = string.IsNullOrWhiteSpace(nowPlayingTitle)
            ? "Raga — Offline Music Player"
            : $"Raga — {nowPlayingTitle}";

        // NotifyIcon.Text is limited to 63 characters on Windows.
        _notifyIcon.Text = tooltip.Length > 63 ? tooltip[..63] : tooltip;
    }

    private static (Icon Icon, IntPtr Handle) CreateRagaIcon()
    {
        using var bitmap = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using var bgBrush = new SolidBrush(Color.FromArgb(255, 0, 120, 212));
            g.FillEllipse(bgBrush, 1, 1, 30, 30);

            using var noteBrush = new SolidBrush(Color.White);
            using var stemPen = new Pen(Color.White, 2.5f);
            g.FillEllipse(noteBrush, 8, 18, 7, 6);
            g.FillEllipse(noteBrush, 17, 16, 7, 6);
            g.DrawLine(stemPen, 14, 21, 14, 9);
            g.DrawLine(stemPen, 23, 19, 23, 7);
            g.DrawLine(stemPen, 14, 9, 23, 7);
        }

        IntPtr hIcon = bitmap.GetHicon();
        Icon icon = Icon.FromHandle(hIcon);
        return (icon, hIcon);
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
        _contextMenu.Dispose();
        _trayIcon.Dispose();

        if (_iconHandle != IntPtr.Zero)
        {
            DestroyIcon(_iconHandle);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
