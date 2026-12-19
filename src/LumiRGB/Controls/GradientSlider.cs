using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace LumiRGB.Controls;

/// <summary>
/// Minimal slider with a gradient track - used for the hue / saturation / value pickers.
/// Value ranges 0..1; position follows the pointer while dragging.
/// </summary>
public class GradientSlider : Control
{
    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(nameof(Value), typeof(double), typeof(GradientSlider),
            new PropertyMetadata(0.0, OnValueChanged));

    public static readonly DependencyProperty TrackBrushProperty =
        DependencyProperty.Register(nameof(TrackBrush), typeof(Brush), typeof(GradientSlider),
            new PropertyMetadata(Brushes.Red));

    public static readonly DependencyProperty OrientationProperty =
        DependencyProperty.Register(nameof(Orientation), typeof(Orientation), typeof(GradientSlider),
            new PropertyMetadata(Orientation.Horizontal));

    public static readonly DependencyProperty LabelProperty =
        DependencyProperty.Register(nameof(Label), typeof(string), typeof(GradientSlider),
            new PropertyMetadata(""));

    private Border? _track;
    private FrameworkElement? _thumb;

    public GradientSlider()
    {
        Focusable = false;
    }

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public Brush TrackBrush
    {
        get => (Brush)GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    public Orientation Orientation
    {
        get => (Orientation)GetValue(OrientationProperty);
        set => SetValue(OrientationProperty, value);
    }

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public event EventHandler<double>? ValueChanged;

    private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is GradientSlider s)
        {
            s.UpdateThumb();
            s.ValueChanged?.Invoke(s, (double)e.NewValue);
        }
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _track = GetTemplateChild("PART_Track") as Border;
        _thumb = GetTemplateChild("PART_Thumb") as FrameworkElement;
        UpdateThumb();
    }

    private void UpdateThumb()
    {
        if (_thumb == null) return;
        if (Orientation == Orientation.Horizontal)
        {
            double w = ActualWidth;
            if (w <= 0) return;
            double x = Value * (w - _thumb.Width);
            _thumb.Margin = new Thickness(x, 0, 0, 0);
        }
        else
        {
            double h = ActualHeight;
            if (h <= 0) return;
            double y = Value * (h - _thumb.Height);
            _thumb.Margin = new Thickness(0, y, 0, 0);
        }
    }

    protected override Size MeasureOverride(Size constraint)
    {
        var size = base.MeasureOverride(constraint);
        if (Orientation == Orientation.Horizontal)
        {
            if (size.Width < 120) size.Width = Math.Max(size.Width, 120);
            size.Height = Math.Max(size.Height, 22);
        }
        else
        {
            size.Width = Math.Max(size.Width, 22);
            size.Height = Math.Max(size.Height, 140);
        }
        return size;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        UpdateThumb();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        CaptureMouse();
        ApplyFromPointer(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (IsMouseCaptured) ApplyFromPointer(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        ReleaseMouseCapture();
    }

    private void ApplyFromPointer(MouseEventArgs e)
    {
        var pos = e.GetPosition(this);
        double v;
        if (Orientation == Orientation.Horizontal)
        {
            double usable = ActualWidth - 16; // thumb width
            v = usable <= 0 ? 0 : (pos.X - 8) / usable;
        }
        else
        {
            double usable = ActualHeight - 16;
            v = usable <= 0 ? 0 : (pos.Y - 8) / usable;
        }
        Value = Math.Clamp(v, 0, 1);
    }
}