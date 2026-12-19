using NUnit.Framework;
using NUnit.Framework.Legacy;
using W3ChampionsStatisticService.WebApi.Authorization;

namespace WC3ChampionsStatisticService.Tests.Auth;

[TestFixture]
public class MetricsCredentialsTests
{
    [Test]
    public void MatchingCredentials_Accepted()
    {
        ClassicAssert.IsTrue(BasicAuthConfiguration.CredentialsMatch("admin", "admin", "admin", "admin"));
    }

    [TestCase("admin", "wrong")]
    [TestCase("wrong", "admin")]
    [TestCase("admin", "admi")]
    [TestCase("admin", "")]
    [TestCase(null, null)]
    public void MismatchingCredentials_Rejected(string username, string password)
    {
        ClassicAssert.IsFalse(BasicAuthConfiguration.CredentialsMatch("admin", "admin", username, password));
    }
}
