using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using FleaTrackr.Core.Pricing;

namespace FleaTrackr.App.Controls;

/// <summary>
/// Net-roubles-vs-list-price curve for the sweet-spot calculator, drawn like <see cref="Sparkline"/>
/// (no axes, scaled to fill). Shades the flat band, marks the peak with a vertical rule and dot, and
/// marks the user's considered price with a second dot. A dashed zero line appears when the curve
/// dips below zero (far past the peak the fee exceeds the price). Renders nothing with fewer than two
/// points.
/// </summary>
public sealed class NetCurveChart : Control
{
    /// <summary>Curve samples in ascending list-price order.</summary>
    public static readonly StyledProperty<IReadOnlyList<PricePoint>?> PointsProperty =
        AvaloniaProperty.Register<NetCurveChart, IReadOnlyList<PricePoint>?>(nameof(Points));

    /// <summary>List price of the peak, marked with a rule and dot.</summary>
    public static readonly StyledProperty<long?> PeakPriceProperty =
        AvaloniaProperty.Register<NetCurveChart, long?>(nameof(PeakPrice));

    /// <summary>List price the user is considering, marked with a dot.</summary>
    public static readonly StyledProperty<long?> MarkerPriceProperty =
        AvaloniaProperty.Register<NetCurveChart, long?>(nameof(MarkerPrice));

    /// <summary>Low edge of the flat band (net within 2% of the peak).</summary>
    public static readonly StyledProperty<long?> BandLowProperty =
        AvaloniaProperty.Register<NetCurveChart, long?>(nameof(BandLow));

    /// <summary>High edge of the flat band.</summary>
    public static readonly StyledProperty<long?> BandHighProperty =
        AvaloniaProperty.Register<NetCurveChart, long?>(nameof(BandHigh));

    public static readonly StyledProperty<IBrush> StrokeProperty =
        AvaloniaProperty.Register<NetCurveChart, IBrush>(nameof(Stroke), Brushes.SteelBlue);

    public static readonly StyledProperty<IBrush> PeakBrushProperty =
        AvaloniaProperty.Register<NetCurveChart, IBrush>(nameof(PeakBrush), Brushes.SeaGreen);

    public static readonly StyledProperty<IBrush> MarkerBrushProperty =
        AvaloniaProperty.Register<NetCurveChart, IBrush>(nameof(MarkerBrush), Brushes.DarkOrange);

    public static readonly StyledProperty<IBrush?> BandFillProperty =
        AvaloniaProperty.Register<NetCurveChart, IBrush?>(nameof(BandFill));

    static NetCurveChart()
    {
        AffectsRender<NetCurveChart>(PointsProperty, PeakPriceProperty, MarkerPriceProperty,
            BandLowProperty, BandHighProperty, StrokeProperty, PeakBrushProperty, MarkerBrushProperty,
            BandFillProperty);
    }

    public IReadOnlyList<PricePoint>? Points
    {
        get => GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    public long? PeakPrice
    {
        get => GetValue(PeakPriceProperty);
        set => SetValue(PeakPriceProperty, value);
    }

    public long? MarkerPrice
    {
        get => GetValue(MarkerPriceProperty);
        set => SetValue(MarkerPriceProperty, value);
    }

    public long? BandLow
    {
        get => GetValue(BandLowProperty);
        set => SetValue(BandLowProperty, value);
    }

    public long? BandHigh
    {
        get => GetValue(BandHighProperty);
        set => SetValue(BandHighProperty, value);
    }

    public IBrush Stroke
    {
        get => GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public IBrush PeakBrush
    {
        get => GetValue(PeakBrushProperty);
        set => SetValue(PeakBrushProperty, value);
    }

    public IBrush MarkerBrush
    {
        get => GetValue(MarkerBrushProperty);
        set => SetValue(MarkerBrushProperty, value);
    }

    public IBrush? BandFill
    {
        get => GetValue(BandFillProperty);
        set => SetValue(BandFillProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        IReadOnlyList<PricePoint>? points = Points;
        if (points is null || points.Count < 2) return;

        const double pad = 6;
        Rect bounds = Bounds;
        double width = bounds.Width - 2 * pad;
        double height = bounds.Height - 2 * pad;
        if (width <= 0 || height <= 0) return;

        double minX = points[0].ListPrice, maxX = points[^1].ListPrice;
        double minY = Math.Min(0, points.Min(p => p.Net)), maxY = points.Max(p => p.Net);
        if (maxX <= minX || maxY <= minY) return;

        double X(double price) => pad + width * (price - minX) / (maxX - minX);
        double Y(double net) => pad + height * (1 - (net - minY) / (maxY - minY));

        // Flat band: a soft vertical strip where net is within 2% of the peak.
        if (BandFill is { } bandFill && BandLow is { } bl && BandHigh is { } bh && bh > bl)
        {
            double x0 = Math.Clamp(X(bl), pad, pad + width), x1 = Math.Clamp(X(bh), pad, pad + width);
            context.FillRectangle(bandFill, new Rect(x0, pad, Math.Max(1, x1 - x0), height));
        }

        // Zero line, only when the curve goes negative.
        if (minY < 0)
        {
            var zeroPen = new Pen(Brushes.Gray, 1, dashStyle: DashStyle.Dash);
            context.DrawLine(zeroPen, new Point(pad, Y(0)), new Point(pad + width, Y(0)));
        }

        var geometry = new StreamGeometry();
        using (StreamGeometryContext ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(X(points[0].ListPrice), Y(points[0].Net)), isFilled: false);
            for (int i = 1; i < points.Count; i++)
                ctx.LineTo(new Point(X(points[i].ListPrice), Y(points[i].Net)));
            ctx.EndFigure(isClosed: false);
        }
        context.DrawGeometry(null, new Pen(Stroke, 2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), geometry);

        if (PeakPrice is { } peak && peak >= minX && peak <= maxX)
        {
            double px = X(peak);
            context.DrawLine(new Pen(PeakBrush, 1, dashStyle: DashStyle.Dot), new Point(px, pad), new Point(px, pad + height));
            context.DrawEllipse(PeakBrush, null, new Point(px, Y(NetAt(points, peak))), 4.5, 4.5);
        }

        if (MarkerPrice is { } marker && marker >= minX && marker <= maxX)
            context.DrawEllipse(MarkerBrush, null, new Point(X(marker), Y(NetAt(points, marker))), 4.5, 4.5);
    }

    /// <summary>Net at <paramref name="price"/>, linearly interpolated between the bracketing samples.</summary>
    private static double NetAt(IReadOnlyList<PricePoint> points, long price)
    {
        for (int i = 1; i < points.Count; i++)
        {
            PricePoint a = points[i - 1], b = points[i];
            if (price > b.ListPrice) continue;
            double span = b.ListPrice - a.ListPrice;
            double t = span <= 0 ? 0 : (price - a.ListPrice) / span;
            return a.Net + t * (b.Net - a.Net);
        }
        return points[^1].Net;
    }
}
