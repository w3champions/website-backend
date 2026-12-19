using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using NUnit.Framework;
using NUnit.Framework.Legacy;
using W3ChampionsStatisticService.NetworkDiagnostics;
using W3ChampionsStatisticService.NetworkDiagnostics.Results;
using W3ChampionsStatisticService.NetworkDiagnostics.Runs;
using W3ChampionsStatisticService.NetworkDiagnostics.Submission;

namespace WC3ChampionsStatisticService.Tests.NetworkDiagnostics;

[TestFixture]
public class MeasurementDetailMapperTests
{
    private static readonly DateTime Now = new(2026, 10, 12, 12, 0, 0, DateTimeKind.Utc);

    private static BuiltResult Built(string json = SubmissionFixtures.FullJson) => ResultBuilder.Build(
        SubmissionFixtures.Parse(json),
        new NetworkDiagnosticAssignment { Id = SubmissionFixtures.MeasurementId, RunId = "run-1", BattleTag = "Name#1234" },
        Now, "81.2.69.160", new Dictionary<string, ClientGeo> { ["81.2.69.160"] = new() { Country = "GB" } });

    private static readonly List<NetworkDiagnosticIpInfo> IpInfo =
        [new() { RunId = "run-1", Ip = "1.2.3.4", Asn = 13335, AsnOrg = "Cloudflare", Country = "US", City = "Ashburn", Lat = 39.0, Lon = -77.5, GeoDbBuild = "2026-10-07" }];

    private static string Json(object o) => JsonSerializer.Serialize(o, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    [Test]
    public void Summary_HasTheC6Fields()
    {
        var s = MeasurementDetailMapper.Summary(Built().Measurement);

        ClassicAssert.AreEqual(SubmissionFixtures.MeasurementId, s.MeasurementId);
        ClassicAssert.AreEqual("run-1", s.RunId);
        ClassicAssert.AreEqual("Name#1234", s.BattleTag);
        ClassicAssert.AreEqual(Now, s.SubmittedAt);
        ClassicAssert.AreEqual("81.2.69.160", s.ClientIp);
        ClassicAssert.AreEqual("GB", s.ClientGeo.Country);
        ClassicAssert.AreEqual("windows", s.Os);
        ClassicAssert.AreEqual("ethernet", s.PrimaryAdapterType);
        ClassicAssert.IsTrue(s.VpnSuspected);
        ClassicAssert.AreEqual(1, s.TargetCount);
        ClassicAssert.AreEqual(1, s.Restarts);
    }

    [Test]
    public void Summary_UnknownVpn_IsNullInTheJson_NotFalse()
    {
        var m = Built().Measurement with { VpnSuspected = null };

        using var doc = JsonDocument.Parse(Json(MeasurementDetailMapper.Summary(m)));

        ClassicAssert.IsNull(MeasurementDetailMapper.Summary(m).VpnSuspected);
        ClassicAssert.AreEqual(JsonValueKind.Null, doc.RootElement.GetProperty("vpnSuspected").ValueKind);
    }

    [Test]
    public void Detail_UnknownVpn_IsNullInTheJson()
    {
        var built = Built();

        using var doc = JsonDocument.Parse(Json(MeasurementDetailMapper.Detail(built.Measurement with { VpnSuspected = null }, built.RawSeries, IpInfo, includeRaw: false)));

        ClassicAssert.AreEqual(JsonValueKind.Null, doc.RootElement.GetProperty("vpnSuspected").ValueKind);
    }

    [Test]
    public void Detail_ProbeAndHopWithoutStats_SerializeStatsNull()
    {
        var m = Built().Measurement;
        var probe = m.Targets[0].Paths[0].Probes[0] with { Stats = null, Hops = [new MeasuredHop { Ttl = 1, Ip = "10.0.0.1", Stats = null }] };
        m = m with { Targets = [m.Targets[0] with { Paths = [m.Targets[0].Paths[0] with { Probes = [probe] }] }] };

        using var doc = JsonDocument.Parse(Json(MeasurementDetailMapper.Detail(m, null, IpInfo, includeRaw: false)));

        var jsonProbe = doc.RootElement.GetProperty("targets")[0].GetProperty("paths")[0].GetProperty("probes")[0];
        ClassicAssert.AreEqual(JsonValueKind.Null, jsonProbe.GetProperty("stats").ValueKind);
        ClassicAssert.AreEqual(JsonValueKind.Null, jsonProbe.GetProperty("hops")[0].GetProperty("stats").ValueKind);
    }

    // Documents stored before the "no samples, no stats" rule hold a zero-filled stats object: serve them as null too.
    [Test]
    public void Detail_StoredZeroSentStats_AreServedAsNull_ForProbeAndHop()
    {
        var m = Built().Measurement;
        var zero = new StatsDto();
        var probe = m.Targets[0].Paths[0].Probes[0] with { Stats = zero, Hops = [new MeasuredHop { Ttl = 1, Ip = "10.0.0.1", Stats = zero }, new MeasuredHop { Ttl = 2, Ip = "1.2.3.4", Stats = new StatsDto { Sent = 2, Received = 0, LossPct = 100 } }] };
        m = m with { Targets = [m.Targets[0] with { Paths = [m.Targets[0].Paths[0] with { Probes = [probe] }] }] };

        var served = MeasurementDetailMapper.Detail(m, null, IpInfo, includeRaw: false).Targets[0].Paths[0].Probes[0];

        ClassicAssert.IsNull(served.Stats);
        ClassicAssert.IsNull(served.Hops[0].Stats);
        ClassicAssert.AreEqual(100.0, served.Hops[1].Stats.LossPct, "a hop that sent and lost everything keeps its stats");
    }

    // C6: exactly these keys, camelCase.
    [Test]
    public void Summary_SerializesTheC6Keys()
    {
        using var doc = JsonDocument.Parse(Json(MeasurementDetailMapper.Summary(Built().Measurement)));

        ClassicAssert.AreEqual(
            new[] { "measurementId", "runId", "battleTag", "submittedAt", "clientIp", "clientGeo", "os", "primaryAdapterType", "vpnSuspected", "targetCount", "restarts" },
            doc.RootElement.EnumerateObject().Select(p => p.Name).ToArray());
        ClassicAssert.AreEqual("2026-10-12T12:00:00Z", doc.RootElement.GetProperty("submittedAt").GetString());
    }

    // The launcher's unsigned 32-bit restart counter is stored as long (P10) and must not be narrowed on the way out.
    [Test]
    public void Summary_RestartsAboveIntMaxValue_AreKept() =>
        ClassicAssert.AreEqual(4294967295L, MeasurementDetailMapper.Summary(Built(SubmissionFixtures.LauncherProducedJson).Measurement).Restarts);

    [Test]
    public void Detail_WithoutRaw_OmitsSamples_AndMapsIpInfo()
    {
        var built = Built();

        var d = MeasurementDetailMapper.Detail(built.Measurement, built.RawSeries, IpInfo, includeRaw: false);
        var json = Json(d);

        var info = d.IpInfo["1.2.3.4"];
        ClassicAssert.AreEqual(13335, info.Asn);
        ClassicAssert.AreEqual(("Cloudflare", "US", "Ashburn", "2026-10-07"), (info.AsnOrg, info.Country, info.City, info.GeoDbBuild));
        ClassicAssert.AreEqual(39.0, info.Lat);
        ClassicAssert.AreEqual(-77.5, info.Lon);
        ClassicAssert.AreEqual("1.6.20", d.LauncherVersion);
        ClassicAssert.AreEqual("Windows 11 Pro", d.OsInfo.Name);
        ClassicAssert.AreEqual("windows", d.Os);
        ClassicAssert.AreEqual("192.168.1.1", d.DefaultGateway);
        ClassicAssert.AreEqual(6000, d.Pacing.MtrRoundMs);
        ClassicAssert.AreEqual(2000, d.Pacing.IcmpSendGapUs);
        ClassicAssert.AreEqual("AMD Ryzen 7", d.System.Cpu.Model);
        ClassicAssert.AreEqual(new DateTime(2026, 10, 12, 10, 0, 0, DateTimeKind.Utc), d.AttemptStartedAt);
        ClassicAssert.AreEqual(new DateTime(2026, 10, 12, 10, 0, 15, DateTimeKind.Utc), d.WindowStartedAt);
        ClassicAssert.IsNotNull(d.WindowEndedAt);
        // P3: floSnapshot[].samples is a C5 count and always there; the "no samples key" rule is about the targets.
        ClassicAssert.AreEqual(256, d.FloSnapshot.Single().Samples);
        StringAssert.Contains("\"samples\":256", json);
        StringAssert.DoesNotContain("\"samples\"", Json(d.Targets));
        StringAssert.DoesNotContain("\"rawExpired\"", json);
        StringAssert.Contains("\"p50Ms\":15", json);
    }

    [Test]
    public void Detail_Targets_KeepTheStoredStructure()
    {
        var built = Built();

        var d = MeasurementDetailMapper.Detail(built.Measurement, built.RawSeries, IpInfo, includeRaw: false);

        var target = d.Targets.Single();
        ClassicAssert.AreEqual(("flo:12", "US East 4"), (target.TargetKey, target.Label));
        var path = target.Paths.Single();
        ClassicAssert.AreEqual(("direct", (string)null, "1.2.3.4:3554"), (path.Path, path.RouteLabel, path.Endpoints.Tcp));
        ClassicAssert.AreEqual(new[] { "IcmpMtr", "TcpPing", "TcpMtr", "FloUdpPing" }, path.Probes.Select(p => p.Method).ToArray());
        ClassicAssert.AreEqual(("unsupported", "os_requires_admin"), (path.Probes[2].Outcome, path.Probes[2].Reason));
        var mtr = path.Probes[0];
        ClassicAssert.AreEqual(15.0, mtr.Stats.P50Ms);
        ClassicAssert.AreEqual(new[] { 1, 2, 3 }, mtr.Hops.Select(h => h.Ttl).ToArray());
        ClassicAssert.AreEqual("1.128.0.1", mtr.Hops[1].Ip);
        ClassicAssert.AreEqual(50.0, mtr.Hops[0].Stats.LossPct);
        ClassicAssert.IsEmpty(path.Probes[1].Hops);
    }

    [Test]
    public void Detail_JsonKeys_AreTheC6CamelCaseNames()
    {
        var built = Built();

        using var doc = JsonDocument.Parse(Json(MeasurementDetailMapper.Detail(built.Measurement, built.RawSeries, IpInfo, includeRaw: true)));
        var root = doc.RootElement;

        ClassicAssert.AreEqual(
            new[]
            {
                "measurementId", "runId", "battleTag", "submittedAt", "clientIp", "clientGeo", "os", "primaryAdapterType", "vpnSuspected",
                "targetCount", "restarts", "osInfo", "launcherVersion", "attemptStartedAt", "windowStartedAt", "windowEndedAt", "pacing",
                "system", "floSnapshot", "defaultGateway", "ipInfo", "targets",
            },
            root.EnumerateObject().Select(p => p.Name).ToArray());
        CollectionAssert.AreEquivalent(new[] { "asn", "asnOrg", "country", "city", "lat", "lon", "geoDbBuild" },
            root.GetProperty("ipInfo").GetProperty("1.2.3.4").EnumerateObject().Select(p => p.Name).ToArray());
        // The C5 leaf records are written camelCase too.
        ClassicAssert.AreEqual(6000, root.GetProperty("pacing").GetProperty("mtrRoundMs").GetInt64());
        ClassicAssert.AreEqual(2000, root.GetProperty("pacing").GetProperty("icmpSendGapUs").GetInt64());
        ClassicAssert.AreEqual("US East 4", root.GetProperty("floSnapshot")[0].GetProperty("nodeName").GetString());
        ClassicAssert.AreEqual(12.5, root.GetProperty("system").GetProperty("cpu").GetProperty("usagePct").GetDouble());
        var probe = root.GetProperty("targets")[0].GetProperty("paths")[0].GetProperty("probes")[0];
        ClassicAssert.AreEqual(new[] { "method", "outcome", "reason", "stats", "hops" }, probe.EnumerateObject().Select(p => p.Name).ToArray());
        ClassicAssert.AreEqual(new[] { "ttl", "ip", "stats", "samples" }, probe.GetProperty("hops")[0].EnumerateObject().Select(p => p.Name).ToArray());
        ClassicAssert.AreEqual("[[0,1.234],[6000,null]]", probe.GetProperty("hops")[0].GetProperty("samples").GetRawText());
    }

    [Test]
    public void Detail_WithRaw_RestoresSamplesInMilliseconds()
    {
        var built = Built();

        var d = MeasurementDetailMapper.Detail(built.Measurement, built.RawSeries, IpInfo, includeRaw: true);

        var probes = d.Targets[0].Paths[0].Probes;
        ClassicAssert.AreEqual(new double?[] { 0, 15.0 }, probes[0].Hops[2].Samples[0]);
        ClassicAssert.AreEqual(new double?[] { 6000, 17.0 }, probes[0].Hops[2].Samples[1]);
        ClassicAssert.AreEqual(new double?[] { 1000, null }, probes[1].Samples[1]);
        ClassicAssert.AreEqual(15.234, probes[1].Samples[0][1]);
        ClassicAssert.IsNull(probes[0].Samples, "an MTR probe has its series on the hops");
        ClassicAssert.IsNull(probes[2].Samples, "an unsupported probe has no series");
        ClassicAssert.IsNull(probes[3].Samples, "a probe submitted without samples has no series");
        ClassicAssert.IsNull(d.RawExpired);
    }

    // A4: with raw=true every MTR/traceroute hop carries its own [[offsetMs, rttMs|null]] series.
    [Test]
    public void Detail_WithRaw_EveryHopCarriesItsOwnSeries()
    {
        var built = Built();

        var d = MeasurementDetailMapper.Detail(built.Measurement, built.RawSeries, IpInfo, includeRaw: true);

        var hops = d.Targets[0].Paths[0].Probes[0].Hops;
        var entries = built.RawSeries.Series.Where(e => e.ProbeIndex == 0).ToList();
        ClassicAssert.AreEqual(3, entries.Count);
        foreach (var entry in entries)
        {
            var expected = RawSeriesCodec.Decode(entry.Data)
                .Select(x => new double?[] { x.OffsetMs, x.RttUs is { } us ? us / 1000.0 : null }).ToList();
            ClassicAssert.AreEqual(expected, hops[entry.HopIndex!.Value].Samples, $"hop {entry.HopIndex}");
        }
    }

    // Series are addressed by (target, path, probe, hop) index: a second target and a second path get their own.
    [Test]
    public void Detail_WithRaw_SeriesOfLaterTargetsAndPaths_AreNotMixedUp()
    {
        var built = Built(SubmissionFixtures.LauncherProducedJson);

        var d = MeasurementDetailMapper.Detail(built.Measurement, built.RawSeries, [], includeRaw: true);

        ClassicAssert.AreEqual(new double?[] { 0, 1.234 }, d.Targets[0].Paths[0].Probes[0].Hops[0].Samples[0]);
        ClassicAssert.IsNull(d.Targets[0].Paths[0].Probes[1].Samples, "empty samples were submitted, so nothing was stored");
        var udp = d.Targets[1].Paths[0].Probes[1];
        ClassicAssert.AreEqual(new double?[] { 0, 15.234 }, udp.Samples[0]);
        ClassicAssert.AreEqual(new double?[] { 4294967295, 4294967.294 }, udp.Samples[1]);
        ClassicAssert.IsEmpty(d.IpInfo);
    }

    // A4: a hop that was submitted without samples still carries the key while the raw data exists.
    [Test]
    public void Detail_WithRaw_HopWithoutStoredSeries_HasAnEmptySeries()
    {
        var built = Built();
        var withoutHop1 = built.RawSeries with { Series = built.RawSeries.Series.Where(e => !(e.ProbeIndex == 0 && e.HopIndex == 1)).ToList() };

        var d = MeasurementDetailMapper.Detail(built.Measurement, withoutHop1, IpInfo, includeRaw: true);

        var hops = d.Targets[0].Paths[0].Probes[0].Hops;
        ClassicAssert.IsEmpty(hops[1].Samples);
        ClassicAssert.AreEqual(2, hops[0].Samples.Count);
        ClassicAssert.IsNull(d.RawExpired);
    }

    [Test]
    public void Detail_WithRaw_AfterRawExpired_FlagsIt()
    {
        var d = MeasurementDetailMapper.Detail(Built().Measurement, raw: null, IpInfo, includeRaw: true);

        ClassicAssert.AreEqual(true, d.RawExpired);
        ClassicAssert.IsTrue(d.Targets[0].Paths[0].Probes.All(p => p.Samples == null && p.Hops.All(h => h.Samples == null)));
        StringAssert.DoesNotContain("\"samples\"", Json(d.Targets), "A4: expired samples are omitted, never null");
        StringAssert.Contains("\"rawExpired\":true", Json(d));
    }

    // raw=false never looks at the raw series, so it cannot claim that they expired.
    [Test]
    public void Detail_WithoutRaw_NeverReportsRawExpired() =>
        ClassicAssert.IsNull(MeasurementDetailMapper.Detail(Built().Measurement, raw: null, IpInfo, includeRaw: false).RawExpired);

    [Test]
    public void IpsOf_IsTheClientAndEveryHopIp_OnceEach()
    {
        var ips = MeasurementDetailMapper.IpsOf(Built().Measurement);

        ClassicAssert.AreEqual(new[] { "81.2.69.160", "192.168.1.1", "1.128.0.1", "1.2.3.4" }, ips.ToArray());
    }

    [Test]
    public void IpsOf_SkipsMissingClientAndHopIps()
    {
        var m = new NetworkDiagnosticMeasurement
        {
            Targets = [new MeasuredTarget { Paths = [new MeasuredPath { Probes = [new MeasuredProbe { Hops = [new MeasuredHop { Ttl = 1 }, new MeasuredHop { Ttl = 2, Ip = "9.9.9.9" }, new MeasuredHop { Ttl = 3, Ip = "9.9.9.9" }] }] }] }],
        };

        ClassicAssert.AreEqual(new[] { "9.9.9.9" }, MeasurementDetailMapper.IpsOf(m).ToArray());
    }

    // Documents stored before icmp_send_gap_us existed have no such element; they read back as null.
    [Test]
    public void Pacing_StoredWithoutIcmpSendGapUs_ReadsBackAsNull_AndIsReturnedAsNull()
    {
        var stored = new NetDiagPacing { MtrRoundMs = 6000, IcmpSendGapUs = 2000 }.ToBsonDocument();
        stored.Remove(stored.Names.Single(n => n.Equals("IcmpSendGapUs", StringComparison.OrdinalIgnoreCase)));
        var pacing = BsonSerializer.Deserialize<NetDiagPacing>(stored);
        var m = new NetworkDiagnosticMeasurement { Id = "m1", RunId = "run-1", BattleTag = "Name#1234", SubmittedAt = Now, Pacing = pacing };

        var d = MeasurementDetailMapper.Detail(m, raw: null, [], includeRaw: false);

        ClassicAssert.AreEqual(6000, d.Pacing.MtrRoundMs);
        ClassicAssert.IsNull(d.Pacing.IcmpSendGapUs);
        using var doc = JsonDocument.Parse(Json(d));
        ClassicAssert.AreEqual(JsonValueKind.Null, doc.RootElement.GetProperty("pacing").GetProperty("icmpSendGapUs").ValueKind);
    }

    // Documents read back from Mongo can lack whole sub-documents (A12: every optional part may be absent).
    [Test]
    public void Detail_MeasurementWithoutOptionalParts_Maps()
    {
        var m = new NetworkDiagnosticMeasurement { Id = "m1", RunId = "run-1", BattleTag = "Name#1234", SubmittedAt = Now, Targets = null, FloSnapshot = null };

        var d = MeasurementDetailMapper.Detail(m, raw: null, [], includeRaw: false);

        ClassicAssert.IsEmpty(d.Targets);
        ClassicAssert.IsEmpty(d.FloSnapshot);
        ClassicAssert.IsNull(d.ClientGeo);
        ClassicAssert.IsNull(d.OsInfo);
        ClassicAssert.IsEmpty(MeasurementDetailMapper.IpsOf(m));
    }
}
