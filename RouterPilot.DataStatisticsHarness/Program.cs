using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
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
ApplicationTrafficTableSummary appSummary = DataStatisticsViewModel.SummarizeApplications(policyRows);
Require(appSummary is { Detected: 3, Allowed: 1, Blocked: 1, Unknown: 1 },
    "Application traffic summary counts unknown policy separately without assuming Allowed.");
ApplicationTrafficRow allowedApplication = policyRows.Single(row => row.ApplicationName == "allowed_app");
ApplicationTrafficRow blockedApplication = policyRows.Single(row => row.ApplicationName == "blocked_app");
ApplicationTrafficRow unknownApplication = policyRows.Single(row => row.ApplicationName == "unknown_app");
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
Require(DataStatisticsViewModel.MatchesApplicationFilter(unknownApplication, "Allowed") &&
        DataStatisticsViewModel.MatchesApplicationFilter(unknownApplication, "Blocked"),
    "Rows awaiting state retrieval remain visible long enough for a selected filter to resolve their state.");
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
await RunBoundedApplicationStateReadFixturesAsync();
RunViewModelPresentationFixtures();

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
    context.Switch("router-cache-new");
    await service.ReadApplicationProtectionStateAsync("cache-id", "cached-app");
    Require(factory.OpenCount == 2 && client.ReadCount == 2,
        "Cached application policy does not cross a router-context change.");
    DataStatisticsContextStamp staleContext = new("router-cache", 5);
    ApplicationProtectionStateReadResult staleRead = await service.ReadApplicationProtectionStateAsync(
        "cache-id", "cached-app", expectedContext: staleContext);
    ApplicationProtectionMutationResult staleMutation = await service.SetApplicationContentProtectionAsync(
        "cache-id", "cached-app", false, true, expectedContext: staleContext);
    Require(staleRead.Availability == ApplicationProtectionStateAvailability.Unavailable &&
            staleMutation.Availability == ApplicationProtectionMutationAvailability.ContextChanged &&
            factory.OpenCount == 2 && client.DispatchCount == 0,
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
        analyticsCodeBehind.Contains("await _dataStatistics.EnsureLoadedAsync()", StringComparison.Ordinal),
        "Analytics presents Data Statistics in its dedicated tab and activates its idempotent lazy load");
    Require(!analyticsView.Contains("OpenDnsActivity_Click", StringComparison.Ordinal) &&
        !analyticsView.Contains("OpenDataStatistics_Click", StringComparison.Ordinal),
        "Analytics does not retain obsolete duplicate activity or statistics shortcut handlers");
    Require(analyticsView.Contains("LoadingRow=\"AllApplications_LoadingRow\"", StringComparison.Ordinal) &&
        analyticsView.Contains("Loaded=\"TopApplicationRow_Loaded\"", StringComparison.Ordinal) &&
        analyticsView.Contains("IsBlockedApplicationFilterSelected", StringComparison.Ordinal) &&
        analyticsCodeBehind.Contains("ApplicationFilter_Checked", StringComparison.Ordinal),
        "The virtualized All Applications table, Top Apps, and theme-aware segmented filter use the tested state-loading and selection handlers.");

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
    public bool FailWrite { get; init; }
    public bool BlockFirstRead { get; init; }
    public TimeSpan ReadDelay { get; init; }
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
