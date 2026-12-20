using System;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using RouterPilot.Models;
using RouterPilot.Services;

namespace RouterPilot.Views;

public partial class ClientDetailsWindow : Window
{
    private readonly PassLockService _passLock;

    public ClientDetailsWindow(ClientInfo client, bool allowLiveRefresh = true)
    {
        InitializeComponent();
        _passLock = ((App)Application.Current).Services.GetRequiredService<PassLockService>();
        _passLock.Locked += PassLock_Locked;
        DetailsPanel.CloseRequested += DetailsPanel_CloseRequested;
        DetailsPanel.InitializeClient(client, allowLiveRefresh);
        Closed += (_, _) => { _passLock.Locked -= PassLock_Locked; DetailsPanel.ClearClient(); };
    }

    private void DetailsPanel_CloseRequested(object? sender, EventArgs e) => Close();

    private void PassLock_Locked(object? sender, EventArgs e)
    {
        if (!_passLock.RequiresUnlock(PassLockArea.Devices)) return;
        if (Dispatcher.CheckAccess()) Close();
        else _ = Dispatcher.BeginInvoke(Close);
    }
}
