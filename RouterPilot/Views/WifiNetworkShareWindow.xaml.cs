using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Microsoft.Extensions.DependencyInjection;
using RouterPilot.Models;
using RouterPilot.Services;

namespace RouterPilot.Views;

public partial class WifiNetworkShareWindow : Window
{
    private readonly WifiConfigurationSnapshot _snapshot;
    private readonly WifiConfiguredInterface _network;
    private readonly WifiNetworkCredentialService _credentialService;
    private string? _password;
    private byte[]? _png;
    private bool _shown;
    private readonly PassLockLifecycleService _passLockLifecycle;
    private IDisposable? _protectedDialogRegistration;

    internal WifiNetworkShareWindow(WifiConfigurationSnapshot snapshot, WifiConfiguredInterface network,
        WifiNetworkCredentialService credentialService)
    {
        InitializeComponent();
        _snapshot = snapshot;
        _network = network;
        _credentialService = credentialService;
        _passLockLifecycle = ((App)Application.Current).Services.GetRequiredService<PassLockLifecycleService>();
        NetworkNameText.Text = network.Ssid;
        BandText.Text = network.BandDisplay;
        SecurityText.Text = network.SecurityDisplay;
        VisibilityText.Text = network.Hidden == "Enabled" ? "Hidden" : "Visible";
        Loaded += (_, _) =>
        {
            _protectedDialogRegistration = _passLockLifecycle.RegisterProtectedDialog(SecureForPassLock);
            LoadCredentialAsync(this, new RoutedEventArgs());
        };
        Closed += (_, _) => { _protectedDialogRegistration?.Dispose(); ClearSensitiveState(); };
    }

    private async void LoadCredentialAsync(object sender, RoutedEventArgs e)
    {
        StatusText.Text = "Retrieving the current password from the router…";
        WifiNetworkCredentialResult credential = await _credentialService.ReadAsync(_snapshot, _network);
        if (!credential.IsAvailable || credential.Password is null)
        {
            StatusText.Text = credential.Message;
            DisableCredentialActions();
            return;
        }
        _password = credential.Password;
        string? payload = WifiNetworkSharing.BuildPayload(_network, _password);
        _png = payload is null ? null : WifiNetworkSharing.CreatePng(payload);
        if (_png is null)
        {
            StatusText.Text = "A QR code cannot be generated for this security configuration.";
            DisableCredentialActions();
            return;
        }
        using var stream = new MemoryStream(_png, writable: false);
        var image = new BitmapImage();
        image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.StreamSource = stream; image.EndInit(); image.Freeze();
        QrImage.Source = image;
        StatusText.Text = "Current configuration verified. Nothing has been copied or saved.";
    }

    private void ShowPassword_Click(object sender, RoutedEventArgs e)
    {
        if (_password is null) return;
        _shown = !_shown;
        CurrentPasswordText.Text = _shown ? _password : "••••••••";
        ShowPasswordButton.Content = _shown ? "Hide" : "Show";
    }

    private void CopyPassword_Click(object sender, RoutedEventArgs e)
    {
        if (_password is null) return;
        Clipboard.SetText(_password);
        StatusText.Text = "Password copied to the clipboard.";
    }

    private void CopyQr_Click(object sender, RoutedEventArgs e)
    {
        if (QrImage.Source is not BitmapSource image) return;
        Clipboard.SetImage(image);
        StatusText.Text = "QR code copied to the clipboard.";
    }

    private void SaveQr_Click(object sender, RoutedEventArgs e)
    {
        if (_png is null) return;
        var dialog = new SaveFileDialog { Filter = "PNG image (*.png)|*.png", FileName = "wifi-network.png", AddExtension = true, DefaultExt = ".png" };
        if (dialog.ShowDialog(this) != true) return;
        File.WriteAllBytes(dialog.FileName, _png);
        StatusText.Text = "QR code saved as a PNG file.";
    }

    private void DisableCredentialActions()
    {
        ShowPasswordButton.IsEnabled = CopyPasswordButton.IsEnabled = CopyQrButton.IsEnabled = SaveQrButton.IsEnabled = false;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void ClearSensitiveState()
    {
        _password = null;
        _png = null;
        CurrentPasswordText.Text = string.Empty;
    }

    private void SecureForPassLock()
    {
        Dispatcher.BeginInvoke(() => { ClearSensitiveState(); Close(); });
    }
}
