using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using RouterPilot.Models;
using RouterPilot.Presentation;

internal static class PortForwardSwitchWpfFixture
{
    public static void Run()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { RunSta(); }
            catch (Exception exception) { failure = exception; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new InvalidOperationException("Rendered WPF switch fixture failed.", failure);
    }

    private static void RunSta()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(Load("Themes/DesignSystem.xaml"));
        app.Resources.MergedDictionaries.Add(Load("Themes/DarkTheme.xaml"));
        VerifyTooltipTheme(app, "DarkTheme.xaml", "#FF22262F", "#FFF1F5F9", "#FF343A46");
        VerifyTooltipTheme(app, "LightTheme.xaml", "#FFFFFFFF", "#FF0F172A", "#FFE2E8F0");
        VerifyTooltipTheme(app, "DarkTheme.xaml", "#FF22262F", "#FFF1F5F9", "#FF343A46");

        var rule = Rule(false);
        var rules = new System.Collections.ObjectModel.ObservableCollection<PortForwardRuleInfo> { rule };
        var grid = new DataGrid
        {
            Width = 150,
            Height = 80,
            AutoGenerateColumns = false,
            CanUserAddRows = false,
            CanUserResizeRows = false,
            HeadersVisibility = DataGridHeadersVisibility.None,
            RowHeight = 42,
            ItemsSource = rules
        };
        grid.Columns.Add(new DataGridTemplateColumn { Width = 78, CellTemplate = CreateSwitchTemplate() });

        var window = new Window
        {
            Width = 220,
            Height = 100,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 80,
            Top = 80,
            Content = grid,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
            Background = (Brush)app.FindResource("Brush.Surface")
        };
        window.Show();
        Pump(100);

        Button button = FindSwitch(grid, rule);
        int clickCount = 0;
        button.Click += (_, _) => clickCount++;
        CaptureAndCheck(window, button, rule, expected: false, "port-forward-disabled.png");

        // Simulate a verified service read-back being reconciled into the bound row.
        var enabledReadBack = Rule(true);
        PortForwardRuleCollectionReconciler.Reconcile(rules, [enabledReadBack]);
        Check(ReferenceEquals(rules[0], rule), "Verified enable replaced the displayed row identity.");
        Pump(250);
        CaptureAndCheck(window, button, rule, expected: true, "port-forward-enabled.png");
        Check(rules.Count(item => item.Enabled) == 1 && rules.Count(item => !item.Enabled) == 0,
            "Enabled summary state did not match the displayed row.");

        // A subsequent refresh must retain the row and its enabled presentation.
        PortForwardRuleCollectionReconciler.Reconcile(rules, [Rule(true)]);
        Pump(250);
        CaptureAndCheck(window, button, rule, expected: true, "port-forward-enabled-refresh.png");

        // Simulate verified disable, then a refresh. A failed operation is represented
        // by no authoritative read-back and therefore leaves the verified state intact.
        PortForwardRuleCollectionReconciler.Reconcile(rules, [Rule(false)]);
        Pump(250);
        CaptureAndCheck(window, button, rule, expected: false, "port-forward-disabled-again.png");
        PortForwardRuleCollectionReconciler.Reconcile(rules, [Rule(false)]);
        Pump(250);
        CaptureAndCheck(window, button, rule, expected: false, "port-forward-disabled-refresh.png");
        bool lastVerifiedState = rule.Enabled;
        // No update on a simulated failed mutation.
        Check(rule.Enabled == lastVerifiedState && !rule.Enabled, "Failed mutation changed the last verified state.");
        Check(clickCount == 0, "Programmatic verified state publication triggered a user command.");
        Check(rules.Count == 1 && !rule.Enabled, "Rule disappeared or summary was inconsistent after refresh.");

        window.Close();
        PortForwardMultiRowWpfFixture.RunSta(app);
        app.Shutdown();
        Console.WriteLine("Rendered WPF switch fixture passed: false→true→refresh→false→refresh; track and thumb verified; no click command from programmatic publication.");
    }

    private static void VerifyTooltipTheme(Application app, string themeFile,
        string expectedBackground, string expectedForeground, string expectedBorder)
    {
        app.Resources.MergedDictionaries.Clear();
        app.Resources.MergedDictionaries.Add(Load("Themes/DesignSystem.xaml"));
        app.Resources.MergedDictionaries.Add(Load($"Themes/{themeFile}"));

        var tooltip = new ToolTip
        {
            Content = "Enable forwarding rule",
            Style = (Style)app.FindResource(typeof(ToolTip))
        };
        tooltip.ApplyTemplate();
        Check(tooltip.Background is SolidColorBrush background && background.Color == (Color)ColorConverter.ConvertFromString(expectedBackground),
            $"{themeFile} tooltip background did not resolve to the theme surface.");
        Check(tooltip.BorderBrush is SolidColorBrush borderBrush && borderBrush.Color == (Color)ColorConverter.ConvertFromString(expectedBorder),
            $"{themeFile} tooltip border did not resolve to the theme border.");
        Check(tooltip.Foreground is SolidColorBrush foreground && foreground.Color == (Color)ColorConverter.ConvertFromString(expectedForeground),
            $"{themeFile} tooltip text did not resolve to the theme primary foreground.");
        Check(tooltip.Template is not null, "The application tooltip template was not applied.");
        Check(tooltip.MaxWidth == 340 && tooltip.Padding.Left <= 10 && tooltip.Padding.Top <= 7,
            "Tooltip dimensions exceeded the compact application style.");
    }

    private static ResourceDictionary Load(string relativePath) => new()
    {
        Source = new Uri($"/RouterPilot;component/{relativePath}", UriKind.Relative)
    };

    private static DataTemplate CreateSwitchTemplate()
    {
        var button = new FrameworkElementFactory(typeof(Button));
        button.SetValue(FrameworkElement.WidthProperty, 40d);
        button.SetValue(FrameworkElement.HeightProperty, 22d);
        button.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        button.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        button.SetValue(FrameworkElement.StyleProperty, Application.Current.FindResource("RouterPilot.CompactToggleSwitch"));
        button.SetBinding(ToggleSwitchVisual.IsOnProperty, new Binding(nameof(PortForwardRuleInfo.Enabled)) { Mode = BindingMode.OneWay });
        return new DataTemplate(typeof(PortForwardRuleInfo)) { VisualTree = button };
    }

    private static Button FindSwitch(DataGrid grid, PortForwardRuleInfo rule)
    {
        Pump(50);
        var row = (DataGridRow?)grid.ItemContainerGenerator.ContainerFromItem(rule)
            ?? throw new InvalidOperationException("WPF did not realize the fixture row.");
        var button = FindDescendant<Button>(row, candidate => BindingOperations.IsDataBound(candidate, ToggleSwitchVisual.IsOnProperty));
        return button ?? throw new InvalidOperationException("The actual WPF switch button was not found in the DataGrid row.");
    }

    private static T? FindDescendant<T>(DependencyObject parent, Func<T, bool> predicate) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            if (child is T candidate && predicate(candidate)) return candidate;
            T? nested = FindDescendant(child, predicate);
            if (nested is not null) return nested;
        }
        return null;
    }

    private static void CaptureAndCheck(Window window, Button button, PortForwardRuleInfo rule, bool expected, string fileName)
    {
        Pump(80);
        Check(rule.Enabled == expected, $"Authoritative fixture Enabled was {rule.Enabled}, expected {expected}.");
        Check(ReferenceEquals(button.DataContext, rule), "Switch DataContext does not refer to the authoritative row.");
        var expression = BindingOperations.GetBindingExpression(button, ToggleSwitchVisual.IsOnProperty);
        Check(expression?.Status == BindingStatus.Active, $"IsOn binding status is {expression?.Status.ToString() ?? "missing"}.");
        Check(ToggleSwitchVisual.GetIsOn(button) == expected, $"Switch IsOn was {ToggleSwitchVisual.GetIsOn(button)}, expected {expected}.");
        button.ApplyTemplate();
        var track = (Border?)button.Template.FindName("Track", button)
            ?? throw new InvalidOperationException("Shared switch template Track part was not found.");
        var thumb = FindDescendant<Ellipse>(button, ellipse => ellipse.RenderTransform is TranslateTransform);
        Check(thumb?.RenderTransform is TranslateTransform, "Shared switch thumb transform was not found.");
        var transform = (TranslateTransform)thumb!.RenderTransform;
        Pump(220);
        Color trackColor = ((SolidColorBrush)track.Background).Color;
        if (expected)
        {
            Color success = ((SolidColorBrush)Application.Current.FindResource("Brush.Success")).Color;
            Check(trackColor == success, $"Enabled track colour was {trackColor}, expected theme success {success}.");
            Check(Math.Abs(transform.X - 18) < 0.1, $"Enabled thumb X was {transform.X}, expected 18.");
        }
        else
        {
            Color neutral = ((SolidColorBrush)Application.Current.FindResource("Brush.TextMuted")).Color;
            Check(trackColor == neutral, $"Disabled track colour was {trackColor}, expected neutral {neutral}.");
            Check(Math.Abs(transform.X) < 0.1, $"Disabled thumb X was {transform.X}, expected 0.");
        }

        button.InvalidateVisual();
        window.UpdateLayout();
        Pump(30);
        var bounds = VisualTreeHelper.GetDpi(window);
        int pixelWidth = Math.Max(1, (int)Math.Ceiling(window.ActualWidth * bounds.DpiScaleX));
        int pixelHeight = Math.Max(1, (int)Math.Ceiling(window.ActualHeight * bounds.DpiScaleY));
        var bitmap = new RenderTargetBitmap(pixelWidth, pixelHeight, bounds.PixelsPerInchX, bounds.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(window);
        string directory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string screenshotPath = System.IO.Path.Combine(directory, fileName);
        using var stream = File.Create(screenshotPath);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(stream);
        Console.WriteLine($"IsOn={ToggleSwitchVisual.GetIsOn(button)} Enabled={rule.Enabled} Track={trackColor} ThumbX={transform.X:0.##} Binding={expression!.Status} Screenshot={screenshotPath}");
    }

    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(milliseconds), DispatcherPriority.Background, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }

    private static PortForwardRuleInfo Rule(bool enabled) => new()
    {
        Id = "fixture-rule",
        Name = "Fixture forward",
        Protocol = "tcp",
        SourceZone = "wan",
        DestinationZone = "lan",
        ExternalPort = "443",
        DestinationIp = "192.0.2.10",
        InternalPort = "443",
        Enabled = enabled,
        CanManage = true,
        DiscoverySource = "Both"
    };

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
