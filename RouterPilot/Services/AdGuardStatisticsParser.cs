using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using RouterPilot.Models;

namespace RouterPilot.Services;

/// <summary>
/// Deterministically maps AdGuard statistics responses to RouterPilot models.
/// Transport, authentication, retries, and failure handling remain with RouterManager.
/// </summary>
internal static class AdGuardStatisticsParser
{
    internal static AdGuardStatistics Parse(string json, DateTime now)
    {
        AdGuardStatistics stats = CreateUnavailableStatistics();

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return stats;
        }

        using (document)
        {
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            return stats;

        if (root.TryGetProperty("num_dns_queries", out JsonElement queries) &&
            TryGetInteger(queries, out int totalQueries))
        {
            stats.TotalQueries = totalQueries;
        }

        if (root.TryGetProperty("num_blocked_filtering", out JsonElement blocked) &&
            TryGetInteger(blocked, out int blockedQueries))
        {
            stats.BlockedQueries = blockedQueries;
        }

        if (root.TryGetProperty("avg_processing_time", out JsonElement averageProcessingTime) &&
            TryGetNonNegativeFiniteDouble(averageProcessingTime, out double seconds))
        {
            // AdGuard Home's /control/stats contract reports this duration in
            // seconds; retain the source unit until presentation.
            stats.AverageProcessingTimeSeconds = seconds;
        }

        stats.QueryHistoryTimeUnits = GetStringProperty(root, "time_units", "hours");
        stats.QueryHistory = ParseQueryHistory(
            root,
            stats.QueryHistoryTimeUnits,
            now,
            out bool hasCompatibleBlockedHistory);
        stats.HasCompatibleBlockedHistory = hasCompatibleBlockedHistory;
        stats.TopClients = ParseRankedItems(root, "top_clients");
        stats.TopQueriedDomains = ParseRankedItems(root, "top_queried_domains");
        stats.TopBlockedDomains = ParseRankedItems(root, "top_blocked_domains");

        Debug.WriteLine($"Queries: {stats.TotalQueries}");
        Debug.WriteLine($"Blocked: {stats.BlockedQueries}");
        Debug.WriteLine($"Top clients: {stats.TopClients.Count}");
        Debug.WriteLine($"Top requested: {stats.TopQueriedDomains.Count}");
        Debug.WriteLine($"Top blocked: {stats.TopBlockedDomains.Count}");

        return stats;
        }
    }

    internal static AdGuardStatistics CreateUnavailableStatistics() => new()
    {
        TotalQueries = -1,
        BlockedQueries = -1,
        QueryHistory = new List<AdGuardTimePoint>()
    };

    private static List<AdGuardRankedItem> ParseRankedItems(JsonElement root, string propertyName)
    {
        var result = new List<AdGuardRankedItem>();

        if (!root.TryGetProperty(propertyName, out JsonElement value)) return result;

        if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;

                // AdGuard Home normally returns one-property objects,
                // for example {"example.com": 42}.
                foreach (JsonProperty property in item.EnumerateObject())
                {
                    if (TryGetInteger(property.Value, out int propertyCount))
                    {
                        result.Add(new AdGuardRankedItem { Name = property.Name, Count = propertyCount });
                    }
                }

                // Also accept named object schemas used by forks.
                string name = GetStringProperty(item, "name", string.Empty);
                if (name.Length == 0) name = GetStringProperty(item, "domain", string.Empty);
                if (name.Length == 0) name = GetStringProperty(item, "client", string.Empty);

                if (name.Length > 0 && TryGetNamedInteger(item, out int namedCount))
                {
                    result.Add(new AdGuardRankedItem { Name = name, Count = namedCount });
                }
            }
        }
        else if (value.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in value.EnumerateObject())
            {
                if (TryGetInteger(property.Value, out int mappedCount))
                {
                    result.Add(new AdGuardRankedItem { Name = property.Name, Count = mappedCount });
                }
            }
        }

        return result
            .Where(item => !string.IsNullOrWhiteSpace(item.Name))
            .GroupBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .Select(group => new AdGuardRankedItem { Name = group.Key, Count = group.Sum(item => item.Count) })
            .OrderByDescending(item => item.Count)
            .Take(10)
            .ToList();
    }

    private static bool TryGetNamedInteger(JsonElement item, out int value)
    {
        foreach (string propertyName in new[] { "count", "queries", "value", "num" })
        {
            if (item.TryGetProperty(propertyName, out JsonElement property) &&
                TryGetInteger(property, out value))
            {
                return true;
            }
        }

        value = 0;
        return false;
    }

    private static bool TryGetInteger(JsonElement value, out int result)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out result)) return true;

        if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out result)) return true;

        result = 0;
        return false;
    }

    private static bool TryGetNonNegativeFiniteDouble(JsonElement value, out double result)
    {
        double parsedValue = 0;
        bool parsed = value.ValueKind == JsonValueKind.Number
            ? value.TryGetDouble(out parsedValue)
            : value.ValueKind == JsonValueKind.String && double.TryParse(
                value.GetString(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out parsedValue);

        if (parsed && double.IsFinite(parsedValue) && parsedValue >= 0)
        {
            result = parsedValue;
            return true;
        }

        result = 0;
        return false;
    }

    private static List<AdGuardTimePoint> ParseQueryHistory(
        JsonElement root,
        string timeUnits,
        DateTime now,
        out bool hasCompatibleBlockedHistory)
    {
        var history = new List<AdGuardTimePoint>();
        hasCompatibleBlockedHistory = false;

        if (!root.TryGetProperty("dns_queries", out JsonElement queryArray) ||
            queryArray.ValueKind != JsonValueKind.Array)
        {
            Debug.WriteLine("AdGuard statistics did not contain a dns_queries array.");
            return history;
        }

        if (!HasValidCountValues(queryArray))
        {
            Debug.WriteLine("AdGuard statistics contained invalid DNS history counts.");
            return history;
        }

        hasCompatibleBlockedHistory =
            root.TryGetProperty("blocked_filtering", out JsonElement blockedArray) &&
            blockedArray.ValueKind == JsonValueKind.Array &&
            blockedArray.GetArrayLength() == queryArray.GetArrayLength() &&
            HasCompatibleBlockedCounts(queryArray, blockedArray);

        int pointCount = queryArray.GetArrayLength();
        int startIndex = Math.Max(0, pointCount - 120);

        for (int index = startIndex; index < pointCount; index++)
        {
            int queryCount = GetArrayInteger(queryArray, index);
            int blockedCount = 0;

            if (hasCompatibleBlockedHistory)
            {
                blockedCount = GetArrayInteger(blockedArray, index);
            }

            int intervalsAgo = pointCount - index - 1;
            DateTime timestamp = SubtractTimeInterval(now, timeUnits, intervalsAgo);

            history.Add(new AdGuardTimePoint
            {
                Timestamp = timestamp,
                Queries = queryCount,
                Blocked = blockedCount
            });
        }

        return history;
    }

    private static bool HasValidCountValues(JsonElement array)
    {
        foreach (JsonElement value in array.EnumerateArray())
        {
            if (TryGetInteger(value, out int integerValue) && integerValue >= 0)
                continue;

            if (value.ValueKind == JsonValueKind.Number &&
                value.TryGetInt64(out long longValue) &&
                longValue >= 0 &&
                longValue <= int.MaxValue)
                continue;

            return false;
        }

        return true;
    }

    private static bool HasCompatibleBlockedCounts(JsonElement queries, JsonElement blocked)
    {
        for (int index = 0; index < queries.GetArrayLength(); index++)
        {
            int queryCount = GetArrayInteger(queries, index);
            int blockedCount = GetArrayInteger(blocked, index);
            if (blockedCount < 0 || blockedCount > queryCount)
                return false;
        }

        return true;
    }

    private static int GetArrayInteger(JsonElement array, int index)
    {
        JsonElement value = array[index];

        if (TryGetInteger(value, out int integerValue)) return integerValue;

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long longValue))
        {
            if (longValue > int.MaxValue) return int.MaxValue;
            if (longValue < int.MinValue) return int.MinValue;
            return (int)longValue;
        }

        return 0;
    }

    private static string GetStringProperty(JsonElement root, string propertyName, string fallbackValue)
    {
        if (root.TryGetProperty(propertyName, out JsonElement property) &&
            property.ValueKind == JsonValueKind.String)
        {
            string? value = property.GetString();
            if (!string.IsNullOrWhiteSpace(value)) return value;
        }

        return fallbackValue;
    }

    private static DateTime SubtractTimeInterval(DateTime timestamp, string timeUnits, int intervalCount) =>
        timeUnits.ToLowerInvariant() switch
        {
            "seconds" => timestamp.AddSeconds(-intervalCount),
            "minutes" => timestamp.AddMinutes(-intervalCount),
            "days" => timestamp.AddDays(-intervalCount),
            "months" => timestamp.AddMonths(-intervalCount),
            _ => timestamp.AddHours(-intervalCount)
        };
}
