using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RouterPilot.Models;
using RouterPilot.Services;

namespace RouterPilot.Controls;

/// <summary>Radial presentation of current wireless station RSSI observations.</summary>
public sealed class WifiRadialMap : FrameworkElement
{
    public static readonly DependencyProperty PointsProperty = DependencyProperty.Register(
        nameof(Points), typeof(IEnumerable<WifiSignalMapPoint>), typeof(WifiRadialMap),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public IEnumerable<WifiSignalMapPoint>? Points
    {
        get => (IEnumerable<WifiSignalMapPoint>?)GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    public event Action<WifiSignalMapPoint>? DeviceSelected;
    public event Action<WifiSignalMapPoint>? ViewDeviceDetailsRequested;

    private readonly Dictionary<WifiSignalMapPoint, Point> _positions = new();
    private readonly Popup _popup;
    private readonly Border _card;
    private readonly TextBlock _name;
    private readonly TextBlock _rssi;
    private readonly TextBlock _quality;
    private readonly ProgressBar _signalBar;
    private readonly TextBlock _recommendation;
    private readonly TextBlock _rateNote;
    private Button? _viewDetailsButton;
    private readonly Dictionary<string, (TextBlock Value, FrameworkElement Row)> _detailRows = new();
    private readonly DispatcherTimer _hoverTimer;
    private readonly DispatcherTimer _dismissTimer;
    private INotifyCollectionChanged? _observed;
    private WifiSignalMapPoint? _hovered;
    private WifiSignalMapPoint? _selected;
    private string? _selectedIdentity;
    private Point _popupAnchor;
    private bool _pinned;

    public WifiRadialMap()
    {
        Height = 390;
        MinHeight = 350;
        Focusable = true;
        ClipToBounds = true;
        _hoverTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(360) };
        _hoverTimer.Tick += (_, _) =>
        {
            _hoverTimer.Stop();
            if (!_pinned && _hovered is not null && IsMouseOver)
                ShowCard(_hovered, false);
        };
        _dismissTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(300) };
        _dismissTimer.Tick += (_, _) =>
        {
            _dismissTimer.Stop();
            if (!_pinned && _card is not null && !_card.IsMouseOver && _hovered is null)
                CloseCard(clearSelection: false);
        };

        (_card, _name, _rssi, _quality, _signalBar, _recommendation, _rateNote) = CreateCard();
        _popup = new Popup
        {
            Child = _card,
            PlacementTarget = this,
            Placement = PlacementMode.Custom,
            CustomPopupPlacementCallback = PlacePopup,
            StaysOpen = false,
            AllowsTransparency = true,
            Focusable = true
        };
        _popup.Closed += (_, _) =>
        {
            if (_pinned)
            {
                _pinned = false;
                _selectedIdentity = null;
                _selected = null;
                InvalidateVisual();
            }
        };
        _card.MouseEnter += (_, _) => _dismissTimer.Stop();
        _card.MouseLeave += (_, _) => ScheduleDismiss();
        _card.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                CloseCard(clearSelection: true);
                Focus();
                e.Handled = true;
            }
        };

        MouseLeftButtonUp += OnClick;
        MouseMove += OnMove;
        MouseLeave += (_, _) =>
        {
            _hoverTimer.Stop();
            _hovered = null;
            ScheduleDismiss();
            InvalidateVisual();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && _popup.IsOpen)
            {
                CloseCard(clearSelection: true);
                e.Handled = true;
            }
            else if (e.Key is Key.Enter or Key.Space && _hovered is not null)
            {
                Pin(_hovered);
                e.Handled = true;
            }
        };
        Loaded += (_, _) =>
        {
            ThemeService.ThemeChanged += ThemeChanged;
            SubscribePoints();
        };
        Unloaded += (_, _) =>
        {
            ThemeService.ThemeChanged -= ThemeChanged;
            _hoverTimer.Stop();
            _dismissTimer.Stop();
            if (_observed is not null) _observed.CollectionChanged -= PointsChanged;
            _popup.IsOpen = false;
        };
    }

    private void ThemeChanged(object? sender, EventArgs e)
    {
        InvalidateVisual();
        if (_pinned && _selected is not null)
            UpdateCard(_selected);
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == PointsProperty) SubscribePoints();
    }

    private void SubscribePoints()
    {
        if (_observed is not null) _observed.CollectionChanged -= PointsChanged;
        _observed = Points as INotifyCollectionChanged;
        if (_observed is not null) _observed.CollectionChanged += PointsChanged;
        InvalidateVisual();
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(ReconcileSelection));
    }

    private void PointsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        InvalidateVisual();
        // Wifi projection replaces the snapshot synchronously (clear + add).
        // Reconcile once after that batch so selection survives refresh.
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(ReconcileSelection));
    }

    private void ReconcileSelection()
    {
        if (_selectedIdentity is null) return;
        WifiSignalMapPoint? current = Points?.FirstOrDefault(point => Identity(point) == _selectedIdentity);
        if (current is null)
        {
            CloseCard(clearSelection: true);
            return;
        }
        _selected = current;
        if (_pinned) UpdateCard(current);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        Color foreground = ResourceColor("Brush.TextPrimary", Color.FromRgb(225, 230, 238));
        Brush textBrush = ResourceBrush("Brush.TextPrimary", new SolidColorBrush(foreground));
        Brush mutedBrush = ResourceBrush("Brush.TextSecondary", new SolidColorBrush(Color.FromArgb(205, foreground.R, foreground.G, foreground.B)));
        var gridBrush = new SolidColorBrush(Color.FromArgb(54, foreground.R, foreground.G, foreground.B));
        WifiSignalMapPoint[] points = Points?.ToArray() ?? [];
        string[] bands = points.Select(point => point.Band).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(BandOrder).ToArray();
        if (bands.Length == 0) bands = ["2.4 GHz", "5 GHz"];
        double centerX = ActualWidth / 2;
        double centerY = ActualHeight - 32;
        double radius = Math.Min(ActualWidth / 2 - 42, ActualHeight - 64);
        if (radius < 60) return;

        Color[] palette = [Color.FromRgb(35, 205, 220), Color.FromRgb(106, 116, 255), Color.FromRgb(226, 75, 197)];
        double sector = Math.PI / bands.Length;
        for (int bandIndex = 0; bandIndex < bands.Length; bandIndex++)
        {
            double start = Math.PI + bandIndex * sector;
            double end = start + sector;
            var fill = new SolidColorBrush(palette[Math.Min(BandOrder(bands[bandIndex]), palette.Length - 1)]) { Opacity = .075 };
            var path = new StreamGeometry();
            using (StreamGeometryContext context = path.Open())
            {
                context.BeginFigure(new Point(centerX, centerY), true, true);
                context.LineTo(Polar(centerX, centerY, radius, start), true, false);
                context.ArcTo(Polar(centerX, centerY, radius, end), new Size(radius, radius), 0, false, SweepDirection.Clockwise, true, false);
                context.LineTo(new Point(centerX, centerY), true, false);
            }
            path.Freeze();
            dc.DrawGeometry(fill, new Pen(gridBrush, .7), path);
            DrawText(dc, bands[bandIndex], textBrush, Polar(centerX, centerY, radius * .7, (start + end) / 2), 12, true);
        }

        // Rings use the same inverse radial mapping as station positions.
        for (int index = 1; index <= 4; index++)
        {
            double fraction = index / 4d;
            double ringRadius = radius * fraction;
            var geometry = new StreamGeometry();
            using (StreamGeometryContext context = geometry.Open())
            {
                context.BeginFigure(new Point(centerX - ringRadius, centerY), false, false);
                context.ArcTo(new Point(centerX + ringRadius, centerY), new Size(ringRadius, ringRadius), 0, false, SweepDirection.Clockwise, true, false);
            }
            geometry.Freeze();
            dc.DrawGeometry(null, new Pen(gridBrush, .75), geometry);
            DrawText(dc, $"{(int)(-90 + 60 * (1 - fraction))} dBm", mutedBrush, new Point(centerX + ringRadius + 3, centerY - 17), 10);
        }

        _positions.Clear();
        foreach (WifiSignalMapPoint point in points)
        {
            int bandIndex = Array.FindIndex(bands, band => string.Equals(band, point.Band, StringComparison.OrdinalIgnoreCase));
            if (bandIndex < 0) continue;
            int hash = StringComparer.OrdinalIgnoreCase.GetHashCode(Identity(point)) & int.MaxValue;
            double spread = .12 + (hash % 1000) / 1000d * .76;
            double angle = Math.PI + (bandIndex + spread) * sector;
            double quality = Math.Clamp((point.SignalDbm + 90) / 60d, 0, 1);
            Point position = Polar(centerX, centerY, radius * (1 - quality), angle);
            _positions[point] = position;
            bool selected = _selectedIdentity is not null && Identity(point) == _selectedIdentity;
            bool hovered = _hovered is not null && Identity(point) == Identity(_hovered);
            Color markerColor = quality < .35 ? ResourceColor("Color.Warning", Colors.DarkOrange) : palette[Math.Min(BandOrder(point.Band), palette.Length - 1)];
            dc.DrawEllipse(new SolidColorBrush(markerColor), new Pen(selected || hovered ? textBrush : new SolidColorBrush(markerColor), selected ? 3 : hovered ? 2.5 : 1), position, selected ? 9 : hovered ? 8 : 6.5, selected ? 9 : hovered ? 8 : 6.5);
            if (selected) DrawText(dc, point.Name, textBrush, new Point(position.X + 12, position.Y - 10), 12);
        }

        dc.DrawEllipse(ResourceBrush("Brush.Surface", new SolidColorBrush(Color.FromRgb(42, 52, 68))), new Pen(textBrush, 1), new Point(centerX, centerY), 19, 19);
        DrawText(dc, "⌂", textBrush, new Point(centerX, centerY - 1), 18, true);
        DrawText(dc, "Strong · near router", mutedBrush, new Point(8, 8), 10);
        DrawText(dc, "Weak · outer rings", mutedBrush, new Point(8, ActualHeight - 48), 10);
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (_pinned) return;
        Point pointer = e.GetPosition(this);
        (WifiSignalMapPoint? point, Point position) = Nearest(pointer, 20);
        string? newIdentity = point is null ? null : Identity(point);
        if (newIdentity != (_hovered is null ? null : Identity(_hovered)))
        {
            _hovered = point;
            _hoverTimer.Stop();
            if (point is not null)
            {
                _popupAnchor = position;
                _hoverTimer.Start();
            }
            else ScheduleDismiss();
            InvalidateVisual();
        }
    }

    private void OnClick(object sender, MouseButtonEventArgs e)
    {
        Point pointer = e.GetPosition(this);
        (WifiSignalMapPoint? point, Point position) = Nearest(pointer, 24);
        if (point is null) return;
        _popupAnchor = position;
        Pin(point);
        e.Handled = true;
    }

    private void Pin(WifiSignalMapPoint point)
    {
        Focus();
        _hoverTimer.Stop();
        _dismissTimer.Stop();
        _pinned = true;
        _selected = point;
        _selectedIdentity = Identity(point);
        _hovered = point;
        UpdateCard(point);
        _popup.IsOpen = true;
        DeviceSelected?.Invoke(point);
        InvalidateVisual();
    }

    private (WifiSignalMapPoint? Point, Point Position) Nearest(Point pointer, double threshold)
    {
        if (_positions.Count == 0) return (null, default);
        KeyValuePair<WifiSignalMapPoint, Point> nearest = _positions.OrderBy(item => Distance(item.Value, pointer)).First();
        return Distance(nearest.Value, pointer) <= threshold ? (nearest.Key, nearest.Value) : (null, default);
    }

    private void ShowCard(WifiSignalMapPoint point, bool pinned)
    {
        if (pinned) _pinned = true;
        UpdateCard(point);
        _popup.IsOpen = true;
    }

    private void CloseCard(bool clearSelection)
    {
        _hoverTimer.Stop();
        _dismissTimer.Stop();
        _popup.IsOpen = false;
        _pinned = false;
        if (clearSelection)
        {
            _selectedIdentity = null;
            _selected = null;
        }
        InvalidateVisual();
    }

    private void ScheduleDismiss()
    {
        if (!_pinned && _popup.IsOpen && !_card.IsMouseOver)
        {
            _dismissTimer.Stop();
            _dismissTimer.Start();
        }
    }

    private void UpdateCard(WifiSignalMapPoint point)
    {
        if (_viewDetailsButton is not null) _viewDetailsButton.Tag = point;
        _name.Text = string.IsNullOrWhiteSpace(point.Name) ? "Wireless device" : point.Name;
        _rssi.Text = $"{point.SignalDbm:0} dBm";
        _quality.Text = point.SignalQuality;
        _signalBar.Value = Math.Clamp((point.SignalDbm + 90d) / 60d * 100d, 0, 100);
        _signalBar.Foreground = point.SignalDbm <= -70 ? ResourceBrush("Brush.Warning", Brushes.DarkOrange) : ResourceBrush("Brush.Success", Brushes.MediumSeaGreen);
        SetDetail("ssid", point.Ssid);
        SetDetail("band", point.Band);
        SetDetail("generation", point.Generation);
        SetDetail("channel", point.Channel);
        SetDetail("width", point.ChannelWidth);
        SetDetail("rx", point.RxRate);
        SetDetail("tx", point.TxRate);
        SetDetail("ip", point.IpAddress);
        SetDetail("mac", point.MacAddress);
        bool hasRates = Useful(point.RxRate) || Useful(point.TxRate);
        _rateNote.Visibility = hasRates ? Visibility.Visible : Visibility.Collapsed;
        bool weak = point.SignalDbm <= -70;
        _recommendation.Text = weak
            ? $"Observed weak signal ({point.SignalDbm:0} dBm). Consider reviewing this device's placement or the nearby radio."
            : string.Empty;
        _recommendation.Visibility = weak ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetDetail(string key, string? value)
    {
        if (!_detailRows.TryGetValue(key, out var detail)) return;
        bool available = Useful(value);
        detail.Value.Text = value ?? string.Empty;
        detail.Row.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
    }

    private (Border Card, TextBlock Name, TextBlock Rssi, TextBlock Quality, ProgressBar Bar, TextBlock Recommendation, TextBlock RateNote) CreateCard()
    {
        var card = new Border
        {
            Width = 300,
            Padding = new Thickness(14),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Opacity = .2 }
        };
        card.SetResourceReference(Border.BackgroundProperty, "Brush.Surface");
        card.SetResourceReference(Border.BorderBrushProperty, "Brush.Border");
        var content = new StackPanel();
        var header = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(8), Background = BrushFor("Brush.PrimarySubtle") };
        icon.Child = StyledText("◉", 16, "Brush.Primary", true);
        header.Children.Add(icon);
        var name = StyledText(string.Empty, 14, "Brush.TextPrimary", false, true);
        name.FontWeight = FontWeights.SemiBold;
        name.Margin = new Thickness(9, 0, 6, 0);
        name.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(name, 1);
        header.Children.Add(name);
        var close = new Button { Content = "×", Width = 27, Height = 27, Padding = new Thickness(0), Style = (Style?)TryFindResource("Button.Secondary"), ToolTip = "Close device card", Focusable = true };
        close.Click += (_, _) => CloseCard(clearSelection: true);
        Grid.SetColumn(close, 2);
        header.Children.Add(close);
        content.Children.Add(header);

        var signalHeader = new Grid { Margin = new Thickness(0, 0, 0, 3) };
        signalHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        signalHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var rssi = StyledText("", 21, "Brush.TextPrimary", false);
        rssi.FontWeight = FontWeights.SemiBold;
        signalHeader.Children.Add(rssi);
        var quality = StyledText("", 11, "Brush.TextSecondary", false);
        quality.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(quality, 1);
        signalHeader.Children.Add(quality);
        content.Children.Add(signalHeader);
        var bar = new ProgressBar { Height = 6, Minimum = 0, Maximum = 100, Margin = new Thickness(0, 0, 0, 10), Background = BrushFor("Brush.Border") };
        content.Children.Add(bar);

        foreach ((string key, string label) in new[]
        {
            ("ssid", "Network"), ("band", "Band"), ("generation", "Observed Wi-Fi"),
            ("channel", "Channel"), ("width", "Width"), ("rx", "RX link rate"),
            ("tx", "TX link rate"), ("ip", "IP address"), ("mac", "MAC address")
        })
        {
            var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var labelText = StyledText(label, 11, "Brush.TextSecondary", false);
            var valueText = StyledText(string.Empty, 11, "Brush.TextPrimary", false, true);
            Grid.SetColumn(valueText, 1);
            row.Children.Add(labelText);
            row.Children.Add(valueText);
            _detailRows[key] = (valueText, row);
            content.Children.Add(row);
        }
        var rateNote = StyledText("Negotiated link rates; not measured traffic throughput.", 10, "Brush.TextSecondary", false, true);
        rateNote.Margin = new Thickness(0, 5, 0, 0);
        content.Children.Add(rateNote);
        var recommendation = StyledText(string.Empty, 11, "Brush.Warning", false, true);
        recommendation.TextWrapping = TextWrapping.Wrap;
        recommendation.Margin = new Thickness(0, 8, 0, 2);
        content.Children.Add(recommendation);
        var view = new Button { Content = "View device details", Margin = new Thickness(0, 9, 0, 0), Padding = new Thickness(10, 6, 10, 6), Style = (Style?)TryFindResource("Button.Primary"), HorizontalAlignment = HorizontalAlignment.Stretch };
        view.Click += (_, _) =>
        {
            // Keep the clicked device independent from selection state. Popup.Closed can
            // clear _selected and background reconciliation can replace the point object.
            WifiSignalMapPoint? selected = view.Tag as WifiSignalMapPoint;
            if (selected is null || !ClientIdentity.IsMacKey(ClientIdentity.NormalizeMac(selected.MacAddress))) return;
            ViewDeviceDetailsRequested?.Invoke(selected);
            CloseCard(clearSelection: true);
        };
        _viewDetailsButton = view;
        content.Children.Add(view);
        card.Child = content;
        return (card, name, rssi, quality, bar, recommendation, rateNote);
    }

    private CustomPopupPlacement[] PlacePopup(Size popupSize, Size targetSize, Point offset)
    {
        Point anchor = _popupAnchor;
        return
        [
            new CustomPopupPlacement(new Point(anchor.X + 16, anchor.Y - popupSize.Height / 2), PopupPrimaryAxis.Horizontal),
            new CustomPopupPlacement(new Point(anchor.X - popupSize.Width - 16, anchor.Y - popupSize.Height / 2), PopupPrimaryAxis.Horizontal),
            new CustomPopupPlacement(new Point(anchor.X - popupSize.Width / 2, anchor.Y - popupSize.Height - 14), PopupPrimaryAxis.Vertical),
            new CustomPopupPlacement(new Point(anchor.X - popupSize.Width / 2, anchor.Y + 14), PopupPrimaryAxis.Vertical)
        ];
    }

    private TextBlock StyledText(string text, double size, string resource, bool centered, bool wrap = false)
    {
        var block = new TextBlock { Text = text, FontSize = size, VerticalAlignment = VerticalAlignment.Center, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = centered ? TextAlignment.Center : TextAlignment.Left };
        block.SetResourceReference(TextBlock.ForegroundProperty, resource);
        return block;
    }

    private Brush BrushFor(string resource) => ResourceBrush(resource, Brushes.Transparent);
    private Brush ResourceBrush(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;
    private Color ResourceColor(string key, Color fallback) => (TryFindResource(key) as SolidColorBrush)?.Color ?? fallback;
    private static bool Useful(string? value) => !string.IsNullOrWhiteSpace(value) && value is not "-" and not "N/A" and not "Unknown" and not "—";
    private static string Identity(WifiSignalMapPoint point) => ClientIdentity.NormalizeMac(point.MacAddress) is { Length: > 0 } mac && ClientIdentity.IsMacKey(mac)
        ? mac
        : $"{point.Name}|{point.Ssid}|{point.Band}";
    private static Point Polar(double x, double y, double radius, double angle) => new(x + radius * Math.Cos(angle), y + radius * Math.Sin(angle));
    private static double Distance(Point a, Point b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));
    private static int BandOrder(string band) => band.StartsWith("2.4", StringComparison.OrdinalIgnoreCase) ? 0 : band.StartsWith("5", StringComparison.OrdinalIgnoreCase) ? 1 : 2;

    private void DrawText(DrawingContext dc, string text, Brush brush, Point point, double size, bool centered = false)
    {
        var formatted = new FormattedText(text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(formatted, centered ? new Point(point.X - formatted.Width / 2, point.Y - formatted.Height / 2) : point);
    }
}
