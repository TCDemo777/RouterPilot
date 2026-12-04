namespace RouterPilot.Services;

/// <summary>Protects the cached token from late rejection responses.</summary>
internal sealed class AdGuardTokenState
{
    private readonly object _sync = new();
    private string? _token;

    public string? Current
    {
        get { lock (_sync) return _token; }
    }

    public void Set(string token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        lock (_sync) _token = token;
    }

    public bool TryInvalidate(string rejectedToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rejectedToken);
        lock (_sync)
        {
            if (!string.Equals(_token, rejectedToken, StringComparison.Ordinal)) return false;
            _token = null;
            return true;
        }
    }
}
