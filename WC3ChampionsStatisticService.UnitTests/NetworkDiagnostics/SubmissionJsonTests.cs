using System;
using System.Text.Json;
using NUnit.Framework;
using NUnit.Framework.Legacy;
using W3ChampionsStatisticService.NetworkDiagnostics.Submission;

namespace WC3ChampionsStatisticService.Tests.NetworkDiagnostics;

[TestFixture]
public class SubmissionJsonTests
{
    [Test]
    public void FullC5Payload_BindsEveryField()
    {
        var d = SubmissionFixtures.Parse(SubmissionFixtures.FullJson);

        // One assert per field (no tuples: nullable vs non-nullable tuple types never compare equal).
        ClassicAssert.AreEqual(SubmissionFixtures.MeasurementId, d.MeasurementId);
        ClassicAssert.AreEqual("1.6.20", d.LauncherVersion);
        ClassicAssert.AreEqual("windows", d.Os.Family);
        ClassicAssert.AreEqual("Windows 11 Pro", d.Os.Name);
        ClassicAssert.AreEqual("10.0.26200", d.Os.Version);
        ClassicAssert.AreEqual(new DateTime(2026, 10, 12, 10, 0, 0, DateTimeKind.Utc), d.AttemptStartedAt);
        ClassicAssert.AreEqual(new DateTime(2026, 10, 12, 10, 0, 15, DateTimeKind.Utc), d.WindowStartedAt);
        // 9 fraction digits (chrono AutoSi): .NET keeps 7.
        ClassicAssert.AreEqual(new DateTime(2026, 10, 12, 10, 1, 15, DateTimeKind.Utc).AddTicks(1234567), d.WindowEndedAt);
        ClassicAssert.AreEqual(DateTimeKind.Utc, d.WindowEndedAt.Value.Kind);
        ClassicAssert.AreEqual(1, d.Restarts);
        ClassicAssert.AreEqual("81.2.69.160", d.PublicIpv4);
        ClassicAssert.AreEqual("192.168.1.1", d.DefaultGateway);
        ClassicAssert.AreEqual(6000, d.Pacing.MtrRoundMs);
        ClassicAssert.AreEqual(1000, d.Pacing.PingIntervalMs);
        ClassicAssert.AreEqual(330, d.Pacing.Streams);
        ClassicAssert.AreEqual(2000, d.Pacing.IcmpSendGapUs);

        var s = d.System;
        ClassicAssert.AreEqual("AMD Ryzen 7", s.Cpu.Model);
        ClassicAssert.AreEqual(8.0, s.Cpu.Cores);
        ClassicAssert.AreEqual(12.5, s.Cpu.UsagePct);
        ClassicAssert.AreEqual(32768.0, s.Memory.TotalMb);
        ClassicAssert.AreEqual(14000.0, s.Memory.UsedMb);
        ClassicAssert.AreEqual(123456.0, s.UptimeS);
        ClassicAssert.AreEqual(12.0, s.ClockSkewMs);
        ClassicAssert.AreEqual(false, s.LauncherProxyConfigured);
        var a = s.Adapters[0];
        ClassicAssert.AreEqual("Ethernet 2", a.Name);
        ClassicAssert.AreEqual("ethernet", a.Kind);
        ClassicAssert.AreEqual(1000.0, a.LinkSpeedMbps);
        ClassicAssert.AreEqual(1500, a.Mtu);
        ClassicAssert.AreEqual("192.168.1.1", a.Gateway);
        ClassicAssert.AreEqual(new[] { "192.168.1.1" }, a.Dns);
        ClassicAssert.AreEqual(true, a.HasDefaultRoute);
        ClassicAssert.AreEqual(12000.0, a.RxBps);
        ClassicAssert.AreEqual(3000.0, a.TxBps);
        ClassicAssert.AreEqual("2026-10-12T08:00:00Z", a.UpSince);
        ClassicAssert.IsNull(a.UpSinceReason);
        ClassicAssert.AreEqual(-55.0, s.Wifi.RssiDbm);
        ClassicAssert.AreEqual(-90.0, s.Wifi.NoiseDbm);
        ClassicAssert.AreEqual(36, s.Wifi.Channel);
        ClassicAssert.AreEqual("5GHz", s.Wifi.Band);
        ClassicAssert.AreEqual(573.0, s.Wifi.TxRateMbps);
        ClassicAssert.AreEqual(true, s.Vpn.Suspected);
        ClassicAssert.AreEqual(new[] { "utun3 holds default route" }, s.Vpn.Evidence);
        ClassicAssert.AreEqual(new[] { "Kaspersky" }, s.Antivirus.ThirdParty);

        var f = d.FloSnapshot[0];
        ClassicAssert.AreEqual(12, f.NodeId);
        ClassicAssert.AreEqual("US East 4", f.NodeName);
        ClassicAssert.AreEqual("US East 4 -> US East 3", f.RouteLabel);
        ClassicAssert.AreEqual("QUIC", f.Transport);
        ClassicAssert.AreEqual("ok", f.Health);
        ClassicAssert.AreEqual("connected", f.ControllerStatus);
        ClassicAssert.AreEqual(10.0, f.Min);
        ClassicAssert.AreEqual(15.0, f.Max);
        ClassicAssert.AreEqual(12.0, f.Avg);
        ClassicAssert.AreEqual(0.8, f.Stddev);
        ClassicAssert.AreEqual(12.0, f.Current);
        ClassicAssert.AreEqual(0.0, f.LossRate);
        ClassicAssert.AreEqual(12.0, f.P50);
        ClassicAssert.AreEqual(14.0, f.P90);
        ClassicAssert.AreEqual(16.0, f.P99);
        ClassicAssert.AreEqual(40.0, f.MaxTrue);
        ClassicAssert.AreEqual(256, f.Samples);
        ClassicAssert.AreEqual(3800000.0, f.WindowMs);

        var t = d.Targets[0];
        ClassicAssert.AreEqual("flo:12", t.TargetKey);
        ClassicAssert.AreEqual("US East 4", t.Label);
        var p = t.Paths[0];
        ClassicAssert.AreEqual("direct", p.Path);
        ClassicAssert.IsNull(p.RouteLabel);
        ClassicAssert.AreEqual("1.2.3.4", p.Endpoints.Icmp);
        ClassicAssert.AreEqual("1.2.3.4:3554", p.Endpoints.Tcp);
        ClassicAssert.AreEqual("1.2.3.4:3552", p.Endpoints.Udp);
        var mtr = p.Probes[0];
        ClassicAssert.AreEqual("IcmpMtr", mtr.Method);
        ClassicAssert.AreEqual("ok", mtr.Outcome);
        ClassicAssert.IsNull(mtr.Reason);
        ClassicAssert.AreEqual(1, mtr.Hops[0].Ttl);
        ClassicAssert.AreEqual("192.168.1.1", mtr.Hops[0].Ip);
        ClassicAssert.AreEqual(new long?[] { 6000, null }, mtr.Hops[0].Samples[1]);
        ClassicAssert.AreEqual(new long?[] { 0, 15234 }, p.Probes[1].Samples[0]);
        ClassicAssert.AreEqual("os_requires_admin", p.Probes[2].Reason);
        ClassicAssert.IsNull(p.Probes[3].Hops);
        ClassicAssert.IsNull(p.Probes[3].Samples);
    }

    [Test]
    public void UnknownMethodAndOutcome_StayStrings_AndUnknownFieldsAreIgnored()
    {
        const string json = """
        { "measurement_id": "m", "future_field": 1,
          "targets": [{ "target_key": "gateway", "paths": [{ "path": "direct",
            "probes": [{ "method": "QuicPing", "outcome": "rate_limited", "samples": [] }] }] }] }
        """;

        var probe = SubmissionFixtures.Parse(json).Targets[0].Paths[0].Probes[0];

        ClassicAssert.AreEqual("QuicPing", probe.Method);
        ClassicAssert.AreEqual("rate_limited", probe.Outcome);
    }

    [TestCase("""{ "pacing": { "streams": 1 } }""")]
    [TestCase("""{ "pacing": { "streams": 1, "icmp_send_gap_us": null } }""")]
    public void IcmpSendGapUs_AbsentOrNull_IsNull(string json) =>
        ClassicAssert.IsNull(SubmissionFixtures.Parse(json).Pacing.IcmpSendGapUs);

    // A12: unknown properties at every nesting level are ignored.
    [Test]
    public void UnknownPropertiesAtEveryLevel_AreIgnored()
    {
        const string json = """
        { "measurement_id": "m", "x": {"a": [1]},
          "os": { "family": "macos", "x": 1 },
          "pacing": { "streams": 1, "x": 1 },
          "system": { "x": 1,
            "cpu": { "cores": 2, "x": 1 }, "memory": { "x": 1 },
            "adapters": [{ "name": "a", "x": 1 }],
            "wifi": { "x": 1 }, "vpn": { "x": 1 }, "antivirus": { "x": 1 } },
          "flo_snapshot": [{ "node_id": 1, "x": 1 }],
          "targets": [{ "target_key": "gateway", "x": 1, "paths": [{ "path": "direct", "x": 1,
            "endpoints": { "x": 1 },
            "probes": [{ "method": "TcpMtr", "x": 1, "hops": [{ "ttl": 1, "x": 1, "samples": [] }] }] }] }] }
        """;

        var d = SubmissionFixtures.Parse(json);

        ClassicAssert.AreEqual(1, d.Pacing.Streams);
        ClassicAssert.AreEqual(1, d.Targets[0].Paths[0].Probes[0].Hops[0].Ttl);
        ClassicAssert.IsNull(SubmissionValidator.ValidateSubmission(d, "m"));
    }

    // A12: every optional sub-object and field may be an explicit null.
    [Test]
    public void AllOptionalsExplicitNull_ParseAndValidate()
    {
        const string json = """
        { "measurement_id": "m", "launcher_version": null, "os": null,
          "attempt_started_at": null, "window_started_at": null, "window_ended_at": null,
          "public_ipv4": null, "default_gateway": null, "pacing": null,
          "system": { "cpu": null, "memory": null, "uptime_s": null, "clock_skew_ms": null,
            "launcher_proxy_configured": null, "adapters": null, "wifi": null, "vpn": null, "antivirus": null },
          "flo_snapshot": null,
          "targets": [{ "target_key": "gateway", "label": null, "paths": [{ "path": "direct", "route_label": null,
            "endpoints": { "icmp": null, "tcp": null, "udp": null },
            "probes": [{ "method": "IcmpMtr", "outcome": "ok", "reason": null, "hops": null, "samples": null }] }] },
            { "target_key": "x", "paths": [{ "path": "direct", "endpoints": null, "probes": null }] },
            { "target_key": "y", "paths": null }] }
        """;

        var d = SubmissionFixtures.Parse(json);

        ClassicAssert.IsNull(d.Os);
        ClassicAssert.IsNull(d.System.Cpu);
        ClassicAssert.IsNull(d.Targets[0].Paths[0].Endpoints.Icmp);
        ClassicAssert.IsNull(d.Targets[1].Paths[0].Endpoints);
        ClassicAssert.IsNull(SubmissionValidator.ValidateSubmission(d, "m"));
    }

    // A12: every optional key may be absent altogether.
    [Test]
    public void AllOptionalsAbsent_ParseAndValidate()
    {
        const string json = """
        { "measurement_id": "m",
          "system": {},
          "targets": [{ "target_key": "gateway", "paths": [{ "path": "direct",
            "probes": [{ "method": "IcmpMtr", "outcome": "ok" }, { "method": "TcpPing", "outcome": "ok" }] }] }] }
        """;

        var d = SubmissionFixtures.Parse(json);

        ClassicAssert.IsNull(d.Os);
        ClassicAssert.IsNull(d.Pacing);
        ClassicAssert.IsNull(d.FloSnapshot);
        ClassicAssert.IsNull(d.Targets[0].Paths[0].Endpoints);
        ClassicAssert.IsNull(d.Targets[0].Paths[0].Probes[0].Hops);
        ClassicAssert.IsNull(d.Targets[0].Paths[0].Probes[1].Samples);
        ClassicAssert.IsNull(SubmissionValidator.ValidateSubmission(d, "m"));
    }

    [Test]
    public void LauncherProducedPayload_BindsAndValidates()
    {
        var d = SubmissionFixtures.Parse(SubmissionFixtures.LauncherProducedJson);

        ClassicAssert.AreEqual(4294967295L, d.Restarts);
        ClassicAssert.AreEqual(new DateTime(2026, 9, 21, 14, 13, 22, 250, DateTimeKind.Utc), d.WindowStartedAt);
        ClassicAssert.AreEqual(new DateTime(2026, 9, 21, 14, 14, 22, 250, DateTimeKind.Utc).AddTicks(1230), d.WindowEndedAt);
        ClassicAssert.IsNull(d.DefaultGateway);
        ClassicAssert.AreEqual(4294967295L, d.Pacing.Streams);
        ClassicAssert.AreEqual(4294967295L, d.System.Adapters[0].Mtu);
        ClassicAssert.AreEqual(4294967295L, d.System.Wifi.Channel);
        ClassicAssert.AreEqual(286.5, d.System.Wifi.TxRateMbps);
        ClassicAssert.AreEqual(4294967295L, d.FloSnapshot[0].Samples);
        ClassicAssert.AreEqual("controller_unreachable", d.FloSnapshot[0].Health);
        ClassicAssert.IsEmpty(d.System.Adapters[0].Dns);
        ClassicAssert.AreEqual("proxied", d.Targets[1].Paths[0].Path);
        ClassicAssert.IsEmpty(d.Targets[0].Paths[0].Probes[1].Samples);
        ClassicAssert.IsEmpty(d.Targets[1].Paths[0].Probes[0].Hops);
        ClassicAssert.IsNull(SubmissionValidator.ValidateSubmission(d, SubmissionFixtures.MeasurementId));
    }

    [Test]
    public void SnakeCaseRecords_WriteCamelCase_ForTheAdminApi()
    {
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var json = JsonSerializer.Serialize(new NetDiagWifi { RssiDbm = -55, TxRateMbps = 573 }, web);
        StringAssert.Contains("\"rssiDbm\":-55", json);
        StringAssert.Contains("\"txRateMbps\":573", json);
    }
}
