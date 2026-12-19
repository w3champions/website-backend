using System;
using System.Linq;
using MongoDB.Bson;
using NUnit.Framework;
using NUnit.Framework.Legacy;
using W3ChampionsStatisticService.NetworkDiagnostics;
using W3ChampionsStatisticService.NetworkDiagnostics.Results;

namespace WC3ChampionsStatisticService.Tests.NetworkDiagnostics;

[TestFixture]
public class NetDiagQueryTests
{
    private static readonly DateTime From = new(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);

    private static NetDiagQuery Full() => new()
    {
        BattleTag = "Name#1234",
        RunId = ["r1", "r2"],
        MeasurementId = ["m1"],
        TargetKey = "flo:12",
        NodeId = 12,
        TargetIp = "1.2.3.4",
        Path = "direct",
        Method = "IcmpMtr",
        Country = "DE",
        City = "Berlin",
        Asn = 3320,
        Os = "windows",
        AdapterType = "wifi",
        Vpn = false,
        From = From,
        To = From.AddDays(1),
    };

    [Test]
    public void Observations_MapsEveryFilterToItsFlatField()
    {
        var rendered = FilterRender.Render(NetDiagFilters.Observations(Full()));

        ClassicAssert.AreEqual("Name#1234", rendered["BattleTag"].AsString);
        ClassicAssert.AreEqual(new BsonArray { "r1", "r2" }, rendered["RunId"]["$in"]);
        ClassicAssert.AreEqual(new BsonArray { "m1" }, rendered["MeasurementId"]["$in"]);
        ClassicAssert.AreEqual("flo:12", rendered["TargetKey"].AsString, "targetKey and the same node asked through nodeId are one clause");
        ClassicAssert.AreEqual("1.2.3.4", rendered["TargetIp"].AsString);
        ClassicAssert.AreEqual("direct", rendered["Path"].AsString);
        ClassicAssert.AreEqual("IcmpMtr", rendered["Method"].AsString);
        ClassicAssert.AreEqual("DE", rendered["Country"].AsString);
        ClassicAssert.AreEqual("Berlin", rendered["City"].AsString);
        ClassicAssert.AreEqual(3320L, rendered["Asn"].ToInt64());
        ClassicAssert.AreEqual("windows", rendered["Os"].AsString);
        ClassicAssert.AreEqual("wifi", rendered["PrimaryAdapterType"].AsString);
        ClassicAssert.AreEqual(false, rendered["VpnSuspected"].AsBoolean);
        ClassicAssert.AreEqual(From, rendered["SubmittedAt"]["$gte"].ToUniversalTime());
        ClassicAssert.AreEqual(From.AddDays(1), rendered["SubmittedAt"]["$lt"].ToUniversalTime());
        ClassicAssert.AreEqual(14, rendered.ElementCount, "one clause per filter, the two time bounds on one field");
    }

    // An observation has NodeId N exactly when its TargetKey is "flo:N"; TargetKey leads indexes, NodeId none.
    [TestCase(12, "flo:12")]
    [TestCase(0, "flo:0")]
    [TestCase(-3, "flo:-3")]
    public void Observations_NodeId_IsAskedThroughTheIndexedTargetKey(int nodeId, string targetKey)
    {
        var rendered = FilterRender.Render(NetDiagFilters.Observations(new NetDiagQuery { NodeId = nodeId }));

        ClassicAssert.AreEqual(new BsonDocument("TargetKey", targetKey), rendered);
    }

    [Test]
    public void Observations_NodeIdAndADifferentTargetKey_RequireBoth_SoMatchNothing()
    {
        var rendered = FilterRender.Render(NetDiagFilters.Observations(new NetDiagQuery { TargetKey = "core:eu", NodeId = 12 }));

        ClassicAssert.AreEqual(
            new BsonArray { new BsonDocument("TargetKey", "core:eu"), new BsonDocument("TargetKey", "flo:12") },
            rendered["$and"]);
        ClassicAssert.AreEqual(1, rendered.ElementCount);
    }

    // Path and method are matched exactly as stored: anything else can match nothing and is refused, not scanned for.
    [TestCase("direct", "IcmpMtr", null)]
    [TestCase("proxied", "FloUdpPing", null)]
    [TestCase(null, null, null)]
    [TestCase("", "", null)]
    [TestCase("Direct", "IcmpMtr", "path")]
    [TestCase("via-proxy", null, "path")]
    [TestCase("direct", "tcpping", "method")]
    [TestCase(null, "Ping", "method")]
    [TestCase("x", "y", "path")]
    public void InvalidParameter_NamesAnUnknownPathOrMethod(string path, string method, string expected) =>
        ClassicAssert.AreEqual(expected, new NetDiagQuery { Path = path, Method = method, TargetKey = "anything", Os = "anything" }.InvalidParameter());

    [Test]
    public void InvalidParameter_AcceptsEveryMethodName()
    {
        foreach (var method in NetDiagConstants.AllMethods) ClassicAssert.IsNull(new NetDiagQuery { Method = method }.InvalidParameter(), method);
        ClassicAssert.AreEqual(6, NetDiagConstants.AllMethods.Count);
        CollectionAssert.AreEquivalent(new[] { "direct", "proxied" }, NetDiagConstants.AllPaths);
    }

    // The measurement document keeps the client's geo nested and has no per-target fields.
    [Test]
    public void Measurements_MapsEveryClientLevelFilter_AndNoTargetLevelField()
    {
        var rendered = FilterRender.Render(NetDiagFilters.Measurements(Full(), ["m1"]));

        ClassicAssert.AreEqual("Name#1234", rendered["BattleTag"].AsString);
        ClassicAssert.AreEqual(new BsonArray { "r1", "r2" }, rendered["RunId"]["$in"]);
        ClassicAssert.AreEqual(new BsonArray { "m1" }, rendered["_id"]["$in"]);
        ClassicAssert.AreEqual("DE", rendered["ClientGeo.Country"].AsString);
        ClassicAssert.AreEqual("Berlin", rendered["ClientGeo.City"].AsString);
        ClassicAssert.AreEqual(3320L, rendered["ClientGeo.Asn"].ToInt64());
        ClassicAssert.AreEqual("windows", rendered["Os"].AsString);
        ClassicAssert.AreEqual("wifi", rendered["PrimaryAdapterType"].AsString);
        ClassicAssert.AreEqual(false, rendered["VpnSuspected"].AsBoolean);
        ClassicAssert.AreEqual(From, rendered["SubmittedAt"]["$gte"].ToUniversalTime());
        ClassicAssert.AreEqual(From.AddDays(1), rendered["SubmittedAt"]["$lt"].ToUniversalTime());
        ClassicAssert.AreEqual(10, rendered.ElementCount, "target-level filters reach the measurement only through the _id clause");
    }

    // A5: from is inclusive ($gte), to is exclusive ($lt), both compared in UTC. No $gt/$lte anywhere.
    [Test]
    public void TimeWindow_FromInclusive_ToExclusive_InBothFilterBuilders()
    {
        var q = new NetDiagQuery { From = From, To = From.AddHours(1) };

        foreach (var rendered in new[]
                 {
                     FilterRender.Render(NetDiagFilters.Observations(q)),
                     FilterRender.Render(NetDiagFilters.Measurements(q, null)),
                 })
        {
            var window = rendered["SubmittedAt"].AsBsonDocument;
            ClassicAssert.AreEqual(new[] { "$gte", "$lt" }, window.Names.ToArray());
            ClassicAssert.AreEqual(From, window["$gte"].ToUniversalTime());
            ClassicAssert.AreEqual(From.AddHours(1), window["$lt"].ToUniversalTime());
        }
    }

    // A value without an offset ("2026-10-01T00:00:00") is UTC, whatever the server's time zone; a local one is converted.
    [Test]
    public void TimeWindow_LocalAndUnspecifiedTimes_BecomeTheSameUtcInstant()
    {
        var q = new NetDiagQuery { From = From.ToLocalTime(), To = DateTime.SpecifyKind(From, DateTimeKind.Unspecified) };

        foreach (var rendered in new[]
                 {
                     FilterRender.Render(NetDiagFilters.Observations(q)),
                     FilterRender.Render(NetDiagFilters.Measurements(q, null)),
                 })
        {
            ClassicAssert.AreEqual(From, rendered["SubmittedAt"]["$gte"].ToUniversalTime());
            ClassicAssert.AreEqual(From, rendered["SubmittedAt"]["$lt"].ToUniversalTime());
        }
    }

    [Test]
    public void EmptyQuery_MatchesEverything()
    {
        ClassicAssert.AreEqual(new BsonDocument(), FilterRender.Render(NetDiagFilters.Observations(new NetDiagQuery())));
        ClassicAssert.AreEqual(new BsonDocument(), FilterRender.Render(NetDiagFilters.Measurements(new NetDiagQuery(), null)));
    }

    // An empty value (?battleTag=&runId=) is no filter.
    [Test]
    public void EmptyStringsAndEmptyLists_AreNoFilter()
    {
        var q = new NetDiagQuery { BattleTag = "", RunId = [], MeasurementId = [], TargetKey = "", Country = "", Os = "" };

        ClassicAssert.AreEqual(new BsonDocument(), FilterRender.Render(NetDiagFilters.Observations(q)));
        ClassicAssert.AreEqual(new BsonDocument(), FilterRender.Render(NetDiagFilters.Measurements(q, null)));
        ClassicAssert.IsFalse(q.HasTargetFilters);
    }

    [Test]
    public void Measurements_UsesNestedGeoFields_AndIntersectsTargetMatches()
    {
        var q = new NetDiagQuery { Country = "DE", Asn = 3320, MeasurementId = ["m1", "m2"], TargetKey = "flo:12" };

        var rendered = FilterRender.Render(NetDiagFilters.Measurements(q, ["m2", "m3"]));

        ClassicAssert.AreEqual("DE", rendered["ClientGeo.Country"].AsString);
        ClassicAssert.AreEqual(3320L, rendered["ClientGeo.Asn"].ToInt64());
        ClassicAssert.AreEqual(new BsonArray { "m2" }, rendered["_id"]["$in"], "explicit ids ∩ ids matching the target filters");
        ClassicAssert.IsFalse(rendered.Contains("TargetKey"));
    }

    [Test]
    public void Measurements_TargetFilterOnly_UsesTheMatchingIds() =>
        ClassicAssert.AreEqual(new BsonArray { "m2", "m3" },
            FilterRender.Render(NetDiagFilters.Measurements(new NetDiagQuery { Method = "TcpPing" }, ["m2", "m3"]))["_id"]["$in"]);

    // Without a target-level filter the looked-up ids are not consulted at all.
    [Test]
    public void Measurements_NoTargetFilter_IgnoresTheMatchingIds() =>
        ClassicAssert.AreEqual(new BsonArray { "m1" },
            FilterRender.Render(NetDiagFilters.Measurements(new NetDiagQuery { MeasurementId = ["m1"] }, ["m9"]))["_id"]["$in"]);

    [Test]
    public void Measurements_TargetFilterWithNoMatches_MatchesNothing()
    {
        ClassicAssert.AreEqual(new BsonArray(), FilterRender.Render(NetDiagFilters.Measurements(new NetDiagQuery { Method = "TcpPing" }, []))["_id"]["$in"]);
        ClassicAssert.AreEqual(new BsonArray(), FilterRender.Render(NetDiagFilters.Measurements(new NetDiagQuery { Method = "TcpPing" }, null))["_id"]["$in"]);
    }

    [Test]
    public void HasTargetFilters()
    {
        ClassicAssert.IsFalse(new NetDiagQuery { Country = "DE", RunId = ["r"] }.HasTargetFilters);
        ClassicAssert.IsTrue(new NetDiagQuery { TargetKey = "flo:12" }.HasTargetFilters);
        ClassicAssert.IsTrue(new NetDiagQuery { NodeId = 3 }.HasTargetFilters);
        ClassicAssert.IsTrue(new NetDiagQuery { NodeId = 0 }.HasTargetFilters);
        ClassicAssert.IsTrue(new NetDiagQuery { TargetIp = "1.2.3.4" }.HasTargetFilters);
        ClassicAssert.IsTrue(new NetDiagQuery { Path = "direct" }.HasTargetFilters);
        ClassicAssert.IsTrue(new NetDiagQuery { Method = "TcpPing" }.HasTargetFilters);
    }
}
