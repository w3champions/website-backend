using System;
using System.Linq;
using System.Threading.Tasks;
using Mongo2Go;
using MongoDB.Bson;
using MongoDB.Driver;
using NUnit.Framework;
using NUnit.Framework.Legacy;
using W3ChampionsStatisticService.NetworkDiagnostics;
using W3ChampionsStatisticService.NetworkDiagnostics.Persistence;
using W3ChampionsStatisticService.NetworkDiagnostics.Runs;

namespace WC3ChampionsStatisticService.Tests.NetworkDiagnostics;

[TestFixture]
public class NetworkDiagnosticsAssignmentRepositoryMongoTests
{
    private static readonly DateTime Now = new(2026, 10, 12, 12, 0, 0, DateTimeKind.Utc);
    private MongoDbRunner _runner;
    private MongoClient _client;
    private NetworkDiagnosticsAssignmentRepository _repo;

    [SetUp]
    public async Task SetUp()
    {
        _runner = MongoDbRunner.Start();
        _client = new MongoClient(_runner.ConnectionString);
        _repo = new NetworkDiagnosticsAssignmentRepository(_client);
        await _repo.EnsureIndexesAsync();
    }

    [TearDown]
    public void TearDown() => _runner.Dispose();

    private static NetworkDiagnosticAssignment New(string runId = "run-1", string tag = "Name#1234", DateTime? after = null, DateTime? by = null) =>
        AssignmentFactory.Create(runId, tag, after ?? Now.AddMinutes(-1), by ?? Now.AddDays(1));

    [Test]
    public async Task EnsureIndexes_CreatesTtlAndUniqueRunTag()
    {
        var indexes = await (await _client.GetDatabase("W3Champions-Statistic-Service")
            .GetCollection<BsonDocument>(NetDiagConstants.AssignmentsCollection).Indexes.ListAsync()).ToListAsync();

        ClassicAssert.IsTrue(indexes.Any(i => i["key"].AsBsonDocument.Contains("ExpiresAt") && i.GetValue("expireAfterSeconds", -1).ToInt64() == 0));
        ClassicAssert.IsTrue(indexes.Any(i => i["key"].AsBsonDocument.Names.SequenceEqual(["RunId", "BattleTag"]) && i.GetValue("unique", false).ToBoolean()));
    }

    // The WindowEnd sweep of the push loop: only Pending assignments of that run that were never delivered.
    [Test]
    public async Task ExpireUndelivered_ExpiresOnlyNeverDeliveredPendingOnesOfTheRun()
    {
        var undelivered = New(tag: "A#1111");
        var alsoUndelivered = New(tag: "B#2222");
        var delivered = New(tag: "C#3333");
        var submitted = New(tag: "D#4444");
        var otherRun = New(runId: "run-2", tag: "A#1111");
        await _repo.InsertManyAsync([undelivered, alsoUndelivered, delivered, submitted, otherRun]);
        ClassicAssert.IsTrue(await _repo.TryMarkDeliveredAsync(delivered.Id, Now));
        ClassicAssert.IsNotNull(await _repo.TrySubmitAsync(submitted.Id, submitted.BattleTag, Now));

        ClassicAssert.AreEqual(2, await _repo.ExpireUndeliveredAsync("run-1"));
        ClassicAssert.AreEqual(0, await _repo.ExpireUndeliveredAsync("run-1"), "a second sweep finds nothing: the count is exact");

        ClassicAssert.AreEqual(AssignmentStatus.Expired, (await _repo.GetAsync(undelivered.Id)).Status);
        ClassicAssert.AreEqual(AssignmentStatus.Expired, (await _repo.GetAsync(alsoUndelivered.Id)).Status);
        ClassicAssert.AreEqual(AssignmentStatus.Pending, (await _repo.GetAsync(delivered.Id)).Status);
        ClassicAssert.AreEqual(AssignmentStatus.Submitted, (await _repo.GetAsync(submitted.Id)).Status);
        ClassicAssert.AreEqual(AssignmentStatus.Pending, (await _repo.GetAsync(otherRun.Id)).Status);
        // What was expired no longer reaches the dispatcher's push batch.
        ClassicAssert.AreEqual(new[] { otherRun.Id },
            (await _repo.DueUndeliveredAsync(["A#1111", "B#2222", "C#3333", "D#4444"], Now, 500)).Select(a => a.Id).ToArray());
    }

    [Test]
    public async Task TrySubmit_SecondCallFails()
    {
        var a = New();
        await _repo.InsertManyAsync([a]);

        var first = await _repo.TrySubmitAsync(a.Id, a.BattleTag, Now);
        ClassicAssert.IsNull(await _repo.TrySubmitAsync(a.Id, a.BattleTag, Now));

        ClassicAssert.AreEqual(AssignmentStatus.Submitted, first.Status);
        ClassicAssert.AreEqual("run-1", first.RunId);
        var stored = await _repo.GetAsync(a.Id);
        ClassicAssert.AreEqual(AssignmentStatus.Submitted, stored.Status);
        ClassicAssert.AreEqual(Now, stored.SubmittedAt);
    }

    [Test]
    public async Task TrySubmit_RejectsForeignTagAndPastDeliverBy()
    {
        var a = New(by: Now.AddSeconds(-1));
        var b = New(runId: "run-2");
        await _repo.InsertManyAsync([a, b]);

        ClassicAssert.IsNull(await _repo.TrySubmitAsync(a.Id, a.BattleTag, Now), "past deliverBy");
        ClassicAssert.IsNull(await _repo.TrySubmitAsync(b.Id, "Other#1111", Now), "foreign tag");
        ClassicAssert.AreEqual(AssignmentStatus.Pending, (await _repo.GetAsync(b.Id)).Status);
    }

    // A10: the plaintext token round-trips through Mongo, so every re-push sends the same value.
    [Test]
    public async Task Token_IsStoredAndReadBackUnchanged()
    {
        var a = New();
        await _repo.InsertManyAsync([a]);

        ClassicAssert.AreEqual(a.Token, (await _repo.GetAsync(a.Id)).Token);
    }

    [Test]
    public async Task TryMarkDelivered_OnlyTheFirstCallWins()
    {
        var a = New();
        await _repo.InsertManyAsync([a]);

        ClassicAssert.IsTrue(await _repo.TryMarkDeliveredAsync(a.Id, Now));
        ClassicAssert.IsFalse(await _repo.TryMarkDeliveredAsync(a.Id, Now.AddSeconds(5)));
        ClassicAssert.AreEqual(Now, (await _repo.GetAsync(a.Id)).DeliveredAt);
    }

    [Test]
    public async Task TryInsert_DuplicateRunAndTag_ReturnsFalse()
    {
        ClassicAssert.IsTrue(await _repo.TryInsertAsync(New()));
        ClassicAssert.IsFalse(await _repo.TryInsertAsync(New()));
        ClassicAssert.IsTrue(await _repo.ExistsAsync("run-1", "Name#1234"));
        ClassicAssert.AreEqual(new[] { "Name#1234" }, await _repo.AssignedBattleTagsAsync("run-1"));
    }

    [Test]
    public async Task Due_OnlyPendingInsideTheDeliveryWindow()
    {
        var due = New(tag: "A#1111");
        var early = New(tag: "B#2222", after: Now.AddMinutes(1));
        var late = New(tag: "C#3333", by: Now.AddMinutes(-1));
        var delivered = New(tag: "D#4444");
        await _repo.InsertManyAsync([due, early, late, delivered]);
        await _repo.TryMarkDeliveredAsync(delivered.Id, Now);

        ClassicAssert.AreEqual(new[] { due.Id }, (await _repo.DueForAsync("A#1111", Now)).Select(x => x.Id));
        ClassicAssert.IsEmpty(await _repo.DueForAsync("B#2222", Now));
        ClassicAssert.AreEqual(1, (await _repo.DueForAsync("D#4444", Now)).Count, "delivered but pending is re-pushed on reconnect");

        var undelivered = await _repo.DueUndeliveredAsync(["A#1111", "B#2222", "C#3333", "D#4444"], Now, 500);
        ClassicAssert.AreEqual(new[] { due.Id }, undelivered.Select(x => x.Id));
        ClassicAssert.AreEqual(2, await _repo.CountPendingUndeliveredAsync("run-1", ["A#1111", "B#2222", "C#3333", "D#4444"], Now), "A due + B scheduled");
    }

    [Test]
    public async Task ExpireOverdue_CountsPerRun_AndLeavesSubmittedAlone()
    {
        var r1a = New("run-1", "A#1111", by: Now.AddMinutes(-1));
        var r1b = New("run-1", "B#2222", by: Now.AddMinutes(-1));
        var r2a = New("run-2", "A#1111", by: Now.AddMinutes(-1));
        var open = New("run-2", "C#3333");
        await _repo.InsertManyAsync([r1a, r1b, r2a, open]);
        // Simulate a submit that landed before the deadline.
        await _client.GetDatabase("W3Champions-Statistic-Service").GetCollection<NetworkDiagnosticAssignment>(NetDiagConstants.AssignmentsCollection)
            .UpdateOneAsync(x => x.Id == r1b.Id, Builders<NetworkDiagnosticAssignment>.Update.Set(x => x.Status, AssignmentStatus.Submitted));

        var expired = await _repo.ExpireOverdueAsync(Now);

        ClassicAssert.AreEqual(1, expired["run-1"]);
        ClassicAssert.AreEqual(1, expired["run-2"]);
        ClassicAssert.AreEqual(AssignmentStatus.Submitted, (await _repo.GetAsync(r1b.Id)).Status);
        ClassicAssert.AreEqual(AssignmentStatus.Pending, (await _repo.GetAsync(open.Id)).Status);
        ClassicAssert.IsEmpty(await _repo.ExpireOverdueAsync(Now));
        ClassicAssert.AreEqual(1, await _repo.ExpireAllPendingAsync("run-2"));
    }
}
