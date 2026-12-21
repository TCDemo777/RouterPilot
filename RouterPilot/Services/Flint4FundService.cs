using System.Net.Http;
using System.Text.Json;
using System.IO;
using RouterPilot.Models;

namespace RouterPilot.Services;

/// <summary>Reads the public aggregate fund document only when the About page is opened.</summary>
public sealed class Flint4FundService
{
    internal static readonly Uri ProgressUri = new("https://raw.githubusercontent.com/TCDemo777/RouterPilot/master/docs/community/flint4-fund.json");
    internal static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(5);
    private readonly HttpClient _client;
    private readonly string _cachePath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TimeProvider _clock;
    private Flint4FundSnapshot _current = Flint4FundSnapshot.Unavailable;
    private DateTimeOffset? _fetchedAt;
    public DateTimeOffset? LastSuccessfulRefresh => _fetchedAt;

    public Flint4FundService(HttpClient client, ApplicationDataPathProvider paths)
        : this(client, paths, TimeProvider.System)
    {
    }

    public Flint4FundService(HttpClient client, ApplicationDataPathProvider paths, TimeProvider clock)
    {
        _client = client;
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _cachePath = Path.Combine(paths.CurrentPath, "flint4-fund-cache.json");
        _current = ChooseLatestConfirmed(LoadBundledSnapshot(), LoadCachedSnapshot());
    }
    public Flint4FundSnapshot Current => _current;

    public Task<Flint4FundSnapshot> GetCurrentAsync(CancellationToken cancellationToken = default) => GetCurrentAsync(false, cancellationToken);

    public async Task<Flint4FundSnapshot> GetCurrentAsync(bool forceRefresh, CancellationToken cancellationToken = default)
    {
        if (!forceRefresh && _fetchedAt is DateTimeOffset fetched && _clock.GetUtcNow() - fetched < CacheLifetime)
            return _current;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!forceRefresh && _fetchedAt is DateTimeOffset refreshed && _clock.GetUtcNow() - refreshed < CacheLifetime)
                return _current;

            using var request = new HttpRequestMessage(HttpMethod.Get, ProgressUri);
            request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = forceRefresh, NoStore = forceRefresh };
            using HttpResponseMessage response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.NotModified)
            {
                _fetchedAt = _clock.GetUtcNow();
                return _current;
            }
            string rawJson = response.IsSuccessStatusCode
                ? await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)
                : string.Empty;
            if (!response.IsSuccessStatusCode || !TryParse(rawJson, out Flint4FundSnapshot parsed))
                return PreserveLastKnown();

            _current = ChooseLatestConfirmed(_current, parsed);
            if (ReferenceEquals(_current, parsed))
                SaveCachedSnapshot(rawJson);
            _fetchedAt = _clock.GetUtcNow();
            return _current;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (HttpRequestException) { return PreserveLastKnown(); }
        catch (JsonException) { return PreserveLastKnown(); }
        finally { _gate.Release(); }
    }

    public static bool TryParse(string json, out Flint4FundSnapshot snapshot)
    {
        snapshot = Flint4FundSnapshot.Unavailable;
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("schemaVersion", out JsonElement schema) || schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out int schemaVersion) || schemaVersion != 1 ||
                !root.TryGetProperty("campaignId", out JsonElement campaignId) || campaignId.ValueKind != JsonValueKind.String || campaignId.GetString() != "flint4-development-fund" ||
                !root.TryGetProperty("currency", out JsonElement currency) || currency.ValueKind != JsonValueKind.String || currency.GetString() != "USD" ||
                !root.TryGetProperty("targetAmount", out JsonElement target) || target.ValueKind != JsonValueKind.Number || !target.TryGetDecimal(out decimal targetAmount) || targetAmount <= 0 ||
                !root.TryGetProperty("campaignStatus", out JsonElement status) || status.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(status.GetString()))
                return false;

            decimal? amount = null;
            if (root.TryGetProperty("confirmedAmount", out JsonElement amountElement) && amountElement.ValueKind != JsonValueKind.Null)
            {
                if (amountElement.ValueKind != JsonValueKind.Number || !amountElement.TryGetDecimal(out decimal parsedAmount) || parsedAmount < 0)
                    return false;
                amount = parsedAmount;
            }

            DateTimeOffset? lastUpdated = null;
            if (root.TryGetProperty("lastUpdated", out JsonElement updatedElement) && updatedElement.ValueKind != JsonValueKind.Null)
            {
                if (updatedElement.ValueKind != JsonValueKind.String || !DateTimeOffset.TryParse(updatedElement.GetString(), out DateTimeOffset parsedUpdated))
                    return false;
                lastUpdated = parsedUpdated;
            }

            string? message = root.TryGetProperty("message", out JsonElement messageElement) && messageElement.ValueKind == JsonValueKind.String
                ? messageElement.GetString()?.Trim() : null;
            snapshot = new(amount, targetAmount, lastUpdated, status.GetString()!.Trim(), message);
            return true;
        }
        catch (Exception exception) when (exception is JsonException or FormatException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Returns the newest complete aggregate; null update dates never displace dated confirmations.</summary>
    public static Flint4FundSnapshot ChooseLatestConfirmed(Flint4FundSnapshot first, Flint4FundSnapshot second)
    {
        if (!first.IsAvailable) return second;
        if (!second.IsAvailable) return first;
        if (second.LastUpdated is null) return first;
        if (first.LastUpdated is null || second.LastUpdated >= first.LastUpdated) return second;
        return first;
    }

    private Flint4FundSnapshot LoadBundledSnapshot()
    {
        foreach (string path in new[]
                 {
                     Path.Combine(AppContext.BaseDirectory, "Assets", "flint4-fund.json"),
                     Path.Combine(Directory.GetCurrentDirectory(), "docs", "community", "flint4-fund.json")
                 })
        {
            try
            {
                if (File.Exists(path) && TryParse(File.ReadAllText(path), out Flint4FundSnapshot snapshot))
                    return snapshot;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }

        return Flint4FundSnapshot.Unavailable;
    }

    private Flint4FundSnapshot LoadCachedSnapshot()
    {
        try
        {
            return File.Exists(_cachePath) && TryParse(File.ReadAllText(_cachePath), out Flint4FundSnapshot snapshot)
                ? snapshot : Flint4FundSnapshot.Unavailable;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return Flint4FundSnapshot.Unavailable; }
    }

    private void SaveCachedSnapshot(string rawJson)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_cachePath)!);
            File.WriteAllText(_cachePath, rawJson);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }

    private Flint4FundSnapshot PreserveLastKnown()
    {
        if (_current.IsAvailable)
            _current = _current with { IsStale = true };
        return _current;
    }
}
