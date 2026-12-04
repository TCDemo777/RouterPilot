using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using RouterPilot.Models;
using RouterPilot.Presentation;

internal static class PortForwardMultiRowWpfFixture
{
    internal static void RunSta(Application app)
    {
        PortForwardRuleInfo a = Rule("rule-a", false);
        PortForwardRuleInfo b = Rule("rule-b", true);
        PortForwardRuleInfo c = Rule("rule-c", false);
        ObservableCollection<PortForwardRuleInfo> rules = [a, b, c];
        List<string> requests = [];
        bool failNextMutation = false;
        var grid = new DataGrid { Width = 230, Height = 190, AutoGenerateColumns = false, CanUserAddRows = false,
            HeadersVisibility = DataGridHeadersVisibility.None, RowHeight = 42, ItemsSource = rules };
        grid.Columns.Add(new DataGridTemplateColumn { Width = 78, CellTemplate = CreateTemplate() });
        var window = new Window { Width = 260, Height = 220, Left = 70, Top = 70, Content = grid,
            ShowInTaskbar = false, WindowStyle = WindowStyle.None, ShowActivated = false,
            Background = (Brush)app.FindResource("Brush.Surface") };
        window.Show();
        Pump(100);

        Button[] switches = [FindSwitch(grid, a), FindSwitch(grid, b), FindSwitch(grid, c)];
        PortForwardRuleInfo[] initialRows = [a, b, c];
        for (int i = 0; i < switches.Length; i++)
        {
            int rowIndex = i;
            Button button = switches[i];
            button.Click += (_, _) =>
            {
                PortForwardRuleInfo target = (PortForwardRuleInfo)button.DataContext;
                requests.Add(target.Id);
                target.IsMutationPending = true;
                Check(switches.Where(other => !ReferenceEquals(other, button)).All(other => !ToggleSwitchVisual.GetIsBusy(other)),
                    $"Pending state leaked from {target.Id} to another row.");
                if (failNextMutation)
                {
                    failNextMutation = false;
                    target.IsMutationPending = false;
                    return;
                }
                PortForwardRuleInfo[] readback = rules.Select(item => Rule(item.Id,
                    ReferenceEquals(item, target) ? !item.Enabled : item.Enabled)).ToArray();
                PortForwardRuleCollectionReconciler.Reconcile(rules, readback);
                target.IsMutationPending = false;
            };
        }

        Verify(window, grid, rules, [false, true, false], "dark-initial");
        ClickAndVerify(switches[0], "rule-a", requests);
        Verify(window, grid, rules, [true, true, false], "dark-after-a");
        ClickAndVerify(switches[1], "rule-b", requests);
        Verify(window, grid, rules, [true, false, false], "dark-after-b");
        ClickAndVerify(switches[2], "rule-c", requests);
        Verify(window, grid, rules, [true, false, true], "dark-after-c");
        ClickAndVerify(switches[2], "rule-c", requests);
        Verify(window, grid, rules, [true, false, false], "dark-after-c-disable");
        failNextMutation = true;
        ClickAndVerify(switches[1], "rule-b", requests);
        Verify(window, grid, rules, [true, false, false], "dark-after-failed-b");

        Check(requests.SequenceEqual(["rule-a", "rule-b", "rule-c", "rule-c", "rule-b"]), "A row issued a mutation for another rule or more than once.");
        Check(rules.Select((rule, index) => ReferenceEquals(rule, initialRows[index])).All(value => value),
            "Verified state publication replaced a row object or changed its position.");
        PortForwardRuleInfo[] sorted = rules.OrderBy(rule => rule.Id, StringComparer.Ordinal).ToArray();
        PortForwardRuleCollectionReconciler.Reconcile(rules, sorted);
        Check(FindSwitch(grid, a).DataContext == a && FindSwitch(grid, b).DataContext == b && FindSwitch(grid, c).DataContext == c,
            "Sorting changed the command target identity.");

        ResourceDictionary dark = app.Resources.MergedDictionaries.Last();
        app.Resources.MergedDictionaries.Remove(dark);
        app.Resources.MergedDictionaries.Add(Load("Themes/LightTheme.xaml"));
        Pump(80);
        Verify(window, grid, rules, [true, false, false], "light-after-sort");

        window.Close();
        Console.WriteLine("Three-row WPF switch isolation fixture passed in dark and light themes.");
    }

    private static DataTemplate CreateTemplate()
    {
        var factory = new FrameworkElementFactory(typeof(Button));
        factory.SetValue(FrameworkElement.WidthProperty, 40d);
        factory.SetValue(FrameworkElement.HeightProperty, 22d);
        factory.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        factory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        factory.SetValue(FrameworkElement.StyleProperty, Application.Current.FindResource("RouterPilot.CompactToggleSwitch"));
        factory.SetBinding(ToggleSwitchVisual.IsOnProperty, new Binding(nameof(PortForwardRuleInfo.Enabled)) { Mode = BindingMode.OneWay });
        factory.SetBinding(ToggleSwitchVisual.IsBusyProperty, new Binding(nameof(PortForwardRuleInfo.IsMutationPending)) { Mode = BindingMode.OneWay });
        return new DataTemplate(typeof(PortForwardRuleInfo)) { VisualTree = factory };
    }

    private static void ClickAndVerify(Button button, string ruleId, List<string> requests)
    {
        int count = requests.Count;
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(requests.Count == count + 1 && requests[^1] == ruleId, $"Expected one command for {ruleId}.");
    }

    private static void Verify(Window window, DataGrid grid, ObservableCollection<PortForwardRuleInfo> rules, bool[] states, string label)
    {
        Pump(240);
        for (int index = 0; index < rules.Count; index++)
        {
            PortForwardRuleInfo rule = rules[index];
            Button button = FindSwitch(grid, rule);
            Check(ReferenceEquals(button.DataContext, rule), $"{label}: switch DataContext crossed rows.");
            Check(ToggleSwitchVisual.GetIsOn(button) == states[index] && rule.Enabled == states[index], $"{label}: enabled projection mismatched for {rule.Id}.");
            button.ApplyTemplate();
            Border track = (Border)button.Template.FindName("Track", button);
            Ellipse thumb = FindThumb(button);
            var transform = (TranslateTransform)thumb.RenderTransform;
            Color expectedTrack = ((SolidColorBrush)Application.Current.FindResource(states[index] ? "Brush.Success" : "Brush.TextMuted")).Color;
            Check(((SolidColorBrush)track.Background).Color == expectedTrack, $"{label}: track color mismatched for {rule.Id}.");
            Check(Math.Abs(transform.X - (states[index] ? 18 : 0)) < .1, $"{label}: thumb position mismatched for {rule.Id}.");
        }
        Capture(window, label + ".png");
    }

    private static Button FindSwitch(DataGrid grid, PortForwardRuleInfo rule)
    {
        Pump(30);
        DataGridRow row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(rule);
        return Find<Button>(row, button => BindingOperations.IsDataBound(button, ToggleSwitchVisual.IsOnProperty));
    }

    private static Ellipse FindThumb(DependencyObject root) => Find<Ellipse>(root, ellipse => ellipse.RenderTransform is TranslateTransform);

    private static T Find<T>(DependencyObject root, Func<T, bool> test) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T found && test(found)) return found;
            try { return Find<T>(child, test); } catch (InvalidOperationException) { }
        }
        throw new InvalidOperationException($"Could not find rendered {typeof(T).Name}.");
    }

    private static void Capture(Window window, string name)
    {
        var dpi = VisualTreeHelper.GetDpi(window);
        var bitmap = new RenderTargetBitmap((int)(window.ActualWidth * dpi.DpiScaleX), (int)(window.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(window);
        string path = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), name);
        using var file = File.Create(path);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(file);
        Console.WriteLine($"{name}: {path}");
    }

    private static ResourceDictionary Load(string path) => new() { Source = new Uri($"/RouterPilot;component/{path}", UriKind.Relative) };
    private static PortForwardRuleInfo Rule(string id, bool enabled) => new() { Id = id, Name = id, Enabled = enabled, Protocol = "tcp", ExternalPort = "443", DestinationIp = "192.0.2.10", InternalPort = "443" };
    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(milliseconds), DispatcherPriority.Background, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        timer.Start(); Dispatcher.PushFrame(frame); timer.Stop();
    }
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
