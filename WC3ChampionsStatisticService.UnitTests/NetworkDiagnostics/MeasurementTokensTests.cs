using System.Linq;
using NUnit.Framework;
using NUnit.Framework.Legacy;
using W3ChampionsStatisticService.NetworkDiagnostics;

namespace WC3ChampionsStatisticService.Tests.NetworkDiagnostics;

[TestFixture]
public class MeasurementTokensTests
{
    [Test]
    public void NewToken_Is43CharBase64Url_AndRandom()
    {
        var tokens = Enumerable.Range(0, 1000).Select(_ => MeasurementTokens.NewToken()).ToList();

        Assert.That(tokens, Has.All.Match("^[A-Za-z0-9_-]{43}$"), "256 bits, base64url, no padding");
        ClassicAssert.AreEqual(tokens.Count, tokens.Distinct().Count());
    }

    [Test]
    public void Matches_OnlyTheExactStoredToken()
    {
        var token = MeasurementTokens.NewToken();

        ClassicAssert.IsTrue(MeasurementTokens.Matches(token, token));
        ClassicAssert.IsTrue(MeasurementTokens.Matches(token, new string(token.ToCharArray())), "value equality, not reference equality");
        ClassicAssert.IsFalse(MeasurementTokens.Matches(token, token[..^1] + (token[^1] == 'A' ? 'B' : 'A')), "one character off");
        ClassicAssert.IsFalse(MeasurementTokens.Matches(token, token[..^1]), "too short");
        ClassicAssert.IsFalse(MeasurementTokens.Matches(token, token + "A"), "too long");
        ClassicAssert.IsFalse(MeasurementTokens.Matches(token, new string('A', 500)));
        ClassicAssert.IsFalse(MeasurementTokens.Matches(token, null));
        ClassicAssert.IsFalse(MeasurementTokens.Matches(token, ""));
        ClassicAssert.IsFalse(MeasurementTokens.Matches(null, token), "an assignment without a token never matches");
        ClassicAssert.IsFalse(MeasurementTokens.Matches(null, null));
    }
}
