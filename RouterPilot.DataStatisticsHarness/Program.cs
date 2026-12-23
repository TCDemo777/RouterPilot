using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using RouterPilot.Models;
using RouterPilot.Services;
using RouterPilot.ViewModels;
using RouterPilot.Presentation;

static void Require(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

using JsonDocument hour = JsonDocument.Parse("""
{
  "period_seconds": 3600,
  "max_bytes": 600000000,
  "top_apps": [
    { "application_id": "0", "application_name": "http", "label": "HTTP/S", "icon": "", "upload": 10, "download": 90, "total": 100,
      "time_series": [{ "start_time": 1700000000, "end_time": 1700000300, "upload": 3, "download": 27, "total": 30 }] },
    { "application_id": "0", "application_name": "wireguard", "label": "WireGuard", "icon": null, "upload": 20, "download": 180, "total": 200,
      "time_series": [{ "start_time": 1700000000, "end_time": 1700000300, "upload": 6, "download": 54, "total": 60 }] }
  ]
}
""");
var hourSnapshot = DataStatisticsParser.ParseSnapshot(hour.RootElement);
Require(hourSnapshot.PeriodSeconds == 3600, "Hour period was not parsed.");
Require(hourSnapshot.TopApps.Count == 2, "Duplicate application ID rows collided.");
Require(hourSnapshot.TopApps[0].TimeSeries[0].EndTimeUtc!.Value.ToUnixTimeSeconds() - hourSnapshot.TopApps[0].TimeSeries[0].StartTimeUtc!.Value.ToUnixTimeSeconds() == 300, "Hour bucket was not parsed.");

using JsonDocument day = JsonDocument.Parse("""
{ "period_seconds": 86400, "max_bytes": 300000000000, "top_apps": [
  { "application_id": "app", "application_name": "example", "label": "Example", "upload": 100000000000, "download": 200000000000, "total": 300000000000,
    "time_series": [{ "start_time": 1700000000, "end_time": 1700007200, "upload": 1, "download": 2, "total": 3 }] }
] }
""");
var daySnapshot = DataStatisticsParser.ParseSnapshot(day.RootElement);
Require(daySnapshot.PeriodSeconds == 86400, "Day period was not parsed.");
using JsonDocument week = JsonDocument.Parse("""{ "period_seconds": 604800, "top_apps": [] }""");
var weekSnapshot = DataStatisticsParser.ParseSnapshot(week.RootElement);
Require(weekSnapshot.PeriodSeconds == 604800, "Week period was not parsed.");
Require(DataStatisticsViewModel.ArePeriodsStrictlyAligned(3600, "hour"), "Hour application responses should align.");
Require(DataStatisticsViewModel.ArePeriodsStrictlyAligned(86400, "day"), "Day application responses should align.");
Require(DataStatisticsViewModel.ArePeriodsStrictlyAligned(604800, "week"), "Week application responses should align.");
Require(!DataStatisticsViewModel.ArePeriodsStrictlyAligned(604800, "day"), "Mismatched application periods must be rejected.");
Require(!DataStatisticsViewModel.ArePeriodsStrictlyAligned(null, "week"), "Unknown application periods must be rejected.");
DateTimeOffset axisTime = new(2026, 12, 17, 0, 0, 0, TimeSpan.Zero);
double axisUnix = axisTime.ToUnixTimeSeconds();
Require(DataStatisticsViewModel.FormatApplicationAxisLabel(axisUnix, 604800, false) == "17 Dec",
    "Weekly chart ticks should show dates rather than repeated midnight times.");
Require(DataStatisticsViewModel.FormatApplicationAxisLabel(axisUnix, 86400, true).EndsWith("00:00", StringComparison.Ordinal),
    "Daily chart ticks crossing midnight should retain date context and time.");
Require(DataStatisticsViewModel.FormatApplicationAxisLabel(axisUnix, 3600, false) == "00:00",
    "Hourly chart ticks should use HH:mm formatting.");
Require(daySnapshot.TopApps[0].TotalBytes == 300000000000, "64-bit total was not parsed.");
Require(daySnapshot.TopApps[0].TimeSeries[0].EndTimeUtc!.Value.ToUnixTimeSeconds() - daySnapshot.TopApps[0].TimeSeries[0].StartTimeUtc!.Value.ToUnixTimeSeconds() == 7200, "Day bucket was not parsed.");

using JsonDocument malformed = JsonDocument.Parse("""{ "period_seconds": 999, "top_apps": null }""");
var malformedSnapshot = DataStatisticsParser.ParseSnapshot(malformed.RootElement);
Require(malformedSnapshot.TopApps.Count == 0 && malformedSnapshot.PeriodSeconds == 999, "Malformed response was not tolerated.");

using JsonDocument activeStatus = JsonDocument.Parse("""{ "system": { "flow_statistics_enabled": true, "dpi_info": { "status": "1" } } }""");
using JsonDocument disabledStatus = JsonDocument.Parse("""{ "system": { "flow_statistics_enabled": false } }""");
Require(DataStatisticsParser.ParseStatus(activeStatus.RootElement).IsDpiActive, "Active status was not parsed.");
Require(DataStatisticsParser.ParseStatus(disabledStatus.RootElement).FlowStatisticsEnabled is false, "Disabled status was not parsed.");

using JsonDocument fullHour = JsonDocument.Parse("""
{
  "time": "hour",
  "applications": [
    { "application_id": "-1", "application_name": "all_traffic", "label": "All traffic", "upload": 200000000000, "download": 300000000000, "total": 500000000000, "icon": "" },
    { "application_id": "0", "application_name": "http", "label": "HTTP/S", "upload": 10, "download": 90, "total": 100, "packets": 15, "icon": "" },
    { "application_id": "0", "application_name": "quic", "label": "QUIC", "upload": 20, "download": 180, "total": 200, "icon": "" },
    { "application_id": "malformed", "application_name": "partial", "total": "not-a-number" },
    "not-an-application"
  ]
}
""");
var fullHourSnapshot = DataStatisticsParser.ParseFullSnapshot(fullHour.RootElement);
Require(fullHourSnapshot.Period == "hour", "Full table hour period was not parsed.");
Require(fullHourSnapshot.Aggregate?.TotalBytes == 500000000000, "All traffic aggregate was not extracted.");
Require(fullHourSnapshot.Applications.Count == 3, "Aggregate or malformed rows were handled incorrectly.");
Require(fullHourSnapshot.Applications.Count(row => row.ApplicationId == "0") == 2, "Duplicate application ID rows collided in full table.");
Require(fullHourSnapshot.Applications.Single(row => row.ApplicationName == "quic").PacketCount is null, "Missing packets were not tolerated.");
Require(fullHourSnapshot.Applications.Single(row => row.ApplicationName == "partial").TotalBytes == 0, "Malformed numeric field was not tolerated.");
using JsonDocument policyTable = JsonDocument.Parse("""
{ "time":"hour", "applications":[
  {"application_id":"a","application_name":"allowed_app","label":"Allowed App","application_block":false},
  {"application_id":"b","application_name":"blocked_app","label":"Blocked App","application_block":true},
  {"application_id":"c","application_name":"unknown_app","label":"Unknown App"}
] }
""");
ApplicationTrafficRow[] policyRows = DataStatisticsParser.ParseFullSnapshot(policyTable.RootElement).Applications.ToArray();
Require(policyRows.Single(row => row.ApplicationName == "allowed_app").IsBlocked == false &&
        policyRows.Single(row => row.ApplicationName == "blocked_app").IsBlocked == true &&
        policyRows.Single(row => row.ApplicationName == "unknown_app").IsBlocked is null,
    "Full table block state distinguishes authoritative allowed, blocked and unknown values.");
using JsonDocument robloxDetail = JsonDocument.Parse("""{"application_id":"router-roblox","application_name":"ROBLOX","application_block":true}""");
ApplicationTrafficDetail parsedRoblox = DataStatisticsParser.ParseApplicationDetail(robloxDetail.RootElement);
Require(parsedRoblox.ApplicationId == "router-roblox" && parsedRoblox.ApplicationName == "ROBLOX" && parsedRoblox.IsBlocked == true,
    "The application details payload parses ROBLOX application_block as the authoritative Blocked state.");
ApplicationTrafficTableSummary appSummary = DataStatisticsViewModel.SummarizeApplications(policyRows);
Require(appSummary is { Detected: 3, Allowed: 1, Blocked: 1, Unknown: 1 },
    "Application traffic summary counts unknown policy separately without assuming Allowed.");
ApplicationTrafficRow allowedApplication = policyRows.Single(row => row.ApplicationName == "allowed_app");
ApplicationTrafficRow blockedApplication = policyRows.Single(row => row.ApplicationName == "blocked_app");
ApplicationTrafficRow unknownApplication = policyRows.Single(row => row.ApplicationName == "unknown_app");
unknownApplication.ProtectionStateAvailability = ApplicationProtectionStateAvailability.Unavailable;
Require(DataStatisticsViewModel.MatchesApplicationSearch(allowedApplication, "allowed_app") &&
        DataStatisticsViewModel.MatchesApplicationSearch(allowedApplication, "Allowed App") &&
        !DataStatisticsViewModel.MatchesApplicationSearch(allowedApplication, "Blocked App"),
    "Application search matches canonical names and labels without cross-matching rows.");
Require(DataStatisticsViewModel.MatchesApplicationFilter(allowedApplication, "Allowed") &&
        !DataStatisticsViewModel.MatchesApplicationFilter(allowedApplication, "Blocked") &&
        DataStatisticsViewModel.MatchesApplicationFilter(blockedApplication, "Blocked") &&
        DataStatisticsViewModel.MatchesApplicationFilter(unknownApplication, "Unknown") &&
        DataStatisticsViewModel.MatchesApplicationFilter(unknownApplication, "All"),
    "All, Allowed, Blocked and Unknown filters use authoritative nullable state.");
unknownApplication.ProtectionStateAvailability = ApplicationProtectionStateAvailability.Loading;
Require(!DataStatisticsViewModel.MatchesApplicationFilter(unknownApplication, "Allowed") &&
        !DataStatisticsViewModel.MatchesApplicationFilter(unknownApplication, "Blocked") &&
        !DataStatisticsViewModel.MatchesApplicationFilter(unknownApplication, "Unknown"),
    "Checking rows remain distinct from verified Allowed, Blocked and unavailable Unknown filter results.");
unknownApplication.ProtectionStateAvailability = ApplicationProtectionStateAvailability.Unavailable;
Require(!DataStatisticsViewModel.MatchesApplicationFilter(unknownApplication, "Allowed") &&
        DataStatisticsViewModel.MatchesApplicationFilter(unknownApplication, "Unknown"),
    "Genuinely unavailable state is removed from Allowed and Blocked filters and remains Unknown.");
allowedApplication.IsProtectionPending = true;
Require(allowedApplication.IsProtectionPending && !blockedApplication.IsProtectionPending,
    "Application mutation pending state is independent per row.");
Require(DataStatisticsViewModel.ArePeriodsAligned(3600, fullHourSnapshot.Period), "Hour periods should align.");
Require(DataStatisticsViewModel.ArePeriodsAligned(86400, "day"), "Day periods should align.");
Require(!DataStatisticsViewModel.ArePeriodsAligned(3600, "day"), "Period mismatch was not detected.");

using JsonDocument emptyFullTable = JsonDocument.Parse("""{ "time": "week", "applications": [] }""");
var emptyFullSnapshot = DataStatisticsParser.ParseFullSnapshot(emptyFullTable.RootElement);
Require(emptyFullSnapshot.Period == "week" && emptyFullSnapshot.Aggregate is null && emptyFullSnapshot.Applications.Count == 0,
    "Empty full table was not tolerated.");

using JsonDocument detail = JsonDocument.Parse("""
{
  "application_id": "0", "application_name": "example_protocol", "identifier": "example", "label": "Example",
  "url": "https://example.invalid", "desc": "Sanitised application description.", "logo": "", "application_block": false,
  "period_seconds": 3600, "total_upload": 200000000000, "total_download": 300000000000,
  "metadata": { "start_time": 1700000000, "end_time": 1700000300 },
  "mac_addresses": {
    "AA:BB:CC:DD:EE:FF": { "hostname": "Example device", "upload": 10, "download": 90, "total": 100, "packets": 5, "record_count": 2, "last_active_time": 1700000300, "last_active_relative": "recently" },
    "aabbccddeeff": { "hostname": "", "upload": 20, "download": 180, "total": 200, "record_count": 1 },
    "invalid-key": { "upload": 1, "download": 2, "total": 3 },
    "malformed": "not-an-object"
  },
  "time_series": [{ "start_time": 1700000000, "end_time": 1700000300, "upload": 30, "download": 270, "total": 300 }]
}
""");
var detailSnapshot = DataStatisticsParser.ParseApplicationDetail(detail.RootElement);
Require(detailSnapshot.ApplicationId == "0" && detailSnapshot.ApplicationName == "example_protocol", "Detail request key was not retained.");
Require(detailSnapshot.TotalBytes == 500000000000, "Large application detail counters were not added safely.");
Require(detailSnapshot.MetadataEndUtc?.ToUnixTimeSeconds() == 1700000300 && detailSnapshot.TimeSeries.Count == 1, "Detail metadata or time series was not parsed.");
Require(detailSnapshot.Devices.Count == 3, "MAC dictionary or malformed device handling failed.");
Require(detailSnapshot.Devices.Count(device => device.CanViewClient) == 2, "MAC normalization did not retain valid MAC keys.");
Require(detailSnapshot.Devices.First(device => device.Hostname == string.Empty && device.CanViewClient).PacketCount is null, "Missing device packets were not tolerated.");
Require(ClientIdentity.NormalizeMac("aa-bb-cc-dd-ee-ff") == "AABBCCDDEEFF", "ClientIdentity MAC normalization failed.");
Require(ApplicationProtectionVerification.Matches(detailSnapshot, false), "Block verification should accept the requested unblocked state.");
Require(!ApplicationProtectionVerification.Matches(detailSnapshot, true), "Verification mismatch should not report success.");
Require(ApplicationProtectionVerification.MatchesCurrentState(false, false) &&
        !ApplicationProtectionVerification.MatchesCurrentState(null, false) &&
        !ApplicationProtectionVerification.MatchesCurrentState(true, false),
    "Mutation dispatch requires a known current state matching the observed state.");
var capturedApplicationContext = new DataStatisticsContextStamp("router-a", 8);
Require(ApplicationProtectionVerification.IsSameRouterContext(capturedApplicationContext, "router-a", 8) &&
        !ApplicationProtectionVerification.IsSameRouterContext(capturedApplicationContext, "router-b", 8) &&
        !ApplicationProtectionVerification.IsSameRouterContext(capturedApplicationContext, "router-a", 9),
    "Application operation context checks reject profile changes and session invalidation.");

var blockedDetail = new ApplicationTrafficDetail { ApplicationId = "0", ApplicationName = "example_protocol", IsBlocked = true };
Require(ApplicationProtectionVerification.Matches(blockedDetail, true), "Block verification should accept the requested blocked state.");
Require(!ApplicationProtectionVerification.Matches(null, true), "Missing read-back detail should not report success.");

using JsonDocument emptyDetail = JsonDocument.Parse("""{ "application_id": "app", "application_name": "example", "mac_addresses": {} }""");
Require(DataStatisticsParser.ParseApplicationDetail(emptyDetail.RootElement).Devices.Count == 0, "Empty detail devices were not tolerated.");

Console.WriteLine("Data Statistics parser fixtures passed.");

var traffic = new TrafficSessionAccumulator();
DateTime t0 = DateTime.UnixEpoch;
Require(traffic.Add(new NetworkTrafficObservation(100, 50, t0, "wan")) is null, "Traffic baseline must not count lifetime bytes.");
var sample = traffic.Add(new NetworkTrafficObservation(300, 150, t0.AddSeconds(2), "wan"));
Require(sample is { DownloadBytesPerSecond: 100, UploadBytesPerSecond: 50 } && traffic.DownloadedBytes == 200 && traffic.UploadedBytes == 100,
    "Traffic deltas or session totals were incorrect.");
Require(traffic.Add(new NetworkTrafficObservation(250, 160, t0.AddSeconds(4), "wan")) is null && traffic.SampleCount == 1,
    "Counter reset must establish a new baseline without a negative rate.");
Require(traffic.Add(new NetworkTrafficObservation(350, 260, t0.AddSeconds(6), "wwan")) is null,
    "Interface changes must establish a new baseline.");
Require(traffic.Add(new NetworkTrafficObservation(350, 260, t0.AddSeconds(8), "wwan")) is { DownloadBytesPerSecond: 0, UploadBytesPerSecond: 0 },
    "A genuine zero-rate sample was not retained.");
Require(TrafficRateFormatter.Format(10_764) == "10.51 KiB/s" &&
        TrafficRateFormatter.Format(12_346) == "12.06 KiB/s" &&
        TrafficRateFormatter.Format(76_477) == "74.68 KiB/s" &&
        TrafficRateFormatter.Format(2_107_392) == "2.01 MiB/s",
    "Recent samples and main traffic figures share binary rate formatting and precision.");
var throttled = new TrafficSessionAccumulator();
Require(throttled.Add(new NetworkTrafficObservation(0, 0, t0, "wan")) is null,
    "Throttled traffic baseline must not count lifetime bytes.");
for (int second = 2; second <= 20; second += 2)
    Require(throttled.Add(new NetworkTrafficObservation(second * 100, second * 50, t0.AddSeconds(second), "wan"), second == 2 || second == 12) is not null,
        "Fast telemetry observation was not accepted.");
Require(throttled.DownloadedBytes == 2000 && throttled.UploadedBytes == 1000 &&
        throttled.SampleCount == 2 && throttled.History.Count == 2,
    "Throttled history must retain all byte deltas while keeping only selected samples.");

var recentWindow = new TrafficSessionAccumulator();
Require(recentWindow.GetMostRecentHistory(5).Count == 0, "An empty traffic session must have no recent samples.");
Require(recentWindow.Add(new NetworkTrafficObservation(0, 0, t0, "wan")) is null,
    "Recent-window baseline must not create a sample.");
for (int sampleIndex = 1; sampleIndex <= 7; sampleIndex++)
    Require(recentWindow.Add(new NetworkTrafficObservation(sampleIndex * 100, sampleIndex * 50, t0.AddSeconds(sampleIndex * 2), "wan")) is not null,
        "Recent-window sample was not retained.");
Require(recentWindow.GetMostRecentHistory(5).Count == 5 &&
        recentWindow.GetMostRecentHistory(5).First().TimestampUtc == t0.AddSeconds(6) &&
        recentWindow.GetMostRecentHistory(5).Last().TimestampUtc == t0.AddSeconds(14),
    "Recent traffic window must retain the five newest samples in chronological order.");
Require(recentWindow.History.Count == 7 && recentWindow.SampleCount == 7,
    "Recent traffic display window must not truncate underlying session history.");
Require(recentWindow.Add(new NetworkTrafficObservation(800, 400, t0.AddSeconds(16), "wan")) is not null &&
        recentWindow.GetMostRecentHistory(5).First().TimestampUtc == t0.AddSeconds(8) &&
        recentWindow.GetMostRecentHistory(5).Last().TimestampUtc == t0.AddSeconds(16) &&
        recentWindow.History.Count == 8,
    "Recent traffic window must advance without truncating underlying history.");
traffic.Reset();
Require(traffic.SampleCount == 0 && traffic.History.Count == 0 && traffic.Add(new NetworkTrafficObservation(1, 1, t0, "wan")) is null,
    "Traffic reset must be local and restore the baseline.");
Console.WriteLine("Traffic session fixtures passed.");

await RunReadSeamFixturesAsync();
await RunApplicationMutationFixturesAsync();
await RunApplicationStateCacheFixturesAsync();
await RunApplicationNameIdentityAndRevisionFixturesAsync();
await RunBoundedApplicationStateReadFixturesAsync();
RunViewModelPresentationFixtures();
await RunVirtualizedAnalyticsResponsivenessFixtureAsync();

static async Task RunApplicationMutationFixturesAsync()
{
    var context = new HarnessActiveRouterContext("router-a", 1);
    var allowed = new ApplicationTrafficDetail { ApplicationId = "a", ApplicationName = "synthetic-app", IsBlocked = false };
    var client = new FakeApplicationTrafficControlClient(allowed);
    var service = new DataStatisticsService(new ThrowingRouterManagerProvider(), new FakeDataStatisticsReader(), context,
        new FakeApplicationTrafficControlClientFactory(client));
    int stateNotifications = 0;
    bool? lastNotifiedState = null;
    service.ApplicationProtectionStateChanged += (_, state) =>
    {
        stateNotifications++;
        lastNotifiedState = state.IsBlocked;
    };
    ApplicationProtectionMutationResult success = await service.SetApplicationContentProtectionAsync("a", "synthetic-app", true, false);
    Require(success.Availability == ApplicationProtectionMutationAvailability.Succeeded && success.VerifiedDetail?.IsBlocked == true &&
            client.DispatchCount == 1 && client.ReadCount == 2 && stateNotifications == 2 && lastNotifiedState == true,
        "Mocked application mutation checks current state, dispatches once, verifies readback and publishes state changes.");
    ApplicationProtectionStateReadResult sharedState = await service.ReadApplicationProtectionStateAsync("a", "synthetic-app");
    Require(sharedState.IsBlocked == true && client.ReadCount == 2,
        "A verified mutation immediately updates the shared cached state used by table and detail presentations.");

    var staleClient = new FakeApplicationTrafficControlClient(allowed);
    var staleService = new DataStatisticsService(new ThrowingRouterManagerProvider(), new FakeDataStatisticsReader(),
        new HarnessActiveRouterContext("router-a", 1), new FakeApplicationTrafficControlClientFactory(staleClient));
    ApplicationProtectionMutationResult stale = await staleService.SetApplicationContentProtectionAsync("a", "synthetic-app", true, true);
    Require(stale.Availability == ApplicationProtectionMutationAvailability.StateChanged && staleClient.DispatchCount == 0,
        "A stale switch state is rejected before any router mutation dispatch.");

    var changedContext = new HarnessActiveRouterContext("router-a", 1);
    var preDispatchClient = new FakeApplicationTrafficControlClient(allowed);
    var preDispatchFactory = new FakeApplicationTrafficControlClientFactory(preDispatchClient) { OnOpen = () => changedContext.Switch("router-b") };
    var preDispatchService = new DataStatisticsService(new ThrowingRouterManagerProvider(), new FakeDataStatisticsReader(), changedContext, preDispatchFactory);
    ApplicationProtectionMutationResult beforeDispatch = await preDispatchService.SetApplicationContentProtectionAsync("a", "synthetic-app", true, false);
    Require(beforeDispatch.Availability == ApplicationProtectionMutationAvailability.ContextChanged && preDispatchClient.DispatchCount == 0,
        "A router-context change immediately before dispatch prevents the operation.");

    var duringContext = new HarnessActiveRouterContext("router-a", 1);
    var inFlightClient = new FakeApplicationTrafficControlClient(allowed) { OnWrite = () => duringContext.Switch("router-b") };
    var inFlightService = new DataStatisticsService(new ThrowingRouterManagerProvider(), new FakeDataStatisticsReader(), duringContext,
        new FakeApplicationTrafficControlClientFactory(inFlightClient));
    ApplicationProtectionMutationResult afterDispatch = await inFlightService.SetApplicationContentProtectionAsync("a", "synthetic-app", true, false);
    Require(afterDispatch.Availability == ApplicationProtectionMutationAvailability.ContextChanged &&
            inFlightClient.DispatchCount == 1 && inFlightClient.ReadCount == 2,
        "An already-dispatched operation completes readback but its stale-router result is not presented as current.");

    var failedVerificationClient = new FakeApplicationTrafficControlClient(allowed) { ForceReadback = allowed };
    var failedVerificationService = new DataStatisticsService(new ThrowingRouterManagerProvider(), new FakeDataStatisticsReader(),
        new HarnessActiveRouterContext("router-a", 1), new FakeApplicationTrafficControlClientFactory(failedVerificationClient));
    ApplicationProtectionMutationResult failedVerification = await failedVerificationService.SetApplicationContentProtectionAsync("a", "synthetic-app", true, false);
    Require(failedVerification.Availability == ApplicationProtectionMutationAvailability.VerificationFailed &&
            failedVerificationClient.DispatchCount == 1,
        "A write without matching router readback is not reported as successful.");

    var failedWriteClient = new FakeApplicationTrafficControlClient(allowed) { FailWrite = true };
    var failedWriteService = new DataStatisticsService(new ThrowingRouterManagerProvider(), new FakeDataStatisticsReader(),
        new HarnessActiveRouterContext("router-a", 1), new FakeApplicationTrafficControlClientFactory(failedWriteClient));
    ApplicationProtectionMutationResult failedWrite = await failedWriteService.SetApplicationContentProtectionAsync("a", "synthetic-app", true, false);
    Require(failedWrite.Availability == ApplicationProtectionMutationAvailability.WriteFailed &&
            failedWriteClient.DispatchCount == 1 && failedWriteClient.ReadCount == 1,
        "Failed application mutation is reported as failed and is never represented as verified success.");

    var gateClient = new FakeApplicationTrafficControlClient(allowed) { BlockFirstRead = true };
    var gateService = new DataStatisticsService(new ThrowingRouterManagerProvider(), new FakeDataStatisticsReader(),
        new HarnessActiveRouterContext("router-a", 1), new FakeApplicationTrafficControlClientFactory(gateClient));
    Task<ApplicationProtectionMutationResult> firstOperation = gateService.SetApplicationContentProtectionAsync("a", "synthetic-app", true, false);
    await gateClient.FirstReadEntered.Task;
    ApplicationProtectionMutationResult duplicate = await gateService.SetApplicationContentProtectionAsync("other-id", "SYNTHETIC-APP", true, false);
    Require(duplicate.Availability == ApplicationProtectionMutationAvailability.Busy && gateClient.DispatchCount == 0,
        "Concurrent requests for the same router application rule are rejected before dispatch.");
    gateClient.ReleaseFirstRead.TrySetResult();
    ApplicationProtectionMutationResult firstResult = await firstOperation;
    Require(firstResult.Availability == ApplicationProtectionMutationAvailability.Succeeded && gateClient.DispatchCount == 1,
        "The serialized application operation dispatches once and completes readback.");
}

static async Task RunApplicationStateCacheFixturesAsync()
{
    var detail = new ApplicationTrafficDetail { ApplicationId = "cache-id", ApplicationName = "cached-app", IsBlocked = true };
    var client = new FakeApplicationTrafficControlClient(detail);
    var factory = new FakeApplicationTrafficControlClientFactory(client);
    var context = new HarnessActiveRouterContext("router-cache", 5);
    var service = new DataStatisticsService(new ThrowingRouterManagerProvider(), new FakeDataStatisticsReader(),
        context, factory);
    int stateEvents = 0;
    service.ApplicationProtectionStateChanged += (_, _) => stateEvents++;

    Task<ApplicationProtectionStateReadResult> first = service.ReadApplicationProtectionStateAsync("cache-id", "cached-app");
    Task<ApplicationProtectionStateReadResult> concurrent = service.ReadApplicationProtectionStateAsync("cache-id", "cached-app");
    ApplicationProtectionStateReadResult[] results = await Task.WhenAll(first, concurrent);
    ApplicationProtectionStateReadResult cached = await service.ReadApplicationProtectionStateAsync("cache-id", "cached-app");
    Require(results.All(result => result.Availability == ApplicationProtectionStateAvailability.Available && result.IsBlocked == true) &&
            cached.Availability == ApplicationProtectionStateAvailability.Available && cached.IsBlocked == true,
        "Bounded policy reads return the authoritative application_block state.");
    Require(factory.OpenCount == 1 && client.ReadCount == 1 && stateEvents == 1,
        "Concurrent and subsequent state requests share one cached detail read and one state notification.");
    client.SetExternalPolicy(false);
    ApplicationProtectionStateReadResult externallyChanged = await service.ReadApplicationProtectionStateAsync(
        "cache-id", "cached-app", forceAuthoritativeRead: true);
    ApplicationProtectionStateReadResult externallyChangedCached = await service.ReadApplicationProtectionStateAsync(
        "cache-id", "cached-app");
    Require(externallyChanged.IsBlocked == false && externallyChangedCached.IsBlocked == false &&
            client.ReadCount == 2 && client.DispatchCount == 0,
        "An authoritative access-state refresh observes a router-side policy change without dispatching a write.");
    for (int cycle = 0; cycle < 10; cycle++)
    {
        client.SetExternalPolicy(cycle % 2 == 0);
        ApplicationProtectionStateReadResult refreshed = await service.ReadApplicationProtectionStateAsync(
            "cache-id", "cached-app", forceAuthoritativeRead: true);
        Require(refreshed.IsBlocked == (cycle % 2 == 0),
            "Repeated authoritative refreshes retain the current router policy state.");
    }
    Require(client.DispatchCount == 0,
        "Repeated authoritative refreshes never perform an unintended router configuration write.");
    context.Switch("router-cache-new");
    await service.ReadApplicationProtectionStateAsync("cache-id", "cached-app");
    Require(factory.OpenCount == 13 && client.ReadCount == 13,
        "Cached application policy does not cross a router-context change.");
    DataStatisticsContextStamp staleContext = new("router-cache", 5);
    ApplicationProtectionStateReadResult staleRead = await service.ReadApplicationProtectionStateAsync(
        "cache-id", "cached-app", expectedContext: staleContext);
    ApplicationProtectionMutationResult staleMutation = await service.SetApplicationContentProtectionAsync(
        "cache-id", "cached-app", false, true, expectedContext: staleContext);
    Require(staleRead.Availability == ApplicationProtectionStateAvailability.Unavailable &&
            staleMutation.Availability == ApplicationProtectionMutationAvailability.ContextChanged &&
            factory.OpenCount == 13 && client.DispatchCount == 0,
        "Stale view context is rejected before any application RPC or mutation dispatch.");

    var unknownClient = new FakeApplicationTrafficControlClient(new ApplicationTrafficDetail
    {
        ApplicationId = "unknown-id", ApplicationName = "unknown-app", IsBlocked = null
    });
    var unknownFactory = new FakeApplicationTrafficControlClientFactory(unknownClient);
    var unknownService = new DataStatisticsService(new ThrowingRouterManagerProvider(), new FakeDataStatisticsReader(),
        new HarnessActiveRouterContext("router-unknown", 1), unknownFactory);
    ApplicationProtectionStateReadResult unavailable = await unknownService.ReadApplicationProtectionStateAsync("unknown-id", "unknown-app");
    ApplicationProtectionStateReadResult unavailableCached = await unknownService.ReadApplicationProtectionStateAsync("unknown-id", "unknown-app");
    Require(unavailable.Availability == ApplicationProtectionStateAvailability.Unavailable &&
            unavailableCached.Availability == ApplicationProtectionStateAvailability.Unavailable &&
            unknownFactory.OpenCount == 1 && unknownClient.ReadCount == 1,
        "Missing authoritative block state stays Unknown and is cached to avoid repeated detail polling.");
}

static async Task RunBoundedApplicationStateReadFixturesAsync()
{
    var client = new FakeApplicationTrafficControlClient(
        new ApplicationTrafficDetail { IsBlocked = false }) { ReadDelay = TimeSpan.FromMilliseconds(40) };
    var service = new DataStatisticsService(new ThrowingRouterManagerProvider(), new FakeDataStatisticsReader(),
        new HarnessActiveRouterContext("router-bounded", 1), new FakeApplicationTrafficControlClientFactory(client));
    ApplicationProtectionStateReadResult[] results = await Task.WhenAll(Enumerable.Range(0, 12)
        .Select(index => service.ReadApplicationProtectionStateAsync($"id-{index}", $"app-{index}")).ToArray());
    Require(results.All(result => result.Availability == ApplicationProtectionStateAvailability.Available) &&
            client.MaxConcurrentReads == 3,
        "Visible application policy reads share a strict three-request concurrency bound.");
}

static async Task RunApplicationNameIdentityAndRevisionFixturesAsync()
{
    var oldReadEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var releaseOldRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    int robloxCalls = 0;
    var client = new FakeApplicationTrafficControlClient(new ApplicationTrafficDetail())
    {
        ReadHandler = async (id, name, token) =>
        {
            if (string.Equals(name, "roblox", StringComparison.OrdinalIgnoreCase) && id == "old-table-id" &&
                Interlocked.Increment(ref robloxCalls) == 1)
            {
                oldReadEntered.TrySetResult();
                await releaseOldRead.Task.WaitAsync(token);
                return new ApplicationTrafficDetail { ApplicationId = id, ApplicationName = name, IsBlocked = false };
            }
            return new ApplicationTrafficDetail { ApplicationId = "router-roblox-id", ApplicationName = "ROBLOX", IsBlocked = true };
        }
    };
    var context = new HarnessActiveRouterContext("router-roblox", 9);
    var service = new DataStatisticsService(new ThrowingRouterManagerProvider(), new FakeDataStatisticsReader(),
        context, new FakeApplicationTrafficControlClientFactory(client));
    Task<ApplicationProtectionStateReadResult> oldRead = service.ReadApplicationProtectionStateAsync("old-table-id", "roblox");
    await oldReadEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
    ApplicationTrafficDetailReadResult details = await service.ReadApplicationDetailAsync("details-id", "RoBlOx");
    releaseOldRead.TrySetResult();
    ApplicationProtectionStateReadResult stale = await oldRead;
    ApplicationProtectionStateReadResult shared = await service.ReadApplicationProtectionStateAsync("different-table-id", "roblox");
    Require(details.Detail?.IsBlocked == true && stale.IsBlocked == true && shared.IsBlocked == true &&
            shared.Availability == ApplicationProtectionStateAvailability.Available,
        "The ROBLOX details result and table identity share the newer verified Blocked state despite different IDs and casing.");
    Require(client.DispatchCount == 0,
        "Reading and synchronizing application access state never dispatches a router mutation.");
    ApplicationProtectionStateReadResult afterOlderTrafficSnapshot = service.CacheObservedApplicationProtectionState(
        "router-roblox", 9, "table-id", "roblox", isBlocked: false, revision: Math.Max(0, details.ProtectionStateRevision - 1));
    Require(afterOlderTrafficSnapshot.IsBlocked == true,
        "An older traffic-table application_block value cannot overwrite the newer verified details state.");

    var row = new ApplicationTrafficRow { ApplicationId = "table-id", ApplicationName = "roblox", IsBlocked = true,
        ProtectionStateAvailability = ApplicationProtectionStateAvailability.Available };
    var allowed = new ApplicationTrafficRow { ApplicationId = "allowed-id", ApplicationName = "Allowed fixture", IsBlocked = false,
        ProtectionStateAvailability = ApplicationProtectionStateAvailability.Available };
    var checking = new ApplicationTrafficRow { ApplicationId = "checking-id", ApplicationName = "Checking fixture",
        ProtectionStateAvailability = ApplicationProtectionStateAvailability.Loading };
    var unknown = new ApplicationTrafficRow { ApplicationId = "unknown-id", ApplicationName = "Unknown fixture",
        ProtectionStateAvailability = ApplicationProtectionStateAvailability.Unavailable };
    ApplicationTrafficRow[] mixed = [row, allowed, checking, unknown];
    Require(DataStatisticsViewModel.MatchesApplicationFilter(row, "Blocked") &&
            !DataStatisticsViewModel.MatchesApplicationFilter(row, "Allowed") &&
            !DataStatisticsViewModel.MatchesApplicationFilter(row, "Unknown") &&
            DataStatisticsViewModel.MatchesApplicationFilter(allowed, "Allowed") &&
            DataStatisticsViewModel.MatchesApplicationFilter(unknown, "Unknown") &&
            !DataStatisticsViewModel.MatchesApplicationFilter(checking, "Unknown"),
        "Verified Blocked/Allowed, Checking and unavailable Unknown rows have disjoint filter membership.");
    ApplicationTrafficTableSummary summary = DataStatisticsViewModel.SummarizeApplications(mixed);
    Require(summary is { Detected: 4, Allowed: 1, Blocked: 1, Unknown: 2 },
        "Mixed access-state counts retain Checking as unresolved rather than treating it as Allowed or Blocked.");
    Require(DataStatisticsViewModel.MatchesApplicationSearch(row, "ROBLOX") &&
            DataStatisticsViewModel.MatchesApplicationFilter(row, "Blocked"),
        "Search and the Blocked filter compose for the case-normalized ROBLOX row.");
}

static async Task RunReadSeamFixturesAsync()
{
    var activeReader = new FakeDataStatisticsReader
    {
        Traffic = _ => Task.FromResult(new NetworkTrafficSnapshot
        {
            InterfaceName = "wan",
            ReceivedBytes = 100,
            TransmittedBytes = 50,
            IsValid = true
        }),
        Status = _ => Task.FromResult(new DataStatisticsStatus
        {
            FlowStatisticsEnabled = true,
            DpiStatus = "1"
        }),
        TopApps = _ => Task.FromResult(new DataStatisticsSnapshot
        {
            PeriodSeconds = 3600,
            TopApps = [new ApplicationTrafficStat { ApplicationName = "http" }]
        })
    };
    DataStatisticsReadResult active = await CreateService(activeReader).ReadAsync();
    Require(active.Availability == DataStatisticsAvailability.Available &&
        active.Status?.IsDpiActive == true && active.Snapshot?.TopApps.Count == 1 &&
        active.TrafficSnapshot?.IsValid == true,
        "fake reader drives the real service's available classification without altering compatibility data");
    RequireFact(active, DataStatisticsCapabilitySupport.Supported,
        DataStatisticsOperatingState.EnabledAndDpiActive, DataStatisticsReadAvailability.Available,
        "router-a", 1, "active read exposes the supported, active, data-available fact with its captured context");
    Require(activeReader.Calls.SequenceEqual(["Open", "Traffic", "Status", "TopApps"]),
        "active normal refresh acquires one read session and performs the existing three reads in order");

    var disabledReader = new FakeDataStatisticsReader
    {
        Status = _ => Task.FromResult(new DataStatisticsStatus { FlowStatisticsEnabled = false })
    };
    DataStatisticsReadResult disabled = await CreateService(disabledReader).ReadAsync();
    Require(disabled.Availability == DataStatisticsAvailability.Disabled && !disabledReader.Calls.Contains("TopApps"),
        "disabled status remains distinct and skips the top-app read through the read seam");
    RequireFact(disabled, DataStatisticsCapabilitySupport.Supported,
        DataStatisticsOperatingState.Disabled, DataStatisticsReadAvailability.NotReadBecauseDisabled,
        "router-a", 1, "disabled remains supported and explains why top-app data was not read");

    var dpiInactiveReader = new FakeDataStatisticsReader
    {
        Status = _ => Task.FromResult(new DataStatisticsStatus { FlowStatisticsEnabled = true, DpiStatus = "0" })
    };
    DataStatisticsReadResult dpiInactive = await CreateService(dpiInactiveReader).ReadAsync();
    Require(dpiInactive.Availability == DataStatisticsAvailability.DpiInactive && !dpiInactiveReader.Calls.Contains("TopApps"),
        "inactive DPI remains distinct and skips the top-app read through the read seam");
    RequireFact(dpiInactive, DataStatisticsCapabilitySupport.Supported,
        DataStatisticsOperatingState.DpiInactive, DataStatisticsReadAvailability.NotReadBecauseDpiInactive,
        "router-a", 1, "inactive DPI remains supported and explains why top-app data was not read");

    var unsupportedStatusReader = new FakeDataStatisticsReader
    {
        Status = _ => Task.FromResult(new DataStatisticsStatus())
    };
    DataStatisticsReadResult unsupportedStatus = await CreateService(unsupportedStatusReader).ReadAsync();
    Require(unsupportedStatus.Availability == DataStatisticsAvailability.Unsupported &&
        unsupportedStatus.Status is { HasFlowStatisticsState: false } &&
        !unsupportedStatusReader.Calls.Contains("TopApps"),
        "missing flow-statistics status remains the existing unsupported status-path classification");
    RequireFact(unsupportedStatus, DataStatisticsCapabilitySupport.Unsupported,
        DataStatisticsOperatingState.Unknown, DataStatisticsReadAvailability.Unknown,
        "router-a", 1, "missing flow-statistics state establishes unsupported without inventing an operating state");

    var optionalTrafficFailureReader = new FakeDataStatisticsReader
    {
        Traffic = _ => Task.FromException<NetworkTrafficSnapshot>(new InvalidOperationException("optional traffic unavailable")),
        Status = _ => Task.FromResult(new DataStatisticsStatus { FlowStatisticsEnabled = true, DpiStatus = "1" }),
        TopApps = _ => Task.FromResult(new DataStatisticsSnapshot())
    };
    DataStatisticsReadResult optionalTrafficFailure = await CreateService(optionalTrafficFailureReader).ReadAsync();
    Require(optionalTrafficFailure.Availability == DataStatisticsAvailability.Available &&
        optionalTrafficFailure.TrafficSnapshot is null &&
        optionalTrafficFailureReader.Calls.SequenceEqual(["Open", "Traffic", "Status", "TopApps"]),
        "optional traffic failure does not prevent the existing status and top-app read path");

    var unsupportedReader = new FakeDataStatisticsReader
    {
        Status = _ => Task.FromException<DataStatisticsStatus>(new DataStatisticsRpcException(-32601))
    };
    DataStatisticsReadResult unsupportedRpc = await CreateService(unsupportedReader).ReadAsync();
    Require(unsupportedRpc.Availability == DataStatisticsAvailability.Unsupported,
        "the fake reader can drive the existing method-or-service-unavailable classification");
    RequireFact(unsupportedRpc, DataStatisticsCapabilitySupport.Unsupported,
        DataStatisticsOperatingState.Unknown, DataStatisticsReadAvailability.Unknown,
        "router-a", 1, "method-or-service unavailable establishes unsupported");

    var temporaryFailureReader = new FakeDataStatisticsReader
    {
        Status = _ => Task.FromException<DataStatisticsStatus>(new DataStatisticsRpcException(-1))
    };
    DataStatisticsReadResult temporaryFailure = await CreateService(temporaryFailureReader).ReadAsync();
    Require(temporaryFailure.Availability == DataStatisticsAvailability.TemporarilyUnavailable,
        "the fake reader can drive the existing transient Data Statistics RPC classification");
    RequireFact(temporaryFailure, DataStatisticsCapabilitySupport.Unknown,
        DataStatisticsOperatingState.Unknown, DataStatisticsReadAvailability.TemporarilyUnavailable,
        "router-a", 1, "a transient failure remains unknown rather than claiming unsupported");

    var delayedStatus = new TaskCompletionSource<DataStatisticsStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
    var delayedReader = new FakeDataStatisticsReader
    {
        Status = _ => delayedStatus.Task,
        TopApps = _ => Task.FromResult(new DataStatisticsSnapshot())
    };
    var delayedContext = new HarnessActiveRouterContext("router-a", version: 1);
    Task<DataStatisticsReadResult> delayedRead = CreateService(delayedReader, context: delayedContext).ReadAsync();
    await Task.Yield();
    Require(delayedReader.Calls.SequenceEqual(["Open", "Traffic", "Status"]),
        "fake reader can hold a normal service read at the status operation");
    delayedContext.Switch("router-b");
    delayedStatus.SetResult(new DataStatisticsStatus { FlowStatisticsEnabled = true, DpiStatus = "1" });
    DataStatisticsReadResult delayedResult = await delayedRead;
    Require(delayedResult.Availability == DataStatisticsAvailability.Available,
        "a held fake read can complete through the real service classification path");
    RequireFact(delayedResult, DataStatisticsCapabilitySupport.Supported,
        DataStatisticsOperatingState.EnabledAndDpiActive, DataStatisticsReadAvailability.Available,
        "router-a", 1, "a delayed read remains stamped with its router-A context after that context switches");

    string[] seamMethods = typeof(IDataStatisticsReadSession).GetMethods()
        .Select(method => method.Name)
        .OrderBy(name => name, StringComparer.Ordinal)
        .ToArray();
    Require(seamMethods.SequenceEqual([
            nameof(IDataStatisticsReadSession.GetDataStatisticsStatusAsync),
            nameof(IDataStatisticsReadSession.GetNetworkTrafficSnapshotAsync),
            nameof(IDataStatisticsReadSession.GetTopAppFlowStatisticsAsync)]),
        "the Data Statistics read seam exposes exactly the normal refresh reads and no mutation operation");

    string adapterSource = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Services", "RouterManagerDataStatisticsReader.cs"));
    Require(adapterSource.Contains("GetRouterManagerAsync", StringComparison.Ordinal) &&
        adapterSource.Contains("routerManager.GetNetworkTrafficSnapshotAsync", StringComparison.Ordinal) &&
        adapterSource.Contains("routerManager.GetDataStatisticsStatusAsync", StringComparison.Ordinal) &&
        adapterSource.Contains("routerManager.GetTopAppFlowStatisticsAsync", StringComparison.Ordinal) &&
        !adapterSource.Contains("SetApplicationContentProtectionAsync", StringComparison.Ordinal),
        "production adapter delegates only the established RouterManager normal-refresh reads without mutation translation");

    string viewModelSource = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "ViewModels", "DataStatisticsViewModel.cs"));
    Require(viewModelSource.Contains("CapabilityFact", StringComparison.Ordinal) &&
        viewModelSource.Contains("DataStatisticsReadAvailability", StringComparison.Ordinal) &&
        !viewModelSource.Contains("DataStatisticsAvailability", StringComparison.Ordinal),
        "Data Statistics ViewModel consumes the service-produced typed fact without retaining legacy availability interpretation");

    string analyticsView = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "AnalyticsView.xaml"));
    string analyticsCodeBehind = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "AnalyticsView.xaml.cs"));
    Require(analyticsView.Contains("<TabItem Header=\"Data Statistics\" />", StringComparison.Ordinal) &&
        analyticsView.Contains("Text=\"{Binding StatusTitle}\"", StringComparison.Ordinal) &&
        analyticsView.Contains("Text=\"{Binding StatusDetail}\"", StringComparison.Ordinal) &&
        analyticsCodeBehind.Contains("AnalyticsTabs.SelectedIndex == 1", StringComparison.Ordinal) &&
        analyticsCodeBehind.Contains("await _dataStatistics.EnsureLoadedAsync(token)", StringComparison.Ordinal) &&
        analyticsCodeBehind.Contains("await _dataStatistics.PreloadApplicationDataAsync()", StringComparison.Ordinal) &&
        analyticsCodeBehind.Contains("IsCurrentActivation(generation, token)", StringComparison.Ordinal) &&
        !analyticsCodeBehind.Contains("DevelopmentCrashDiagnostics", StringComparison.Ordinal),
        "Analytics keeps its Data Statistics lazy load, app-owned Applications preload and production lifecycle guard without temporary crash instrumentation");
    Require(!analyticsView.Contains("OpenDnsActivity_Click", StringComparison.Ordinal) &&
        !analyticsView.Contains("OpenDataStatistics_Click", StringComparison.Ordinal),
        "Analytics does not retain obsolete duplicate activity or statistics shortcut handlers");
    Require(!analyticsView.Contains("LoadingRow=\"AllApplications_LoadingRow\"", StringComparison.Ordinal) &&
        !analyticsView.Contains("Loaded=\"TopApplicationRow_Loaded\"", StringComparison.Ordinal) &&
        analyticsView.Contains("Click=\"LoadApplicationAccessStates_Click\"", StringComparison.Ordinal) &&
        viewModelSource.Contains("MaxDegreeOfParallelism = 3", StringComparison.Ordinal) &&
        viewModelSource.Contains("forceAuthoritativeRead", StringComparison.Ordinal) &&
        analyticsCodeBehind.Contains("CancelApplicationAccessStateLoad()", StringComparison.Ordinal) &&
        analyticsCodeBehind.Contains("RefreshApplicationAccessStatesOnActivationAsync(token)", StringComparison.Ordinal) &&
        viewModelSource.Contains("RestartApplicationAccessStateLoadAsync", StringComparison.Ordinal) &&
        analyticsView.Contains("IsBlockedApplicationFilterSelected", StringComparison.Ordinal) &&
        analyticsCodeBehind.Contains("ApplicationFilter_Checked", StringComparison.Ordinal),
        "Applications activation performs one bounded authoritative access-state synchronisation; virtualized rows do not initiate per-row reads and filters remain bound.");
    Require(analyticsView.Contains("Text=\"{Binding ApplicationAccessSummary}\"", StringComparison.Ordinal) &&
        !analyticsView.Contains("ApplicationAccessCoverageDisplay", StringComparison.Ordinal) &&
        !analyticsView.Contains("Text=\"APPLICATION\"", StringComparison.Ordinal),
        "Applications uses one dynamic access summary and one aligned DataGrid header row.");

    Console.WriteLine("Data Statistics read seam fixtures passed.");
}

static void RunViewModelPresentationFixtures()
{
    RunOnSta(() =>
    {
        var context = new HarnessActiveRouterContext("router-filter", 1);
        using var filterViewModel = new DataStatisticsViewModel(
            CreateService(new FakeDataStatisticsReader(), context: context), new ClientInventoryState(),
            new ClientProfileService(), context);
        filterViewModel.AllApplications.Add(new ApplicationTrafficRow { ApplicationName = "allowed", Label = "Allowed app", IsBlocked = false });
        filterViewModel.AllApplications.Add(new ApplicationTrafficRow { ApplicationName = "blocked", Label = "Blocked app", IsBlocked = true });
        filterViewModel.AllApplications.Add(new ApplicationTrafficRow
        {
            ApplicationName = "unknown", Label = "Unknown app",
            ProtectionStateAvailability = ApplicationProtectionStateAvailability.Unavailable
        });
        filterViewModel.SelectedApplicationFilter = "Blocked";
        Require(filterViewModel.IsBlockedApplicationFilterSelected &&
                filterViewModel.AllApplicationsView.Cast<ApplicationTrafficRow>().Select(row => row.ApplicationName).SequenceEqual(["blocked"]),
            "The bound segmented filter selection updates the view and selected-segment state.");
        filterViewModel.SelectedApplicationFilter = "Unknown";
        Require(filterViewModel.IsUnknownApplicationFilterSelected &&
                filterViewModel.AllApplicationsView.Cast<ApplicationTrafficRow>().Single().ApplicationName == "unknown",
            "Unknown segmented filter includes rows without an authoritative policy state.");
    });

    RunOnSta(() =>
    {
        AssertViewModelPresentation(
            "available",
            new FakeDataStatisticsReader
            {
                Traffic = _ => Task.FromResult(ValidTraffic()),
                Status = _ => Task.FromResult(ActiveStatus()),
                TopApps = _ => Task.FromResult(new DataStatisticsSnapshot
                {
                    PeriodSeconds = 3600,
                    TopApps = [new ApplicationTrafficStat { ApplicationName = "http", Label = "HTTP/S", TotalBytes = 10 }]
                })
            },
            RouterPilotStatus.Active,
            "Data Statistics active",
            "Application traffic classified by the router's DPI engine.",
            "Past Hour",
            expectedTopApps: 1);

        DataStatisticsStatus acceptedStatus = ActiveStatus();
        var acceptedSnapshot = new DataStatisticsSnapshot
        {
            PeriodSeconds = 3600,
            TopApps = [new ApplicationTrafficStat { ApplicationName = "accepted-a" }]
        };
        var acceptedReader = new FakeDataStatisticsReader
        {
            Status = _ => Task.FromResult(acceptedStatus),
            TopApps = _ => Task.FromResult(acceptedSnapshot)
        };
        var acceptedContext = new HarnessActiveRouterContext("router-a", version: 1);
        var acceptedProvider = new ThrowingRouterManagerProvider();
        using (var acceptedViewModel = CreateViewModelWithProvider(acceptedReader, acceptedContext, acceptedProvider))
        {
            Require(acceptedViewModel.CurrentCapabilityFact is null,
                "Data Statistics exposes no capability fact before the first accepted load");
            acceptedViewModel.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            DataStatisticsCapabilityReadFact? acceptedFact = acceptedViewModel.CurrentCapabilityFact;
            Require(acceptedFact is not null &&
                ReferenceEquals(acceptedFact.Status, acceptedStatus) &&
                ReferenceEquals(acceptedFact.Snapshot, acceptedSnapshot) &&
                acceptedFact.Context.RouterProfileId == "router-a" && acceptedFact.Context.Version == 1 &&
                acceptedViewModel.HasLoaded && acceptedProvider.GetManagerCalls == 1,
                "accepted router-A refresh exposes the exact service-produced fact payload and router-A stamp without changing Analytics follow-up behavior");
            acceptedViewModel.ResetForRouterSession();
            Require(acceptedViewModel.CurrentCapabilityFact is null && !acceptedViewModel.HasLoaded &&
                acceptedViewModel.Status == RouterPilotStatus.Pending &&
                acceptedViewModel.StatusTitle == "Data Statistics" &&
                acceptedViewModel.StatusDetail == "Loading statistics for the selected router.",
                "router-session reset clears the accepted capability fact with the existing reset presentation");
        }

        AssertViewModelPresentation(
            "disabled",
            new FakeDataStatisticsReader { Status = _ => Task.FromResult(new DataStatisticsStatus { FlowStatisticsEnabled = false }) },
            RouterPilotStatus.Disabled,
            "Data Statistics is disabled",
            "Data Statistics is disabled on the router.",
            "Current period unavailable",
            expectedTopApps: 0);

        AssertViewModelPresentation(
            "DPI inactive",
            new FakeDataStatisticsReader { Status = _ => Task.FromResult(new DataStatisticsStatus { FlowStatisticsEnabled = true, DpiStatus = "0" }) },
            RouterPilotStatus.Pending,
            "Data Statistics is unavailable",
            "The router's DPI engine is not currently active.",
            "Current period unavailable",
            expectedTopApps: 0);

        AssertViewModelPresentation(
            "unsupported",
            new FakeDataStatisticsReader { Status = _ => Task.FromResult(new DataStatisticsStatus()) },
            RouterPilotStatus.Disabled,
            "Data Statistics is not available",
            "This router does not expose the required Data Statistics read interface.",
            "Current period unavailable",
            expectedTopApps: 0);

        AssertViewModelPresentation(
            "temporarily unavailable",
            new FakeDataStatisticsReader
            {
                Status = _ => Task.FromException<DataStatisticsStatus>(new DataStatisticsRpcException(-1))
            },
            RouterPilotStatus.Error,
            "Data Statistics temporarily unavailable",
            "RouterPilot could not read Data Statistics. Try Refresh again.",
            "Current period unavailable",
            expectedTopApps: 0);

        var fullAndDetailReader = new FakeDataStatisticsReader
        {
            Status = _ => Task.FromResult(ActiveStatus()),
            TopApps = _ => Task.FromResult(new DataStatisticsSnapshot { PeriodSeconds = 3600 })
        };
        var fullAndDetailProvider = new ThrowingRouterManagerProvider();
        using (var fullAndDetailViewModel = CreateViewModelWithProvider(fullAndDetailReader,
                   new HarnessActiveRouterContext("router-a", version: 1), fullAndDetailProvider))
        {
            fullAndDetailViewModel.SelectedDetail = new ApplicationTrafficDetail
            {
                ApplicationId = "app-id",
                ApplicationName = "app-name"
            };
            fullAndDetailViewModel.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Require(fullAndDetailProvider.GetManagerCalls == 2,
                "an available typed fact retains the existing full-table and selected-detail follow-up reads");
        }

        var context = new HarnessActiveRouterContext("router-a", version: 1);
        var delayedStatus = new TaskCompletionSource<DataStatisticsStatus>();
        var delayedReader = new FakeDataStatisticsReader
        {
            Traffic = _ => Task.FromResult(ValidTraffic()),
            Status = _ => delayedStatus.Task,
            TopApps = _ => Task.FromResult(new DataStatisticsSnapshot
            {
                PeriodSeconds = 3600,
                TopApps = [new ApplicationTrafficStat { ApplicationName = "router-a-app" }]
            })
        };
        var staleFollowUpProvider = new ThrowingRouterManagerProvider();
        using var viewModel = CreateViewModelWithProvider(delayedReader, context, staleFollowUpProvider);
        Task staleRefresh = viewModel.RefreshCommand.ExecuteAsync(null);
        Require(delayedReader.Calls.SequenceEqual(["Open", "Traffic", "Status"]),
            "router-A refresh is held before any accepted-result follow-up work");

        context.Switch("router-b");
        viewModel.ResetForRouterSession();
        Require(viewModel.CurrentCapabilityFact is null && !viewModel.HasLoaded && viewModel.Status == RouterPilotStatus.Pending &&
            viewModel.TopApps.Count == 0 && viewModel.AllApplications.Count == 0 &&
            viewModel.TrafficHistory.Count == 0,
            "router-session reset clears the existing Data Statistics presentation before a stale completion");

        delayedStatus.SetResult(ActiveStatus());
        staleRefresh.GetAwaiter().GetResult();
        Require(viewModel.CurrentCapabilityFact is null && !viewModel.HasLoaded && viewModel.Status == RouterPilotStatus.Pending &&
            viewModel.StatusTitle == "Data Statistics" &&
            viewModel.StatusDetail == "Loading statistics for the selected router." &&
            viewModel.TopApps.Count == 0 && viewModel.AllApplications.Count == 0 &&
            viewModel.TrafficHistory.Count == 0 && staleFollowUpProvider.GetManagerCalls == 0,
            "delayed router-A completion may finish its in-flight read but cannot overwrite reset router-B presentation, loaded state, traffic, collections, or trigger ViewModel follow-up reads");

        delayedReader.Calls.Clear();
        delayedReader.Status = _ => Task.FromResult(ActiveStatus());
        delayedReader.TopApps = _ => Task.FromResult(new DataStatisticsSnapshot
        {
            PeriodSeconds = 3600,
            TopApps = [new ApplicationTrafficStat { ApplicationName = "router-b-app", Label = "Router B", TotalBytes = 20 }]
        });
        viewModel.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Require(viewModel.CurrentCapabilityFact is { Context: { RouterProfileId: "router-b", Version: 2 } } &&
            viewModel.HasLoaded && viewModel.Status == RouterPilotStatus.Active &&
            viewModel.TopApps.Count == 1 && viewModel.TopApps[0].ApplicationName == "router-b-app" &&
            delayedReader.Calls.SequenceEqual(["Open", "Traffic", "Status", "TopApps"]),
            "successful current router-B refresh is accepted and published normally after stale router-A rejection");
    });

    Console.WriteLine("Data Statistics ViewModel presentation and router-context fixtures passed.");
}

static async Task RunVirtualizedAnalyticsResponsivenessFixtureAsync()
{
    Exception? failure = null;
    int finalHeartbeatCount = 0;
    double finalMaxHeartbeatGapMs = 0;
    int finalMaxConcurrentReads = 0;
    double finalOuterScrollHeight = 0;
    double finalOuterViewportHeight = 0;
    double finalOuterExtentHeight = 0;
    double finalDpiScale = 1;
    double finalSmallWindowGridHeight = 0;
    double finalSmallWindowOuterScrollHeight = 0;
    var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var thread = new Thread(() =>
    {
        try
        {
            var app = new HeadlessAnalyticsApp { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/RouterPilot;component/Themes/LightTheme.xaml", UriKind.Absolute)
            });
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/RouterPilot;component/Themes/DesignSystem.xaml", UriKind.Absolute)
            });
            app.Resources["BooleanToVisibilityConverter"] = new BooleanToVisibilityConverter();
            var serviceCollection = new ServiceCollection()
                .AddSingleton<IMetricHistoryService>(new FakeMetricHistoryService());
            var context = new HarnessActiveRouterContext("wpf-router", 1);
            var profiles = new FakeRouterProfileService();
            var client = new FakeApplicationTrafficControlClient(new ApplicationTrafficDetail { IsBlocked = false })
            {
                ReadDelay = TimeSpan.FromMilliseconds(35),
                ReadHandler = async (id, name, token) =>
                {
                    if (string.Equals(name, "roblox", StringComparison.OrdinalIgnoreCase))
                        return new ApplicationTrafficDetail { ApplicationId = "router-roblox-id", ApplicationName = "ROBLOX", IsBlocked = true };
                    if (name.StartsWith("slow-", StringComparison.Ordinal))
                        await Task.Delay(95, token);
                    if (name.StartsWith("restart-", StringComparison.Ordinal))
                        await Task.Delay(250, token);
                    if (name.StartsWith("failed-", StringComparison.Ordinal))
                        throw new DataStatisticsRpcException(-1);
                    if (name.StartsWith("timeout-", StringComparison.Ordinal))
                        throw new TimeoutException("synthetic timeout");
                    return new ApplicationTrafficDetail { ApplicationId = id, ApplicationName = name, IsBlocked = name.EndsWith("-blocked", StringComparison.Ordinal) };
                }
            };
            var statisticsReader = new FakeDataStatisticsReader
            {
                Traffic = _ => Task.FromResult(ValidTraffic()),
                Status = _ => Task.FromResult(ActiveStatus()),
                TopApps = _ => Task.FromResult(new DataStatisticsSnapshot
                {
                    PeriodSeconds = 3600,
                    TopApps = [new ApplicationTrafficStat
                    {
                        ApplicationId = "top-1", ApplicationName = "top-app", Label = "Top app", TotalBytes = 900,
                        TimeSeries = [
                            new ApplicationTrafficPoint { StartTimeUtc = DateTimeOffset.UtcNow.AddMinutes(-1), UploadBytes = 20, DownloadBytes = 180, TotalBytes = 200 },
                            new ApplicationTrafficPoint { StartTimeUtc = DateTimeOffset.UtcNow.AddMinutes(-2), UploadBytes = 10, DownloadBytes = 90, TotalBytes = 100 },
                            new ApplicationTrafficPoint { StartTimeUtc = DateTimeOffset.UtcNow.AddMinutes(-3), UploadBytes = 0, DownloadBytes = 0, TotalBytes = 0 }]
                    }]
                })
            };
            var service = new DataStatisticsService(new ThrowingRouterManagerProvider(), statisticsReader,
                context, new FakeApplicationTrafficControlClientFactory(client));
            serviceCollection.AddSingleton(service);
            serviceCollection.AddSingleton<ClientInventoryState>();
            serviceCollection.AddSingleton<ClientProfileService>();
            serviceCollection.AddSingleton<IActiveRouterContext>(context);
            string isolatedProfile = Path.Combine(Path.GetTempPath(), $"RouterPilot-WifiEditorWpf-{Guid.NewGuid():N}");
            var isolatedPaths = new ApplicationDataPathProvider(isolatedProfile, isolatedProfile + "-legacy");
            var isolatedSettings = new SettingsService(applicationDataPaths: isolatedPaths);
            var isolatedPassLock = new PassLockService(isolatedSettings, isolatedPaths);
            serviceCollection.AddSingleton(isolatedPaths);
            serviceCollection.AddSingleton(isolatedSettings);
            serviceCollection.AddSingleton(isolatedPassLock);
            serviceCollection.AddSingleton<PassLockLifecycleService>();
            var appServices = serviceCollection.BuildServiceProvider();
            typeof(RouterPilot.App).GetField("_services", System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic)!.SetValue(app, appServices);
            using var viewModel = new DataStatisticsViewModel(service, new ClientInventoryState(),
                new ClientProfileService(), context, profiles, isolatedPassLock);
            var analyticsView = new RouterPilot.Views.AnalyticsView(new FakeInternetSpeedTestService(),
                new SettingsService(Path.Combine(Path.GetTempPath(), $"RouterPilot-AnalyticsWpf-{Guid.NewGuid():N}")),
                new DashboardViewModel(), viewModel);
            var tabs = (TabControl)analyticsView.FindName("AnalyticsTabs");
            DataGrid? grid = null;
            ComboBox? applicationPeriodCombo = null;
            ScrollViewer? pageScroll = null;
            int loadingRows = 0;
            var window = new Window { Width = 1920, Height = 1080, ShowInTaskbar = false, WindowStyle = WindowStyle.ToolWindow,
                Content = analyticsView };
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(12), DispatcherPriority.Background, (_, _) => { }, Dispatcher.CurrentDispatcher);
            DateTime lastBeat = DateTime.UtcNow;
            double maxHeartbeatGapMs = 0;
            int beats = 0;
            window.Loaded += (_, _) => { lastBeat = DateTime.UtcNow; maxHeartbeatGapMs = 0; beats = 0; };
            bool began = false;
            bool completed = false;
            bool initializing = false;
            bool initialized = false;
            bool statsRefreshStarted = false;
            DateTime? accessRetrievalCompletedAt = null;
            ApplicationTrafficRow MakeSyntheticRow(int index, string prefix = "synthetic")
            {
                if (prefix == "synthetic" && index == 0)
                    return new ApplicationTrafficRow { ApplicationId = "top-1", ApplicationName = "top-app", Label = "Top app", TotalBytes = 10000 };
                if (prefix == "synthetic" && index == 91)
                    return new ApplicationTrafficRow { ApplicationId = "table-roblox-id", ApplicationName = "roblox", Label = "ROBLOX", TotalBytes = 9 };
                string name = index % 13 == 0 ? $"failed-{prefix}-{index}" : index % 17 == 0 ? $"timeout-{prefix}-{index}" :
                    index % 11 == 0 ? $"slow-{prefix}-{index}" : $"{prefix}-app-{index}{(index % 2 == 0 ? "-blocked" : "-allowed")}";
                return new ApplicationTrafficRow
                {
                    ApplicationId = $"{prefix}-{index}", ApplicationName = name, Label = $"{prefix} application {index}",
                    TotalBytes = 1000 - index
                };
            }
            async Task InitializeAsync()
            {
                await viewModel.RefreshCommand.ExecuteAsync(null);
                viewModel.AllApplications.ReplaceRange(Enumerable.Range(0, 92).Select(index => MakeSyntheticRow(index)));
                viewModel.Aggregate = new ApplicationTrafficRow { ApplicationId = "aggregate", ApplicationName = "all", TotalBytes = 125000, DownloadBytes = 90000, UploadBytes = 35000 };
                typeof(DataStatisticsViewModel).GetMethod("BuildApplicationDistribution", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(viewModel, [viewModel.AllApplications.ToArray()]);
                typeof(DataStatisticsViewModel).GetMethod("NotifyPresentationChanged", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(viewModel, null);
                Require(analyticsView.FindName("OverviewContent") is FrameworkElement { Visibility: Visibility.Visible } &&
                        WpfHarnessHelpers.FindVisualChildren<Button>(analyticsView).Any(button => Equals(button.Tag, "1H")) &&
                        WpfHarnessHelpers.FindVisualChildren<LiveChartsCore.SkiaSharpView.WPF.CartesianChart>(analyticsView).Any(),
                    "The existing Overview charts and reporting-range controls remain available after tab reorganization.");
                tabs.SelectedIndex = 1;
                Require(analyticsView.FindName("DataStatisticsContent") is FrameworkElement { Visibility: Visibility.Visible } &&
                        analyticsView.FindName("ApplicationsContent") is FrameworkElement { Visibility: Visibility.Collapsed },
                    "The Data Statistics subtab retains the session counters and history separately from Applications.");
                tabs.SelectedIndex = 2;
                DataGrid applicationGrid = WpfHarnessHelpers.FindVisualChild<DataGrid>(analyticsView)
                    ?? throw new InvalidOperationException("The actual Analytics XAML exposes its virtualized All Applications DataGrid.");
                grid = applicationGrid;
                analyticsView.UpdateLayout();
                Require(analyticsView.FindName("ApplicationsContent") is FrameworkElement { Visibility: Visibility.Visible } &&
                        analyticsView.FindName("DataStatisticsContent") is FrameworkElement { Visibility: Visibility.Collapsed },
                    "The Applications subtab is separate from Data Statistics while sharing the same view model.");
                ComboBox periodCombo = WpfHarnessHelpers.FindVisualChildren<ComboBox>(analyticsView)
                    .Single(combo => BindingOperations.GetBinding(combo, ComboBox.SelectedItemProperty)?.Path.Path == "SelectedApplicationReportingPeriod");
                applicationPeriodCombo = periodCombo;
                Require(BindingOperations.GetBinding(periodCombo, ItemsControl.ItemsSourceProperty)?.Path.Path == "ApplicationReportingPeriods" &&
                        periodCombo.Style == periodCombo.TryFindResource("RouterPilot.ComboBox") as Style &&
                        periodCombo.ItemContainerStyle == periodCombo.TryFindResource("RouterPilot.ComboBoxItem") as Style &&
                        viewModel.ApplicationReportingPeriods.SequenceEqual(["Past Hour", "Past Day", "Past Week"]),
                    "The reporting period selector binds the three supported periods and uses RouterPilot's themed control and popup item templates.");
                Require(applicationGrid.Columns.LastOrDefault()?.Header?.ToString() == "Access",
                    "The compact application table places the access control at the right edge.");
                Require(applicationGrid.Columns.Select(column => column.Header?.ToString()).SequenceEqual(
                        ["Application", "Download", "Upload", "Total", "Packets", "Access"]),
                    "The actual WPF Applications table has one aligned six-column header row.");
                Require(WpfHarnessHelpers.FindVisualChildren<TextBlock>(analyticsView)
                        .Any(text => text.Text.StartsWith("Access states:", StringComparison.Ordinal)),
                    "The actual WPF Applications view presents one concise dynamic access-state summary.");
                Require(!WpfHarnessHelpers.FindVisualChildren<LiveChartsCore.SkiaSharpView.WPF.PieChart>(analyticsView).Any() &&
                        viewModel.ApplicationDistribution.Count > 0 &&
                        WpfHarnessHelpers.FindVisualChildren<ItemsControl>(analyticsView)
                            .Any(control => BindingOperations.GetBinding(control, ItemsControl.ItemsSourceProperty)?.Path.Path == "ApplicationDistribution"),
                    "The redundant doughnut is removed while the compact bandwidth breakdown remains bound below the historical chart.");
                Require(WpfHarnessHelpers.FindVisualChildren<System.Windows.Controls.Primitives.ToggleButton>(analyticsView)
                        .Any(button => BindingOperations.GetBinding(button, System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty)?.Path.Path == "IsVisible") &&
                        viewModel.ApplicationChartLegend.Count == viewModel.TrafficSeries.OfType<LiveChartsCore.SkiaSharpView.LineSeries<ApplicationTrafficChartPoint?>>().Count() &&
                        viewModel.TrafficSeries.OfType<LiveChartsCore.SkiaSharpView.ScatterSeries<ApplicationTrafficChartPoint?>>().All(series => series.GeometrySize == 9 && !series.Values!.Any()),
                    "A compact clickable application legend controls the matching historical series.");
                Require(WpfHarnessHelpers.FindVisualChildren<LiveChartsCore.SkiaSharpView.WPF.CartesianChart>(analyticsView)
                            .Any(chart => BindingOperations.GetBinding(chart, LiveChartsCore.SkiaSharpView.WPF.CartesianChart.SeriesProperty)?.Path.Path == "TrafficSeries"),
                    "The Applications subtab retains the interactive application time-series chart and its existing legend binding.");
                LiveChartsCore.SkiaSharpView.WPF.CartesianChart applicationTrafficChart = WpfHarnessHelpers
                    .FindVisualChildren<LiveChartsCore.SkiaSharpView.WPF.CartesianChart>(analyticsView)
                    .Single(chart => BindingOperations.GetBinding(chart, LiveChartsCore.SkiaSharpView.WPF.CartesianChart.SeriesProperty)?.Path.Path == "TrafficSeries");
                Require(applicationTrafficChart.ActualHeight >= 220,
                    $"Applications traffic plot receives a meaningful responsive height (chart={applicationTrafficChart.ActualHeight:F0} DIP).");
                Require(viewModel.TrafficSeries.OfType<LiveChartsCore.SkiaSharpView.LineSeries<ApplicationTrafficChartPoint?>>().All(line =>
                            line.GeometrySize == 0 && line.Fill is null && line.LineSmoothness == 0 &&
                            line.Stroke?.StrokeThickness >= 2f),
                    "The historical chart uses visible two-pixel unfilled strokes without markers; shape-preserving samples provide the smooth curve.");
                LiveChartsCore.SkiaSharpView.LineSeries<ApplicationTrafficChartPoint?> renderedSeries =
                    viewModel.TrafficSeries.OfType<LiveChartsCore.SkiaSharpView.LineSeries<ApplicationTrafficChartPoint?>>().Single();
                ApplicationTrafficChartPoint?[] renderedPoints = renderedSeries.Values!.Cast<ApplicationTrafficChartPoint?>().ToArray();
                Require(renderedPoints.Length == 17 && renderedPoints.All(point => point is not null) &&
                        renderedPoints.Zip(renderedPoints.Skip(1), (left, right) => left!.TimestampSeconds < right!.TimestampSeconds).All(ascending => ascending) &&
                        renderedPoints[^1]!.TotalBytes == 200 && renderedPoints.Any(point => point is { IsRecorded: true, TotalBytes: 0 }),
                    "The production chart series built from reverse-ordered historical telemetry has a continuous ascending path and retains the genuine zero bucket.");
                Require(viewModel.ApplicationDistribution.Any(item => item.Name == "Other applications" && item.ColorHex == "#718096") &&
                        viewModel.ApplicationDistribution.Single(item => item.ApplicationId == "top-1").ColorHex == viewModel.ApplicationChartLegend.Single().ColorHex,
                    "The bandwidth breakdown retains a neutral Other grouping and matches an application row to its chart-series colour.");
                Require(BindingOperations.GetBinding(applicationTrafficChart, LiveChartsCore.SkiaSharpView.WPF.CartesianChart.LegendTextPaintProperty)?.Path.Path == "TrafficLegendTextPaint" &&
                        BindingOperations.GetBinding(applicationTrafficChart, LiveChartsCore.SkiaSharpView.WPF.CartesianChart.TooltipTextPaintProperty)?.Path.Path == "TrafficTooltipTextPaint" &&
                        applicationTrafficChart.Tooltip is RouterPilot.Controls.ApplicationTrafficChartTooltip &&
                        viewModel.TrafficChartTooltip is RouterPilot.Controls.ApplicationTrafficChartTooltip &&
                        viewModel.TrafficXAxes[0].CrosshairPaint is not null && viewModel.TrafficXAxes[0].CrosshairSnapEnabled &&
                        viewModel.TrafficYAxes[0].MinStep > 0 && viewModel.TrafficYAxes[0].MaxLimit > 0 && viewModel.TrafficXAxes[0].MinStep >= TimeSpan.FromMinutes(15).TotalSeconds,
                    "Applications chart binds its compact custom tooltip, theme paints and timestamp crosshair with bounded readable axes.");
                Require(!WpfHarnessHelpers.FindVisualChildren<TextBlock>(analyticsView)
                            .Any(text => string.Equals(text.Text, "MOST ACTIVE APPLICATIONS", StringComparison.Ordinal)) &&
                        !WpfHarnessHelpers.FindVisualChildren<ItemsControl>(analyticsView)
                            .Any(control => BindingOperations.GetBinding(control, ItemsControl.ItemsSourceProperty)?.Path.Path == "TopApps"),
                    "The redundant Most Active Applications heading and list are removed while the underlying statistics remain available.");
                pageScroll = analyticsView.FindName("AnalyticsPageScrollViewer") as ScrollViewer
                    ?? throw new InvalidOperationException("The Analytics outer scroll viewport is available for responsive-layout measurement.");
                Require(pageScroll.ViewportWidth > 0 && applicationGrid.ActualWidth > 0 && applicationGrid.MaxHeight <= 320,
                    $"Maximized WPF Applications layout measures within the available work area (viewport={pageScroll.ViewportWidth:F0}x{pageScroll.ViewportHeight:F0}, grid={applicationGrid.ActualWidth:F0}x{applicationGrid.ActualHeight:F0}, DPI={VisualTreeHelper.GetDpi(analyticsView).DpiScaleX:F2}).");
                finalOuterScrollHeight = pageScroll.ScrollableHeight;
                finalOuterViewportHeight = pageScroll.ViewportHeight;
                finalOuterExtentHeight = pageScroll.ExtentHeight;
                finalDpiScale = VisualTreeHelper.GetDpi(analyticsView).DpiScaleX;
                Require(finalOuterExtentHeight <= 1600,
                    $"Applications content remains scrollable with the full-width chart and compact breakdown (extent={finalOuterExtentHeight:F0} DIP).");
                grid!.LoadingRow += (_, _) => loadingRows++;
                initialized = true;
            }
            var interpolate = typeof(DataStatisticsViewModel).GetMethod("BuildShapePreservingChartPoints",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("The production chart interpolation path is available for deterministic validation.");
            DateTimeOffset interpolationStart = DateTimeOffset.UtcNow.AddMinutes(-10);
            ApplicationTrafficPoint[] recordedMeasurements =
            [
                new() { StartTimeUtc = interpolationStart, TotalBytes = 100 },
                new() { StartTimeUtc = interpolationStart.AddMinutes(1), TotalBytes = 900 },
                new() { StartTimeUtc = null, TotalBytes = 0 },
                new() { StartTimeUtc = interpolationStart.AddMinutes(3), TotalBytes = 400 },
                new() { StartTimeUtc = interpolationStart.AddMinutes(4), TotalBytes = 100 }
            ];
            List<ApplicationTrafficChartPoint?> visualSamples = (List<ApplicationTrafficChartPoint?>)interpolate.Invoke(null, [recordedMeasurements])!;
            Require(visualSamples.Any(point => point is null) && visualSamples.Where(point => point is not null)
                        .All(point => point!.TotalBytes >= 0 &&
                            (point.IsRecorded || (point.TotalBytes >= Math.Min(point.RecordedStart.TotalBytes, point.RecordedEnd.TotalBytes) &&
                                                  point.TotalBytes <= Math.Max(point.RecordedStart.TotalBytes, point.RecordedEnd.TotalBytes)))) &&
                    visualSamples.Where(point => point is not null && point.IsRecorded).Count() == 4,
                "Chart-only interpolation remains non-negative and within recorded endpoint bounds while preserving telemetry gaps and exact recorded samples.");
            ApplicationTrafficPoint[] reverseOrderedMeasurements =
            [
                new() { StartTimeUtc = interpolationStart.AddMinutes(3), TotalBytes = 0 },
                new() { StartTimeUtc = interpolationStart.AddMinutes(2), TotalBytes = 80 },
                new() { StartTimeUtc = interpolationStart.AddMinutes(1), TotalBytes = 900 },
                new() { StartTimeUtc = interpolationStart, TotalBytes = 100 }
            ];
            List<ApplicationTrafficChartPoint?> orderedVisualSamples =
                (List<ApplicationTrafficChartPoint?>)interpolate.Invoke(null, [reverseOrderedMeasurements])!;
            Require(orderedVisualSamples.Count == 25 && orderedVisualSamples.All(point => point is not null) &&
                    orderedVisualSamples.Zip(orderedVisualSamples.Skip(1), (left, right) => left!.TimestampSeconds < right!.TimestampSeconds).All(ascending => ascending) &&
                    orderedVisualSamples[0]!.RecordedStart.StartTimeUtc == interpolationStart &&
                    orderedVisualSamples[^1]!.RecordedStart.TotalBytes == 0 &&
                    orderedVisualSamples.Any(point => point is { IsRecorded: false }),
                $"Reverse-ordered router samples are sorted into continuous chart geometry, and genuine zero-usage samples stay recorded data (count={orderedVisualSamples.Count}, null={orderedVisualSamples.Any(point => point is null)}, first={orderedVisualSamples.FirstOrDefault()?.TimestampSeconds}, last={orderedVisualSamples.LastOrDefault()?.TimestampSeconds}, zero={orderedVisualSamples.LastOrDefault()?.RecordedStart.TotalBytes}).");
            async Task InitializeWithFailureCaptureAsync()
            {
                try { await InitializeAsync(); }
                catch (Exception exception)
                {
                    failure = exception;
                    timer.Stop();
                    window.Close();
                    Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                    finished.TrySetResult();
                }
            }
            async Task ContinueWithContextCancellationAsync()
            {
                try
                {
                    var robloxDetailsWindow = new RouterPilot.Views.ApplicationTrafficDetailsWindow("details-roblox-id", "RoBlOx")
                    {
                        Owner = window,
                        ShowInTaskbar = false
                    };
                    robloxDetailsWindow.Show();
                    await Task.Delay(180);
                    var detailsViewModel = (ApplicationTrafficDetailsViewModel)robloxDetailsWindow.DataContext;
                    ApplicationTrafficRow robloxRow = viewModel.AllApplications.Single(row => row.ApplicationId == "table-roblox-id");
                    Require(detailsViewModel.ProtectionState == "Blocked" && robloxRow.IsBlocked == true &&
                            robloxRow.ProtectionStateAvailability == ApplicationProtectionStateAvailability.Available,
                        "The actual WPF details dialog's application_block response updates the differently identified, differently cased table row.");
                    TextBlock protectionBinding = WpfHarnessHelpers.FindVisualChildren<TextBlock>(robloxDetailsWindow)
                        .First(text => BindingOperations.GetBinding(text, TextBlock.TextProperty)?.Path.Path == "ProtectionState");
                    Require(protectionBinding.Text == "Blocked",
                        "The actual details dialog's WPF binding displays the verified Blocked state.");
                    Button detailsSwitch = (Button)robloxDetailsWindow.FindName("ApplicationAccessSwitch");
                    Require(!RouterPilot.Presentation.ToggleSwitchVisual.GetIsOn(detailsSwitch) &&
                            detailsSwitch.IsEnabled && detailsViewModel.HasKnownProtectionState,
                        "The application details popup uses RouterPilot's standard grey Blocked switch after authoritative verification.");
                    int dispatchBeforeCancel = client.DispatchCount;
                    await DismissApplicationConfirmationAsync(detailsSwitch, "Allow application", NativeMessageBox.IdNo);
                    Require(client.DispatchCount == dispatchBeforeCancel && detailsViewModel.ProtectionState == "Blocked",
                        "Cancelling the popup confirmation leaves the verified access state unchanged and dispatches no mutation.");
                    client.FailWrite = true;
                    await DismissApplicationConfirmationAsync(detailsSwitch, "Allow application", NativeMessageBox.IdYes);
                    await Task.Delay(80);
                    Require(client.DispatchCount == dispatchBeforeCancel + 1 && detailsViewModel.ProtectionState == "Blocked" && !detailsViewModel.IsMutatingProtection,
                        "A failed popup mutation retains the prior verified Blocked state and clears pending presentation.");
                    client.FailWrite = false;

                    ApplicationTrafficRow popupRow = viewModel.AllApplications.Single(row => row.ApplicationId == "synthetic-1");
                    client.ReadHandler = (id, name, _) => Task.FromResult(new ApplicationTrafficDetail
                    {
                        ApplicationId = id,
                        ApplicationName = name,
                        IsBlocked = client.Current.IsBlocked
                    });
                    var popupSuccessWindow = new RouterPilot.Views.ApplicationTrafficDetailsWindow("synthetic-1", popupRow.ApplicationName)
                    {
                        Owner = window,
                        ShowInTaskbar = false
                    };
                    popupSuccessWindow.Show();
                    await Task.Delay(100);
                    var popupSuccessViewModel = (ApplicationTrafficDetailsViewModel)popupSuccessWindow.DataContext;
                    Button popupSuccessSwitch = (Button)popupSuccessWindow.FindName("ApplicationAccessSwitch");
                    for (int attempt = 0; attempt < 20 && !popupSuccessViewModel.CanChangeProtection; attempt++)
                        await Task.Delay(50);
                    Require(popupSuccessViewModel.ProtectionState == "Allowed" && popupRow.IsBlocked == false && popupSuccessViewModel.CanChangeProtection,
                        $"Popup and application table begin from the same authoritative Allowed state (state={popupSuccessViewModel.ProtectionState}, canChange={popupSuccessViewModel.CanChangeProtection}, loading={popupSuccessViewModel.IsLoading}, mutating={popupSuccessViewModel.IsMutatingProtection}, context={service.IsCurrentRouterContext(context.CurrentProfileId, context.Version)}, status={popupSuccessViewModel.StatusMessage}).");
                    await DismissApplicationConfirmationAsync(popupSuccessSwitch, "Block application", NativeMessageBox.IdYes);
                    await Task.Delay(100);
                    Require(popupSuccessViewModel.ProtectionState == "Blocked" && popupRow.IsBlocked == true &&
                            viewModel.BlockedApplicationsDisplay != "0" &&
                            viewModel.AllApplicationsView.Cast<ApplicationTrafficRow>().Any(row => row.ApplicationId == popupRow.ApplicationId),
                        "A verified popup change immediately updates the shared table row, summary and Blocked filter membership.");
                    popupSuccessWindow.Close();
                    viewModel.SelectedApplicationFilter = "Blocked";
                    viewModel.AllApplicationsSearchText = string.Empty;
                    bool robloxInBlocked = viewModel.AllApplicationsView.Cast<ApplicationTrafficRow>().Any(row => row.ApplicationId == "table-roblox-id");
                    int blockedSummary = int.Parse(viewModel.BlockedApplicationsDisplay);
                    Require(robloxInBlocked && blockedSummary > 0,
                        $"ROBLOX appears in the Blocked filter and contributes to the synchronized summary count (included={robloxInBlocked}, blockedCount={blockedSummary}, row={robloxRow.IsBlocked}/{robloxRow.ProtectionStateAvailability}, filter={viewModel.SelectedApplicationFilter}, search='{viewModel.AllApplicationsSearchText}', items={string.Join(",", viewModel.AllApplicationsView.Cast<ApplicationTrafficRow>().Take(3).Select(row => row.ApplicationName))}, match={DataStatisticsViewModel.MatchesApplicationFilter(robloxRow, "Blocked")}/{DataStatisticsViewModel.MatchesApplicationSearch(robloxRow, viewModel.AllApplicationsSearchText)}).");
                    grid!.ScrollIntoView(robloxRow);
                    grid.UpdateLayout();
                    await Task.Delay(40);
                    grid.UpdateLayout();
                    DataGridRow? robloxGridRow = (DataGridRow?)grid.ItemContainerGenerator.ContainerFromItem(robloxRow);
                    Button? robloxSwitch = robloxGridRow is null ? null : WpfHarnessHelpers.FindVisualChildren<Button>(robloxGridRow).FirstOrDefault();
                    Require(robloxSwitch is not null && !RouterPilot.Presentation.ToggleSwitchVisual.GetIsOn(robloxSwitch),
                        $"The actual virtualized table row binds the verified Blocked state to the grey switch presentation (container={robloxGridRow is not null}, switch={robloxSwitch is not null}, isOn={(robloxSwitch is null ? "n/a" : RouterPilot.Presentation.ToggleSwitchVisual.GetIsOn(robloxSwitch).ToString())}, row={robloxRow.IsBlocked}/{robloxRow.IsAllowed}).");
                    viewModel.SelectedApplicationFilter = "Allowed";
                    Require(!viewModel.AllApplicationsView.Cast<ApplicationTrafficRow>().Any(row => row.ApplicationId == "table-roblox-id"),
                        "A verified blocked ROBLOX row is excluded from Allowed.");
                    viewModel.SelectedApplicationFilter = "Unknown";
                    Require(!viewModel.AllApplicationsView.Cast<ApplicationTrafficRow>().Any(row => row.ApplicationId == "table-roblox-id"),
                        "A verified blocked ROBLOX row is excluded from Unknown.");
                    viewModel.SelectedApplicationFilter = "All";
                    robloxDetailsWindow.Close();

                    Color lightBackground = ((SolidColorBrush)app.Resources["Brush.WindowBackground"]).Color;
                    Color lightPeriodBackground = ((SolidColorBrush)applicationPeriodCombo!.Background).Color;
                    app.Resources.MergedDictionaries.RemoveAt(0);
                    app.Resources.MergedDictionaries.Insert(0, new ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/RouterPilot;component/Themes/DarkTheme.xaml", UriKind.Absolute)
                    });
                    await Task.Delay(50);
                    window.UpdateLayout();
                    Color darkBackground = ((SolidColorBrush)app.Resources["Brush.WindowBackground"]).Color;
                    Color darkPeriodBackground = ((SolidColorBrush)applicationPeriodCombo!.Background).Color;
                    Require(lightBackground != darkBackground &&
                            darkPeriodBackground == ((SolidColorBrush)app.Resources["Brush.Surface"]).Color &&
                            darkPeriodBackground != lightPeriodBackground &&
                            WpfHarnessHelpers.FindVisualChildren<LiveChartsCore.SkiaSharpView.WPF.CartesianChart>(analyticsView)
                                .Any(chart => BindingOperations.GetBinding(chart, LiveChartsCore.SkiaSharpView.WPF.CartesianChart.SeriesProperty)?.Path.Path == "TrafficSeries"),
                        "The Applications chart and reporting period control update their themed surfaces without recreating the view.");
                    var darkDetailsWindow = new RouterPilot.Views.ApplicationTrafficDetailsWindow("details-roblox-id", "ROBLOX")
                    {
                        Owner = window,
                        ShowInTaskbar = false
                    };
                    darkDetailsWindow.Show();
                    await Task.Delay(100);
                    Button darkDetailsSwitch = (Button)darkDetailsWindow.FindName("ApplicationAccessSwitch");
                    Require(((ApplicationTrafficDetailsViewModel)darkDetailsWindow.DataContext).ProtectionState == "Blocked" &&
                            !RouterPilot.Presentation.ToggleSwitchVisual.GetIsOn(darkDetailsSwitch),
                        "The application details popup and standard access switch retain verified Blocked state in dark theme.");
                    darkDetailsWindow.Close();

                    // Exercise the same WPF view at a compact window size; scrolling is allowed here.
                    window.Width = 960;
                    window.Height = 720;
                    window.UpdateLayout();
                    finalSmallWindowGridHeight = grid!.ActualHeight;
                    finalSmallWindowOuterScrollHeight = pageScroll!.ScrollableHeight;
                    Require(grid!.ActualWidth > 0 && grid.ActualHeight > 0 && pageScroll!.ViewportWidth > 0,
                        "The virtualized Applications table remains usable at a smaller window size.");
                    Require(finalSmallWindowOuterScrollHeight > 0,
                        "The Analytics page provides outer scrolling when a smaller window cannot fit all sections.");
                    window.Width = 1920;
                    window.Height = 1080;
                    window.UpdateLayout();

                    var detailWindow = new RouterPilot.Views.ApplicationTrafficDetailsWindow("detail", "synthetic-detail")
                    {
                        Owner = window,
                        ShowInTaskbar = false
                    };
                    detailWindow.Show();
                    await Task.Delay(75);
                    detailWindow.Close();
                    viewModel.SelectedDetail = null;
                    context.Switch("wpf-router-b");
                    profiles.SetActiveProfile("wpf-router-b");
                    viewModel.ResetForRouterSession();
                    await viewModel.RefreshCommand.ExecuteAsync(null);
                    viewModel.AllApplications.ReplaceRange(Enumerable.Range(0, 92)
                        .Select(index => MakeSyntheticRow(index, "context-b")));
                    Task inFlight = viewModel.LoadApplicationAccessStatesAsync();
                    await Task.Delay(50);
                    for (int navigation = 0; navigation < 3; navigation++)
                    {
                        tabs.SelectedIndex = 0;
                        tabs.SelectedIndex = 2;
                    }
                    context.Switch("wpf-router-c");
                    profiles.SetActiveProfile("wpf-router-c");
                    viewModel.ResetForRouterSession();
                    await inFlight;
                    Require(!viewModel.IsLoadingApplicationAccessStates && viewModel.AllApplications.Count == 0 &&
                            viewModel.SelectedDetail is null,
                        "Leaving Analytics and changing router context cancels pending retrieval and clears stale application presentation.");

                    tabs.SelectedIndex = 0;
                    await Task.Delay(60);
                    context.Switch("wpf-router-d");
                    profiles.SetActiveProfile("wpf-router-d");
                    viewModel.ResetForRouterSession();
                    await viewModel.RefreshCommand.ExecuteAsync(null);
                    viewModel.AllApplications.ReplaceRange(Enumerable.Range(0, 12)
                        .Select(index => MakeSyntheticRow(index, "restart")));
                    int readsBeforeReentry = client.ReadCount;
                    tabs.SelectedIndex = 2;
                    DateTime reentryDeadline = DateTime.UtcNow.AddSeconds(2);
                    while (client.ReadCount == readsBeforeReentry && DateTime.UtcNow < reentryDeadline)
                        await Task.Delay(5);
                    Require(client.ReadCount > readsBeforeReentry, "The first view activation started access-state verification before navigation away.");
                    tabs.SelectedIndex = 0;
                    tabs.SelectedIndex = 2;
                    DateTime resumeDeadline = DateTime.UtcNow.AddSeconds(5);
                    while ((viewModel.IsLoadingApplicationAccessStates ||
                            viewModel.AllApplications.Any(row => row.ProtectionStateAvailability == ApplicationProtectionStateAvailability.Loading)) &&
                           DateTime.UtcNow < resumeDeadline)
                        await Task.Delay(10);
                    Require(!viewModel.IsLoadingApplicationAccessStates &&
                            viewModel.AllApplications.All(row => row.ProtectionStateAvailability != ApplicationProtectionStateAvailability.Loading) &&
                            viewModel.AllApplications.Any(row => row.ProtectionStateAvailability == ApplicationProtectionStateAvailability.Available),
                        $"A rapid return to Applications cancels and joins the prior policy read, then resumes one current access-state load without stuck Checking rows (loading={viewModel.IsLoadingApplicationAccessStates}, reads={client.ReadCount - readsBeforeReentry}, statuses={string.Join(',', viewModel.AllApplications.Select(row => row.ProtectionStateAvailability).Distinct())}, message={viewModel.ApplicationAccessStateStatus}).");

                    // Router-profile callbacks can cancel from outside the WPF
                    // dispatcher while navigation completion disposes the batch
                    // CancellationTokenSource. Exercise the production cancellation
                    // method concurrently with repeated completion in both orders.
                    for (int cycle = 0; cycle < 16; cycle++)
                    {
                        viewModel.AllApplications.ReplaceRange(Enumerable.Range(0, 9)
                            .Select(index => MakeSyntheticRow(index, $"cancel-race-{cycle}-{index}")));
                        Task verification = viewModel.LoadApplicationAccessStatesAsync();
                        Task cancellationStorm = Task.Run(async () =>
                        {
                            await Task.Delay(20 + (cycle % 5) * 15);
                            for (int cancellation = 0; cancellation < 12; cancellation++)
                            {
                                viewModel.CancelApplicationAccessStateLoad();
                                await Task.Delay(1);
                            }
                        });
                        await Task.WhenAll(verification, cancellationStorm);
                        Require(!viewModel.IsLoadingApplicationAccessStates &&
                                viewModel.AllApplications.All(row => row.ProtectionStateAvailability != ApplicationProtectionStateAvailability.Loading),
                            $"Concurrent navigation/profile cancellation remains safe during verification completion (cycle={cycle}, loading={viewModel.IsLoadingApplicationAccessStates}).");
                    }

                    // Exercise the same app-owned preload used after dashboard
                    // connection. Navigate the actual Analytics view out of the
                    // window while policy requests are active; view teardown must
                    // not cancel the shared operation or publish into stale context.
                    viewModel.AllApplications.ReplaceRange(Enumerable.Range(0, 12)
                        .Select(index => MakeSyntheticRow(index, "preload")));
                    typeof(DataStatisticsViewModel).GetField("_verifiedAccessStateContext",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                        .SetValue(viewModel, null);
                    int readsBeforeBackgroundPreload = client.ReadCount;
                    Task backgroundPreload = viewModel.PreloadApplicationDataAsync();
                    DateTime preloadStartDeadline = DateTime.UtcNow.AddSeconds(2);
                    while (!viewModel.IsLoadingApplicationAccessStates && DateTime.UtcNow < preloadStartDeadline)
                        await Task.Delay(5);
                    Require(viewModel.IsLoadingApplicationAccessStates,
                        "The app-owned preload begins authoritative application access verification on the connected router.");
                    window.Content = new Grid();
                    await Task.Delay(35);
                    Require(viewModel.IsLoadingApplicationAccessStates,
                        "Leaving Analytics does not cancel application-owned preload verification.");
                    await backgroundPreload;
                    DateTime preloadPresentationDeadline = DateTime.UtcNow.AddSeconds(3);
                    while (viewModel.AllApplications.Any(row => row.ProtectionStateAvailability == ApplicationProtectionStateAvailability.Loading) &&
                           DateTime.UtcNow < preloadPresentationDeadline)
                        await Task.Delay(10);
                    Require(!viewModel.IsLoadingApplicationAccessStates &&
                            viewModel.AllApplications.All(row => row.ProtectionStateAvailability != ApplicationProtectionStateAvailability.Loading) &&
                            client.ReadCount > readsBeforeBackgroundPreload,
                        $"Background preloading completes and publishes access states while Analytics is unloaded (loading={viewModel.IsLoadingApplicationAccessStates}, reads={client.ReadCount - readsBeforeBackgroundPreload}, rows={viewModel.AllApplications.Count}, states={string.Join(',', viewModel.AllApplications.Select(row => row.ProtectionStateAvailability).Distinct())}, status={viewModel.ApplicationAccessStateStatus}).");
                    int readsAfterBackgroundPreload = client.ReadCount;
                    window.Content = analyticsView;
                    window.UpdateLayout();
                    await Task.Delay(100);
                    Require(client.ReadCount == readsAfterBackgroundPreload,
                        "Returning to Applications reuses freshly preloaded statistics and access states without restarting verification.");

                    viewModel.AllApplications.ReplaceRange(Enumerable.Range(0, 12)
                        .Select(index => MakeSyntheticRow(index, "preload-profile-change")));
                    typeof(DataStatisticsViewModel).GetField("_verifiedAccessStateContext",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                        .SetValue(viewModel, null);
                    Task staleProfilePreload = viewModel.PreloadApplicationDataAsync();
                    DateTime stalePreloadStartDeadline = DateTime.UtcNow.AddSeconds(2);
                    while (!viewModel.IsLoadingApplicationAccessStates && DateTime.UtcNow < stalePreloadStartDeadline)
                        await Task.Delay(5);
                    context.Switch("wpf-router-preload-next");
                    viewModel.ResetForRouterSession();
                    await staleProfilePreload;
                    Require(viewModel.AllApplications.Count == 0 && !viewModel.IsLoadingApplicationAccessStates,
                        "Switching router context cancels background preload and rejects data from the previous profile.");
                    await viewModel.RefreshCommand.ExecuteAsync(null);
                    viewModel.AllApplications.ReplaceRange(Enumerable.Range(0, 4)
                        .Select(index => MakeSyntheticRow(index, "preload-next-profile")));
                    await viewModel.PreloadApplicationDataAsync();
                    Require(viewModel.AllApplications.Count == 4 &&
                            viewModel.AllApplications.All(row => row.ProtectionStateAvailability != ApplicationProtectionStateAvailability.Loading),
                        "A new router profile can start and complete its own application preload after the prior profile is cancelled.");

                    // A locked, protected Applications area must never start the
                    // startup preload. Use the harness's isolated PassLock store.
                    isolatedPassLock.Configure("1234", new PassLockSettings
                    {
                        Enabled = true,
                        AnalyticsApplications = true
                    });
                    isolatedPassLock.Lock();
                    int readsBeforeLockedPreload = client.ReadCount;
                    typeof(DataStatisticsViewModel).GetField("_verifiedAccessStateContext",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                        .SetValue(viewModel, null);
                    await viewModel.PreloadApplicationDataAsync();
                    Require(client.ReadCount == readsBeforeLockedPreload && !viewModel.IsLoadingApplicationAccessStates,
                        "PassLock prevents preloading protected application policy while locked.");
                    Require(isolatedPassLock.TryUnlock("1234"), "The harness can unlock its isolated PassLock policy after the preload check.");
                    isolatedPassLock.Disable("1234");

                    await ValidateWifiEditorPresentationAsync(window, app, context);
                }
                catch (Exception exception)
                {
                    failure = exception;
                }
                finally
                {
                    window.Close();
                    timer.Stop();
                    Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                    finished.TrySetResult();
                }
            }
            timer.Tick += (_, _) =>
            {
                DateTime now = DateTime.UtcNow;
                maxHeartbeatGapMs = Math.Max(maxHeartbeatGapMs, (now - lastBeat).TotalMilliseconds);
                lastBeat = now;
                beats++;
                if (!initialized)
                {
                    if (!initializing)
                    {
                        initializing = true;
                        _ = InitializeWithFailureCaptureAsync();
                    }
                    return;
                }
                if (!began)
                {
                    if (!viewModel.IsLoadingApplicationAccessStates)
                    {
                        Require(beats < 40,
                            "Applications activation starts the bounded authoritative access-state synchronisation.");
                        return;
                    }
                    began = true;
                    Require(client.ReadCount > 0,
                        "Applications activation starts router policy reads; virtualized DataGrid row realization does not own that lifecycle.");
                }
                if (began && !statsRefreshStarted && viewModel.IsLoadingApplicationAccessStates)
                {
                    statsRefreshStarted = true;
                    _ = service.ReadAsync();
                }
                if (!completed && beats % 3 == 0)
                {
                    viewModel.SelectedApplicationFilter = beats % 2 == 0 ? "Allowed" : "Unknown";
                    viewModel.AllApplicationsSearchText = beats % 2 == 0 ? "synthetic" : string.Empty;
                    if (viewModel.AllApplications.Count > 0)
                        grid!.ScrollIntoView(viewModel.AllApplications[(beats * 7) % viewModel.AllApplications.Count]);
                }
                if (!completed && !viewModel.IsLoadingApplicationAccessStates && began && beats > 10)
                {
                    accessRetrievalCompletedAt ??= DateTime.UtcNow;
                    bool presentationPending = viewModel.AllApplications.Any(row => row.ProtectionStateAvailability == ApplicationProtectionStateAvailability.Loading) ||
                        viewModel.TopApps.Any(row => row.ProtectionStateAvailability == ApplicationProtectionStateAvailability.Loading);
                    if (presentationPending)
                    {
                        Require(DateTime.UtcNow - accessRetrievalCompletedAt < TimeSpan.FromSeconds(3),
                            "Queued presentation updates eventually clear all Checking states after retrieval completes.");
                        return;
                    }
                    completed = true;
                    Require(viewModel.AllApplications.Count == 92, "The WPF fixture retains all 92 synthetic application rows.");
                    Require(loadingRows > 0, "The real virtualized WPF DataGrid realized rows during the fixture.");
                    Require(client.MaxConcurrentReads <= 3, "Application access retrieval never exceeded three concurrent reads.");
                    Require(statsRefreshStarted && statisticsReader.Calls.Contains("Traffic") &&
                            statisticsReader.Calls.Contains("TopApps"),
                        "Normal traffic and application-statistics refresh continues concurrently with access-state retrieval.");
                    int unavailableCount = viewModel.AllApplications.Count(row => row.ProtectionStateAvailability == ApplicationProtectionStateAvailability.Unavailable);
                    Require(unavailableCount >= 8,
                        $"Failed and timed-out synthetic reads become unavailable rather than remaining pending (count={unavailableCount}, status={viewModel.ApplicationAccessStateStatus}).");
                    Require(viewModel.AllApplications.All(row => row.ProtectionStateAvailability != ApplicationProtectionStateAvailability.Loading),
                        $"Every completed, failed or timed-out application request clears its Checking state (remaining={string.Join(",", viewModel.AllApplications.Where(row => row.ProtectionStateAvailability == ApplicationProtectionStateAvailability.Loading).Select(row => row.ApplicationName))}, loading={viewModel.IsLoadingApplicationAccessStates}, status={viewModel.ApplicationAccessStateStatus}).");
                    Require(viewModel.AllApplications.Count(row => row.IsBlocked.HasValue) >= 75,
                        "Slow synthetic reads eventually return authoritative access state.");
                    Require(beats >= 15 && maxHeartbeatGapMs < 500,
                        $"WPF dispatcher remained responsive during retrieval (beats={beats}, max gap={maxHeartbeatGapMs:F0} ms).");
                    finalHeartbeatCount = beats;
                    finalMaxHeartbeatGapMs = maxHeartbeatGapMs;
                    finalMaxConcurrentReads = client.MaxConcurrentReads;
                    viewModel.SelectedApplicationFilter = "All";
                    viewModel.AllApplicationsSearchText = string.Empty;
                    _ = ContinueWithContextCancellationAsync();
                }
            };
            window.Show();
            timer.Start();
            Dispatcher.Run();
            app.Shutdown();
            appServices.Dispose();
        }
        catch (Exception exception)
        {
            failure = exception;
            finished.TrySetResult();
        }
    });
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    await finished.Task.WaitAsync(TimeSpan.FromSeconds(20));
    thread.Join(TimeSpan.FromSeconds(2));
    if (failure is not null)
        throw new InvalidOperationException("Virtualized Analytics WPF responsiveness fixture failed.", failure);
    Console.WriteLine($"Virtualized Analytics WPF fixture passed (92 synthetic applications; {finalHeartbeatCount} dispatcher beats; max gap {finalMaxHeartbeatGapMs:F0} ms; max {finalMaxConcurrentReads} concurrent access-state reads; 1920x1080 logical layout: scroll {finalOuterScrollHeight:F0} DIP, viewport {finalOuterViewportHeight:F0} DIP, extent {finalOuterExtentHeight:F0} DIP at host DPI {finalDpiScale:F2}; smaller window: table {finalSmallWindowGridHeight:F0} DIP, outer scroll {finalSmallWindowOuterScrollHeight:F0} DIP).");
}

static async Task ValidateWifiEditorPresentationAsync(Window owner, HeadlessAnalyticsApp app, HarnessActiveRouterContext context)
{
    app.Resources.MergedDictionaries.RemoveAt(0);
    app.Resources.MergedDictionaries.Insert(0, new ResourceDictionary
    {
        Source = new Uri("pack://application:,,,/RouterPilot;component/Themes/LightTheme.xaml", UriKind.Absolute)
    });
    var network = new WifiConfiguredInterface("wifi-iface-1", "Synthetic network", "2g", "Enabled", "ap",
        "sae-mixed", "Disabled", true) { OperationalStatus = "Up" };
    var snapshot = new WifiConfigurationSnapshot(
        context.CurrentProfileId, context.Version, DateTimeOffset.UtcNow,
        [new WifiConfiguredRadio("radio-2g", "2g", "auto", "20", "11ax", "20 dBm", "up", "6", [1, 6, 11], [], [], ["sae-mixed", "psk2"])],
        [network], [], [], [], [], "Available")
    {
        SetConfigWriteSupport = WifiDiscoveryState.Supported
    };
    var mutation = new WifiNetworkMutationService(new NoOpWifiMutationTransport(), context);
    var credentials = new WifiNetworkCredentialService(new ThrowingRouterManagerProvider(), context, new NoOpRouterSwitchCoordinator());
    var editor = new RouterPilot.Views.WifiNetworkEditorWindow(snapshot, network, mutation, credentials, 3)
    {
        Owner = owner,
        ShowInTaskbar = false
    };

    try
    {
        editor.Show();
        await Task.Delay(120);
        editor.UpdateLayout();
        var scroll = (ScrollViewer)editor.FindName("EditorScrollViewer");
        var security = (ComboBox)editor.FindName("SecurityComboBox");
        var currentPassword = (TextBlock)editor.FindName("CurrentPasswordText");
        var retrieve = (Button)editor.FindName("RetrieveCurrentPasswordButton");
        var showCurrent = (Button)editor.FindName("ShowCurrentPasswordButton");
        var copyCurrent = (Button)editor.FindName("CopyCurrentPasswordButton");
        var review = (Button)editor.FindName("ReviewButton");
        var share = (Button)editor.FindName("ShareButton");
        var cancel = (Button)editor.FindName("CancelButton");
        var noChangesStatus = (TextBlock)editor.FindName("NoChangesText");
        var password = (PasswordBox)editor.FindName("PasswordBox");
        var watermark = (TextBlock)editor.FindName("NewPasswordWatermark");
        double initialHeight = editor.ActualHeight;
        double retrieveY = retrieve.TransformToAncestor(editor).Transform(new Point(0, 0)).Y;
        double reviewY = review.TransformToAncestor(editor).Transform(new Point(0, 0)).Y;
        Require(Math.Abs(editor.Width - 620) < 1 && Math.Abs(editor.Height - 650) < 1 && scroll.ScrollableHeight <= 1 && scroll.ScrollableWidth <= 1,
            $"The default 620x650 WPF editor fits without scrollbars (size={editor.Width:F2}x{editor.Height:F2}, actual={editor.ActualWidth:F2}x{editor.ActualHeight:F2}, scroll={scroll.ScrollableWidth:F2}x{scroll.ScrollableHeight:F2}, DPI={VisualTreeHelper.GetDpi(editor).DpiScaleX:F2}).");
        var selectedPresenter = security.Template.FindName("ItemTemplateSelectionPresenter", security) as ContentPresenter;
        bool friendlySelected = security.SelectedValue as string == "sae-mixed" && security.SelectedItem is WifiSecurityOption selectedOption &&
                selectedOption.Display == "WPA2/WPA3 Personal" && selectedOption.ToString() == "WPA2/WPA3 Personal" &&
                selectedPresenter is { Visibility: Visibility.Visible, ContentTemplate: not null } &&
                ReferenceEquals(selectedPresenter.Content, selectedOption) && security.Items.Count == 2 &&
                WpfHarnessHelpers.FindVisualChildren<TextBlock>(security).Any(text => text.Text == "WPA2/WPA3 Personal") &&
                WpfHarnessHelpers.FindVisualChildren<TextBlock>(security).All(text => !text.Text.StartsWith("WifiSecurityOption", StringComparison.Ordinal));
        Require(friendlySelected,
            $"The selected security presenter uses the friendly item template while preserving the exact sae-mixed RPC value and supported-only option list (value={security.SelectedValue}, display={security.SelectedItem}, presenter={selectedPresenter?.Visibility}/{selectedPresenter?.ContentTemplate is not null}/{ReferenceEquals(selectedPresenter?.Content, security.SelectedItem)}, texts={string.Join("|", WpfHarnessHelpers.FindVisualChildren<TextBlock>(security).Select(text => text.Text))}).");

        security.IsDropDownOpen = true;
        await Task.Delay(60);
        editor.UpdateLayout();
        object selectedItem = security.SelectedItem;
        var container = security.ItemContainerGenerator.ContainerFromItem(selectedItem) as ComboBoxItem;
        Require(container is not null && WpfHarnessHelpers.FindVisualChildren<TextBlock>(container)
                    .Any(text => text.Text == "WPA2/WPA3 Personal"),
            "The dropdown item template also shows the friendly security label.");
        Require(WifiConfigurationDisplay.Security("none") == "Open (No security)" &&
                WifiConfigurationDisplay.SecurityOptions(["none", "sae", "psk2"]).Select(option => option.Display)
                    .SequenceEqual(["Open (No security)", "WPA3 Personal", "WPA2 Personal"]),
            "Open and secured modes use friendly labels without adding modes outside the router-advertised set.");
        security.IsDropDownOpen = false;

        Require(watermark.Visibility == Visibility.Visible && retrieve.IsVisible && showCurrent.IsVisible && copyCurrent.IsVisible &&
                !showCurrent.IsEnabled && !copyCurrent.IsEnabled && review.IsVisible && share.IsVisible && cancel.IsVisible &&
                noChangesStatus.IsVisible && noChangesStatus.ActualHeight > 0 &&
                noChangesStatus.Parent is StackPanel statusPanel && Grid.GetRow(statusPanel) == 2,
            "The blank-password watermark, current-password row, fixed status area and footer render in the initial state.");

        retrieve.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(120);
        editor.UpdateLayout();
        Require(currentPassword.Text.Contains("could not be retrieved", StringComparison.OrdinalIgnoreCase) &&
                !showCurrent.IsEnabled && !copyCurrent.IsEnabled && scroll.ScrollableHeight <= 1,
            "A failed synthetic router read stays unavailable and does not resize the editor or create scrolling.");

        typeof(RouterPilot.Views.WifiNetworkEditorWindow).GetField("_currentPassword",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(editor, "SyntheticCurrentWifiPassword-123");
        currentPassword.Text = "••••••••";
        showCurrent.IsEnabled = copyCurrent.IsEnabled = true;
        double retrieveWidth = retrieve.ActualWidth;
        double showWidth = showCurrent.ActualWidth;
        double copyWidth = copyCurrent.ActualWidth;
        showCurrent.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        editor.UpdateLayout();
        Require(currentPassword.Text == "SyntheticCurrentWifiPassword-123" && showCurrent.Content?.ToString() == "Hide" &&
                editor.ActualHeight == initialHeight && scroll.ScrollableHeight <= 1 &&
                Math.Abs(retrieve.ActualWidth - retrieveWidth) < 0.5 && Math.Abs(showCurrent.ActualWidth - showWidth) < 0.5 &&
                Math.Abs(copyCurrent.ActualWidth - copyWidth) < 0.5 &&
                Math.Abs(retrieve.TransformToAncestor(editor).Transform(new Point(0, 0)).Y - retrieveY) < 0.5 &&
                Math.Abs(review.TransformToAncestor(editor).Transform(new Point(0, 0)).Y - reviewY) < 0.5,
            "Revealing a long synthetic current password keeps button sizes, footer positions, window size and scrolling stable.");
        showCurrent.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        editor.UpdateLayout();
        Require(currentPassword.Text == "••••••••" && showCurrent.Content?.ToString() == "Show" && scroll.ScrollableHeight <= 1,
            "Hiding the current password restores the mask without layout movement.");

        password.Password = "SyntheticNewPassword-456";
        Require(watermark.Visibility == Visibility.Collapsed,
            "The new-password keep-current watermark disappears when an input is staged.");
        password.Clear();
        Require(watermark.Visibility == Visibility.Visible,
            "The new-password keep-current watermark returns when the field is cleared.");
        security.SelectedValue = "psk2";
        Require(security.SelectedValue as string == "psk2" &&
                WpfHarnessHelpers.FindVisualChildren<TextBlock>(security).Any(text => text.Text == "WPA2 Personal"),
            "Selecting another friendly security mode retains its exact underlying RPC value.");

        var hiddenSwitch = (Button)editor.FindName("HiddenSwitch");
        var enabledSwitch = (Button)editor.FindName("EnabledSwitch");
        bool enabledBefore = RouterPilot.Presentation.ToggleSwitchVisual.GetIsOn(enabledSwitch);
        hiddenSwitch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(RouterPilot.Presentation.ToggleSwitchVisual.GetIsOn(hiddenSwitch) != network.Hidden.Equals("Enabled", StringComparison.Ordinal) &&
                RouterPilot.Presentation.ToggleSwitchVisual.GetIsOn(enabledSwitch) == enabledBefore,
            "The compact standard Hide network switch remains independent from Network enabled.");
        enabledSwitch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(RouterPilot.Presentation.ToggleSwitchVisual.GetIsOn(enabledSwitch) != enabledBefore,
            "The Network enabled switch stages independently.");

        ((TextBox)editor.FindName("SsidTextBox")).Text = "Synthetic network updated";
        editor.UpdateLayout();
        review.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        editor.UpdateLayout();
        Require(((FrameworkElement)editor.FindName("EditPanel")).Visibility == Visibility.Collapsed &&
                ((FrameworkElement)editor.FindName("ReviewPanel")).Visibility == Visibility.Visible &&
                ((Button)editor.FindName("ApplyButton")).IsVisible && cancel.IsVisible && scroll.ScrollableHeight <= 1,
            "The staged review state keeps the status and footer visible without requiring scrolling at default size.");

        var lightBackground = ((SolidColorBrush)app.Resources["Brush.WindowBackground"]).Color;
        app.Resources.MergedDictionaries.RemoveAt(0);
        app.Resources.MergedDictionaries.Insert(0, new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/RouterPilot;component/Themes/DarkTheme.xaml", UriKind.Absolute)
        });
        await Task.Delay(60);
        editor.UpdateLayout();
        var darkBackground = ((SolidColorBrush)app.Resources["Brush.WindowBackground"]).Color;
        var darkSelectedPresenter = security.Template.FindName("ItemTemplateSelectionPresenter", security) as ContentPresenter;
        var darkSelectedOption = security.SelectedItem as WifiSecurityOption;
        Require(lightBackground != darkBackground && scroll.ScrollableHeight <= 1 && share.IsVisible && cancel.IsVisible &&
                darkSelectedPresenter is { Visibility: Visibility.Visible, ContentTemplate: not null } &&
                darkSelectedOption?.Value == "psk2" && darkSelectedOption.Display == "WPA2 Personal" &&
                WpfHarnessHelpers.FindVisualChildren<TextBlock>(security).Any(text => text.Text == "WPA2 Personal"),
            $"The compact editor retains the selected friendly label, no-scroll layout and visible footer in dark theme (light={lightBackground}, dark={darkBackground}, scroll={scroll.ScrollableHeight:F2}, share={share.IsVisible}, cancel={cancel.IsVisible}).");
        security.IsDropDownOpen = true;
        await Task.Delay(60);
        editor.UpdateLayout();
        container = security.ItemContainerGenerator.ContainerFromItem(darkSelectedOption) as ComboBoxItem;
        Require(container is not null && WpfHarnessHelpers.FindVisualChildren<TextBlock>(container)
                    .Any(text => text.Text == "WPA2 Personal"),
            "The expanded security dropdown retains friendly item labels in dark theme.");
        security.IsDropDownOpen = false;

        editor.Height = 560;
        editor.Width = 540;
        editor.UpdateLayout();
        Require(editor.ActualWidth > 0 && editor.ActualHeight > 0 && scroll.ViewportWidth > 0 &&
                share.IsVisible && cancel.IsVisible && !scroll.HorizontalScrollBarVisibility.Equals(ScrollBarVisibility.Visible),
            "The minimum-size editor remains usable with responsive vertical scrolling available when needed.");
    }
    finally
    {
        if (editor.IsVisible) editor.Close();
    }
}

static async Task DismissApplicationConfirmationAsync(Button target, string title, int buttonId)
{
    bool dismissed = false;
    var timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher.CurrentDispatcher)
    {
        Interval = TimeSpan.FromMilliseconds(25)
    };
    timer.Tick += (_, _) =>
    {
        nint dialog = NativeMessageBox.FindWindow(null, title);
        if (dialog == 0) return;
        NativeMessageBox.SendMessage(dialog, NativeMessageBox.WmCommand, (nint)buttonId, 0);
        dismissed = true;
        timer.Stop();
    };
    timer.Start();
    target.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    timer.Stop();
    await Task.Delay(80);
    Require(dismissed, $"The WPF {title} confirmation appeared and was dismissed by the synthetic UI fixture.");
}

static void AssertViewModelPresentation(
    string scenario,
    FakeDataStatisticsReader reader,
    RouterPilotStatus expectedStatus,
    string expectedTitle,
    string expectedDetail,
    string expectedPeriod,
    int expectedTopApps)
{
    var provider = new ThrowingRouterManagerProvider();
    using var viewModel = CreateViewModelWithProvider(reader, new HarnessActiveRouterContext("router-a", version: 1), provider);
    viewModel.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
    Require(viewModel.HasLoaded && !viewModel.IsLoading &&
        viewModel.Status == expectedStatus &&
        viewModel.StatusTitle == expectedTitle &&
        viewModel.StatusDetail == expectedDetail &&
        viewModel.CurrentPeriod == expectedPeriod &&
        viewModel.TopApps.Count == expectedTopApps &&
        viewModel.AllApplications.Count == 0 &&
        viewModel.TrafficHistory.Count == 0,
        $"{scenario} ViewModel presentation retains the current observable status, text, period, collection, and initial traffic state");
    Require(provider.GetManagerCalls == (expectedStatus == RouterPilotStatus.Active ? 1 : 0),
        $"{scenario} typed presentation retains the existing full-table follow-up condition");
}

static DataStatisticsViewModel CreateViewModelWithProvider(FakeDataStatisticsReader reader, IActiveRouterContext context,
    ThrowingRouterManagerProvider provider) =>
    new(CreateService(reader, provider, context), new ClientInventoryState(), new ClientProfileService(), context);

static void RequireFact(
    DataStatisticsReadResult result,
    DataStatisticsCapabilitySupport expectedSupport,
    DataStatisticsOperatingState expectedOperatingState,
    DataStatisticsReadAvailability expectedReadAvailability,
    string expectedProfileId,
    long expectedVersion,
    string message)
{
    DataStatisticsCapabilityReadFact? fact = result.CapabilityFact;
    Require(fact is not null &&
        fact.Support == expectedSupport &&
        fact.OperatingState == expectedOperatingState &&
        fact.ReadAvailability == expectedReadAvailability &&
        fact.Context.RouterProfileId == expectedProfileId &&
        fact.Context.Version == expectedVersion &&
        fact.Status == result.Status &&
        fact.Snapshot == result.Snapshot &&
        fact.TrafficSnapshot == result.TrafficSnapshot &&
        fact.ToLegacyAvailability() == result.Availability,
        message);
}

static DataStatisticsStatus ActiveStatus() => new() { FlowStatisticsEnabled = true, DpiStatus = "1" };

static NetworkTrafficSnapshot ValidTraffic() => new()
{
    InterfaceName = "wan",
    ReceivedBytes = 100,
    TransmittedBytes = 50,
    IsValid = true,
    CapturedAtUtc = DateTime.UnixEpoch
};

static void RunOnSta(Action action)
{
    Exception? failure = null;
    using var completed = new ManualResetEventSlim();
    var thread = new Thread(() =>
    {
        try { action(); }
        catch (Exception exception) { failure = exception; }
        finally { completed.Set(); }
    });
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    completed.Wait();
    if (failure is not null)
        throw new InvalidOperationException("Data Statistics ViewModel fixture failed.", failure);
}

static DataStatisticsService CreateService(FakeDataStatisticsReader reader,
    ThrowingRouterManagerProvider? provider = null,
    IActiveRouterContext? context = null) =>
    new(provider ?? new ThrowingRouterManagerProvider(), reader,
        context ?? new HarnessActiveRouterContext("router-a", version: 1));

sealed class FakeDataStatisticsReader : IDataStatisticsReader, IDataStatisticsReadSession
{
    public List<string> Calls { get; } = [];
    public Func<CancellationToken, Task<NetworkTrafficSnapshot>> Traffic { get; set; } =
        _ => Task.FromResult(new NetworkTrafficSnapshot());
    public Func<CancellationToken, Task<DataStatisticsStatus>> Status { get; set; } =
        _ => Task.FromResult(new DataStatisticsStatus());
    public Func<CancellationToken, Task<DataStatisticsSnapshot>> TopApps { get; set; } =
        _ => Task.FromResult(new DataStatisticsSnapshot());

    public Task<IDataStatisticsReadSession> OpenReadSessionAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("Open");
        return Task.FromResult<IDataStatisticsReadSession>(this);
    }

    public Task<NetworkTrafficSnapshot> GetNetworkTrafficSnapshotAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("Traffic");
        return Traffic(cancellationToken);
    }

    public Task<DataStatisticsStatus> GetDataStatisticsStatusAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("Status");
        return Status(cancellationToken);
    }

    public Task<DataStatisticsSnapshot> GetTopAppFlowStatisticsAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("TopApps");
        return TopApps(cancellationToken);
    }
}

sealed class ThrowingRouterManagerProvider : IRouterManagerProvider
{
    public int GetManagerCalls { get; private set; }

    public Task<RouterManager> GetRouterManagerAsync(CancellationToken cancellationToken = default) =>
        Task.FromException<RouterManager>(CreateReadFailure());

    public RouterManager CreateTransientAdGuardTestManager(RouterProfile profile, string routerPassword, string dedicatedAdGuardPassword) =>
        throw CreateReadFailure();

    public void Invalidate() { }
    public Task ResetAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private Exception CreateReadFailure()
    {
        GetManagerCalls++;
        return new InvalidOperationException("Normal Data Statistics reads must use IDataStatisticsReader.");
    }
}

sealed class FakeApplicationTrafficControlClientFactory(IApplicationTrafficControlClient client) : IApplicationTrafficControlClientFactory
{
    public Action? OnOpen { get; init; }
    public int OpenCount { get; private set; }

    public Task<IApplicationTrafficControlClient> OpenAsync(CancellationToken cancellationToken = default)
    {
        OpenCount++;
        OnOpen?.Invoke();
        return Task.FromResult(client);
    }
}

sealed class FakeApplicationTrafficControlClient(ApplicationTrafficDetail initial) : IApplicationTrafficControlClient
{
    private int _blockedReadWaitUsed;
    private int _readCount;
    private int _activeReads;
    private int _maxConcurrentReads;
    public int DispatchCount { get; private set; }
    public int ReadCount => Volatile.Read(ref _readCount);
    public int MaxConcurrentReads => Volatile.Read(ref _maxConcurrentReads);
    public ApplicationTrafficDetail Current { get; private set; } = initial;
    public ApplicationTrafficDetail? ForceReadback { get; init; }
    public Action? OnWrite { get; init; }
    public bool FailWrite { get; set; }
    public bool BlockFirstRead { get; init; }
    public TimeSpan ReadDelay { get; init; }
    public Func<string, string, CancellationToken, Task<ApplicationTrafficDetail>>? ReadHandler { get; set; }
    public TaskCompletionSource FirstReadEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource ReleaseFirstRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<ApplicationTrafficDetail> GetAppFlowStatisticsAsync(
        string applicationId, string applicationName, CancellationToken cancellationToken = default)
    {
        int readCount = Interlocked.Increment(ref _readCount);
        int active = Interlocked.Increment(ref _activeReads);
        UpdateMaximum(ref _maxConcurrentReads, active);
        try
        {
            if (BlockFirstRead && Interlocked.Exchange(ref _blockedReadWaitUsed, 1) == 0)
            {
                FirstReadEntered.TrySetResult();
                await ReleaseFirstRead.Task.WaitAsync(cancellationToken);
            }
            if (ReadDelay > TimeSpan.Zero)
                await Task.Delay(ReadDelay, cancellationToken);
            if (ReadHandler is not null)
                return await ReadHandler(applicationId, applicationName, cancellationToken);
            return readCount > 1 && ForceReadback is not null ? ForceReadback : Current;
        }
        finally
        {
            Interlocked.Decrement(ref _activeReads);
        }
    }

    private static void UpdateMaximum(ref int maximum, int value)
    {
        int current;
        while ((current = Volatile.Read(ref maximum)) < value &&
               Interlocked.CompareExchange(ref maximum, value, current) != current) { }
    }

    public Task SetApplicationContentProtectionAsync(string applicationName, bool blocked, CancellationToken cancellationToken = default)
    {
        DispatchCount++;
        if (FailWrite)
            throw new InvalidOperationException("Synthetic write failure.");
        Current = new ApplicationTrafficDetail
        {
            ApplicationId = Current.ApplicationId,
            ApplicationName = Current.ApplicationName,
            IsBlocked = blocked
        };
        OnWrite?.Invoke();
        return Task.CompletedTask;
    }

    public void SetExternalPolicy(bool blocked) => Current = new ApplicationTrafficDetail
    {
        ApplicationId = Current.ApplicationId,
        ApplicationName = Current.ApplicationName,
        IsBlocked = blocked
    };
}

sealed class FakeRouterProfileService : IRouterProfileService
{
    public event EventHandler? ActiveProfileChanged;
    public IReadOnlyList<RouterProfile> GetProfiles() => [];
    public RouterProfile? GetActiveProfile() => null;
    public RouterProfile SaveProfile(RouterProfile profile) => profile;
    public bool RemoveInactiveProfile(string profileId) => false;
    public bool SetActiveProfile(string profileId) { ActiveProfileChanged?.Invoke(this, EventArgs.Empty); return true; }
}

sealed class FakeMetricHistoryService : IMetricHistoryService
{
    public event EventHandler? AvailabilityHistoryChanged { add { } remove { } }
    public int RetentionDays => 30;
    public long StorageSizeBytes => 0;
    public Task InitializeAsync() => Task.CompletedTask;
    public void RecordMetric(MetricKind metric, double value, DateTimeOffset timestamp) { }
    public Task RecordInternetStateAsync(bool online, DateTimeOffset timestamp, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public IReadOnlyList<MetricSample> GetMetrics(MetricKind metric, TimeSpan range, DateTimeOffset now) => [];
    public InternetReliabilitySummary GetReliability(TimeSpan range, DateTimeOffset now) => new();
    public InternetInstabilitySummary GetInternetInstability(TimeSpan range, DateTimeOffset now, int threshold) => new();
    public Task ClearAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task FlushAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}

sealed class FakeInternetSpeedTestService : IInternetSpeedTestService
{
    private readonly ObservableCollection<SpeedTestResult> _history = [];
    private readonly ReadOnlyObservableCollection<SpeedTestResult> _readonlyHistory;
    public FakeInternetSpeedTestService() => _readonlyHistory = new ReadOnlyObservableCollection<SpeedTestResult>(_history);
    public ReadOnlyObservableCollection<SpeedTestResult> History => _readonlyHistory;
    public IReadOnlyList<SpeedTestResult> RecentHistory => [];
    public SpeedTestResult Current { get; } = new();
    public bool IsRunning => false;
    public string ProgressText => "Ready";
    public string RouterAvailabilityText => "Synthetic test service";
    public string? FailureMessage => null;
    public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
    public Task InitializeAsync() => Task.CompletedTask;
    public Task<SpeedTestResult> RunAsync(bool routerConnected, bool internetConnected, CancellationToken cancellationToken = default) => Task.FromResult(new SpeedTestResult());
    public void Cancel() { }
    public Task ClearHistoryAsync(CancellationToken cancellationToken = default) { _history.Clear(); return Task.CompletedTask; }
}

static class WpfHarnessHelpers
{
    public static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        int childCount = VisualTreeHelper.GetChildrenCount(parent);
        for (int index = 0; index < childCount; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match)
                yield return match;
            foreach (T descendant in FindVisualChildren<T>(child))
                yield return descendant;
        }
    }

    public static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject => FindVisualChildren<T>(parent).FirstOrDefault();
}

sealed class HeadlessAnalyticsApp : RouterPilot.App
{
    protected override void OnStartup(StartupEventArgs e) { }
}

sealed class HarnessActiveRouterContext : IActiveRouterContext
{
    private RouterProfile _profile;

    public HarnessActiveRouterContext(string profileId, long version)
    {
        _profile = new RouterProfile { Id = profileId };
        Version = version;
    }

    public RouterProfile CurrentProfile => _profile;
    public string CurrentProfileId => _profile.Id;
    public bool TryGetCurrentProfileId(out string profileId)
    {
        profileId = _profile.Id;
        return !string.IsNullOrWhiteSpace(profileId);
    }
    public long Version { get; private set; }
    public void InvalidateSession() => Version++;

    public void Switch(string profileId)
    {
        _profile = new RouterProfile { Id = profileId };
        Version++;
    }
}

static class NativeMessageBox
{
    public const uint WmCommand = 0x0111;
    public const int IdYes = 6;
    public const int IdNo = 7;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern nint FindWindow(string? className, string? windowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);
}

sealed class NoOpWifiMutationTransport : IWifiNetworkMutationTransport
{
    public Task<WifiNetworkCurrentState?> ReadAsync(string interfaceName, string profileId, long contextVersion,
        CancellationToken cancellationToken) => Task.FromResult<WifiNetworkCurrentState?>(null);

    public Task<int> SendAsync(WifiSetConfigPayload payload, CancellationToken cancellationToken) =>
        Task.FromException<int>(new InvalidOperationException("Synthetic presentation fixture does not dispatch router mutations."));

    public void InvalidateConnection() { }
}

sealed class NoOpRouterSwitchCoordinator : IRouterSwitchCoordinator
{
    public bool IsSwitching => false;
    public event EventHandler<RouterProfile>? Switched { add { } remove { } }
    public Task<bool> SwitchAsync(string profileId, CancellationToken cancellationToken = default) => Task.FromResult(false);
    public Task ReconnectActiveAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task<IDisposable> AcquireOperationLeaseAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IDisposable>(new NoOpLease());

    private sealed class NoOpLease : IDisposable { public void Dispose() { } }
}
