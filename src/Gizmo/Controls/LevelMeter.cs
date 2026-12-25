using System.Windows;
using System.Windows.Media;

namespace Gizmo.Controls;

/// <summary>A column of lights showing how loud something is.</summary>
public sealed class LevelMeter : FrameworkElement
{
    private const int Lights = 22;
    private double _shown;
    private int _lit = -1;

    public static readonly DependencyProperty ColorProperty = DependencyProperty.Register(nameof(Color), typeof(Brush), typeof(LevelMeter), new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty OffProperty = DependencyProperty.Register(nameof(Off), typeof(Brush), typeof(LevelMeter), new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty HotProperty = DependencyProperty.Register(nameof(Hot), typeof(Brush), typeof(LevelMeter), new FrameworkPropertyMetadata(Brushes.Red, FrameworkPropertyMetadataOptions.AffectsRender));
    public Brush Color { get => (Brush)GetValue(ColorProperty); set => SetValue(ColorProperty, value); }
    public Brush Off { get => (Brush)GetValue(OffProperty); set => SetValue(OffProperty, value); }
    public Brush Hot { get => (Brush)GetValue(HotProperty); set => SetValue(HotProperty, value); }

    /// <summary>Feed the newest peak, about 30 times per second.</summary>
    public void Push(float peak)
    {
        double level = peak <= 0.0001 ? 0 : Math.Clamp((20 * Math.Log10(peak) + 54) / 54, 0, 1); // the lights span 54 dB
        _shown = level > _shown ? level : Math.Max(level, _shown - 0.035);
        int lit = (int)Math.Round(_shown * Lights);
        if (lit == _lit) return;
        _lit = lit;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double step = ActualHeight / Lights;
        for (int i = 0; i < Lights; i++)
        {
            var brush = i < _lit ? (i >= Lights - 2 ? Hot : Color) : Off;
            dc.DrawRoundedRectangle(brush, null, new Rect(0, ActualHeight - (i + 1) * step + 1.5, ActualWidth, Math.Max(1, step - 3)), 1.5, 1.5);
        }
    }
}
