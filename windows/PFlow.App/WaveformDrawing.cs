using System.Windows.Media.Effects;

namespace PFlow.Windows;

/// The one routine that draws the recording waveform (W1), with the Mac's formulas from PFlow.Core Waveform: the
/// capsule draws live levels with it (WaveView) and the Settings Appearance picker its sample levels (WaveformPreview).
internal static class WaveformDrawing
{
    static readonly Pen waveStroke = Frozen(new Pen(new SolidColorBrush(Color.FromArgb((byte)Math.Round(255 * Waveform.WaveStrokeOpacity), 0, 0, 0)), Waveform.WaveStrokeWidth));

    /// The Mac's shadow under both styles: black at 25%, blur radius 1.5, 1 down. SwiftUI's radius is about one standard
    /// deviation of the blur and WPF's BlurRadius about three, so 1.5 becomes 4.5.
    internal static DropShadowEffect Shadow() => new() { Color = Colors.Black, Opacity = Waveform.ShadowOpacity, BlurRadius = Waveform.ShadowRadius * 3, ShadowDepth = Waveform.ShadowOffsetY, Direction = 270 };

    /// `levels` as shown (Waveform.Fit for the capsule; the picker's samples as they are) in a `width` x `height` box at
    /// the element's origin, in `ink` (the palette, mapped to the box): "lines" as rounded bars, anything else as Wave.
    internal static void Draw(DrawingContext dc, string style, IReadOnlyList<double> levels, double width, double height, Brush ink)
    {
        var emphasized = Waveform.Emphasized(levels);
        if (style == "lines") {
            foreach (var bar in Waveform.Bars(emphasized, width, height)) dc.DrawRoundedRectangle(ink, null, new Rect(bar.X, bar.Y, bar.Width, bar.Height), bar.Radius, bar.Radius);
            return;
        }
        var outline = Waveform.Outline(emphasized, width, height);
        var shape = new StreamGeometry();
        using (var path = shape.Open()) {
            path.BeginFigure(At(outline.Start), true, true);
            foreach (var step in outline.Steps) {
                if (step.Control is { } control) path.QuadraticBezierTo(At(control), At(step.End), true, false);
                else path.LineTo(At(step.End), true, false);
            }
        }
        shape.Freeze();
        dc.DrawGeometry(ink, waveStroke, shape);
    }

    /// The processing sweep at `angle` (Waveform.SweepAngle) across a `width` x `height` box.
    internal static void Sweep(DrawingContext dc, double width, double height, double angle, Brush ink)
    {
        double length = width * Waveform.SweepLength, x = Waveform.SweepStart(width, angle), y = height / 2;
        dc.DrawLine(new Pen(ink, Waveform.SweepThickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, new Point(x, y), new Point(x + length, y));
    }

    static Point At(WavePoint point) => new(point.X, point.Y);
    static Pen Frozen(Pen pen) { pen.Freeze(); return pen; }
}
