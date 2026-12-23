using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LiveChartsCore;
using LiveChartsCore.Drawing;
using LiveChartsCore.Drawing.Layouts;
using LiveChartsCore.Kernel;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Drawing;
using LiveChartsCore.SkiaSharpView.Drawing.Geometries;
using LiveChartsCore.SkiaSharpView.Drawing.Layouts;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.Painting.ImageFilters;
using LiveChartsCore.SkiaSharpView.SKCharts;
using RouterPilot.Models;
using SkiaSharp;

namespace RouterPilot.Controls;

/// <summary>A compact, theme-aware tooltip that only reports recorded samples.</summary>
public sealed class ApplicationTrafficChartTooltip : SKDefaultTooltip
{
    private readonly Dictionary<ISeries, ScatterSeries<ApplicationTrafficChartPoint?>> _hoverSeries = new();
    private SKColor _background = new(31, 41, 55);
    private SKColor _foreground = new(241, 245, 249);
    private SKColor _border = new(71, 85, 105);
    private SKColor _muted = new(148, 163, 184);

    public void SetPalette(SKColor background, SKColor foreground, SKColor border, SKColor muted)
    {
        _background = background.WithAlpha(255);
        _foreground = foreground.WithAlpha(255);
        _border = border.WithAlpha(255);
        _muted = muted.WithAlpha(255);
        Geometry.Fill = new SolidColorPaint(_background)
        {
            ImageFilter = new DropShadow(1, 1, 4, 4, new SKColor(0, 0, 0, 65))
        };
        Geometry.Stroke = new SolidColorPaint(_border) { StrokeThickness = 1 };
        Geometry.Wedge = 0;
        Geometry.WedgeThickness = 0;
    }

    public void SetHoverSeries(IEnumerable<(ISeries Line, ScatterSeries<ApplicationTrafficChartPoint?> Marker)> series)
    {
        _hoverSeries.Clear();
        foreach (var item in series) _hoverSeries[item.Line] = item.Marker;
    }

    public override void Show(IEnumerable<ChartPoint> foundPoints, Chart chart)
    {
        ChartPoint[] points = foundPoints.ToArray();
        var hoverPoints = _hoverSeries.Values.ToDictionary(
            marker => marker,
            _ => new List<ApplicationTrafficChartPoint?>());

        var candidates = points
            .Where(point => point.Context.Series.IsVisible &&
                point.Context.Series is LineSeries<ApplicationTrafficChartPoint?> &&
                point.Context.DataSource is ApplicationTrafficChartPoint)
            .Select(point => (Point: point, Model: (ApplicationTrafficChartPoint)point.Context.DataSource!))
            .ToArray();
        ApplicationTrafficPoint? anchor = candidates
            .SelectMany(item => new[] { item.Model.RecordedStart, item.Model.RecordedEnd })
            .Where(sample => sample.StartTimeUtc.HasValue)
            .OrderBy(sample => candidates.Min(item => Math.Abs(item.Model.TimestampSeconds - sample.StartTimeUtc!.Value.ToUnixTimeSeconds())))
            .FirstOrDefault();
        long? timestamp = anchor?.StartTimeUtc?.ToUnixTimeSeconds();
        if (timestamp is not null)
        {
            foreach (var item in candidates)
            {
                ApplicationTrafficPoint? sample = new[] { item.Model.RecordedStart, item.Model.RecordedEnd }
                    .Where(value => value.StartTimeUtc?.ToUnixTimeSeconds() == timestamp.Value)
                    .Distinct()
                    .FirstOrDefault();
                if (sample is null || !_hoverSeries.TryGetValue(item.Point.Context.Series, out ScatterSeries<ApplicationTrafficChartPoint?>? marker))
                    continue;
                hoverPoints[marker].Add(
                    new ApplicationTrafficChartPoint(timestamp.Value, sample.TotalBytes, sample, sample));
            }
        }
        foreach (var entry in hoverPoints)
            ((BulkObservableCollection<ApplicationTrafficChartPoint?>)entry.Key.Values!).ReplaceAll(entry.Value);
        base.Show(points, chart);
    }

    public override void Hide(Chart chart)
    {
        foreach (ScatterSeries<ApplicationTrafficChartPoint?> marker in _hoverSeries.Values)
            ((BulkObservableCollection<ApplicationTrafficChartPoint?>)marker.Values!).ReplaceAll([]);
        base.Hide(chart);
    }

    protected override void Initialize(Chart chart)
    {
        Wedge = 0;
        Geometry.Wedge = 0;
        Geometry.WedgeThickness = 0;
        SetPalette(_background, _foreground, _border, _muted);
        AnimationsSpeed = TimeSpan.Zero;
    }

    protected override Layout<SkiaSharpDrawingContext> GetLayout(IEnumerable<ChartPoint> foundPoints, Chart chart)
    {
        ChartPoint[] points = foundPoints.ToArray();
        var valid = points
            .Where(point => point.Context.Series.IsVisible && point.Context.DataSource is ApplicationTrafficChartPoint)
            .Select(point => (Point: point, Model: (ApplicationTrafficChartPoint)point.Context.DataSource!))
            .ToArray();
        ApplicationTrafficPoint? selectedSample = valid
            .SelectMany(item => new[] { item.Model.RecordedStart, item.Model.RecordedEnd })
            .Where(sample => sample.StartTimeUtc.HasValue)
            .OrderBy(sample => valid.Min(item => Math.Abs(item.Model.TimestampSeconds - sample.StartTimeUtc!.Value.ToUnixTimeSeconds())))
            .FirstOrDefault();

        long? selectedTimestamp = selectedSample?.StartTimeUtc?.ToUnixTimeSeconds();
        string heading = selectedSample?.StartTimeUtc?.LocalDateTime.ToString("ddd, d MMM 'at' HH:mm:ss", CultureInfo.CurrentCulture)
            ?? "Measurement unavailable";

        var layout = new StackLayout
        {
            Padding = new Padding(9, 7),
            Orientation = ContainerOrientation.Vertical,
            HorizontalAlignment = Align.Start,
            VerticalAlignment = Align.Start
        };
        layout.Children.Add(new LabelGeometry
        {
            Text = heading,
            Paint = new SolidColorPaint(_foreground),
            TextSize = 12,
            Padding = new Padding(0, 0, 0, 5),
            HorizontalAlign = Align.Start,
            VerticalAlign = Align.Start
        });

        var rows = new List<(string Name, SKColor Color, long Bytes)>();
        int unavailable = 0;
        foreach (var item in valid.GroupBy(value => value.Point.Context.Series))
        {
            ISeries series = item.Key;
            ApplicationTrafficChartPoint model = item
                .OrderBy(value => Math.Abs(value.Model.TimestampSeconds - (selectedTimestamp ?? value.Model.TimestampSeconds)))
                .First().Model;

            ApplicationTrafficPoint? recorded = selectedTimestamp is null
                ? null
                : new[] { model.RecordedStart, model.RecordedEnd }
                    .Where(sample => sample.StartTimeUtc.HasValue && sample.StartTimeUtc.Value.ToUnixTimeSeconds() == selectedTimestamp.Value)
                    .Distinct()
                    .FirstOrDefault();

            if (recorded is null)
            {
                unavailable++;
                continue;
            }
            if (recorded.TotalBytes <= 0) continue;

            SKColor color = series is LineSeries<ApplicationTrafficChartPoint?> line && line.Stroke is SolidColorPaint stroke
                ? stroke.Color
                : _foreground;
            rows.Add((series.Name ?? "Application", color, recorded.TotalBytes));
        }

        long total = 0;
        foreach (var row in rows.OrderByDescending(row => row.Bytes).ThenBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            total = row.Bytes > long.MaxValue - total ? long.MaxValue : total + row.Bytes;
            var label = new LabelGeometry
            {
                Text = TrimName(row.Name),
                MaxWidth = 160,
                Paint = new SolidColorPaint(_foreground),
                TextSize = 11,
                Padding = new Padding(0, 1),
                HorizontalAlign = Align.Start,
                VerticalAlign = Align.Start
            };
            var value = new LabelGeometry
            {
                Text = FormatBytes(row.Bytes),
                MaxWidth = 64,
                Paint = new SolidColorPaint(_foreground),
                TextSize = 11,
                Padding = new Padding(6, 1, 0, 1),
                HorizontalAlign = Align.End,
                VerticalAlign = Align.Start
            };
            var marker = new CircleGeometry
            {
                Width = 7,
                Height = 7,
                Fill = new SolidColorPaint(row.Color)
            };
            var rowLayout = new TableLayout
            {
                HorizontalAlignment = Align.Start,
                VerticalAlignment = Align.Middle
            };
            _ = rowLayout.AddChild(marker, 0, 0);
            _ = rowLayout.AddChild(label, 0, 1, horizontalAlign: Align.Start);
            _ = rowLayout.AddChild(value, 0, 2, horizontalAlign: Align.End);
            layout.Children.Add(rowLayout);
        }

        if (unavailable > 0)
        {
            layout.Children.Add(new LabelGeometry
            {
                Text = $"{unavailable} measurement{(unavailable == 1 ? "" : "s")} unavailable",
                Paint = new SolidColorPaint(_muted),
                TextSize = 10,
                Padding = new Padding(0, 2),
                HorizontalAlign = Align.Start,
                VerticalAlign = Align.Start
            });
        }

        layout.Children.Add(new LabelGeometry
        {
            Text = unavailable > 0 && rows.Count == 0
                ? "Displayed total unavailable"
                : $"Displayed total     {FormatBytes(total)}",
            Paint = new SolidColorPaint(_foreground),
            TextSize = 11,
            Padding = new Padding(0, 5, 0, 0),
            HorizontalAlign = Align.Start,
            VerticalAlign = Align.Start
        });
        return layout;
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = Math.Max(0, bytes);
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return $"{value:0.##} {units[unit]}";
    }

    private static string TrimName(string name) => name.Length <= 30 ? name : $"{name[..27]}…";
}
