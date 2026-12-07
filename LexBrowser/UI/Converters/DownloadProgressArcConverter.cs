using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace LexBrowser.UI.Converters;

/// <summary>
/// Convierte un porcentaje (0-100) en una geometría de arco circular para indicadores de progreso de descarga.
/// </summary>
public sealed class DownloadProgressArcConverter : IValueConverter
{
    public double Size { get; set; } = 42.0;
    public double StrokeThickness { get; set; } = 3.0;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        double pct = value switch
        {
            int i => i,
            double d => d,
            float f => f,
            long l => l,
            _ => 0.0
        };

        return BuildArcGeometry(pct, Size, StrokeThickness);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;

    public static Geometry BuildArcGeometry(double percent, double size = 42.0, double strokeThickness = 3.0)
    {
        double clamped = Math.Clamp(percent, 0.0, 100.0);
        if (clamped <= 0.0)
            return Geometry.Empty;

        double half = size / 2.0;
        double radius = Math.Max(1.0, half - (strokeThickness / 2.0) - 0.5);
        var center = new Point(half, half);

        if (clamped >= 100.0)
        {
            var full = new EllipseGeometry(center, radius, radius);
            full.Freeze();
            return full;
        }

        double angleRad = (clamped / 100.0) * (2.0 * Math.PI);
        double startX = half;
        double startY = half - radius;

        // En sentido horario desde las 12 en punto (-90°)
        double endX = half + radius * Math.Sin(angleRad);
        double endY = half - radius * Math.Cos(angleRad);

        var startPoint = new Point(startX, startY);
        var endPoint = new Point(endX, endY);
        bool isLargeArc = clamped > 50.0;

        var figure = new PathFigure
        {
            StartPoint = startPoint,
            IsClosed = false,
            IsFilled = false
        };
        figure.Segments.Add(new ArcSegment
        {
            Point = endPoint,
            Size = new Size(radius, radius),
            RotationAngle = 0,
            IsLargeArc = isLargeArc,
            SweepDirection = SweepDirection.Clockwise,
            IsStroked = true
        });

        var geo = new PathGeometry();
        geo.Figures.Add(figure);
        geo.Freeze();
        return geo;
    }
}
