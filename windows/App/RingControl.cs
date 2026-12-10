using System.Windows;
using System.Windows.Media;

namespace MoeOchistka;

/// <summary>Кольцо занятой памяти (дизайн «Кольцо»).</summary>
public sealed class RingControl : FrameworkElement
{
    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(RingControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        const double w = 22;
        double size = Math.Min(ActualWidth, ActualHeight);
        double r = (size - w) / 2;
        if (r <= 0) return;
        double cx = ActualWidth / 2, cy = ActualHeight / 2;
        var track = new Pen(new SolidColorBrush(Color.FromRgb(0xDC, 0xE5, 0xF3)), w);
        dc.DrawEllipse(null, track, new Point(cx, cy), r, r);
        double p = Math.Clamp(Progress, 0, 0.9999);
        if (p <= 0.001) return;
        double ang = 2 * Math.PI * p;
        var start = new Point(cx, cy - r);
        var end = new Point(cx + r * Math.Sin(ang), cy - r * Math.Cos(ang));
        var fig = new PathFigure(start, new[] { new ArcSegment(end, new Size(r, r), 0, p > 0.5, SweepDirection.Clockwise, true) }, false);
        var pen = new Pen(new SolidColorBrush(Color.FromRgb(0x1F, 0x6F, 0xEB)), w)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        };
        dc.DrawGeometry(null, pen, new PathGeometry(new[] { fig }));
    }
}
