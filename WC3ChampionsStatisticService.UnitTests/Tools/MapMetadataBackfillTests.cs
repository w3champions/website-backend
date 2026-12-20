using System.Collections.Generic;
using System.Reflection;
using MongoDB.Bson;
using NUnit.Framework;
using NUnit.Framework.Legacy;
using W3ChampionsStatisticService.Tools.MapMetadataBackfill;

namespace WC3ChampionsStatisticService.Tests.Tools;

public class MapMetadataBackfillTests
{
    [Test]
    public void Resolve_PrefersExactLegacyEchoIslesOverV2Family()
    {
        var resolver = new MapMetadataResolver(new[]
        {
            new SourceMapMetadata("EchoIsles", "Echo Isles", 2, 11, 11, new[] { 1 }, 10),
            new SourceMapMetadata("EchoIslesv2_2", "Echo Isles 2.0", 1051, 12, 12, new[] { 1 }, 10)
        });

        var resolution = resolver.Resolve("EchoIsles");

        ClassicAssert.AreEqual(MapMetadataResolutionStatus.Resolved, resolution.Status);
        ClassicAssert.AreEqual("exact", resolution.Confidence);
        ClassicAssert.AreEqual("Echo Isles", resolution.MapName);
        ClassicAssert.AreEqual(2, resolution.MapId);
    }

    [Test]
    public void Resolve_UsesSeason24NameWhenOneMapIdHasLaterDisplayName()
    {
        var resolver = new MapMetadataResolver(new[]
        {
            new SourceMapMetadata("AutumnLeavesv2-0", "Autumn Leaves", 44, 11, 11, new[] { 1 }, 10),
            new SourceMapMetadata("2404091839AutumnLeavesv2_0", "Autumn Leaves v2", 44, 24, 24, new[] { 1 }, 10)
        });

        var resolution = resolver.Resolve("AutumnLeavesv2_0");

        ClassicAssert.AreEqual(MapMetadataResolutionStatus.Resolved, resolution.Status);
        ClassicAssert.AreEqual("Autumn Leaves v2", resolution.MapName);
        ClassicAssert.AreEqual(44, resolution.MapId);
        StringAssert.Contains("season 24", resolution.Notes);
    }

    [Test]
    public void Resolve_UsesLatestNameWhenPreferredNameSeasonIsUnavailable()
    {
        var resolver = new MapMetadataResolver(new[]
        {
            new SourceMapMetadata("AutumnLeavesv2-0", "Autumn Leaves", 44, 11, 11, new[] { 1 }, 10),
            new SourceMapMetadata("2404091839AutumnLeavesv2_0", "Autumn Leaves v2", 44, 20, 20, new[] { 1 }, 10)
        });

        var resolution = resolver.Resolve("AutumnLeavesv2_0");

        ClassicAssert.AreEqual(MapMetadataResolutionStatus.Resolved, resolution.Status);
        ClassicAssert.AreEqual("Autumn Leaves v2", resolution.MapName);
        ClassicAssert.AreEqual(44, resolution.MapId);
        StringAssert.Contains("latest source-season", resolution.Notes);
    }

    [Test]
    public void Resolve_ReportsAmbiguousFamilyWhenMultipleMapIdsMatch()
    {
        var resolver = new MapMetadataResolver(new[]
        {
            new SourceMapMetadata("SomeMapv1_0", "Some Map", 10, 11, 11, new[] { 1 }, 10),
            new SourceMapMetadata("SomeMapv2_0", "Some Map v2", 11, 12, 12, new[] { 1 }, 10)
        }, new Dictionary<string, ManualMapMetadata>());

        var resolution = resolver.Resolve("SomeMap");

        ClassicAssert.AreEqual(MapMetadataResolutionStatus.Ambiguous, resolution.Status);
    }

    [Test]
    public void Resolve_UsesManualMetadataForOldOnlyMap()
    {
        var resolver = new MapMetadataResolver(new SourceMapMetadata[] { });

        var resolution = resolver.Resolve("RuinsOfAzshara");

        ClassicAssert.AreEqual(MapMetadataResolutionStatus.Resolved, resolution.Status);
        ClassicAssert.AreEqual("manual", resolution.Confidence);
        ClassicAssert.AreEqual("Ruins of Azshara", resolution.MapName);
        ClassicAssert.IsNull(resolution.MapId);
    }

    [TestCase("3c2511040950LastRefugev1_5", "lastrefugev15")]
    [TestCase("s13_1LastRefugev1_5", "lastrefugev15")]
    [TestCase("EchoIslesv2_2w3c26012513571051", "echoislesv22")]
    [TestCase("AutumnLeavesv2-0", "autumnleavesv20")]
    public void StableKey_RemovesUploadNoiseButKeepsVersionSignal(string input, string expected)
    {
        ClassicAssert.AreEqual(expected, MapKeyNormalizer.StableKey(input));
    }

    [Test]
    public void Parse_DefaultsToDryRunWithConsolePreview()
    {
        var options = MapMetadataBackfillOptions.Parse(new[] { "--connection-string", "mongodb://localhost:27017" });

        ClassicAssert.IsFalse(options.Apply);
        ClassicAssert.AreEqual(25, options.PreviewLimit);
        ClassicAssert.AreEqual(24, options.PreferredNameSeason);
    }

    [Test]
    public void Parse_AllowsPreferredNameSeasonOverride()
    {
        var options = MapMetadataBackfillOptions.Parse(new[]
        {
            "--connection-string",
            "mongodb://localhost:27017",
            "--preferred-name-season",
            "23"
        });

        ClassicAssert.AreEqual(23, options.PreferredNameSeason);
    }

    [Test]
    public void Parse_AllowsPreviewToBeHidden()
    {
        var options = MapMetadataBackfillOptions.Parse(new[] { "--connection-string", "mongodb://localhost:27017", "--preview-limit", "0" });

        ClassicAssert.AreEqual(0, options.PreviewLimit);
    }

    [Test]
    public void Parse_SeasonSetsSingleTargetSeason()
    {
        var options = MapMetadataBackfillOptions.Parse(new[]
        {
            "--connection-string",
            "mongodb://localhost:27017",
            "--season",
            "3"
        });

        ClassicAssert.AreEqual(3, options.TargetMinSeason);
        ClassicAssert.AreEqual(3, options.TargetMaxSeason);
    }

    [Test]
    public void MissingCountExpressions_TreatAbsentFieldsAsNull()
    {
        var mapIdExpression = InvokePrivateBsonDocument("CountMissingExpression", "$MapId").ToString();
        var mapNameExpression = InvokePrivateBsonDocument("CountMissingOrEmptyExpression", "$MapName").ToString();

        StringAssert.Contains("$ifNull", mapIdExpression);
        StringAssert.Contains("$ifNull", mapNameExpression);
        StringAssert.Contains("$in", mapNameExpression);
    }

    private static BsonDocument InvokePrivateBsonDocument(string methodName, string fieldName)
    {
        var method = typeof(MapMetadataBackfillCommand).GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static);
        return (BsonDocument)method.Invoke(null, new object[] { fieldName });
    }
}
