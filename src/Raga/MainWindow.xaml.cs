using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Raga.Services;
using Raga.ViewModels;

namespace Raga;

public partial class MainWindow : Window
{
    private const int LongPressThresholdMs = 400;
    private const int ScrubRepeatIntervalMs = 300;
    private const long ScrubStepMs = 5000;

    private readonly MainViewModel _viewModel;
    private readonly DispatcherTimer _holdThresholdTimer;
    private readonly DispatcherTimer _scrubRepeatTimer;

    private Button? _heldButton;
    private int _scrubDirection; // -1 = rewind, +1 = fast-forward
    private bool _isLongPressActive;
    private bool _isExiting;

    public MainWindow(MainViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        DataContext = _viewModel;

        _holdThresholdTimer = new DispatcherTimer(DispatcherPriority.Normal)
        {
            Interval = TimeSpan.FromMilliseconds(LongPressThresholdMs)
        };
        _holdThresholdTimer.Tick += OnHoldThresholdElapsed;

        _scrubRepeatTimer = new DispatcherTimer(DispatcherPriority.Normal)
        {
            Interval = TimeSpan.FromMilliseconds(ScrubRepeatIntervalMs)
        };
        _scrubRepeatTimer.Tick += OnScrubRepeatTick;
    }

    public void RestoreFromTray()
    {
        ShowInTaskbar = true;
        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        SingleInstanceManager.BringWindowToForeground(hwnd);
    }

    public void RequestApplicationExit()
    {
        _isExiting = true;
        Close();
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);

        // Minimize (_) hides Raga to the Windows System Tray while audio continues playing.
        if (WindowState == WindowState.Minimized && !_isExiting)
        {
            ShowInTaskbar = false;
            Hide();
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _isExiting = true;
        CancelHoldScrub();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        Application.Current?.Shutdown();
    }

    private void AboutButton_Click(object sender, RoutedEventArgs e)
    {
        var about = new AboutWindow
        {
            Owner = this
        };
        about.ShowDialog();
    }

    private void AlphabetLetter_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string letter })
        {
            JumpToAlphabetLetter(letter);
        }
    }

    private void AlphabetLetter_MouseEnter(object sender, MouseEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && sender is FrameworkElement { Tag: string letter })
        {
            JumpToAlphabetLetter(letter);
        }
    }

    private void JumpToAlphabetLetter(string letter)
    {
        (int index, TrackViewModel? track) = _viewModel.FindJumpTargetForAlphabetKey(letter);
        if (index < 0 || track is null)
        {
            return;
        }

        ScrollViewer? scrollViewer = FindVisualChild<ScrollViewer>(TracksListView);
        if (scrollViewer is not null)
        {
            scrollViewer.ScrollToVerticalOffset(index);
        }
        else
        {
            TracksListView.ScrollIntoView(track);
        }

        TracksListView.SelectedItem = track;
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typed)
            {
                return typed;
            }

            T? nested = FindVisualChild<T>(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private void TracksListView_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (TracksListView.SelectedItem is TrackViewModel track &&
            _viewModel.PlayTrackCommand.CanExecute(track))
        {
            _viewModel.PlayTrackCommand.Execute(track);
        }
    }

    private void SeekSlider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _viewModel.BeginSeek();
    }

    private void SeekSlider_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _viewModel.CommitSeek(SeekSlider.Value);
    }

    private void PrevButton_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        BeginButtonHold(PrevButton, direction: -1);
    }

    private void NextButton_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        BeginButtonHold(NextButton, direction: 1);
    }

    private void PrevButton_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        EndButtonHold(PrevButton, () => _viewModel.PlayPreviousTrack());
    }

    private void NextButton_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        EndButtonHold(NextButton, () => _viewModel.PlayNextTrack(isAutoAdvance: false));
    }

    private void ScrubButton_LostMouseCapture(object sender, MouseEventArgs e)
    {
        CancelHoldScrub();
    }

    private void PrevButton_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space)
        {
            e.Handled = true;
            _viewModel.PlayPreviousTrack();
        }
    }

    private void NextButton_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space)
        {
            e.Handled = true;
            _viewModel.PlayNextTrack(isAutoAdvance: false);
        }
    }

    private void BeginButtonHold(Button button, int direction)
    {
        CancelHoldScrub();
        _heldButton = button;
        _scrubDirection = direction;
        _isLongPressActive = false;
        button.CaptureMouse();
        _holdThresholdTimer.Start();
    }

    private void EndButtonHold(Button button, Action singleClickAction)
    {
        bool wasLongPress = _isLongPressActive;
        bool wasThisButton = ReferenceEquals(_heldButton, button);
        CancelHoldScrub();

        if (wasThisButton && !wasLongPress)
        {
            singleClickAction();
        }
    }

    private void OnHoldThresholdElapsed(object? sender, EventArgs e)
    {
        _holdThresholdTimer.Stop();
        _isLongPressActive = true;
        _viewModel.ScrubRelativeMs(_scrubDirection * ScrubStepMs);
        _scrubRepeatTimer.Start();
    }

    private void OnScrubRepeatTick(object? sender, EventArgs e)
    {
        if (!_isLongPressActive)
        {
            return;
        }

        _viewModel.ScrubRelativeMs(_scrubDirection * ScrubStepMs);
    }

    private void CancelHoldScrub()
    {
        _holdThresholdTimer.Stop();
        _scrubRepeatTimer.Stop();
        _isLongPressActive = false;

        if (_heldButton is not null)
        {
            if (_heldButton.IsMouseCaptured)
            {
                _heldButton.ReleaseMouseCapture();
            }
            _heldButton = null;
        }
    }
}
