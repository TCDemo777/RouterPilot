using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Xml;
using System.Xml.Linq;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace RouterPilot.Converters;

/// <summary>
/// Converts the SVG already returned as part of AdGuard Home's blocked-services
/// catalogue to native WPF geometry. Invalid/unsupported artwork safely falls
/// back to the existing generic service glyph.
/// </summary>
public sealed class AdGuardServiceIconGeometryConverter : IValueConverter
{
    private sealed record ParsedIcon(Geometry? Geometry);
    private static readonly ConcurrentDictionary<string, ParsedIcon> Cache = new(StringComparer.Ordinal);
    private const int MaximumSvgCharacters = 64 * 1024;

    public static Geometry? Parse(string? svg)
    {
        if (string.IsNullOrWhiteSpace(svg) || svg.Length > MaximumSvgCharacters * 2)
            return null;

        string? decoded = DecodeSvg(svg);
        if (decoded is null)
            return null;

        return Cache.GetOrAdd(svg, _ => new ParsedIcon(ParseCore(decoded))).Geometry;
    }

    private static string? DecodeSvg(string source)
    {
        string payload = source.Trim();
        if (payload.StartsWith("data:image/svg+xml;base64,", StringComparison.OrdinalIgnoreCase))
            payload = payload[(payload.IndexOf(',') + 1)..];

        if (payload.StartsWith('<'))
            return payload.Length <= MaximumSvgCharacters ? payload : null;

        try
        {
            byte[] bytes = System.Convert.FromBase64String(payload);
            if (bytes.Length == 0 || bytes.Length > MaximumSvgCharacters) return null;
            string decoded = new System.Text.UTF8Encoding(false, true).GetString(bytes).Trim();
            return decoded.StartsWith('<') && decoded.Length <= MaximumSvgCharacters ? decoded : null;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            return null;
        }
    }

    private static Geometry? ParseCore(string svg)
    {
        try
        {
            using var text = new StringReader(svg);
            using XmlReader reader = XmlReader.Create(text, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaximumSvgCharacters
            });
            XDocument document = XDocument.Load(reader, LoadOptions.None);
            XElement? root = document.Root;
            if (root is null || !string.Equals(root.Name.LocalName, "svg", StringComparison.OrdinalIgnoreCase))
                return null;

            XElement drawing = root.DescendantsAndSelf()
                .FirstOrDefault(element => string.Equals(element.Name.LocalName, "symbol", StringComparison.OrdinalIgnoreCase))
                ?? root;
            string? viewBoxText = (string?)drawing.Attribute("viewBox") ?? (string?)root.Attribute("viewBox");
            if (!TryParseViewBox(viewBoxText, out double x, out double y, out double width, out double height))
                return null;

            var group = new GeometryGroup { FillRule = FillRule.EvenOdd };
            int pathCount = 0;
            foreach (XElement path in drawing.DescendantsAndSelf()
                         .Where(element => string.Equals(element.Name.LocalName, "path", StringComparison.OrdinalIgnoreCase)))
            {
                string? data = (string?)path.Attribute("d");
                if (string.IsNullOrWhiteSpace(data) || data.Length > 32 * 1024 || ++pathCount > 64)
                    return null;

                Geometry geometry = Geometry.Parse(data);
                if (geometry.CanFreeze) geometry.Freeze();
                group.Children.Add(geometry);
            }

            if (pathCount == 0 || group.Bounds.IsEmpty)
                return null;

            double scale = 24d / Math.Max(width, height);
            double offsetX = (24d - width * scale) / 2d - x * scale;
            double offsetY = (24d - height * scale) / 2d - y * scale;
            group.Transform = new MatrixTransform(new Matrix(scale, 0, 0, scale, offsetX, offsetY));
            if (group.CanFreeze) group.Freeze();
            return group;
        }
        catch (Exception ex) when (ex is XmlException or FormatException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    private static bool TryParseViewBox(string? text, out double x, out double y, out double width, out double height)
    {
        x = y = width = height = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string[] parts = text.Split([' ', '\t', '\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 4 ||
            !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out x) ||
            !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out y) ||
            !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out width) ||
            !double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out height))
            return false;
        return double.IsFinite(x) && double.IsFinite(y) && double.IsFinite(width) && double.IsFinite(height) && width > 0 && height > 0;
    }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        Parse(value as string) ?? DependencyProperty.UnsetValue;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class AdGuardServiceIconVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool hasIcon = AdGuardServiceIconGeometryConverter.Parse(value as string) is not null;
        bool showFallback = string.Equals(parameter as string, "Fallback", StringComparison.OrdinalIgnoreCase);
        return (showFallback ? !hasIcon : hasIcon) ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
