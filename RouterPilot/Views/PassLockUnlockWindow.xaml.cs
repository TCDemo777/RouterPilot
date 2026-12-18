using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using RouterPilot.Services;

namespace RouterPilot.Views;
public partial class PassLockUnlockWindow : Window
{
    private readonly PassLockService _passLock;
    private readonly bool _orphanRecovery;
    private readonly PassLockDiagnostics? _diagnostics;
    private bool _authenticated;
    private bool _authenticationInProgress;
    private readonly CancellationTokenSource _authenticationCancellation = new();
    internal PassLockUnlockWindow(PassLockService passLock, string area, bool orphanRecovery = false)
    {
        InitializeComponent();
        _passLock = passLock;
        _orphanRecovery = orphanRecovery;
        _diagnostics = Application.Current is App app ? app.Services.GetService<PassLockDiagnostics>() : null;
        MessageText.Text = orphanRecovery ? "Enter your existing PassLock PIN to verify and repair the inconsistent local state." : $"Enter your PassLock PIN to access {area}.";
        Loaded += (_, _) => { _diagnostics?.Record("auth.dialog.opened", destination: orphanRecovery ? "recovery" : area); PinInput.Focus(); };
        Closed += (_, _) =>
        {
            _authenticationCancellation.Cancel();
            _authenticationCancellation.Dispose();
            _diagnostics?.Record("auth.dialog.closed", destination: orphanRecovery ? "recovery" : area,
                reason: _authenticated ? "authenticated" : "cancelled-or-rejected", succeeded: _authenticated);
        };
        _diagnostics?.Record("auth.dialog.created", destination: orphanRecovery ? "recovery" : area);
    }
    private async void Unlock_Click(object sender, RoutedEventArgs e)
    {
        if (_authenticationInProgress) return;
        _authenticationInProgress = true;
        ErrorText.Text = string.Empty;
        _diagnostics?.Record("auth.request.started", destination: _orphanRecovery ? "recovery" : "protected-area");
        string pin = PinInput.Password;
        Button? unlockButton = sender as Button;
        PinInput.Clear();
        PinInput.IsEnabled = false;
        if (unlockButton is not null) unlockButton.IsEnabled = false;
        bool unlocked = false;
        try
        {
            unlocked = _orphanRecovery
                ? await _passLock.TryUnlockOrphanedVerifierAsync(pin, _authenticationCancellation.Token)
                : await _passLock.TryUnlockAsync(pin, _authenticationCancellation.Token);
        }
        catch (InvalidOperationException)
        {
            if (IsVisible) ErrorText.Text = "PassLock state cannot be verified. Full local profile recovery is required.";
        }
        catch (OperationCanceledException)
        {
            unlocked = false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException)
        {
            if (IsVisible) ErrorText.Text = "PassLock could not verify the PIN. Protection remains locked.";
        }
        finally
        {
            pin = string.Empty;
            _authenticationInProgress = false;
            if (IsLoaded)
            {
                PinInput.IsEnabled = true;
                if (unlockButton is not null) unlockButton.IsEnabled = true;
            }
        }
        if (!IsVisible) return;
        _diagnostics?.Record("auth.request.completed", succeeded: unlocked);
        if (unlocked && !_passLock.IsLocked) { _authenticated = true; DialogResult = true; return; }
        if (string.IsNullOrEmpty(ErrorText.Text)) ErrorText.Text = "Incorrect PIN or temporarily delayed after failed attempts.";
    }
    private void PinInput_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) Unlock_Click(sender, e); }
}
