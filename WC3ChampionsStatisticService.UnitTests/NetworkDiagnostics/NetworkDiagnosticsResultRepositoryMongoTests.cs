using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Mongo2Go;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Events;
using NUnit.Framework;
using NUnit.Framework.Legacy;
using W3ChampionsStatisticService.NetworkDiagnostics;
using W3ChampionsStatisticService.NetworkDiagnostics.Persistence;
using W3ChampionsStatisticService.NetworkDiagnostics.Results;
using W3ChampionsStatisticService.NetworkDiagnostics.Runs;
using W3ChampionsStatisticService.NetworkDiagnostics.Submission;

namespace WC3ChampionsStatisticService.Tests.NetworkDiagnostics;

[TestFixture]
public class NetworkDiagnosticsResultRepositoryMongoTests
{
    private static readonly DateTime Now = new(2026, 10, 12, 12, 0, 0, DateTimeKind.Utc);
    private MongoDbRunner _runner;
    private MongoClient _client;
    private NetworkDiagnosticsResultRepository _repo;
    private ConcurrentQueue<BsonDocument> _commands;

    [SetUp]
    public async Task SetUp()
    {
        _runner = MongoDbRunner.Start();
        _commands = new ConcurrentQueue<BsonDocument>();
        var settings = MongoClientSettings.FromConnectionString(_runner.ConnectionString);
        // Every command as it goes to the server: what the options of a query really carry.
        settings.ClusterConfigurator = cluster => cluster.Subscribe<CommandStartedEvent>(e => _commands.Enqueue(e.Command.ToBsonDocument().DeepClone().AsBsonDocument));
        _client = new MongoClient(settings);
        _repo = new NetworkDiagnosticsResultRepository(_client);
        await _repo.EnsureIndexesAsync();
    }

    [TearDown]
    public void TearDown() => _runner.Dispose();

    private static BuiltResult Built() => ResultBuilder.Build(
        SubmissionFixtures.Parse(SubmissionFixtures.FullJson),
        new NetworkDiagnosticAssignment { Id = SubmissionFixtures.MeasurementId, RunId = "run-1", BattleTag = "Name#1234" },
        Now, "81.2.69.160",
        new Dictionary<string, ClientGeo> { ["81.2.69.160"] = new() { Country = "GB", Asn = 20712 } });

    [TestCase(NetDiagConstants.MeasurementsCollection)]
    [TestCase(NetDiagConstants.RawSeriesCollection)]
    [TestCase(NetDiagConstants.IpInfoCollection)]
    [TestCase(NetDiagConstants.ObservationsCollection)]
    public async Task EnsureIndexes_EveryCollectionHasAZeroSecondTtl(string collection)
    {
        var indexes = await (await _client.GetDatabase("W3Champions-Statistic-Service")
            .GetCollection<BsonDocument>(collection).Indexes.ListAsync()).ToListAsync();

        ClassicAssert.IsTrue(indexes.Any(i => i["key"].AsBsonDocument.Contains("ExpiresAt") && i.GetValue("expireAfterSeconds", -1).ToInt64() == 0));
    }

    // Spec section 4.6 (P14): the observation lookup by target, path and method over time.
    [Test]
    public async Task EnsureIndexes_ObservationsHaveTheTargetPathMethodTimeIndex()
    {
        var indexes = await (await _client.GetDatabase("W3Champions-Statistic-Service")
            .GetCollection<BsonDocument>(NetDiagConstants.ObservationsCollection).Indexes.ListAsync()).ToListAsync();

        ClassicAssert.IsTrue(indexes.Any(i => i["key"].AsBsonDocument.Names.SequenceEqual(["TargetKey", "Path", "Method", "SubmittedAt"])));
    }

    [Test]
    public async Task InsertResult_RoundTripsMeasurementRawAndObservations()
    {
        var built = Built();
        await _repo.InsertResultAsync(built);

        var m = await _repo.GetMeasurementAsync(SubmissionFixtures.MeasurementId);
        ClassicAssert.AreEqual(15.0, m.Targets[0].Paths[0].Probes[0].Stats.P50Ms);
        ClassicAssert.AreEqual("Kaspersky", m.System.Antivirus.ThirdParty.Single());
        ClassicAssert.AreEqual(4, (await _repo.GetRawSeriesAsync(SubmissionFixtures.MeasurementId)).Series.Count);
        var observations = await _client.GetDatabase("W3Champions-Statistic-Service")
            .GetCollection<NetworkDiagnosticObservation>(NetDiagConstants.ObservationsCollection)
            .CountDocumentsAsync(o => o.MeasurementId == SubmissionFixtures.MeasurementId);
        ClassicAssert.AreEqual(built.Observations.Count, observations);
        ClassicAssert.AreEqual(4, observations);
        var geo = await _repo.ClientGeoByMeasurementAsync([SubmissionFixtures.MeasurementId, "missing"]);
        ClassicAssert.AreEqual("GB", geo[SubmissionFixtures.MeasurementId].Country);
        ClassicAssert.IsFalse(geo.ContainsKey("missing"));
    }

    [Test]
    public async Task UpsertIpInfo_KeepsTheFirstRowPerRunAndIp()
    {
        var first = ResultBuilder.IpInfoRows("run-1", new Dictionary<string, ClientGeo> { ["1.2.3.4"] = new() { Asn = 1, GeoDbBuild = "old" } }, Now);
        var second = ResultBuilder.IpInfoRows("run-1", new Dictionary<string, ClientGeo> { ["1.2.3.4"] = new() { Asn = 2, GeoDbBuild = "new" }, ["5.6.7.8"] = new() { Asn = 3 } }, Now.AddHours(1));

        await _repo.UpsertIpInfoAsync(first);
        await _repo.UpsertIpInfoAsync(second);

        var rows = await _repo.IpInfoAsync("run-1", ["1.2.3.4", "5.6.7.8"]);
        ClassicAssert.AreEqual(2, rows.Count);
        var kept = rows.Single(r => r.Ip == "1.2.3.4");
        ClassicAssert.AreEqual(1, kept.Asn);
        ClassicAssert.AreEqual(Now, kept.FirstSeenAt);
        ClassicAssert.IsEmpty(await _repo.IpInfoAsync("run-2", ["1.2.3.4"]));
    }

    /// <summary>The commands sent on the named collection since the last call, oldest first.</summary>
    private List<BsonDocument> CommandsOn(string collection)
    {
        var sent = new List<BsonDocument>();
        while (_commands.TryDequeue(out var command))
        {
            if (command.ElementCount > 0 && command.GetElement(0).Value == collection) sent.Add(command);
        }
        return sent;
    }

    private static readonly long MaxTimeMs = (long)NetDiagConstants.AdminQueryMaxTime.TotalMilliseconds;

    private static void AssertEveryCommandCarriesTheTimeLimit(List<BsonDocument> commands, params string[] expectedCommandNames)
    {
        ClassicAssert.AreEqual(expectedCommandNames, commands.Select(c => c.GetElement(0).Name).ToArray());
        foreach (var command in commands)
        {
            ClassicAssert.AreEqual(MaxTimeMs, command.GetValue("maxTimeMS", -1).ToInt64(), command.GetElement(0).Name);
        }
    }

    // Ruling a: 15 s, on every admin read. Limits bound what a query returns; only this bounds what it examines.
    [Test]
    public async Task EveryAdminRead_CarriesTheServerSideTimeLimit()
    {
        ClassicAssert.AreEqual(15_000, MaxTimeMs);
        await _repo.InsertResultAsync(Built());
        var filtered = NetDiagFilters.Measurements(new NetDiagQuery { Os = "windows" }, null);
        var everything = NetDiagFilters.Measurements(new NetDiagQuery(), null);
        var observations = NetDiagFilters.Observations(new NetDiagQuery { Method = "TcpPing" });
        CommandsOn(NetDiagConstants.MeasurementsCollection);

        await _repo.ListMeasurementsAsync(filtered, 0, 25);
        AssertEveryCommandCarriesTheTimeLimit(CommandsOn(NetDiagConstants.MeasurementsCollection), "aggregate", "find");

        await _repo.ListMeasurementsAsync(everything, 0, 25);
        AssertEveryCommandCarriesTheTimeLimit(CommandsOn(NetDiagConstants.MeasurementsCollection), "count", "find");

        await _repo.MeasurementIdsAsync(observations, 100);
        AssertEveryCommandCarriesTheTimeLimit(CommandsOn(NetDiagConstants.ObservationsCollection), "aggregate");

        await _repo.GetMeasurementAsync(SubmissionFixtures.MeasurementId);
        await _repo.ClientGeoByMeasurementAsync([SubmissionFixtures.MeasurementId]);
        AssertEveryCommandCarriesTheTimeLimit(CommandsOn(NetDiagConstants.MeasurementsCollection), "find", "find");

        await _repo.GetRawSeriesAsync(SubmissionFixtures.MeasurementId);
        AssertEveryCommandCarriesTheTimeLimit(CommandsOn(NetDiagConstants.RawSeriesCollection), "find");

        await _repo.IpInfoAsync("run-1", ["1.2.3.4"]);
        AssertEveryCommandCarriesTheTimeLimit(CommandsOn(NetDiagConstants.IpInfoCollection), "find");
    }

    // Ruling e: the unfiltered list (the default view) reads the total from the collection's metadata.
    [Test]
    public async Task ListMeasurements_EmptyFilter_TakesTheTotalFromTheCollectionEstimate()
    {
        await InsertMeasurements(Measurement("m0", 0), Measurement("m1", 1), Measurement("m2", 2));
        CommandsOn(NetDiagConstants.MeasurementsCollection);

        var (items, total) = await _repo.ListMeasurementsAsync(NetDiagFilters.Measurements(new NetDiagQuery(), null), 0, 2);

        ClassicAssert.AreEqual(3, total);
        ClassicAssert.AreEqual(2, items.Count);
        var count = CommandsOn(NetDiagConstants.MeasurementsCollection).First();
        ClassicAssert.AreEqual("count", count.GetElement(0).Name);
        ClassicAssert.IsFalse(count.Contains("query"), "an estimate, not a filtered count");
    }

    // Ruling e: a filtered total is counted, but only up to the cap, so no count reads the whole collection.
    [Test]
    public async Task ListMeasurements_Filtered_CountsTheMatches_UpToTheCap()
    {
        await InsertMeasurements(Measurement("m0", 0), Measurement("m1", 1, country: "GB"), Measurement("m2", 2));
        CommandsOn(NetDiagConstants.MeasurementsCollection);

        var (items, total) = await _repo.ListMeasurementsAsync(NetDiagFilters.Measurements(new NetDiagQuery { Country = "DE" }, null), 0, 1);

        ClassicAssert.AreEqual(2, total);
        ClassicAssert.AreEqual("m2", items.Single().Id);
        var count = CommandsOn(NetDiagConstants.MeasurementsCollection).First();
        ClassicAssert.AreEqual("aggregate", count.GetElement(0).Name);
        var stages = count["pipeline"].AsBsonArray.Select(stage => stage.AsBsonDocument).ToList();
        ClassicAssert.AreEqual(new BsonDocument("ClientGeo.Country", "DE"), stages[0]["$match"]);
        ClassicAssert.AreEqual(100_000, stages.Single(stage => stage.Contains("$limit"))["$limit"].ToInt64());
        ClassicAssert.AreEqual(100_000, NetDiagConstants.MaxCountedMeasurements);
        ClassicAssert.Less(stages.FindIndex(stage => stage.Contains("$limit")), stages.FindIndex(stage => stage.Contains("$group")), "the cap applies before counting");
    }

    // Ruling d: the targetIp filter has its own index, newest first.
    [Test]
    public async Task EnsureIndexes_ObservationsHaveTheTargetIpTimeIndex()
    {
        var indexes = await (await Collection<BsonDocument>(NetDiagConstants.ObservationsCollection).Indexes.ListAsync()).ToListAsync();

        ClassicAssert.IsTrue(indexes.Any(i => i["key"].AsBsonDocument == new BsonDocument { { "TargetIp", 1 }, { "SubmittedAt", -1 } }));
    }

    // Observation pages are sorted by _id; this serves the common "rows of these runs" export without a sort.
    [Test]
    public async Task EnsureIndexes_ObservationsHaveTheRunIdIdIndex()
    {
        var indexes = await (await Collection<BsonDocument>(NetDiagConstants.ObservationsCollection).Indexes.ListAsync()).ToListAsync();

        ClassicAssert.IsTrue(indexes.Any(i => i["key"].AsBsonDocument == new BsonDocument { { "RunId", 1 }, { "_id", 1 } }));
    }

    // Ruling c against real documents: nodeId is answered through TargetKey and finds the same rows.
    [Test]
    public async Task MeasurementIds_NodeIdFilter_FindsTheFloTargetsObservations()
    {
        await _repo.InsertResultAsync(Built());

        var hit = await _repo.MeasurementIdsAsync(NetDiagFilters.Observations(new NetDiagQuery { NodeId = 12 }), 100);
        var miss = await _repo.MeasurementIdsAsync(NetDiagFilters.Observations(new NetDiagQuery { NodeId = 1 }), 100);

        ClassicAssert.AreEqual(new[] { SubmissionFixtures.MeasurementId }, hit.Ids.ToArray());
        ClassicAssert.IsEmpty(miss.Ids);
        var stored = await Collection<NetworkDiagnosticObservation>(NetDiagConstants.ObservationsCollection).Find(o => o.TargetKey == "flo:12").ToListAsync();
        ClassicAssert.IsTrue(stored.Count > 0 && stored.All(o => o.NodeId == 12));
    }

    private IMongoCollection<T> Collection<T>(string name) => _client.GetDatabase("W3Champions-Statistic-Service").GetCollection<T>(name);

    private Task InsertMeasurements(params NetworkDiagnosticMeasurement[] measurements) =>
        Collection<NetworkDiagnosticMeasurement>(NetDiagConstants.MeasurementsCollection).InsertManyAsync(measurements);

    private Task InsertObservations(params NetworkDiagnosticObservation[] observations) =>
        Collection<NetworkDiagnosticObservation>(NetDiagConstants.ObservationsCollection).InsertManyAsync(observations);

    private static NetworkDiagnosticMeasurement Measurement(string id, int hoursAfterNow, string country = "DE") => new()
    {
        Id = id,
        RunId = "run-1",
        BattleTag = "Name#1234",
        SubmittedAt = Now.AddHours(hoursAfterNow),
        ExpiresAt = Now.AddDays(365),
        ClientGeo = new ClientGeo { Country = country },
    };

    private static NetworkDiagnosticObservation Observation(string measurementId, int hoursAfterNow, string method = "TcpPing") => new()
    {
        Id = ObjectId.GenerateNewId(),
        MeasurementId = measurementId,
        RunId = "run-1",
        SubmittedAt = Now.AddHours(hoursAfterNow),
        ExpiresAt = Now.AddDays(365),
        TargetKey = "flo:12",
        Method = method,
    };

    // A5: zero-based page (skip page * pageSize), newest first, total over every match.
    [Test]
    public async Task ListMeasurements_NewestFirst_ZeroBasedPages_AndTheTotalOfAllMatches()
    {
        await InsertMeasurements(Measurement("m0", 0), Measurement("m1", 1), Measurement("m2", 2), Measurement("m3", 3), Measurement("m4", 4));
        var all = NetDiagFilters.Measurements(new NetDiagQuery(), null);

        var (first, total) = await _repo.ListMeasurementsAsync(all, 0, 2);
        var (second, _) = await _repo.ListMeasurementsAsync(all, 1, 2);
        var (third, _) = await _repo.ListMeasurementsAsync(all, 2, 2);
        var (beyond, totalBeyond) = await _repo.ListMeasurementsAsync(all, 3, 2);

        ClassicAssert.AreEqual(5, total);
        ClassicAssert.AreEqual(new[] { "m4", "m3" }, first.Select(m => m.Id).ToArray());
        ClassicAssert.AreEqual(new[] { "m2", "m1" }, second.Select(m => m.Id).ToArray());
        ClassicAssert.AreEqual(new[] { "m0" }, third.Select(m => m.Id).ToArray());
        ClassicAssert.IsEmpty(beyond);
        ClassicAssert.AreEqual(5, totalBeyond);
    }

    // A5 against real documents: from is inclusive, to is exclusive.
    [Test]
    public async Task ListMeasurements_TimeWindow_IncludesFrom_ExcludesTo()
    {
        await InsertMeasurements(Measurement("m0", 0), Measurement("m1", 1), Measurement("m2", 2), Measurement("m3", 3));
        var window = NetDiagFilters.Measurements(new NetDiagQuery { From = Now.AddHours(1), To = Now.AddHours(3) }, null);

        var (items, total) = await _repo.ListMeasurementsAsync(window, 0, 25);

        ClassicAssert.AreEqual(2, total);
        ClassicAssert.AreEqual(new[] { "m2", "m1" }, items.Select(m => m.Id).ToArray());
    }

    // The shared filter set against the documents a real submit writes: every field path exists as rendered.
    [Test]
    public async Task SharedFilters_MatchTheDocumentsOfARealResult()
    {
        await _repo.InsertResultAsync(Built());
        await InsertMeasurements(Measurement("other", 1, country: "GB"));
        await InsertObservations(Observation("other", 1, method: "IcmpMtr"));
        var query = new NetDiagQuery
        {
            BattleTag = "Name#1234",
            RunId = ["run-1", "run-9"],
            TargetKey = "flo:12",
            NodeId = 12,
            TargetIp = "1.2.3.4",
            Path = "direct",
            Method = "TcpPing",
            Country = "GB",
            Asn = 20712,
            Os = "windows",
            AdapterType = "ethernet",
            Vpn = true,
            From = Now,
            To = Now.AddSeconds(1),
        };

        var (ids, truncated) = await _repo.MeasurementIdsAsync(NetDiagFilters.Observations(query), 100);
        var (items, total) = await _repo.ListMeasurementsAsync(NetDiagFilters.Measurements(query, ids), 0, 25);

        ClassicAssert.AreEqual(new[] { SubmissionFixtures.MeasurementId }, ids.ToArray());
        ClassicAssert.IsFalse(truncated);
        ClassicAssert.AreEqual(1, total);
        ClassicAssert.AreEqual(SubmissionFixtures.MeasurementId, items.Single().Id);
        ClassicAssert.AreEqual(20712, items.Single().ClientGeo.Asn);

        // Each filter alone can also exclude the real result.
        foreach (var miss in new[]
                 {
                     query with { NodeId = 13 }, query with { Path = "proxied" }, query with { Method = "TcpTraceroute" },
                     query with { TargetIp = "9.9.9.9" }, query with { TargetKey = "flo:13" },
                 })
        {
            ClassicAssert.IsEmpty((await _repo.MeasurementIdsAsync(NetDiagFilters.Observations(miss), 100)).Ids, miss.ToString());
        }
        foreach (var miss in new[]
                 {
                     query with { Country = "DE" }, query with { Asn = 1 }, query with { Os = "macos" }, query with { AdapterType = "wifi" },
                     query with { Vpn = false }, query with { BattleTag = "Other#1" }, query with { RunId = ["run-9"] }, query with { To = Now },
                 })
        {
            ClassicAssert.AreEqual(0, (await _repo.ListMeasurementsAsync(NetDiagFilters.Measurements(miss, ids), 0, 25)).Total, miss.ToString());
        }
    }

    // P6: the lookup reads at most `limit` matching rows, newest first, and says when it read that many.
    [Test]
    public async Task MeasurementIds_ReadsOnlyTheNewestRowsUpToTheLimit_AndReportsReachingIt()
    {
        await InsertObservations(
            Observation("newest", 3), Observation("newest", 3),
            Observation("middle", 2),
            Observation("oldest", 1),
            Observation("other-method", 4, method: "IcmpMtr"));
        var filter = NetDiagFilters.Observations(new NetDiagQuery { Method = "TcpPing" });

        var all = await _repo.MeasurementIdsAsync(filter, 10);
        var three = await _repo.MeasurementIdsAsync(filter, 3);
        var two = await _repo.MeasurementIdsAsync(filter, 2);
        var exactly = await _repo.MeasurementIdsAsync(filter, 4);

        CollectionAssert.AreEquivalent(new[] { "newest", "middle", "oldest" }, all.Ids);
        ClassicAssert.IsFalse(all.Truncated);
        CollectionAssert.AreEquivalent(new[] { "newest", "middle" }, three.Ids);
        ClassicAssert.IsTrue(three.Truncated);
        CollectionAssert.AreEquivalent(new[] { "newest" }, two.Ids);
        ClassicAssert.IsTrue(two.Truncated);
        // Reading exactly `limit` rows cannot tell "all of them" from "more exist": it is reported as reached.
        CollectionAssert.AreEquivalent(new[] { "newest", "middle", "oldest" }, exactly.Ids);
        ClassicAssert.IsTrue(exactly.Truncated);
    }

    [Test]
    public async Task MeasurementIds_NoMatch_IsEmptyAndNotTruncated()
    {
        var (ids, truncated) = await _repo.MeasurementIdsAsync(NetDiagFilters.Observations(new NetDiagQuery { Method = "TcpPing" }), 10);

        ClassicAssert.IsEmpty(ids);
        ClassicAssert.IsFalse(truncated);
    }
}
