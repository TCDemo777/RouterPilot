using System.Windows;
using RouterPilot.Models;
using RouterPilot.Services;

namespace RouterPilot.Views;

public partial class AdGuardHomeUpdateDialog : Window, System.ComponentModel.INotifyPropertyChanged
{
    public AdGuardHomeUpdateDialog(string installedVersion, AdGuardCommunityUpdateAvailability communityUpdate)
    {
        InstalledVersion = installedVersion;
        CommunityUpdate = communityUpdate;
        LatestVersion = communityUpdate.Version ?? "Not available";
        InstalledPrerelease = communityUpdate.Channel == AdGuardCommunityUpdateChannel.Testing;
        InitializeComponent();
        DataContext = this;
        if (InstalledPrerelease)
        {
            SelectRelease.IsChecked = false;
            SelectRelease.IsEnabled = false;
            BetaChannelNotice.Visibility = Visibility.Visible;
            BetaWarning.Visibility = Visibility.Visible;
        }
        OptionsChanged(this, new RoutedEventArgs());
    }

    public string InstalledVersion { get; }
    public string LatestVersion { get; }
    public AdGuardCommunityUpdateAvailability CommunityUpdate { get; }
    public bool InstalledPrerelease { get; }
    public string LatestVersionLabel => InstalledPrerelease ? "COMMUNITY TESTING" : "COMMUNITY STABLE";
    public bool SelectSpecificRelease => SelectRelease.IsChecked == true;
    public string CommandPreview => InstalledPrerelease
        ? AdGuardHomeUpdaterCommand.BuildTesting(CommunityUpdate.ScriptSha256 ?? string.Empty)
        : AdGuardHomeUpdaterCommand.BuildStable(SelectSpecificRelease);

    private void OptionsChanged(object sender, RoutedEventArgs e)
    {
        if (BetaWarning is null) return;
        OpenButton.IsEnabled = !InstalledPrerelease || BetaRiskAcknowledgement.IsChecked == true;
        OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(CommandPreview)));
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e) => PropertyChanged?.Invoke(this, e);
    private void Open_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
