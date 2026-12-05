using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Raga.Controls;

public sealed class MarqueeTextBlock : ContentControl
{
    private readonly Canvas _canvas;
    private readonly TextBlock _textBlock;
    private readonly TranslateTransform _transform;

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text),
        typeof(string),
        typeof(MarqueeTextBlock),
        new PropertyMetadata(string.Empty, OnTextChanged));

    public MarqueeTextBlock()
    {
        ClipToBounds = true;

        _transform = new TranslateTransform();
        _textBlock = new TextBlock
        {
            RenderTransform = _transform,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center
        };

        _canvas = new Canvas
        {
            ClipToBounds = true
        };
        _canvas.Children.Add(_textBlock);
        Content = _canvas;

        SizeChanged += (_, _) => UpdateMarquee();
        _textBlock.SizeChanged += (_, _) => UpdateMarquee();
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is MarqueeTextBlock control)
        {
            control._textBlock.Text = e.NewValue as string ?? string.Empty;
            control.UpdateMarquee();
        }
    }

    private void UpdateMarquee()
    {
        _transform.BeginAnimation(TranslateTransform.XProperty, null);
        _transform.X = 0;

        if (_textBlock.ActualHeight > 0)
        {
            _canvas.Height = _textBlock.ActualHeight;
        }

        double containerWidth = ActualWidth;
        double textWidth = _textBlock.ActualWidth;
        if (containerWidth <= 0 || textWidth <= containerWidth + 2)
        {
            return;
        }

        double overflow = textWidth - containerWidth;
        double durationSeconds = Math.Clamp(overflow / 28.0, 2.5, 14.0);

        var animation = new DoubleAnimation
        {
            From = 0,
            To = -overflow,
            Duration = TimeSpan.FromSeconds(durationSeconds),
            BeginTime = TimeSpan.FromSeconds(1.2),
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever
        };

        _transform.BeginAnimation(TranslateTransform.XProperty, animation);
    }
}
