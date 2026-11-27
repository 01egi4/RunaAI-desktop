using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace RunaAI.Desktop.Controls;

/// <summary>Bar waveform that doubles as a seek bar: click or drag to choose a position.</summary>
public sealed class WaveformControl : FrameworkElement
{
    public static readonly DependencyProperty LevelsProperty = DependencyProperty.Register(
        nameof(Levels), typeof(float[]), typeof(WaveformControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(WaveformControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PlayedBrushProperty = DependencyProperty.Register(
        nameof(PlayedBrush), typeof(Brush), typeof(WaveformControl),
        new FrameworkPropertyMetadata(Brushes.Firebrick, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty RemainingBrushProperty = DependencyProperty.Register(
        nameof(RemainingBrush), typeof(Brush), typeof(WaveformControl),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SeekCommandProperty = DependencyProperty.Register(
        nameof(SeekCommand), typeof(ICommand), typeof(WaveformControl));

    private const int FallbackBars = 80;
    private bool _dragging;
    private double? _dragFraction;

    public WaveformControl()
    {
        Cursor = Cursors.Hand;
        Focusable = true;
        FocusVisualStyle = null;
    }

    public float[]? Levels { get => (float[]?)GetValue(LevelsProperty); set => SetValue(LevelsProperty, value); }
    public double Progress { get => (double)GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }
    public Brush PlayedBrush { get => (Brush)GetValue(PlayedBrushProperty); set => SetValue(PlayedBrushProperty, value); }
    public Brush RemainingBrush { get => (Brush)GetValue(RemainingBrushProperty); set => SetValue(RemainingBrushProperty, value); }

    /// <summary>Executed with the chosen position as a double in 0..1.</summary>
    public ICommand? SeekCommand { get => (ICommand?)GetValue(SeekCommandProperty); set => SetValue(SeekCommandProperty, value); }

    protected override void OnRender(DrawingContext context)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 0 || height <= 0) return;
        context.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height));

        var levels = Levels;
        var bars = levels is { Length: > 0 } ? levels.Length : FallbackBars;
        var slot = width / bars;
        var barWidth = Math.Max(1.5, slot * 0.6);
        var progress = Math.Clamp(_dragFraction ?? Progress, 0, 1);
        var middle = height / 2;

        for (var bar = 0; bar < bars; bar++)
        {
            var level = levels is { Length: > 0 } ? Math.Clamp(levels[bar], 0f, 1f) : 0f;
            var barHeight = Math.Max(3, level * (height - 4));
            var x = bar * slot + (slot - barWidth) / 2;
            var played = (bar + 0.5) / bars <= progress;
            context.DrawRoundedRectangle(
                played ? PlayedBrush : RemainingBrush, null,
                new Rect(x, middle - barHeight / 2, barWidth, barHeight), barWidth / 2, barWidth / 2);
        }

        var thumbX = Math.Clamp(progress * width, 1.5, width - 1.5);
        context.DrawRectangle(PlayedBrush, null, new Rect(thumbX - 1.5, 0, 3, height));
    }

    private double FractionAt(Point point) => ActualWidth <= 0 ? 0 : Math.Clamp(point.X / ActualWidth, 0, 1);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        _dragging = CaptureMouse();
        _dragFraction = FractionAt(e.GetPosition(this));
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging) return;
        _dragFraction = FractionAt(e.GetPosition(this));
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_dragging) return;
        var fraction = FractionAt(e.GetPosition(this));
        _dragging = false;
        _dragFraction = null;
        ReleaseMouseCapture();
        Seek(fraction);
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (!_dragging) return;
        _dragging = false;
        _dragFraction = null;
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var step = e.Key switch { Key.Left => -0.02, Key.Right => 0.02, _ => 0 };
        if (step == 0) return;
        Seek(Math.Clamp(Progress + step, 0, 1));
        e.Handled = true;
    }

    private void Seek(double fraction)
    {
        if (SeekCommand?.CanExecute(fraction) == true) SeekCommand.Execute(fraction);
        InvalidateVisual();
    }
}
