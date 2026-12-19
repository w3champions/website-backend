using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using W3C.Domain.MatchmakingService;

namespace WC3ChampionsStatisticService.Tests.Admin;

[TestFixture]
public class MatchmakingServiceClientCommercialLicenseTests
{
    private const string TaggedPlayerJson =
        "{\"battleTag\":\"Grubby#1234\",\"note\":\"Streams for money\",\"notify\":true,\"createdBy\":\"Admin#1\",\"createdAt\":\"2026-10-08T10:00:00.000Z\",\"updatedBy\":\"Admin#2\",\"updatedAt\":\"2026-10-08T11:00:00.000Z\",\"restrictions\":{\"asPlayer\":true,\"asObserver\":false,\"floTv\":\"custom\",\"includeSmurfs\":true}}";

    private static readonly string ExpectedAdminSecret = AdminSecretTestEnvironment.Secret;

    private static MatchmakingServiceClient CreateClient(StubMatchmakingHandler handler) =>
        new(new StubHttpClientFactory(new HttpClient(handler)));

    [Test]
    public async Task GetTaggedPlayersParsesDtosAndSendsAdminSecret()
    {
        var handler = new StubMatchmakingHandler(HttpStatusCode.OK, $"[{TaggedPlayerJson}]");

        var players = await CreateClient(handler).GetCommercialLicenseTaggedPlayers();

        Assert.That(handler.Requests, Has.Count.EqualTo(1));
        Assert.That(handler.Requests[0].Method, Is.EqualTo(HttpMethod.Get));
        Assert.That(handler.Requests[0].Headers.GetValues("x-admin-secret"), Is.EqualTo(new[] { ExpectedAdminSecret }));
        Assert.That(handler.Requests[0].RequestUri!.AbsolutePath, Does.EndWith("/admin/commercial-license/tagged-players"));
        Assert.That(players, Has.Count.EqualTo(1));
        Assert.That(players[0].battleTag, Is.EqualTo("Grubby#1234"));
        Assert.That(players[0].note, Is.EqualTo("Streams for money"));
        Assert.That(players[0].notify, Is.True);
        Assert.That(players[0].createdBy, Is.EqualTo("Admin#1"));
        Assert.That(players[0].updatedBy, Is.EqualTo("Admin#2"));
        Assert.That(players[0].createdAt, Is.EqualTo(new DateTime(2026, 10, 8, 10, 0, 0, DateTimeKind.Utc)));
        Assert.That(players[0].updatedAt, Is.EqualTo(new DateTime(2026, 10, 8, 11, 0, 0, DateTimeKind.Utc)));
        Assert.That(players[0].Restrictions, Is.Not.Null);
        Assert.That(players[0].Restrictions.AsPlayer, Is.True);
        Assert.That(players[0].Restrictions.AsObserver, Is.False);
        Assert.That(players[0].Restrictions.FloTv, Is.EqualTo("custom"));
        Assert.That(players[0].Restrictions.IncludeSmurfs, Is.True);
    }

    [Test]
    public async Task GetTaggedPlayersReturnsEmptyListForEmptyBody()
    {
        var handler = new StubMatchmakingHandler(HttpStatusCode.OK, "");

        var players = await CreateClient(handler).GetCommercialLicenseTaggedPlayers();

        Assert.That(players, Is.Empty);
    }

    [Test]
    public async Task UpsertEscapesBattleTagAndSendsCamelCaseBody()
    {
        var handler = new StubMatchmakingHandler(HttpStatusCode.OK, TaggedPlayerJson);

        var result = await CreateClient(handler).UpsertCommercialLicenseTaggedPlayer("Grubby#1234", new CommercialLicenseTaggedPlayerRequest
        {
            note = "Streams for money",
            notify = true,
            actingBattleTag = "Admin#1",
        });

        Assert.That(handler.Requests, Has.Count.EqualTo(1));
        Assert.That(handler.Requests[0].Method, Is.EqualTo(HttpMethod.Put));
        Assert.That(handler.Requests[0].Headers.GetValues("x-admin-secret"), Is.EqualTo(new[] { ExpectedAdminSecret }));
        Assert.That(handler.Requests[0].RequestUri!.AbsolutePath, Does.EndWith("/admin/commercial-license/tagged-players/Grubby%231234"));

        var body = JObject.Parse(handler.RequestBodies[0]);
        Assert.That(body["note"]!.Value<string>(), Is.EqualTo("Streams for money"));
        Assert.That(body["notify"]!.Value<bool>(), Is.True);
        Assert.That(body["actingBattleTag"]!.Value<string>(), Is.EqualTo("Admin#1"));

        Assert.That(result.battleTag, Is.EqualTo("Grubby#1234"));
    }

    [Test]
    public async Task UpsertSendsNestedCamelCaseRestrictionsAndParsesThemFromTheResult()
    {
        var handler = new StubMatchmakingHandler(HttpStatusCode.OK, TaggedPlayerJson);

        var result = await CreateClient(handler).UpsertCommercialLicenseTaggedPlayer("Grubby#1234", new CommercialLicenseTaggedPlayerRequest
        {
            note = "n",
            notify = false,
            actingBattleTag = "Admin#1",
            Restrictions = new CommercialLicenseRestrictions { AsPlayer = true, AsObserver = false, FloTv = "custom" },
        });

        var restrictions = JObject.Parse(handler.RequestBodies[0])["restrictions"];
        Assert.That(restrictions, Is.Not.Null);
        Assert.That(restrictions!["asPlayer"]!.Value<bool>(), Is.True);
        Assert.That(restrictions["asObserver"]!.Value<bool>(), Is.False);
        Assert.That(restrictions["floTv"]!.Value<string>(), Is.EqualTo("custom"));

        Assert.That(result.Restrictions, Is.Not.Null);
        Assert.That(result.Restrictions.AsPlayer, Is.True);
        Assert.That(result.Restrictions.FloTv, Is.EqualTo("custom"));
    }

    [Test]
    public async Task UpsertOmitsRestrictionsWhenNull()
    {
        var handler = new StubMatchmakingHandler(HttpStatusCode.OK, TaggedPlayerJson);

        await CreateClient(handler).UpsertCommercialLicenseTaggedPlayer("Grubby#1234", new CommercialLicenseTaggedPlayerRequest
        {
            note = "n",
            notify = false,
            actingBattleTag = "Admin#1",
        });

        // NullValueHandling.Ignore: matchmaking sees no key and keeps the stored restrictions.
        Assert.That(JObject.Parse(handler.RequestBodies[0]).ContainsKey("restrictions"), Is.False);
    }

    [Test]
    public async Task UpsertSendsIncludeSmurfsWhenSet()
    {
        var handler = new StubMatchmakingHandler(HttpStatusCode.OK, TaggedPlayerJson);

        await CreateClient(handler).UpsertCommercialLicenseTaggedPlayer("Grubby#1234", new CommercialLicenseTaggedPlayerRequest
        {
            note = "n",
            notify = false,
            actingBattleTag = "Admin#1",
            Restrictions = new CommercialLicenseRestrictions { AsPlayer = true, AsObserver = false, FloTv = "none", IncludeSmurfs = true },
        });

        var restrictions = JObject.Parse(handler.RequestBodies[0])["restrictions"];
        Assert.That(restrictions!["includeSmurfs"]!.Value<bool>(), Is.True);
    }

    [Test]
    public async Task UpsertOmitsIncludeSmurfsWhenNull()
    {
        var handler = new StubMatchmakingHandler(HttpStatusCode.OK, TaggedPlayerJson);

        await CreateClient(handler).UpsertCommercialLicenseTaggedPlayer("Grubby#1234", new CommercialLicenseTaggedPlayerRequest
        {
            note = "n",
            notify = false,
            actingBattleTag = "Admin#1",
            Restrictions = new CommercialLicenseRestrictions { AsPlayer = true, AsObserver = false, FloTv = "none" },
        });

        // NullValueHandling.Ignore: matchmaking sees no key and keeps the stored value.
        var restrictions = JObject.Parse(handler.RequestBodies[0])["restrictions"];
        Assert.That(restrictions, Is.Not.Null.And.InstanceOf<JObject>(), "restrictions must be forwarded as an object");
        Assert.That(((JObject)restrictions!).ContainsKey("includeSmurfs"), Is.False);
    }

    [Test]
    public async Task UpsertSurfacesMatchmakingValidationErrorMessage()
    {
        var handler = new StubMatchmakingHandler(HttpStatusCode.BadRequest, "{\"error\":\"note must be at most 500 characters\"}");

        var ex = await Assert.ThrowsAsync<HttpRequestException>(async () =>
            await CreateClient(handler).UpsertCommercialLicenseTaggedPlayer("Grubby#1234", new CommercialLicenseTaggedPlayerRequest
            {
                note = new string('x', 501),
                notify = false,
                actingBattleTag = "Admin#1",
            }));

        Assert.That(ex!.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(ex.Message, Is.EqualTo("note must be at most 500 characters"));
    }

    [Test]
    public async Task ServerErrorMessageFromMatchmakingIsNotForwarded()
    {
        var handler = new StubMatchmakingHandler(HttpStatusCode.InternalServerError, "{\"error\":\"connect ECONNREFUSED mongo-internal:27017\"}");

        var ex = await Assert.ThrowsAsync<HttpRequestException>(async () =>
            await CreateClient(handler).GetCommercialLicenseTaggedPlayers());

        Assert.That(ex!.StatusCode, Is.EqualTo(HttpStatusCode.InternalServerError));
        Assert.That(ex.Message, Is.EqualTo(new HttpRequestException().Message));
    }

    [Test]
    public async Task DeleteEscapesBattleTagAndAcceptsNoContent()
    {
        var handler = new StubMatchmakingHandler(HttpStatusCode.NoContent);

        await CreateClient(handler).DeleteCommercialLicenseTaggedPlayer("Grubby#1234");

        Assert.That(handler.Requests, Has.Count.EqualTo(1));
        Assert.That(handler.Requests[0].Method, Is.EqualTo(HttpMethod.Delete));
        Assert.That(handler.Requests[0].Headers.GetValues("x-admin-secret"), Is.EqualTo(new[] { ExpectedAdminSecret }));
        Assert.That(handler.Requests[0].RequestUri!.AbsolutePath, Does.EndWith("/admin/commercial-license/tagged-players/Grubby%231234"));
    }

    [Test]
    public async Task ServerErrorWithLegacyErrorsArrayIsNotForwarded()
    {
        var handler = new StubMatchmakingHandler(HttpStatusCode.InternalServerError, "{\"errors\":[{\"msg\":\"Admin API is not configured\",\"param\":\"p\"}]}");

        var ex = await Assert.ThrowsAsync<HttpRequestException>(async () =>
            await CreateClient(handler).GetCommercialLicenseTaggedPlayers());

        Assert.That(ex!.StatusCode, Is.EqualTo(HttpStatusCode.InternalServerError));
        Assert.That(ex.Message, Is.EqualTo(new HttpRequestException().Message));
    }

    [Test]
    public async Task DeleteOfUntaggedPlayerThrowsNotFoundEvenWithEmptyBody()
    {
        var handler = new StubMatchmakingHandler(HttpStatusCode.NotFound);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(async () =>
            await CreateClient(handler).DeleteCommercialLicenseTaggedPlayer("Nobody#1"));

        Assert.That(ex!.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [TestCase(HttpStatusCode.BadGateway, "<html>502 Bad Gateway</html>")]
    [TestCase(HttpStatusCode.InternalServerError, "plain text failure")]
    [TestCase(HttpStatusCode.BadRequest, "{\"error\":{\"code\":1}}")]
    [TestCase(HttpStatusCode.BadRequest, "[1,2]")]
    public async Task NonStandardErrorBodiesStillThrowHttpRequestExceptionWithStatusCode(HttpStatusCode status, string body)
    {
        var handler = new StubMatchmakingHandler(status, body);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(async () =>
            await CreateClient(handler).DeleteCommercialLicenseTaggedPlayer("Grubby#1234"));

        Assert.That(ex!.StatusCode, Is.EqualTo(status));
    }

    [Test]
    public async Task LegacyErrorsArrayShapeIsStillFormattedAsParamAndMessage()
    {
        var handler = new StubMatchmakingHandler(HttpStatusCode.BadRequest, "{\"errors\":[{\"msg\":\"m\",\"param\":\"p\"}]}");

        var ex = await Assert.ThrowsAsync<HttpRequestException>(async () =>
            await CreateClient(handler).GetCommercialLicenseTaggedPlayers());

        Assert.That(ex!.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(ex.Message, Is.EqualTo("p m"));
    }

    [Test]
    public async Task ErrorBodyWithNeitherErrorsNorErrorStillThrowsWithStatusCode()
    {
        var handler = new StubMatchmakingHandler(HttpStatusCode.Forbidden, "{}");

        var ex = await Assert.ThrowsAsync<HttpRequestException>(async () =>
            await CreateClient(handler).GetCommercialLicenseTaggedPlayers());

        Assert.That(ex!.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        // No custom message leaked from the empty body: same as the framework default.
        Assert.That(ex.Message, Is.EqualTo(new HttpRequestException().Message));
    }

    [Test]
    public async Task GetTaggedPlayersParsesCommercialEventNotice()
    {
        var json = TaggedPlayerJson.Replace("\"notify\":true,", "\"notify\":true,\"commercialEventNotice\":true,");
        var handler = new StubMatchmakingHandler(HttpStatusCode.OK, $"[{json}]");

        var players = await CreateClient(handler).GetCommercialLicenseTaggedPlayers();

        Assert.That(players[0].CommercialEventNotice, Is.True);
    }

    [Test]
    public async Task GetTaggedPlayersReadsMissingCommercialEventNoticeAsFalse()
    {
        var handler = new StubMatchmakingHandler(HttpStatusCode.OK, $"[{TaggedPlayerJson}]");

        var players = await CreateClient(handler).GetCommercialLicenseTaggedPlayers();

        Assert.That(players[0].CommercialEventNotice, Is.False);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task UpsertSendsCommercialEventNoticeWhenSet(bool commercialEventNotice)
    {
        var handler = new StubMatchmakingHandler(HttpStatusCode.OK, TaggedPlayerJson);

        await CreateClient(handler).UpsertCommercialLicenseTaggedPlayer("Grubby#1234", new CommercialLicenseTaggedPlayerRequest
        {
            note = "n",
            notify = false,
            actingBattleTag = "Admin#1",
            CommercialEventNotice = commercialEventNotice,
        });

        Assert.That(JObject.Parse(handler.RequestBodies[0])["commercialEventNotice"]!.Value<bool>(), Is.EqualTo(commercialEventNotice));
    }

    [Test]
    public async Task UpsertOmitsCommercialEventNoticeWhenNull()
    {
        var handler = new StubMatchmakingHandler(HttpStatusCode.OK, TaggedPlayerJson);

        await CreateClient(handler).UpsertCommercialLicenseTaggedPlayer("Grubby#1234", new CommercialLicenseTaggedPlayerRequest
        {
            note = "n",
            notify = false,
            actingBattleTag = "Admin#1",
        });

        // Omitted, so matchmaking keeps the stored value (false for a new tag).
        Assert.That(JObject.Parse(handler.RequestBodies[0]).ContainsKey("commercialEventNotice"), Is.False);
    }
}
