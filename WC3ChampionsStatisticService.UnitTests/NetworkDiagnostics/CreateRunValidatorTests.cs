using System.Linq;
using NUnit.Framework;
using NUnit.Framework.Legacy;
using W3ChampionsStatisticService.NetworkDiagnostics.Runs;

namespace WC3ChampionsStatisticService.Tests.NetworkDiagnostics;

[TestFixture]
public class CreateRunValidatorTests
{
    private static CreateRunRequest Valid() => CreateRunValidator.Normalize(new CreateRunRequest
    {
        Audience = new RunAudience { Kind = AudienceKind.Users, BattleTags = ["Name#1234"] },
        Targets = new RunTargets { FloNodeIds = [12] },
        Methods = ["IcmpMtr", "TcpPing"],
    });

    private static string Validate(CreateRunRequest r) => CreateRunValidator.Validate(CreateRunValidator.Normalize(r));

    [Test]
    public void Valid_PassesAndNormalizes()
    {
        var r = Valid();
        ClassicAssert.IsNull(CreateRunValidator.Validate(r));
        ClassicAssert.AreEqual(60, r.WindowSeconds);
        ClassicAssert.IsNotNull(r.Targets.CoreServers);
        ClassicAssert.IsNotNull(r.Targets.CustomTargets);
    }

    [Test]
    public void Normalize_DefaultsCustomPortTo443_AndDedupesTagsAndMethods()
    {
        var r = CreateRunValidator.Normalize(Valid() with
        {
            Audience = new RunAudience { Kind = AudienceKind.Users, BattleTags = ["A#1234", "A#1234", "B#5678"] },
            Targets = new RunTargets { CustomTargets = [new CustomTarget { Ip = "10.0.0.5" }] },
            Methods = ["TcpPing", "TcpPing"],
        });
        ClassicAssert.AreEqual(443, r.Targets.CustomTargets.Single().TcpPort);
        ClassicAssert.AreEqual(new[] { "A#1234", "B#5678" }, r.Audience.BattleTags);
        ClassicAssert.AreEqual(new[] { "TcpPing" }, r.Methods);
    }

    [Test] public void MissingAudience() => ClassicAssert.AreEqual("audience is required", Validate(Valid() with { Audience = null }));
    [Test] public void MissingTargets() => ClassicAssert.AreEqual("targets is required", Validate(Valid() with { Targets = null }));
    [Test] public void EmptyMethods() => ClassicAssert.AreEqual("methods must not be empty", Validate(Valid() with { Methods = [] }));
    [Test] public void UnknownMethod() => ClassicAssert.AreEqual("unknown method: Ping", Validate(Valid() with { Methods = ["Ping"] }));

    [TestCase(29)]
    [TestCase(301)]
    public void WindowOutOfRange(int s) => ClassicAssert.AreEqual("windowSeconds must be in 30-300", Validate(Valid() with { WindowSeconds = s }));

    [TestCase(30)]
    [TestCase(300)]
    public void WindowBounds(int s) => ClassicAssert.IsNull(Validate(Valid() with { WindowSeconds = s }));

    [Test]
    public void Users_NeedOneToFiveHundredTags()
    {
        ClassicAssert.AreEqual("battleTags must hold 1-500 tags", Validate(Valid() with { Audience = new RunAudience { Kind = AudienceKind.Users, BattleTags = [] } }));
        var many = Enumerable.Range(0, 501).Select(i => $"Name#{1000 + i}").ToList();
        ClassicAssert.AreEqual("battleTags must hold 1-500 tags", Validate(Valid() with { Audience = new RunAudience { Kind = AudienceKind.Users, BattleTags = many } }));
    }

    [TestCase("name")]
    [TestCase("N#1234")]
    [TestCase("Name#12")]
    [TestCase("Na me#1234")]
    [TestCase("Name#1234567")]
    public void InvalidTag(string tag) =>
        ClassicAssert.AreEqual($"invalid battleTag: {tag}", Validate(Valid() with { Audience = new RunAudience { Kind = AudienceKind.Users, BattleTags = [tag] } }));

    [Test]
    public void TagIsNotCaseFolded() =>
        ClassicAssert.AreEqual(new[] { "name#1234", "Name#1234" },
            CreateRunValidator.Normalize(Valid() with { Audience = new RunAudience { Kind = AudienceKind.Users, BattleTags = ["name#1234", "Name#1234"] } }).Audience.BattleTags);

    [TestCase(null)]
    [TestCase(0)]
    public void SampleCountBelowOne(int? count) =>
        ClassicAssert.AreEqual("count must be >= 1", Validate(Valid() with { Audience = new RunAudience { Kind = AudienceKind.SampleCount, Count = count } }));

    [TestCase(0.0)]
    [TestCase(100.5)]
    public void PercentOutOfRange(double p) =>
        ClassicAssert.AreEqual("percent must be in (0, 100]", Validate(Valid() with { Audience = new RunAudience { Kind = AudienceKind.SamplePercent, Percent = p } }));

    [Test] public void PercentHundredOk() => ClassicAssert.IsNull(Validate(Valid() with { Audience = new RunAudience { Kind = AudienceKind.SamplePercent, Percent = 100 } }));
    [Test] public void AllOk() => ClassicAssert.IsNull(Validate(Valid() with { Audience = new RunAudience { Kind = AudienceKind.All } }));
    [Test] public void UnknownKind() => ClassicAssert.AreEqual("unknown audience kind", Validate(Valid() with { Audience = new RunAudience { Kind = "Everyone" } }));

    [Test]
    public void NoTargets() => ClassicAssert.AreEqual("at least one target is required", Validate(Valid() with { Targets = new RunTargets() }));

    [Test]
    public void GatewayAloneIsATarget() => ClassicAssert.IsNull(Validate(Valid() with { Targets = new RunTargets { IncludeDefaultGateway = true } }));

    [TestCase("10.0.0", 443, "invalid custom target ip: 10.0.0")]
    [TestCase("10.0.0.5", 0, "custom target port must be in 1-65535")]
    [TestCase("10.0.0.5", 65536, "custom target port must be in 1-65535")]
    public void BadCustomTarget(string ip, int port, string expected) =>
        ClassicAssert.AreEqual(expected, Validate(Valid() with { Targets = new RunTargets { CustomTargets = [new CustomTarget { Ip = ip, TcpPort = port }] } }));

    [Test]
    public void NullCustomTargetElement_Is400_NotAnException() =>
        ClassicAssert.AreEqual("invalid custom target", Validate(Valid() with { Targets = new RunTargets { CustomTargets = [null] } }));

    [Test]
    public void NullCoreServerElement_IsRejected() =>
        ClassicAssert.AreEqual("invalid core server key", Validate(Valid() with { Targets = new RunTargets { CoreServers = [null] } }));

    [Test]
    public void NullBaselineElement_IsRejected() =>
        ClassicAssert.AreEqual("invalid baseline key", Validate(Valid() with { Targets = new RunTargets { Baselines = [""] } }));

    [Test]
    public void NullTargetLists_AreNormalizedAndMeanNoTargets() =>
        ClassicAssert.AreEqual("at least one target is required", Validate(Valid() with { Targets = new RunTargets { FloNodeIds = null, CoreServers = null, Baselines = null, CustomTargets = null } }));

    [Test]
    public void Validate_OnNonNormalizedNullLists_DoesNotThrow() =>
        ClassicAssert.AreEqual("at least one target is required", CreateRunValidator.Validate(Valid() with { Targets = new RunTargets() }));

    [Test]
    public void NullMethodElement_IsUnknownMethod() =>
        ClassicAssert.AreEqual("unknown method: null", Validate(Valid() with { Methods = [null] }));

    [Test]
    public void NullMethods_Rejected() => ClassicAssert.AreEqual("methods must not be empty", Validate(Valid() with { Methods = null }));

    [Test]
    public void NullBattleTagElement_IsInvalidBattleTag() =>
        ClassicAssert.AreEqual("invalid battleTag: null", Validate(Valid() with { Audience = new RunAudience { Kind = AudienceKind.Users, BattleTags = [null] } }));

    [Test]
    public void NullBattleTagList_IsRejected() =>
        ClassicAssert.AreEqual("battleTags must hold 1-500 tags", Validate(Valid() with { Audience = new RunAudience { Kind = AudienceKind.Users, BattleTags = null } }));

    [Test]
    public void NullAudienceKind_IsUnknown() =>
        ClassicAssert.AreEqual("unknown audience kind", Validate(Valid() with { Audience = new RunAudience() }));

    [Test]
    public void PrivateCustomIpIsAllowed() =>
        ClassicAssert.IsNull(Validate(Valid() with { Targets = new RunTargets { CustomTargets = [new CustomTarget { Ip = "192.168.0.10", TcpPort = 22 }] } }));

    [Test]
    public void TooManyCustomTargets()
    {
        var custom = Enumerable.Range(0, 51).Select(i => new CustomTarget { Ip = $"10.0.0.{i}", TcpPort = 443 }).ToList();
        ClassicAssert.AreEqual("at most 50 custom targets", Validate(Valid() with { Targets = new RunTargets { CustomTargets = custom } }));
    }
}
