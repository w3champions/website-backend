using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using NUnit.Framework;
using NUnit.Framework.Legacy;
using W3C.Contracts.Admin.Permission;
using W3C.Domain.Tracing;
using W3ChampionsStatisticService.NetworkDiagnostics;
using W3ChampionsStatisticService.NetworkDiagnostics.Api;
using W3ChampionsStatisticService.NetworkDiagnostics.Results;
using W3ChampionsStatisticService.NetworkDiagnostics.Runs;
using W3ChampionsStatisticService.WebApi.ActionFilters;

namespace WC3ChampionsStatisticService.Tests.NetworkDiagnostics;

[TestFixture]
public class NetworkDiagnosticsAdminControllerTests
{
    private const string ValidBody = """{"audience":{"kind":"SampleCount","count":5},"targets":{"floNodeIds":[12],"customTargets":[{"ip":"10.0.0.5"}]},"methods":["IcmpMtr"],"windowSeconds":90,"unknownProperty":1}""";

    private Mock<INetworkDiagnosticsRunService> _service;
    private Mock<INetworkDiagnosticsQueryService> _queries;
    private NetworkDiagnosticsAdminController _controller;
    private ListLogger<NetworkDiagnosticsAdminController> _log;

    [SetUp]
    public void SetUp()
    {
        // Strict: an action that answers 400 on its own must not have reached the service.
        _service = new Mock<INetworkDiagnosticsRunService>(MockBehavior.Strict);
        _queries = new Mock<INetworkDiagnosticsQueryService>(MockBehavior.Strict);
        _log = new ListLogger<NetworkDiagnosticsAdminController>();
        _controller = new NetworkDiagnosticsAdminController(_service.Object, _queries.Object, _log)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
    }

    private void Body(Stream body, string contentType = "application/json")
    {
        _controller.Request.Body = body;
        _controller.Request.ContentType = contentType;
    }

    private void Body(string json, string contentType = "application/json") => Body(new MemoryStream(Encoding.UTF8.GetBytes(json)), contentType);

    private static string Json(IActionResult result) =>
        JsonSerializer.Serialize(((ObjectResult)result).Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    [Test]
    public async Task CreateRun_ReadsTheCamelCaseBody_PassesTheActingAdminAndMapsTheStatus()
    {
        CreateRunRequest seen = null;
        _service.Setup(s => s.CreateRunAsync(It.IsAny<CreateRunRequest>(), "Admin#1"))
            .Callback<CreateRunRequest, string>((r, _) => seen = r).ReturnsAsync(new NetDiagResult(201, new { id = "r1" }));
        Body(ValidBody);

        var result = (ObjectResult)await _controller.CreateRun("Admin#1");

        ClassicAssert.AreEqual(201, result.StatusCode);
        ClassicAssert.AreEqual("""{"id":"r1"}""", Json(result));
        ClassicAssert.AreEqual(AudienceKind.SampleCount, seen.Audience.Kind);
        ClassicAssert.AreEqual(5, seen.Audience.Count);
        ClassicAssert.AreEqual(new[] { 12 }, seen.Targets.FloNodeIds);
        ClassicAssert.AreEqual("10.0.0.5", seen.Targets.CustomTargets.Single().Ip);
        ClassicAssert.AreEqual(new[] { "IcmpMtr" }, seen.Methods);
        ClassicAssert.AreEqual(90, seen.WindowSeconds);
    }

    // No [ApiController] and no [FromBody]: the content type never decides whether the body is read (no 415, no 500).
    [TestCase("text/plain")]
    [TestCase(null)]
    public async Task CreateRun_AnyContentType_IsReadAsJson(string contentType)
    {
        _service.Setup(s => s.CreateRunAsync(It.Is<CreateRunRequest>(r => r.WindowSeconds == 90), "Admin#1")).ReturnsAsync(NetDiagResult.Created(new { }));
        Body(ValidBody, contentType);

        ClassicAssert.AreEqual(201, ((ObjectResult)await _controller.CreateRun("Admin#1")).StatusCode);
    }

    [TestCase("{")]
    [TestCase("not json")]
    [TestCase("[]")]
    [TestCase("5")]
    [TestCase("""{"windowSeconds":"abc"}""")]
    [TestCase("""{"windowSeconds":99999999999}""")]
    [TestCase("""{"targets":{"floNodeIds":[null]}}""")]
    [TestCase("""{"targets":{"floNodeIds":"12"}}""")]
    [TestCase("""{"audience":[]}""")]
    [TestCase("""{"allowDuringGame":null}""")]
    public async Task CreateRun_MalformedJson_400InvalidJson_WithoutCallingTheService(string body)
    {
        Body(body);

        var result = (ObjectResult)await _controller.CreateRun("Admin#1");

        ClassicAssert.AreEqual(400, result.StatusCode);
        ClassicAssert.AreEqual("""{"error":"invalid_json"}""", Json(result));
    }

    [Test]
    public async Task CreateRun_InvalidUtf8_400InvalidJson()
    {
        // {"methods":["<0xFF>"]}
        Body(new MemoryStream([.. Encoding.ASCII.GetBytes("{\"methods\":[\""), 0xFF, .. Encoding.ASCII.GetBytes("\"]}")]));

        ClassicAssert.AreEqual("""{"error":"invalid_json"}""", Json(await _controller.CreateRun("Admin#1")));
    }

    // An absent body and a JSON null reach the service as null; its validator answers 400 "body is required".
    [TestCase("")]
    [TestCase("null")]
    public async Task CreateRun_EmptyOrNullBody_ReachesTheValidatorAsNull(string body)
    {
        _service.Setup(s => s.CreateRunAsync(null, "Admin#1")).ReturnsAsync(NetDiagResult.Error(400, "body is required"));
        Body(body);

        var result = (ObjectResult)await _controller.CreateRun("Admin#1");

        ClassicAssert.AreEqual(400, result.StatusCode);
        ClassicAssert.AreEqual("""{"error":"body is required"}""", Json(result));
    }

    [Test]
    public async Task CreateRun_BodyAtTheCap_IsAccepted()
    {
        _service.Setup(s => s.CreateRunAsync(It.IsAny<CreateRunRequest>(), "Admin#1")).ReturnsAsync(NetDiagResult.Created(new { }));
        var padding = new string(' ', AdminRequests.MaxBodyBytes - ValidBody.Length);
        Body(ValidBody + padding);

        ClassicAssert.AreEqual(201, ((ObjectResult)await _controller.CreateRun("Admin#1")).StatusCode);
    }

    [Test]
    public async Task CreateRun_BodyOverTheCap_400_AndTheRestIsNeverRead()
    {
        var body = new CountingStream(new MemoryStream(new byte[4 * AdminRequests.MaxBodyBytes]));
        Body(body);

        var result = (ObjectResult)await _controller.CreateRun("Admin#1");

        ClassicAssert.AreEqual(400, result.StatusCode);
        ClassicAssert.AreEqual("""{"error":"payload_too_large"}""", Json(result));
        Assert.That(body.BytesRead, Is.LessThanOrEqualTo(AdminRequests.MaxBodyBytes + 1));
    }

    [Test]
    public async Task CreateRun_DeclaredLengthOverTheCap_400_WithoutReadingAnything()
    {
        var body = new CountingStream(new MemoryStream(Encoding.UTF8.GetBytes(ValidBody)));
        Body(body);
        _controller.Request.ContentLength = AdminRequests.MaxBodyBytes + 1;

        ClassicAssert.AreEqual("""{"error":"payload_too_large"}""", Json(await _controller.CreateRun("Admin#1")));
        ClassicAssert.AreEqual(0, body.BytesRead);
    }

    // P8: a query value that does not bind (page=abc, from=yesterday) must not silently run with the default.
    [TestCase("pageSize")]
    [TestCase("page")]
    [TestCase("from")]
    [TestCase("to")]
    public async Task EveryAction_InvalidModelState_400NamingTheParameter(string key)
    {
        _controller.ModelState.AddModelError(key, "The value 'abc' is not valid.");
        Body(ValidBody);
        var expected = $$"""{"error":"invalid query parameter: {{key}}"}""";

        IActionResult[] results =
        [
            await _controller.GetTargets(),
            await _controller.CreateRun("Admin#1"),
            await _controller.ListRuns(null, null, null),
            await _controller.GetRun("r1"),
            await _controller.CancelRun("r1"),
            await _controller.ListMeasurements(new NetDiagQuery()),
            await _controller.GetMeasurement("m1"),
        ];

        foreach (var result in results)
        {
            ClassicAssert.AreEqual(400, ((ObjectResult)result).StatusCode);
            ClassicAssert.AreEqual(expected, Json(result));
        }
    }

    [Test]
    public void InvalidQuery_NamesTheFirstInvalidKey_ClippedAndIgnoresValidEntries()
    {
        // A bound value that carries no error is not a failure, whatever its validation state.
        var state = new ModelStateDictionary();
        state.SetModelValue("createdBy", "Admin#1", "Admin#1");
        ClassicAssert.IsNull(AdminRequests.InvalidQuery(state));

        state.AddModelError("to", "bad");
        state.AddModelError("from", "bad");
        state.AddModelError(new string('x', 500), "bad");

        ClassicAssert.AreEqual("""{"error":"invalid query parameter: from"}""",
            JsonSerializer.Serialize(AdminRequests.InvalidQuery(state).Body, new JsonSerializerOptions(JsonSerializerDefaults.Web)));

        var longOnly = new ModelStateDictionary();
        longOnly.AddModelError(new string('x', 500), "bad");
        var message = JsonSerializer.Serialize(AdminRequests.InvalidQuery(longOnly).Body);
        Assert.That(message.Length, Is.LessThan(120));
    }

    // A5: from/to reach the repository as UTC instants; page is passed through zero-based.
    [Test]
    public async Task ListRuns_ConvertsFromAndToToUtc_AndPassesPagingThrough()
    {
        var utc = new DateTime(2026, 10, 12, 10, 0, 0, DateTimeKind.Utc);
        var unspecified = new DateTime(2026, 10, 12, 10, 0, 0, DateTimeKind.Unspecified);
        var local = utc.ToLocalTime();
        DateTime? seenFrom = null, seenTo = null;
        _service.Setup(s => s.ListRunsAsync("Other#2", It.IsAny<DateTime?>(), It.IsAny<DateTime?>(), 3, 50))
            .Callback<string, DateTime?, DateTime?, int, int>((_, from, to, _, _) => (seenFrom, seenTo) = (from, to))
            .ReturnsAsync(NetDiagResult.Ok(new PageDto<RunDto>([], 0)));

        var result = (ObjectResult)await _controller.ListRuns("Other#2", unspecified, local, 3, 50);

        ClassicAssert.AreEqual(200, result.StatusCode);
        ClassicAssert.AreEqual(utc, seenFrom);
        ClassicAssert.AreEqual(DateTimeKind.Utc, seenFrom!.Value.Kind, "a value without offset is taken as UTC, whatever the server's time zone");
        ClassicAssert.AreEqual(utc, seenTo);
        ClassicAssert.AreEqual(DateTimeKind.Utc, seenTo!.Value.Kind);
    }

    [Test]
    public async Task ListRuns_NoBounds_PassesNulls()
    {
        _service.Setup(s => s.ListRunsAsync(null, null, null, 0, 25)).ReturnsAsync(NetDiagResult.Ok(new PageDto<RunDto>([], 0)));

        ClassicAssert.AreEqual(200, ((ObjectResult)await _controller.ListRuns(null, null, null)).StatusCode);
    }

    [Test]
    public async Task ListMeasurements_PassesTheBoundFilterAndPaging_AndMapsTheBody()
    {
        var filter = new NetDiagQuery { BattleTag = "Name#1234", RunId = ["r1"] };
        _queries.Setup(q => q.ListMeasurementsAsync(filter, 3, 50)).ReturnsAsync(NetDiagResult.Ok(new PageDto<MeasurementSummaryDto>([], 7)));

        var result = (ObjectResult)await _controller.ListMeasurements(filter, 3, 50);

        ClassicAssert.AreEqual((200, """{"items":[],"total":7}"""), (result.StatusCode, Json(result)));
        ClassicAssert.IsFalse(_controller.Response.Headers.ContainsKey("X-NetDiag-Truncated"));
    }

    private static readonly MongoDB.Driver.Core.Connections.ConnectionId Connection =
        new(new MongoDB.Driver.Core.Servers.ServerId(new MongoDB.Driver.Core.Clusters.ClusterId(1), new System.Net.DnsEndPoint("localhost", 27017)));

    private static MongoCommandException CommandError(int code) =>
        new(Connection, "command failed", new BsonDocument("find", "x"), new BsonDocument { { "ok", 0 }, { "code", code } });

    private static readonly object[] ExecutionTimeouts =
    [
        new MongoExecutionTimeoutException(Connection, "operation exceeded time limit"),
        CommandError(50),
    ];

    // Ruling a: a query the server stopped at its time limit is a 503 the caller can retry narrower, on every action.
    [TestCaseSource(nameof(ExecutionTimeouts))]
    public async Task EveryAction_MongoExecutionTimeout_503QueryTimeout(MongoException timeout)
    {
        _queries.Setup(q => q.ListMeasurementsAsync(It.IsAny<NetDiagQuery>(), It.IsAny<int>(), It.IsAny<int>())).ThrowsAsync(timeout);
        _queries.Setup(q => q.GetMeasurementAsync("m1", false)).ThrowsAsync(timeout);
        _service.Setup(s => s.GetRunAsync("r1")).ThrowsAsync(timeout);
        _service.Setup(s => s.ListRunsAsync(null, null, null, 0, 25)).ThrowsAsync(timeout);

        IActionResult[] results =
        [
            await _controller.ListMeasurements(new NetDiagQuery { Method = "TcpPing", BattleTag = "Name#1234", TargetIp = "203.0.113.9" }),
            await _controller.GetMeasurement("m1"),
            await _controller.GetRun("r1"),
            await _controller.ListRuns(null, null, null),
        ];

        foreach (var result in results)
        {
            ClassicAssert.AreEqual((503, """{"error":"query_timeout"}"""), (((ObjectResult)result).StatusCode, Json(result)));
        }
        ClassicAssert.IsFalse(_controller.Response.Headers.ContainsKey("X-NetDiag-Truncated"));

        // One warning per timed-out request names the action, so a slow query shows up in the log. It carries neither
        // filter values nor a BattleTag, and not the driver's message (which can quote the command).
        var warnings = _log.AllText.Split('\n');
        string[] actions = ["ListMeasurements", "GetMeasurement", "GetRun", "ListRuns"];
        ClassicAssert.AreEqual(actions.Length, _log.Count(LogLevel.Warning));
        ClassicAssert.AreEqual(actions.Length, warnings.Length, "one line each: no exception text is attached");
        for (var i = 0; i < actions.Length; i++) StringAssert.Contains($" {actions[i]} ", warnings[i]);
        foreach (var leaked in new[] { "TcpPing", "Name#1234", "203.0.113.9", "command failed", "operation exceeded" })
        {
            StringAssert.DoesNotContain(leaked, _log.AllText);
        }
    }

    [Test]
    public async Task AnAnswerThatIsNotATimeout_LogsNothing()
    {
        _service.Setup(s => s.GetRunAsync("r1")).ReturnsAsync(NetDiagResult.Error(404, "not_found"));

        await _controller.GetRun("r1");

        ClassicAssert.AreEqual(0, _log.Count(LogLevel.Warning));
    }

    // A caller that hung up is not a failure of the service: no unhandled exception, no query_timeout.
    [Test]
    public async Task ClientGone_CancelledQuery_Answers499()
    {
        using var gone = new CancellationTokenSource();
        var token = gone.Token;
        _controller.HttpContext.RequestAborted = token;
        gone.Cancel();
        _queries.Setup(q => q.AggregateAsync(It.IsAny<NetDiagQuery>(), "path", token)).ThrowsAsync(new OperationCanceledException(token));
        _queries.Setup(q => q.GetObservationsAsync(It.IsAny<NetDiagQuery>(), null, 1000, token)).ThrowsAsync(new TaskCanceledException());
        _queries.Setup(q => q.OpenObservationStreamAsync(It.IsAny<NetDiagQuery>(), null, 1000, token)).ThrowsAsync(new OperationCanceledException(token));

        IActionResult[] results =
        [
            await _controller.Aggregate(new NetDiagQuery(), "path"),
            await _controller.GetObservations(new NetDiagQuery()),
            await _controller.GetObservations(new NetDiagQuery(), format: "csv"),
        ];

        foreach (var result in results)
        {
            ClassicAssert.AreEqual(499, ((StatusCodeResult)result).StatusCode);
        }
    }

    [Test]
    public async Task Cancellation_NotFromTheCaller_StaysAnError()
    {
        _queries.Setup(q => q.AggregateAsync(It.IsAny<NetDiagQuery>(), "path", It.IsAny<CancellationToken>())).ThrowsAsync(new OperationCanceledException());

        await Assert.ThrowsAsync<OperationCanceledException>(() => _controller.Aggregate(new NetDiagQuery(), "path"));
    }

    [Test]
    public async Task GetObservations_Streamed_SetsTheCursorHeaderAndTheStreamResult()
    {
        var rows = new FakeCursor<NetworkDiagnosticObservation>();
        _queries.Setup(q => q.OpenObservationStreamAsync(It.IsAny<NetDiagQuery>(), "c", 7, It.IsAny<CancellationToken>()))
            .ReturnsAsync(NetDiagResult.Ok(new ObservationStream(rows, "next")));

        var result = await _controller.GetObservations(new NetDiagQuery(), "c", 7, "ndjson");

        ClassicAssert.IsInstanceOf<ObservationStreamResult>(result);
        ClassicAssert.AreEqual("next", _controller.Response.Headers["X-Next-Cursor"].ToString());
        ClassicAssert.AreEqual("X-Next-Cursor", NetDiagConstants.NextCursorHeader);
    }

    // Only the time limit is mapped: any other database error stays an error.
    [Test]
    public async Task OtherMongoErrors_AreNotTurnedInto503()
    {
        _queries.Setup(q => q.GetMeasurementAsync("m1", false)).ThrowsAsync(CommandError(13));
        _queries.Setup(q => q.GetMeasurementAsync("m2", false)).ThrowsAsync(new MongoException("connection lost"));

        await Assert.ThrowsAsync<MongoCommandException>(() => _controller.GetMeasurement("m1"));
        await Assert.ThrowsAsync<MongoException>(() => _controller.GetMeasurement("m2"));
    }

    [Test]
    public async Task ListMeasurements_Defaults_AreTheFirstPageOf25()
    {
        _queries.Setup(q => q.ListMeasurementsAsync(It.IsAny<NetDiagQuery>(), 0, 25)).ReturnsAsync(NetDiagResult.Ok(new PageDto<MeasurementSummaryDto>([], 0)));

        ClassicAssert.AreEqual(200, ((ObjectResult)await _controller.ListMeasurements(new NetDiagQuery())).StatusCode);
    }

    // P6: a bounded lookup that hit its limit is announced in a header; the body keeps its C6 shape.
    [Test]
    public async Task ListMeasurements_TruncatedResult_SetsTheHeader_AndKeepsTheBody()
    {
        _queries.Setup(q => q.ListMeasurementsAsync(It.IsAny<NetDiagQuery>(), 0, 25))
            .ReturnsAsync(NetDiagResult.Ok(new PageDto<MeasurementSummaryDto>([], 0)) with { Truncated = true });

        var result = (ObjectResult)await _controller.ListMeasurements(new NetDiagQuery { TargetKey = "flo:12" });

        ClassicAssert.AreEqual((200, """{"items":[],"total":0}"""), (result.StatusCode, Json(result)));
        ClassicAssert.AreEqual("true", _controller.Response.Headers["X-NetDiag-Truncated"].ToString());
        ClassicAssert.AreEqual("X-NetDiag-Truncated", NetDiagConstants.TruncatedHeader);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task GetMeasurement_PassesIdAndRaw_AndMapsStatusAndBody(bool raw)
    {
        _queries.Setup(q => q.GetMeasurementAsync("m1", raw)).ReturnsAsync(NetDiagResult.Error(404, "not_found"));

        var result = (ObjectResult)await _controller.GetMeasurement("m1", raw);

        ClassicAssert.AreEqual((404, """{"error":"not_found"}"""), (result.StatusCode, Json(result)));
    }

    [Test]
    public async Task GetMeasurement_RawDefaultsToFalse()
    {
        _queries.Setup(q => q.GetMeasurementAsync("m1", false)).ReturnsAsync(NetDiagResult.Ok(new { }));

        ClassicAssert.AreEqual(200, ((ObjectResult)await _controller.GetMeasurement("m1")).StatusCode);
    }

    [Test]
    public async Task Targets_GetRun_Cancel_MapStatusAndBody()
    {
        _service.Setup(s => s.GetTargetsAsync()).ReturnsAsync(NetDiagResult.Error(502, "matchmaking_unavailable"));
        _service.Setup(s => s.GetRunAsync("r1")).ReturnsAsync(NetDiagResult.Error(404, "not_found"));
        _service.Setup(s => s.CancelRunAsync("r1")).ReturnsAsync(NetDiagResult.Error(409, "already_cancelled"));

        var targets = (ObjectResult)await _controller.GetTargets();
        var run = (ObjectResult)await _controller.GetRun("r1");
        var cancel = (ObjectResult)await _controller.CancelRun("r1");

        ClassicAssert.AreEqual((502, """{"error":"matchmaking_unavailable"}"""), (targets.StatusCode, Json(targets)));
        ClassicAssert.AreEqual((404, """{"error":"not_found"}"""), (run.StatusCode, Json(run)));
        ClassicAssert.AreEqual((409, """{"error":"already_cancelled"}"""), (cancel.StatusCode, Json(cancel)));
    }

    // Every action is admin-only with the Proxies permission.
    [Test]
    public void EveryAction_RequiresTheProxiesPermission_AndRoutesUnderTheC6Base()
    {
        var actions = typeof(NetworkDiagnosticsAdminController).GetMethods()
            .Where(m => m.DeclaringType == typeof(NetworkDiagnosticsAdminController) && m.IsPublic && !m.IsStatic)
            .ToList();

        ClassicAssert.AreEqual(9, actions.Count);
        foreach (var action in actions)
        {
            var filter = action.GetCustomAttributes(typeof(BearerHasPermissionFilter), false).Cast<BearerHasPermissionFilter>().SingleOrDefault();
            ClassicAssert.IsNotNull(filter, action.Name);
            ClassicAssert.AreEqual(EPermission.Proxies, filter.Permission, action.Name);
        }
        // The filter overwrites the "battleTag" argument with the acting admin: only CreateRun takes it, kept out of traces.
        var withBattleTag = actions.Where(a => a.GetParameters().Any(p => p.Name == "battleTag")).ToList();
        ClassicAssert.AreEqual(new[] { nameof(NetworkDiagnosticsAdminController.CreateRun) }, withBattleTag.Select(a => a.Name));
        ClassicAssert.IsNotEmpty(withBattleTag.Single().GetParameters().Single().GetCustomAttributes(typeof(NoTraceAttribute), false));
        var route = (RouteAttribute)typeof(NetworkDiagnosticsAdminController).GetCustomAttributes(typeof(RouteAttribute), false).Single();
        ClassicAssert.AreEqual("api/network-diagnostics", route.Template);
        ClassicAssert.IsEmpty(typeof(NetworkDiagnosticsAdminController).GetCustomAttributes(typeof(ApiControllerAttribute), true));
    }

    [Test]
    public void AsUtc_KeepsUtc_ConvertsLocal_AndTakesUnspecifiedAsUtc()
    {
        var utc = new DateTime(2026, 10, 12, 10, 0, 0, DateTimeKind.Utc);

        ClassicAssert.AreEqual(utc, NetDiagTime.AsUtc(utc));
        ClassicAssert.AreEqual(utc, NetDiagTime.AsUtc(utc.ToLocalTime()));
        ClassicAssert.AreEqual(DateTimeKind.Utc, NetDiagTime.AsUtc(utc.ToLocalTime()).Kind);
        ClassicAssert.AreEqual(utc, NetDiagTime.AsUtc(DateTime.SpecifyKind(utc, DateTimeKind.Unspecified)));
        ClassicAssert.AreEqual(DateTimeKind.Utc, NetDiagTime.AsUtc(DateTime.SpecifyKind(utc, DateTimeKind.Unspecified)).Kind);
    }

    private sealed class CountingStream(Stream inner) : Stream
    {
        public long BytesRead { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(buffer, offset, count);
            BytesRead += read;
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await inner.ReadAsync(buffer, cancellationToken);
            BytesRead += read;
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
