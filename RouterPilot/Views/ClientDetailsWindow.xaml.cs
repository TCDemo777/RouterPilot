using System;
using System.Windows;
using RouterPilot.Models;

namespace RouterPilot.Views;

public partial class ClientDetailsWindow : Window
{
    public ClientDetailsWindow(ClientInfo client, bool allowLiveRefresh = true)
    {
        InitializeComponent();
        DetailsPanel.CloseRequested += DetailsPanel_CloseRequested;
        DetailsPanel.InitializeClient(client, allowLiveRefresh);
        Closed += (_, _) => DetailsPanel.ClearClient();
    }

    private void DetailsPanel_CloseRequested(object? sender, EventArgs e) => Close();
}
