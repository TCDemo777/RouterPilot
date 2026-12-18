using System.Windows;
using System.Windows.Input;

namespace RouterPilot.Views;

public partial class PassLockChangePinWindow : Window
{
    private string? _newPin;

    public PassLockChangePinWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => NewPinInput.Focus();
        Closed += (_, _) => { NewPinInput.Clear(); ConfirmPinInput.Clear(); };
    }

    internal string? TakeNewPin()
    {
        string? pin = _newPin;
        _newPin = null;
        return pin;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        string pin = NewPinInput.Password;
        string confirmation = ConfirmPinInput.Password;
        if (pin.Length != 4 || !pin.All(char.IsAsciiDigit))
        {
            ErrorText.Text = "Enter a four-digit PIN.";
            NewPinInput.Clear();
            ConfirmPinInput.Clear();
            NewPinInput.Focus();
            return;
        }
        if (!string.Equals(pin, confirmation, StringComparison.Ordinal))
        {
            ErrorText.Text = "The PIN entries do not match.";
            NewPinInput.Clear();
            ConfirmPinInput.Clear();
            NewPinInput.Focus();
            return;
        }

        _newPin = pin;
        NewPinInput.Clear();
        ConfirmPinInput.Clear();
        DialogResult = true;
    }

    private void PinInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Save_Click(sender, new RoutedEventArgs());
    }
}
