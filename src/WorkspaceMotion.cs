using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace PCClear;

internal static class WorkspaceMotion
{
    internal static bool Enabled => SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

    internal static DoubleAnimationUsingKeyFrames Between(double from, double to, int milliseconds, bool moving = false) =>
        new()
        {
            FillBehavior = FillBehavior.Stop,
            KeyFrames =
            {
                new LinearDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)),
                new SplineDoubleKeyFrame(to, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(milliseconds)),
                    moving ? new KeySpline(.77, 0, .175, 1) : new KeySpline(.23, 1, .32, 1))
            }
        };
}

public sealed class StorageMeter : FrameworkElement
{
    private static readonly Brush Track = MakeBrush(0x535353);
    private static readonly Brush Used = MakeBrush(0xD9D9D9);

    public static readonly DependencyProperty FractionProperty = DependencyProperty.Register(
        nameof(Fraction), typeof(double), typeof(StorageMeter),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public bool Circular { get; set; }

    public double Fraction
    {
        get => (double)GetValue(FractionProperty);
        set => SetValue(FractionProperty, value);
    }

    internal void SetUsage(double usage)
    {
        if ((double)GetAnimationBaseValue(FractionProperty) == usage) return;
        double from = Fraction;
        Fraction = usage;
        BeginAnimation(FractionProperty, WorkspaceMotion.Enabled
            ? WorkspaceMotion.Between(from, usage, 250) : null);
    }

    protected override void OnRender(DrawingContext context)
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        int segments = Math.Clamp((int)(ActualWidth / 8), 1, 52);
        double pitch = ActualWidth / segments;
        double width = Math.Max(1, pitch - 3);
        double used = Math.Clamp(Fraction, 0, 1) * segments;
        var track = SystemParameters.HighContrast ? SystemColors.GrayTextBrush : Track;
        var highlight = SystemParameters.HighContrast ? SystemColors.HighlightBrush : Used;
        if (Circular)
        {
            DrawDial(context, track, highlight);
            return;
        }
        for (int i = 0; i < segments; i++)
        {
            var segment = new Rect(i * pitch, 0, width, ActualHeight);
            context.DrawRoundedRectangle(track, null, segment, 2, 2);
            double visible = Math.Clamp(used - i, 0, 1);
            if (visible > 0)
                context.DrawRoundedRectangle(highlight, null, new Rect(segment.X, 0, width * visible, ActualHeight), 2, 2);
        }
    }

    private void DrawDial(DrawingContext context, Brush track, Brush highlight)
    {
        const int steps = 64;
        double radius = Math.Min(ActualWidth, ActualHeight) * .5 - 2;
        if (radius < 1) return;
        double thickness = radius * .048;
        var empty = new Pen(track, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var filled = new Pen(highlight, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        for (int i = 0; i < steps; i++)
        {
            double angle = Math.Tau * i / steps;
            var direction = new Vector(Math.Sin(angle), -Math.Cos(angle));
            context.DrawLine(i < Math.Round(steps * Fraction) ? filled : empty,
                center + direction * radius * .79, center + direction * radius);
        }
    }

    private static Brush MakeBrush(int rgb)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }
}
