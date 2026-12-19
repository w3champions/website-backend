using System;
using System.Linq;
using NUnit.Framework;
using NUnit.Framework.Legacy;
using W3ChampionsStatisticService.LagReports;

namespace WC3ChampionsStatisticService.Tests.LagReports;

[TestFixture]
public class LagReportControllerTests
{
    // ── Helpers ────────────────────────────────────────────────────────

    private static LagReportSubmissionDto CreateValidDto() => new()
    {
        Diagnostics = new DiagnosticsDataDto
        {
            GameId = 1001,
            PlayerId = 1,
            LagEvents = [new LagEventDto { Timestamp = DateTimeOffset.UtcNow, GameTimeOffsetMs = 300000 }],
            TargetMtr = [new TimedTraceDto
            {
                Timestamp = DateTimeOffset.UtcNow,
                Trace = new TraceResultDto
                {
                    Target = "185.60.112.157",
                    Timestamp = DateTimeOffset.UtcNow,
                    Hops = [new HopDto { HopNumber = 1, Host = "192.168.1.1", AvgRttMs = 1.2, LossPercent = 0 }],
                }
            }],
            AllServerBaselines = [],
            ReverseMtr = [],
            PingHistory = [new TimedPingStatsDto
            {
                Timestamp = DateTimeOffset.UtcNow,
                Stats = new PingStatsDto { Avg = 25, LossRate = 0 },
            }],
            ConnectionEvents = [],
        },
        GameMetadata = new GameMetadataDto
        {
            GameId = 5001,
            FloGameId = 1001,
            GameName = "test-game",
            MapPath = "(2)EchoIsles.w3x",
        },
        ConnectionTopology = new ConnectionTopologyDto
        {
            ServerNodeId = 1,
            ServerNodeName = "EU West",
            ConnectionType = EConnectionType.Direct,
            ClientIp = "203.0.113.1",
        },
        IsExplicit = true,
        Categories = [EIssueCategory.SpikeLag],
        ConnectionIssueTags = [ELagReportTag.LAN],
        FreeText = "Lag spike at 5 min",
        Annotations = [new AnnotationDto { GameTimeOffsetMs = 300000, Text = "Froze for 2 seconds" }],
    };

    // ── Validation tests ──────────────────────────────────────────────

    [Test]
    public void Validate_ValidDto_ReturnsNull()
    {
        var dto = CreateValidDto();
        ClassicAssert.IsNull(LagReportController.ValidateSubmission(dto));
    }

    [Test]
    public void Validate_MissingDiagnostics_ReturnsError()
    {
        var dto = CreateValidDto();
        dto.Diagnostics = null;
        ClassicAssert.AreEqual("Missing diagnostics", LagReportController.ValidateSubmission(dto));
    }

    [Test]
    public void Validate_MissingGameMetadata_ReturnsError()
    {
        var dto = CreateValidDto();
        dto.GameMetadata = null;
        ClassicAssert.AreEqual("Missing game_metadata", LagReportController.ValidateSubmission(dto));
    }

    [Test]
    public void Validate_MissingConnectionTopology_ReturnsError()
    {
        var dto = CreateValidDto();
        dto.ConnectionTopology = null;
        ClassicAssert.AreEqual("Missing connection_topology", LagReportController.ValidateSubmission(dto));
    }

    [Test]
    public void Validate_TooManyLagEvents_ReturnsError()
    {
        var dto = CreateValidDto();
        dto.Diagnostics.LagEvents = Enumerable.Range(0, 201)
            .Select(i => new LagEventDto { Timestamp = DateTimeOffset.UtcNow, GameTimeOffsetMs = i * 1000 })
            .ToList();
        ClassicAssert.AreEqual("Too many lag_events", LagReportController.ValidateSubmission(dto));
    }

    [Test]
    public void Validate_TooManyCategories_ReturnsError()
    {
        var dto = CreateValidDto();
        dto.Categories = Enumerable.Range(0, 21).Select(_ => EIssueCategory.Other).ToList();
        ClassicAssert.AreEqual("Too many categories", LagReportController.ValidateSubmission(dto));
    }

    [Test]
    public void Validate_TooManyTags_ReturnsError()
    {
        var dto = CreateValidDto();
        dto.ConnectionIssueTags = System.Linq.Enumerable.Range(0, 21)
            .Select(_ => ELagReportTag.LAN).ToList();
        ClassicAssert.AreEqual("Too many tags", LagReportController.ValidateSubmission(dto));
    }

    [Test]
    public void Validate_ExactlyAtTagsCap_IsValid()
    {
        // Boundary: exactly 20 tags must pass (cap is > 20, not >= 20).
        var dto = CreateValidDto();
        dto.ConnectionIssueTags = System.Linq.Enumerable.Range(0, 20)
            .Select(i => i % 2 == 0 ? ELagReportTag.LAN : ELagReportTag.LastMile)
            .ToList();
        ClassicAssert.IsNull(LagReportController.ValidateSubmission(dto));
    }

    [Test]
    public void Validate_NullTags_DoesNotThrow()
    {
        var dto = CreateValidDto();
        dto.ConnectionIssueTags = null;
        ClassicAssert.IsNull(LagReportController.ValidateSubmission(dto));
    }

    [Test]
    public void Validate_FreeTextTooLong_ReturnsError()
    {
        var dto = CreateValidDto();
        dto.FreeText = new string('x', 5001);
        ClassicAssert.AreEqual("free_text too long", LagReportController.ValidateSubmission(dto));
    }

    [Test]
    public void Validate_TooManyHopsInTrace_ReturnsError()
    {
        var dto = CreateValidDto();
        dto.Diagnostics.TargetMtr[0].Trace.Hops = Enumerable.Range(0, 65)
            .Select(i => new HopDto { HopNumber = i, LossPercent = 0 })
            .ToList();
        ClassicAssert.AreEqual("Too many hops in trace", LagReportController.ValidateSubmission(dto));
    }

    [Test]
    public void Validate_AnnotationTextTooLong_ReturnsError()
    {
        var dto = CreateValidDto();
        dto.Annotations[0].Text = new string('x', 1001);
        ClassicAssert.AreEqual("Annotation text too long", LagReportController.ValidateSubmission(dto));
    }

    [Test]
    public void Validate_NullLists_DoesNotThrow()
    {
        var dto = CreateValidDto();
        dto.Diagnostics.LagEvents = null;
        dto.Diagnostics.TargetMtr = null;
        dto.Diagnostics.AllServerBaselines = null;
        dto.Diagnostics.ReverseMtr = null;
        dto.Diagnostics.PingHistory = null;
        dto.Diagnostics.ConnectionEvents = null;
        dto.Annotations = null;
        dto.Categories = null;
        ClassicAssert.IsNull(LagReportController.ValidateSubmission(dto));
    }

    [Test]
    public void Validate_ClientIpTooLong_ReturnsError()
    {
        var dto = CreateValidDto();
        dto.ConnectionTopology.ClientIp = new string('x', 101);
        ClassicAssert.AreEqual("client_ip too long", LagReportController.ValidateSubmission(dto));
    }

    // ── Mapping tests ─────────────────────────────────────────────────

    [Test]
    public void MapToPlayer_SetsBasicFields()
    {
        var dto = CreateValidDto();
        var player = LagReportController.MapToPlayer(dto, "TestPlayer#1234");

        ClassicAssert.AreEqual("TestPlayer#1234", player.BattleTag);
        ClassicAssert.AreEqual("203.0.113.1", player.ClientIp);
        ClassicAssert.AreEqual(EConnectionType.Direct, player.ConnectionType);
        ClassicAssert.IsTrue(player.IsExplicit);
        ClassicAssert.AreEqual("Lag spike at 5 min", player.FreeText);
        ClassicAssert.AreEqual(1, player.IssueCategories.Count);
        ClassicAssert.AreEqual(EIssueCategory.SpikeLag, player.IssueCategories[0]);
    }

    [Test]
    public void MapToPlayer_ParsesProxyAddress_IpAndPort()
    {
        var dto = CreateValidDto();
        dto.ConnectionTopology.ConnectionType = EConnectionType.Proxied;
        dto.ConnectionTopology.ProxyName = "EU-Proxy-1";
        dto.ConnectionTopology.ProxyAddress = "10.0.0.1:8080";

        var player = LagReportController.MapToPlayer(dto, "P#1");

        ClassicAssert.AreEqual("10.0.0.1", player.ProxyIp);
        ClassicAssert.AreEqual(8080, player.ProxyPort);
        ClassicAssert.AreEqual("EU-Proxy-1", player.ProxyName);
    }

    [Test]
    public void MapToPlayer_ParsesProxyAddress_IpOnly()
    {
        var dto = CreateValidDto();
        dto.ConnectionTopology.ProxyAddress = "10.0.0.1";

        var player = LagReportController.MapToPlayer(dto, "P#1");

        ClassicAssert.AreEqual("10.0.0.1", player.ProxyIp);
        ClassicAssert.IsNull(player.ProxyPort);
    }

    [Test]
    public void MapToPlayer_NullProxyAddress_SetsNulls()
    {
        var dto = CreateValidDto();
        dto.ConnectionTopology.ProxyAddress = null;

        var player = LagReportController.MapToPlayer(dto, "P#1");

        ClassicAssert.IsNull(player.ProxyIp);
        ClassicAssert.IsNull(player.ProxyPort);
    }

    [Test]
    public void MapToPlayer_MergesAnnotationsIntoLagEvents()
    {
        var dto = CreateValidDto();
        var player = LagReportController.MapToPlayer(dto, "P#1");

        ClassicAssert.AreEqual(1, player.Diagnostics.LagEvents.Count);
        ClassicAssert.AreEqual("Froze for 2 seconds", player.Diagnostics.LagEvents[0].Annotation);
    }

    [Test]
    public void MapToPlayer_LagEventWithoutAnnotation_HasNullAnnotation()
    {
        var dto = CreateValidDto();
        dto.Annotations = [];

        var player = LagReportController.MapToPlayer(dto, "P#1");

        ClassicAssert.IsNull(player.Diagnostics.LagEvents[0].Annotation);
    }

    [Test]
    public void MapToPlayer_NullLists_ProducesEmptyLists()
    {
        var dto = CreateValidDto();
        dto.Diagnostics.LagEvents = null;
        dto.Diagnostics.TargetMtr = null;
        dto.Diagnostics.AllServerBaselines = null;
        dto.Diagnostics.ReverseMtr = null;
        dto.Diagnostics.PingHistory = null;
        dto.Diagnostics.ConnectionEvents = null;
        dto.Annotations = null;
        dto.Categories = null;

        var player = LagReportController.MapToPlayer(dto, "P#1");

        ClassicAssert.IsEmpty(player.Diagnostics.LagEvents);
        ClassicAssert.IsEmpty(player.Diagnostics.TargetMtr);
        ClassicAssert.IsEmpty(player.Diagnostics.AllServerBaselines);
        ClassicAssert.IsEmpty(player.Diagnostics.ReverseMtr);
        ClassicAssert.IsEmpty(player.Diagnostics.PingHistory);
        ClassicAssert.IsEmpty(player.Diagnostics.ConnectionEvents);
        ClassicAssert.IsEmpty(player.Annotations);
        ClassicAssert.IsEmpty(player.IssueCategories);
    }

    // ── Tag mapping tests ─────────────────────────────────────────────

    [Test]
    public void MapToPlayer_CopiesTagsFromDto()
    {
        var dto = CreateValidDto();
        dto.ConnectionIssueTags = [ELagReportTag.LastMile];

        var player = LagReportController.MapToPlayer(dto, "P#1");

        ClassicAssert.AreEqual(1, player.ConnectionIssueTags.Count);
        ClassicAssert.AreEqual(ELagReportTag.LastMile, player.ConnectionIssueTags[0]);
    }

    [Test]
    public void MapToPlayer_NullTags_ProducesEmptyList()
    {
        var dto = CreateValidDto();
        dto.ConnectionIssueTags = null;

        var player = LagReportController.MapToPlayer(dto, "P#1");

        ClassicAssert.IsNotNull(player.ConnectionIssueTags);
        ClassicAssert.IsEmpty(player.ConnectionIssueTags);
    }

    [Test]
    public void MapToPlayer_FiltersOutNullTraces()
    {
        var dto = CreateValidDto();
        dto.Diagnostics.TargetMtr.Add(new TimedTraceDto { Timestamp = DateTimeOffset.UtcNow, Trace = null });
        dto.Diagnostics.ReverseMtr =
        [
            new TimedTraceDto { Timestamp = DateTimeOffset.UtcNow, Trace = null },
        ];
        dto.Diagnostics.AllServerBaselines =
        [
            new ServerTraceDto { Timestamp = DateTimeOffset.UtcNow, ServerId = 1, ServerName = "X", Trace = null },
        ];

        var player = LagReportController.MapToPlayer(dto, "P#1");

        // The valid trace from CreateValidDto survives, the null ones are filtered
        ClassicAssert.AreEqual(1, player.Diagnostics.TargetMtr.Count);
        ClassicAssert.IsEmpty(player.Diagnostics.ReverseMtr);
        ClassicAssert.IsEmpty(player.Diagnostics.AllServerBaselines);
    }

    [Test]
    public void MapToPlayer_MapsDiagnosticsCorrectly()
    {
        var dto = CreateValidDto();
        var player = LagReportController.MapToPlayer(dto, "P#1");

        ClassicAssert.AreEqual(1, player.Diagnostics.TargetMtr.Count);
        ClassicAssert.AreEqual("185.60.112.157", player.Diagnostics.TargetMtr[0].Target);
        ClassicAssert.AreEqual(1, player.Diagnostics.TargetMtr[0].Hops.Count);
        ClassicAssert.AreEqual("192.168.1.1", player.Diagnostics.TargetMtr[0].Hops[0].Host);
        ClassicAssert.AreEqual(1.2, player.Diagnostics.TargetMtr[0].Hops[0].AvgRttMs);

        ClassicAssert.AreEqual(1, player.Diagnostics.PingHistory.Count);
        ClassicAssert.AreEqual(25, player.Diagnostics.PingHistory[0].Avg);
    }

    [Test]
    public void LagReportPlayerSummary_CarriesTags()
    {
        // Asserts the summary DTO has the ConnectionIssueTags property with the correct converter.
        // The actual GetReports projection coverage is in GetReports_ListProjection_IncludesTags
        // (LagReportTagRepositoryTests).
        var summary = new LagReportPlayerSummary { ConnectionIssueTags = [ELagReportTag.LastMile] };

        ClassicAssert.AreEqual(1, summary.ConnectionIssueTags.Count);
        ClassicAssert.AreEqual(ELagReportTag.LastMile, summary.ConnectionIssueTags[0]);
    }
}
