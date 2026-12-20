using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using NUnit.Framework.Legacy;
using W3ChampionsStatisticService.Hubs;
using W3ChampionsStatisticService.NetworkDiagnostics;
using W3ChampionsStatisticService.NetworkDiagnostics.Delivery;
using W3ChampionsStatisticService.NetworkDiagnostics.Persistence;
using W3ChampionsStatisticService.NetworkDiagnostics.Runs;

namespace WC3ChampionsStatisticService.Tests.NetworkDiagnostics;

[TestFixture]
public class NetworkDiagnosticsDeliveryTests
{
    private static readonly DateTime Now = new(2026, 10, 12, 12, 0, 0, DateTimeKind.Utc);

    private ConnectionMapping _connections;
    private Mock<IClientProxy> _proxy;
    private List<IReadOnlyList<string>> _targets;
    private Mock<INetworkDiagnosticsRunRepository> _runs;
    private Mock<INetworkDiagnosticsAssignmentRepository> _assignments;
    private IHubContext<WebsiteBackendHub> _hub;
    private NetworkDiagnosticsDelivery _delivery;

    [SetUp]
    public void SetUp()
    {
        _connections = new ConnectionMapping();
        _proxy = new Mock<IClientProxy>();
        _targets = [];
        var clients = new Mock<IHubClients>();
        clients.Setup(c => c.Clients(It.IsAny<IReadOnlyList<string>>()))
            .Callback<IReadOnlyList<string>>(ids => _targets.Add(ids))
            .Returns(_proxy.Object);
        var hub = new Mock<IHubContext<WebsiteBackendHub>>();
        hub.Setup(h => h.Clients).Returns(clients.Object);
        _runs = new Mock<INetworkDiagnosticsRunRepository>();
        _assignments = new Mock<INetworkDiagnosticsAssignmentRepository>();
        _runs.Setup(r => r.ActiveFleetRunsAsync(It.IsAny<DateTime>())).ReturnsAsync([]);
        _assignments.Setup(a => a.DueForAsync(It.IsAny<string>(), It.IsAny<DateTime>())).ReturnsAsync([]);
        _hub = hub.Object;
        _delivery = Delivery(NullLogger<NetworkDiagnosticsDelivery>.Instance);
    }

    private NetworkDiagnosticsDelivery Delivery(ILogger<NetworkDiagnosticsDelivery> log) => new(
        _hub, _connections, _runs.Object, _assignments.Object, new FixedTimeProvider(new DateTimeOffset(Now)), new QueueRandom(0.5), log);

    private static NetworkDiagnosticRun UsersRun() => new()
    {
        Id = "run-1",
        Audience = new RunAudience { Kind = AudienceKind.Users, BattleTags = ["Name#1234"] },
        Targets = new RunTargets { FloNodeIds = [12], CoreServers = ["bigboi"], IncludeDefaultGateway = true },
        ResolvedEndpoints = [new RunEndpoint { TargetKey = "core:bigboi", Label = "bigboi", Ip = "203.0.113.10", TcpPort = 443 }],
        Methods = ["IcmpMtr", "TcpPing"],
        WindowSeconds = 60,
    };

    private static NetworkDiagnosticRun FleetRun(DateTime windowEnd) => UsersRun() with
    {
        Id = "fleet-1",
        Audience = new RunAudience { Kind = AudienceKind.All },
        WindowStart = windowEnd.AddMinutes(-30),
        WindowEnd = windowEnd,
    };

    private static NetworkDiagnosticAssignment Assignment(string runId = "run-1") =>
        AssignmentFactory.Create(runId, "Name#1234", Now.AddMinutes(-1), Now.AddDays(14));

    /// <summary>An assignment of a run that was never stored, due long enough that the run cannot still be on its way.</summary>
    private static NetworkDiagnosticAssignment Orphan() => Assignment("gone") with { DeliverAfter = Now - NetDiagConstants.OrphanGrace };

    // SendAsync(method, arg) is an extension that calls SendCoreAsync(method, new[] { arg }, ct).
    private NetworkDiagnosticsRequestDto SentPayload(int call = 0) =>
        (NetworkDiagnosticsRequestDto)((object[])_proxy.Invocations[call].Arguments[1])[0];

    [Test]
    public async Task Push_SendsToEveryConnection_AndCountsDeliveredOnce()
    {
        _connections.Add("c1", new WebSocketUser { BattleTag = "Name#1234", ConnectionId = "c1" });
        _connections.Add("c2", new WebSocketUser { BattleTag = "Name#1234", ConnectionId = "c2" });
        var a = Assignment();
        _assignments.SetupSequence(x => x.TryMarkDeliveredAsync(a.Id, Now)).ReturnsAsync(true).ReturnsAsync(false);

        ClassicAssert.IsTrue(await _delivery.PushAsync(a, UsersRun()));
        ClassicAssert.IsTrue(await _delivery.PushAsync(a, UsersRun()));

        Assert.That(_targets[0], Is.EquivalentTo(new[] { "c1", "c2" }));
        _proxy.Verify(p => p.SendCoreAsync(NetDiagConstants.HubEventName, It.IsAny<object[]>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        _runs.Verify(r => r.IncrementCountersAsync("run-1", 0, 1, 0, 0), Times.Once);
        ClassicAssert.AreEqual(SentPayload(0).Token, SentPayload(1).Token, "a re-push carries the same token");
    }

    [Test]
    public async Task Push_PayloadMatchesC4()
    {
        _connections.Add("c1", new WebSocketUser { BattleTag = "Name#1234", ConnectionId = "c1" });
        var a = Assignment();

        await _delivery.PushAsync(a, UsersRun());

        var dto = SentPayload();
        ClassicAssert.AreEqual(a.Id, dto.MeasurementId);
        ClassicAssert.AreEqual(a.Token, dto.Token, "A10: the stored token is sent");
        ClassicAssert.AreEqual(43, dto.Token.Length);
        ClassicAssert.AreEqual(a.DeliverBy, dto.DeliverBy);
        ClassicAssert.AreEqual(new[] { "IcmpMtr", "TcpPing" }, dto.Spec.Methods);
        ClassicAssert.AreEqual(60, dto.Spec.WindowSeconds);
        ClassicAssert.AreEqual(new[] { 12 }, dto.Spec.FloNodeIds);
        ClassicAssert.IsFalse(dto.Spec.AllFloNodes);
        ClassicAssert.IsTrue(dto.Spec.IncludeDefaultGateway);
        ClassicAssert.AreEqual("core:bigboi", dto.Spec.Endpoints[0].TargetKey);
    }

    [Test]
    public async Task Push_Offline_SendsNothing()
    {
        ClassicAssert.IsFalse(await _delivery.PushAsync(Assignment(), UsersRun()));
        _assignments.Verify(x => x.TryMarkDeliveredAsync(It.IsAny<string>(), It.IsAny<DateTime>()), Times.Never);
    }

    [Test]
    public async Task OnConnected_PushesDueAssignments()
    {
        _connections.Add("c1", new WebSocketUser { BattleTag = "Name#1234", ConnectionId = "c1" });
        var a = Assignment();
        _assignments.Setup(x => x.DueForAsync("Name#1234", Now)).ReturnsAsync([a]);
        _runs.Setup(r => r.GetAsync("run-1")).ReturnsAsync(UsersRun());

        await _delivery.OnUserConnectedAsync("Name#1234");

        ClassicAssert.AreEqual(a.Id, SentPayload().MeasurementId);
    }

    [Test]
    public async Task OnConnected_LateJoiner_GetsASlotInTheRemainingWindow()
    {
        var run = FleetRun(Now.AddMinutes(10));
        _runs.Setup(r => r.ActiveFleetRunsAsync(Now)).ReturnsAsync([run]);
        _assignments.Setup(x => x.ExistsAsync("fleet-1", "Name#1234")).ReturnsAsync(false);
        NetworkDiagnosticAssignment inserted = null;
        _assignments.Setup(x => x.TryInsertAsync(It.IsAny<NetworkDiagnosticAssignment>()))
            .Callback<NetworkDiagnosticAssignment>(x => inserted = x).ReturnsAsync(true);

        await _delivery.OnUserConnectedAsync("Name#1234");

        ClassicAssert.AreEqual(Now.AddMinutes(5), inserted.DeliverAfter, "QueueRandom(0.5) puts the slot mid-way");
        ClassicAssert.AreEqual(Now.AddMinutes(10) + NetDiagConstants.FleetSubmitGrace, inserted.DeliverBy);
        _runs.Verify(r => r.IncrementCountersAsync("fleet-1", 1, 0, 0, 0), Times.Once);
    }

    [Test]
    public async Task OnConnected_LateJoiner_AlreadyAssignedOrRaceLost_NotCounted()
    {
        var run = FleetRun(Now.AddMinutes(10));
        _runs.Setup(r => r.ActiveFleetRunsAsync(Now)).ReturnsAsync([run, run with { Id = "fleet-2" }]);
        _assignments.Setup(x => x.ExistsAsync("fleet-1", "Name#1234")).ReturnsAsync(true);
        _assignments.Setup(x => x.ExistsAsync("fleet-2", "Name#1234")).ReturnsAsync(false);
        _assignments.Setup(x => x.TryInsertAsync(It.IsAny<NetworkDiagnosticAssignment>())).ReturnsAsync(false);

        await _delivery.OnUserConnectedAsync("Name#1234");

        _assignments.Verify(x => x.TryInsertAsync(It.Is<NetworkDiagnosticAssignment>(a => a.RunId == "fleet-1")), Times.Never);
        _runs.Verify(r => r.IncrementCountersAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    // A10: the token is never logged (late-joiner assignment logs the BattleTag, run and slot only).
    [Test]
    public async Task LateJoiner_LogsNeverContainTheToken()
    {
        var log = new ListLogger<NetworkDiagnosticsDelivery>();
        var delivery = Delivery(log);
        _runs.Setup(r => r.ActiveFleetRunsAsync(Now)).ReturnsAsync([FleetRun(Now.AddMinutes(10))]);
        _assignments.Setup(x => x.ExistsAsync("fleet-1", "Name#1234")).ReturnsAsync(false);
        NetworkDiagnosticAssignment inserted = null;
        _assignments.Setup(x => x.TryInsertAsync(It.IsAny<NetworkDiagnosticAssignment>()))
            .Callback<NetworkDiagnosticAssignment>(x => inserted = x).ReturnsAsync(true);

        await delivery.OnUserConnectedAsync("Name#1234");

        StringAssert.Contains("fleet-1", log.AllText);
        StringAssert.DoesNotContain(inserted.Token, log.AllText);
    }

    [Test]
    public async Task OnConnected_FleetGracePeriod_RePushesTheDeliveredAssignment_WithTheSameToken()
    {
        // A6: WindowEnd passed 5 min ago, DeliverBy = WindowEnd + 15 min is still ahead.
        _connections.Add("c1", new WebSocketUser { BattleTag = "Name#1234", ConnectionId = "c1" });
        var run = FleetRun(Now.AddMinutes(-5));
        var a = AssignmentFactory.Create(run.Id, "Name#1234", Now.AddMinutes(-20), DeliveryRules.FleetDeliverBy(run))
            with
        { DeliveredAt = Now.AddMinutes(-20) };
        _assignments.Setup(x => x.DueForAsync("Name#1234", Now)).ReturnsAsync([a]);
        _runs.Setup(r => r.GetAsync(run.Id)).ReturnsAsync(run);

        await _delivery.OnUserConnectedAsync("Name#1234");

        ClassicAssert.AreEqual(a.Token, SentPayload().Token);
        ClassicAssert.AreEqual(Now.AddMinutes(10), SentPayload().DeliverBy);
    }

    [Test]
    public async Task OnConnected_FleetGracePeriod_NoFirstDelivery_AndNoLateJoiner()
    {
        // A6: after WindowEnd, an undelivered assignment is not pushed and no new assignment is made.
        _connections.Add("c1", new WebSocketUser { BattleTag = "Name#1234", ConnectionId = "c1" });
        var run = FleetRun(Now.AddMinutes(-5));
        var a = AssignmentFactory.Create(run.Id, "Name#1234", Now.AddMinutes(-20), DeliveryRules.FleetDeliverBy(run));
        _runs.Setup(r => r.ActiveFleetRunsAsync(Now)).ReturnsAsync([run with { Id = "fleet-2" }]); // defensive: even if returned
        _assignments.Setup(x => x.ExistsAsync("fleet-2", "Name#1234")).ReturnsAsync(false);
        _assignments.Setup(x => x.DueForAsync("Name#1234", Now)).ReturnsAsync([a]);
        _runs.Setup(r => r.GetAsync(run.Id)).ReturnsAsync(run);

        await _delivery.OnUserConnectedAsync("Name#1234");

        ClassicAssert.IsEmpty(_proxy.Invocations);
        _assignments.Verify(x => x.TryInsertAsync(It.IsAny<NetworkDiagnosticAssignment>()), Times.Never);
    }

    [TestCase(-1, false, false)]   // window closed, never delivered: no first delivery in the grace period
    [TestCase(-1, true, true)]     // window closed, delivered before: re-push allowed (same token)
    [TestCase(5, false, true)]     // window open
    public void IsDeliverable_FleetWindowRule(int windowEndMinutes, bool delivered, bool expected)
    {
        var a = Assignment("fleet-1") with { DeliveredAt = delivered ? Now.AddMinutes(-20) : null };
        ClassicAssert.AreEqual(expected, DeliveryRules.IsDeliverable(a, FleetRun(Now.AddMinutes(windowEndMinutes)), Now));
    }

    [Test]
    public void IsDeliverable_CancelledOrNotPendingOrOutsideBounds_False()
    {
        ClassicAssert.IsFalse(DeliveryRules.IsDeliverable(Assignment(), UsersRun() with { CancelledAt = Now }, Now));
        ClassicAssert.IsFalse(DeliveryRules.IsDeliverable(Assignment() with { Status = AssignmentStatus.Submitted }, UsersRun(), Now));
        ClassicAssert.IsFalse(DeliveryRules.IsDeliverable(Assignment() with { DeliverAfter = Now.AddSeconds(1) }, UsersRun(), Now));
        ClassicAssert.IsFalse(DeliveryRules.IsDeliverable(Assignment() with { DeliverBy = Now }, UsersRun(), Now));
        ClassicAssert.IsTrue(DeliveryRules.IsDeliverable(Assignment(), UsersRun(), Now));
    }

    // Ruling P4: one failing push must not starve the assignments after it.
    [Test]
    public async Task PushDue_FirstPushThrows_SecondIsStillPushed_AndTheFailureIsLoggedWithoutTheToken()
    {
        var log = new ListLogger<NetworkDiagnosticsDelivery>();
        var delivery = Delivery(log);
        _connections.Add("c1", new WebSocketUser { BattleTag = "Name#1234", ConnectionId = "c1" });
        var first = Assignment();
        var second = Assignment("run-2");
        _runs.Setup(r => r.GetAsync("run-1")).ReturnsAsync(UsersRun());
        _runs.Setup(r => r.GetAsync("run-2")).ReturnsAsync(UsersRun() with { Id = "run-2" });
        _proxy.SetupSequence(p => p.SendCoreAsync(NetDiagConstants.HubEventName, It.IsAny<object[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("send failed"))
            .Returns(Task.CompletedTask);
        _assignments.Setup(x => x.TryMarkDeliveredAsync(second.Id, Now)).ReturnsAsync(true);

        var pushed = await delivery.PushDueAsync([first, second], Now);

        ClassicAssert.AreEqual(1, pushed);
        ClassicAssert.AreEqual(second.Id, SentPayload(1).MeasurementId);
        _assignments.Verify(x => x.TryMarkDeliveredAsync(first.Id, It.IsAny<DateTime>()), Times.Never);
        _assignments.Verify(x => x.TryMarkDeliveredAsync(second.Id, Now), Times.Once);
        _runs.Verify(r => r.IncrementCountersAsync("run-2", 0, 1, 0, 0), Times.Once);
        StringAssert.Contains(first.Id, log.AllText);
        StringAssert.Contains("run-1", log.AllText);
        StringAssert.Contains("Name#1234", log.AllText);
        StringAssert.DoesNotContain(first.Token, log.AllText);
        StringAssert.DoesNotContain(second.Token, log.AllText);
    }

    [Test]
    public async Task PushDue_RunLookupThrowsForOneAssignment_TheOthersAreStillPushed()
    {
        _connections.Add("c1", new WebSocketUser { BattleTag = "Name#1234", ConnectionId = "c1" });
        var first = Assignment();
        var second = Assignment("run-2");
        _runs.Setup(r => r.GetAsync("run-1")).ThrowsAsync(new TimeoutException("mongo down"));
        _runs.Setup(r => r.GetAsync("run-2")).ReturnsAsync(UsersRun() with { Id = "run-2" });

        var pushed = await _delivery.PushDueAsync([first, second], Now);

        ClassicAssert.AreEqual(1, pushed);
        ClassicAssert.AreEqual(second.Id, SentPayload().MeasurementId);
    }

    [Test]
    public async Task PushDue_LooksEachRunUpOnce_AndSkipsUndeliverableMissingRunAndOfflineUsers()
    {
        _connections.Add("c1", new WebSocketUser { BattleTag = "Name#1234", ConnectionId = "c1" });
        var a = Assignment();
        var b = Assignment();
        var notYetDue = Assignment() with { DeliverAfter = Now.AddMinutes(1) };
        var runGone = Assignment("gone");
        var offline = AssignmentFactory.Create("run-1", "Other#5678", Now.AddMinutes(-1), Now.AddDays(14));
        _runs.Setup(r => r.GetAsync("run-1")).ReturnsAsync(UsersRun());
        _runs.Setup(r => r.GetAsync("gone")).ReturnsAsync((NetworkDiagnosticRun)null);

        var pushed = await _delivery.PushDueAsync([a, b, notYetDue, runGone, offline], Now);

        ClassicAssert.AreEqual(2, pushed, "an offline user and an undeliverable assignment do not count");
        ClassicAssert.AreEqual(2, _proxy.Invocations.Count);
        _runs.Verify(r => r.GetAsync("run-1"), Times.Once);
        _runs.Verify(r => r.GetAsync("gone"), Times.Once);
    }

    [Test]
    public async Task PushDue_CancelledRun_PushesNothing()
    {
        _connections.Add("c1", new WebSocketUser { BattleTag = "Name#1234", ConnectionId = "c1" });
        _runs.Setup(r => r.GetAsync("run-1")).ReturnsAsync(UsersRun() with { CancelledAt = Now.AddMinutes(-1) });

        ClassicAssert.AreEqual(0, await _delivery.PushDueAsync([Assignment()], Now));

        ClassicAssert.IsEmpty(_proxy.Invocations);
    }

    // A cancel whose sweep failed leaves Pending assignments in a cancelled run. They can never be pushed, so the
    // push loop finishes the sweep (once per run) instead of meeting them again on every tick.
    [Test]
    public async Task PushDue_CancelledRun_ExpiresItsPendingLeftovers_AndCountsThemOnce()
    {
        _connections.Add("c1", new WebSocketUser { BattleTag = "Name#1234", ConnectionId = "c1" });
        _runs.Setup(r => r.GetAsync("run-1")).ReturnsAsync(UsersRun() with { CancelledAt = Now.AddMinutes(-1) });
        _assignments.Setup(x => x.ExpireAllPendingAsync("run-1")).ReturnsAsync(2);

        ClassicAssert.AreEqual(0, await _delivery.PushDueAsync([Assignment(), Assignment()], Now));

        ClassicAssert.IsEmpty(_proxy.Invocations);
        _assignments.Verify(x => x.ExpireAllPendingAsync("run-1"), Times.Once);
        _runs.Verify(r => r.IncrementCountersAsync("run-1", 0, 0, 0, 2), Times.Once);
    }

    // Assignments whose run was never stored (the run insert failed after the assignment insert) are expired, once
    // per run id. There is no run, so there is no counter to update.
    [Test]
    public async Task PushDue_RunDoesNotExist_ExpiresTheOrphans_WithoutACounter()
    {
        var log = new ListLogger<NetworkDiagnosticsDelivery>();
        var delivery = Delivery(log);
        _connections.Add("c1", new WebSocketUser { BattleTag = "Name#1234", ConnectionId = "c1" });
        var first = Orphan();
        var second = Orphan();
        _runs.Setup(r => r.GetAsync("gone")).ReturnsAsync((NetworkDiagnosticRun)null);
        _assignments.Setup(x => x.ExpireAllPendingAsync("gone")).ReturnsAsync(2);

        ClassicAssert.AreEqual(0, await delivery.PushDueAsync([first, second], Now));

        ClassicAssert.IsEmpty(_proxy.Invocations);
        _assignments.Verify(x => x.ExpireAllPendingAsync("gone"), Times.Once);
        _runs.Verify(r => r.IncrementCountersAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()), Times.Never);
        ClassicAssert.AreEqual(1, log.Count(LogLevel.Warning));
        StringAssert.Contains("gone", log.AllText);
        StringAssert.DoesNotContain(first.Token, log.AllText);
    }

    // A run is stored one round trip after its assignments. A push in between (dispatcher tick, a user connecting)
    // sees due assignments without a run: they are left alone until the run is certain never to arrive.
    [TestCase(-1, false)]  // one tick short of the grace: could still be a run that is being created
    [TestCase(0, true)]
    [TestCase(1, true)]
    public async Task PushDue_RunDoesNotExist_OnlyAssignmentsDueForTheOrphanGraceAreExpired(long ticksPastTheGrace, bool expired)
    {
        var dueSince = NetDiagConstants.OrphanGrace + TimeSpan.FromTicks(ticksPastTheGrace);
        _runs.Setup(r => r.GetAsync("gone")).ReturnsAsync((NetworkDiagnosticRun)null);

        ClassicAssert.AreEqual(0, await _delivery.PushDueAsync([Assignment("gone") with { DeliverAfter = Now - dueSince }], Now));

        _assignments.Verify(x => x.ExpireAllPendingAsync("gone"), expired ? Times.Once : Times.Never);
    }

    // A6: a fleet assignment gets no first delivery after WindowEnd, so from then on an undelivered one is dead
    // weight until DeliverBy (15 min later). It is expired and counted; WindowEnd itself is already outside the window.
    [TestCase(1, true)]    // one tick before WindowEnd: still pushed
    [TestCase(0, false)]   // at WindowEnd: expired
    [TestCase(-1, false)]  // after WindowEnd: expired
    public async Task PushDue_FleetRunPastWindowEnd_ExpiresNeverDeliveredAssignments_AndCountsThem(long ticksUntilWindowEnd, bool pushed)
    {
        _connections.Add("c1", new WebSocketUser { BattleTag = "Name#1234", ConnectionId = "c1" });
        var run = FleetRun(Now.AddTicks(ticksUntilWindowEnd));
        var undelivered = AssignmentFactory.Create(run.Id, "Name#1234", Now.AddMinutes(-20), DeliveryRules.FleetDeliverBy(run));
        _runs.Setup(r => r.GetAsync(run.Id)).ReturnsAsync(run);
        _assignments.Setup(x => x.ExpireUndeliveredAsync(run.Id)).ReturnsAsync(3);

        ClassicAssert.AreEqual(pushed ? 2 : 0, await _delivery.PushDueAsync([undelivered, undelivered with { Id = "second" }], Now));

        ClassicAssert.AreEqual(pushed ? 2 : 0, _proxy.Invocations.Count);
        _assignments.Verify(x => x.ExpireUndeliveredAsync(run.Id), pushed ? Times.Never : Times.Once);
        _runs.Verify(r => r.IncrementCountersAsync(run.Id, 0, 0, 0, 3), pushed ? Times.Never : Times.Once);
        // Never the run-wide sweep: delivered assignments of the run may still be submitted until DeliverBy.
        _assignments.Verify(x => x.ExpireAllPendingAsync(It.IsAny<string>()), Times.Never);
    }

    [Test]
    public async Task PushDue_FleetRunPastWindowEnd_ADeliveredAssignmentIsRePushed_AndNothingIsExpired()
    {
        _connections.Add("c1", new WebSocketUser { BattleTag = "Name#1234", ConnectionId = "c1" });
        var run = FleetRun(Now.AddMinutes(-5));
        var delivered = AssignmentFactory.Create(run.Id, "Name#1234", Now.AddMinutes(-20), DeliveryRules.FleetDeliverBy(run)) with { DeliveredAt = Now.AddMinutes(-10) };
        _runs.Setup(r => r.GetAsync(run.Id)).ReturnsAsync(run);

        ClassicAssert.AreEqual(1, await _delivery.PushDueAsync([delivered], Now));

        _assignments.Verify(x => x.ExpireUndeliveredAsync(It.IsAny<string>()), Times.Never);
        _assignments.Verify(x => x.ExpireAllPendingAsync(It.IsAny<string>()), Times.Never);
    }

    // An explicit audience has no window: its assignments stay deliverable for the whole 14 days.
    [Test]
    public async Task PushDue_UsersRun_NeverExpiresAnUndeliveredAssignment()
    {
        _runs.Setup(r => r.GetAsync("run-1")).ReturnsAsync(UsersRun());

        ClassicAssert.AreEqual(0, await _delivery.PushDueAsync([Assignment()], Now), "the user is offline");

        _assignments.Verify(x => x.ExpireUndeliveredAsync(It.IsAny<string>()), Times.Never);
        _assignments.Verify(x => x.ExpireAllPendingAsync(It.IsAny<string>()), Times.Never);
    }

    // Ruling P4 holds for the sweeps too: one that fails is logged and the assignments of other runs are still pushed.
    [Test]
    public async Task PushDue_ExpiringOneRunsLeftoversThrows_TheOtherRunsAreStillPushed()
    {
        var log = new ListLogger<NetworkDiagnosticsDelivery>();
        var delivery = Delivery(log);
        _connections.Add("c1", new WebSocketUser { BattleTag = "Name#1234", ConnectionId = "c1" });
        var orphan = Orphan();
        var live = Assignment();
        _runs.Setup(r => r.GetAsync("gone")).ReturnsAsync((NetworkDiagnosticRun)null);
        _runs.Setup(r => r.GetAsync("run-1")).ReturnsAsync(UsersRun());
        _assignments.Setup(x => x.ExpireAllPendingAsync("gone")).ThrowsAsync(new TimeoutException("mongo"));

        ClassicAssert.AreEqual(1, await delivery.PushDueAsync([orphan, Orphan(), live], Now));

        ClassicAssert.AreEqual(live.Id, SentPayload().MeasurementId);
        _assignments.Verify(x => x.ExpireAllPendingAsync("gone"), Times.Once, "one attempt per run and call; the next tick retries");
        StringAssert.DoesNotContain(orphan.Token, log.AllText);
    }

    // Cancel race (Task 6 review): a late-joiner insert that loses against a concurrent cancel must not stay Pending.
    [Test]
    public async Task OnConnected_LateJoiner_RunCancelledWhileInserting_TheFreshAssignmentIsExpired()
    {
        var log = new ListLogger<NetworkDiagnosticsDelivery>();
        var delivery = Delivery(log);
        var run = FleetRun(Now.AddMinutes(10));
        _runs.Setup(r => r.ActiveFleetRunsAsync(Now)).ReturnsAsync([run]);
        _runs.Setup(r => r.GetAsync("fleet-1")).ReturnsAsync(run with { CancelledAt = Now });
        _assignments.Setup(x => x.ExistsAsync("fleet-1", "Name#1234")).ReturnsAsync(false);
        NetworkDiagnosticAssignment inserted = null;
        _assignments.Setup(x => x.TryInsertAsync(It.IsAny<NetworkDiagnosticAssignment>()))
            .Callback<NetworkDiagnosticAssignment>(x => inserted = x).ReturnsAsync(true);
        _assignments.Setup(x => x.ExpireAllPendingAsync("fleet-1")).ReturnsAsync(1);

        await delivery.OnUserConnectedAsync("Name#1234");

        _assignments.Verify(x => x.ExpireAllPendingAsync("fleet-1"), Times.Once);
        _runs.Verify(r => r.IncrementCountersAsync("fleet-1", 1, 0, 0, 0), Times.Once);
        _runs.Verify(r => r.IncrementCountersAsync("fleet-1", 0, 0, 0, 1), Times.Once);
        StringAssert.DoesNotContain(inserted.Token, log.AllText);
    }

    [Test]
    public async Task ExpireIfCancelled_CancelledRun_ExpiresPendingAndCountsThem()
    {
        _runs.Setup(r => r.GetAsync("fleet-1")).ReturnsAsync(FleetRun(Now.AddMinutes(10)) with { CancelledAt = Now });
        _assignments.Setup(x => x.ExpireAllPendingAsync("fleet-1")).ReturnsAsync(2);

        var cancelled = await _delivery.ExpireIfCancelledAsync("fleet-1");

        ClassicAssert.IsTrue(cancelled);
        _runs.Verify(r => r.IncrementCountersAsync("fleet-1", 0, 0, 0, 2), Times.Once);
    }

    [Test]
    public async Task ExpireIfCancelled_ActiveOrMissingRun_DoesNothing()
    {
        _runs.Setup(r => r.GetAsync("fleet-1")).ReturnsAsync(FleetRun(Now.AddMinutes(10)));

        ClassicAssert.IsFalse(await _delivery.ExpireIfCancelledAsync("fleet-1"));
        ClassicAssert.IsFalse(await _delivery.ExpireIfCancelledAsync("gone"));

        _assignments.Verify(x => x.ExpireAllPendingAsync(It.IsAny<string>()), Times.Never);
    }

    [Test]
    public async Task OnConnected_LateJoiner_CancelAlreadyExpiredTheFreshAssignment_ExpiredIsNotCountedTwice()
    {
        var run = FleetRun(Now.AddMinutes(10));
        _runs.Setup(r => r.ActiveFleetRunsAsync(Now)).ReturnsAsync([run]);
        _runs.Setup(r => r.GetAsync("fleet-1")).ReturnsAsync(run with { CancelledAt = Now });
        _assignments.Setup(x => x.ExistsAsync("fleet-1", "Name#1234")).ReturnsAsync(false);
        _assignments.Setup(x => x.TryInsertAsync(It.IsAny<NetworkDiagnosticAssignment>())).ReturnsAsync(true);
        _assignments.Setup(x => x.ExpireAllPendingAsync("fleet-1")).ReturnsAsync(0);

        await _delivery.OnUserConnectedAsync("Name#1234");

        _runs.Verify(r => r.IncrementCountersAsync("fleet-1", 0, 0, 0, It.IsAny<int>()), Times.Never);
    }

    [Test]
    public async Task OnConnected_LateJoiner_RunStillActiveAfterInsert_NothingIsExpired()
    {
        var run = FleetRun(Now.AddMinutes(10));
        _runs.Setup(r => r.ActiveFleetRunsAsync(Now)).ReturnsAsync([run]);
        _runs.Setup(r => r.GetAsync("fleet-1")).ReturnsAsync(run);
        _assignments.Setup(x => x.ExistsAsync("fleet-1", "Name#1234")).ReturnsAsync(false);
        _assignments.Setup(x => x.TryInsertAsync(It.IsAny<NetworkDiagnosticAssignment>())).ReturnsAsync(true);

        await _delivery.OnUserConnectedAsync("Name#1234");

        _assignments.Verify(x => x.ExpireAllPendingAsync(It.IsAny<string>()), Times.Never);
    }

    [Test]
    public async Task OnConnected_LateJoiner_CancelledRun_GetsNoAssignment()
    {
        // Defensive: ActiveFleetRunsAsync filters cancelled runs, but a stale snapshot must not assign either.
        _runs.Setup(r => r.ActiveFleetRunsAsync(Now)).ReturnsAsync([FleetRun(Now.AddMinutes(10)) with { CancelledAt = Now.AddMinutes(-1) }]);
        _assignments.Setup(x => x.ExistsAsync("fleet-1", "Name#1234")).ReturnsAsync(false);

        await _delivery.OnUserConnectedAsync("Name#1234");

        _assignments.Verify(x => x.TryInsertAsync(It.IsAny<NetworkDiagnosticAssignment>()), Times.Never);
    }

    [Test]
    public async Task OnConnected_LateJoinerFailureForOneRun_StillPushesDueAssignments()
    {
        _connections.Add("c1", new WebSocketUser { BattleTag = "Name#1234", ConnectionId = "c1" });
        _runs.Setup(r => r.ActiveFleetRunsAsync(Now)).ReturnsAsync([FleetRun(Now.AddMinutes(10))]);
        _assignments.Setup(x => x.ExistsAsync("fleet-1", "Name#1234")).ThrowsAsync(new TimeoutException("mongo hiccup"));
        var a = Assignment();
        _assignments.Setup(x => x.DueForAsync("Name#1234", Now)).ReturnsAsync([a]);
        _runs.Setup(r => r.GetAsync("run-1")).ReturnsAsync(UsersRun());

        await _delivery.OnUserConnectedAsync("Name#1234");

        ClassicAssert.AreEqual(a.Id, SentPayload().MeasurementId);
    }

    // Ruling P13 / A10: a positional record's generated ToString would print every member, the token included.
    [Test]
    public void RequestDto_ToString_NeverContainsTheToken()
    {
        var a = Assignment();
        var dto = new NetworkDiagnosticsRequestDto(a.Id, a.Token, a.DeliverBy, null);

        var text = dto.ToString();

        StringAssert.Contains(a.Id, text);
        StringAssert.DoesNotContain(a.Token, text);
        StringAssert.DoesNotContain(a.Token, $"{dto}");
    }

    // C4: SignalR serializes with System.Text.Json web defaults (camelCase); the token must still be on the wire.
    [Test]
    public async Task Push_PayloadSerializesAsCamelCaseC4_WithTheToken()
    {
        _connections.Add("c1", new WebSocketUser { BattleTag = "Name#1234", ConnectionId = "c1" });
        var a = Assignment();
        await _delivery.PushAsync(a, UsersRun());

        var json = System.Text.Json.JsonSerializer.Serialize(SentPayload(), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var root = doc.RootElement;

        ClassicAssert.AreEqual(a.Id, root.GetProperty("measurementId").GetString());
        ClassicAssert.AreEqual(a.Token, root.GetProperty("token").GetString());
        ClassicAssert.AreEqual(a.DeliverBy, root.GetProperty("deliverBy").GetDateTime());
        StringAssert.EndsWith("Z", root.GetProperty("deliverBy").GetString(), "the launcher needs an explicit UTC instant");
        var spec = root.GetProperty("spec");
        ClassicAssert.AreEqual("IcmpMtr", spec.GetProperty("methods")[0].GetString());
        ClassicAssert.IsFalse(spec.GetProperty("allowDuringGame").GetBoolean());
        ClassicAssert.AreEqual(60, spec.GetProperty("windowSeconds").GetInt32());
        ClassicAssert.AreEqual(12, spec.GetProperty("floNodeIds")[0].GetInt32());
        ClassicAssert.IsFalse(spec.GetProperty("allFloNodes").GetBoolean());
        ClassicAssert.IsTrue(spec.GetProperty("includeDefaultGateway").GetBoolean());
        var endpoint = spec.GetProperty("endpoints")[0];
        ClassicAssert.AreEqual("core:bigboi", endpoint.GetProperty("targetKey").GetString());
        ClassicAssert.AreEqual("203.0.113.10", endpoint.GetProperty("ip").GetString());
        ClassicAssert.AreEqual("bigboi", endpoint.GetProperty("label").GetString());
        ClassicAssert.AreEqual(443, endpoint.GetProperty("tcpPort").GetInt32());
    }

    // Stored instants are UTC. Whatever DateTimeKind reaches the DTO, the wire value is that UTC instant with a "Z".
    [TestCase(DateTimeKind.Unspecified)]
    [TestCase(DateTimeKind.Utc)]
    public async Task Push_DeliverBy_IsSentAsUtcWithZ_ForUtcOrUnspecifiedKind(DateTimeKind kind)
    {
        _connections.Add("c1", new WebSocketUser { BattleTag = "Name#1234", ConnectionId = "c1" });
        var a = Assignment() with { DeliverBy = new DateTime(2026, 10, 26, 12, 0, 0, kind) };

        await _delivery.PushAsync(a, UsersRun());

        ClassicAssert.AreEqual(DateTimeKind.Utc, SentPayload().DeliverBy.Kind);
        ClassicAssert.AreEqual("\"2026-10-26T12:00:00Z\"", System.Text.Json.JsonSerializer.Serialize(SentPayload().DeliverBy));
    }

    [Test]
    public async Task Push_DeliverBy_LocalKind_IsConvertedToTheSameUtcInstant()
    {
        _connections.Add("c1", new WebSocketUser { BattleTag = "Name#1234", ConnectionId = "c1" });
        var utc = new DateTime(2026, 10, 26, 12, 0, 0, DateTimeKind.Utc);
        var a = Assignment() with { DeliverBy = utc.ToLocalTime() };

        await _delivery.PushAsync(a, UsersRun());

        ClassicAssert.AreEqual(DateTimeKind.Utc, SentPayload().DeliverBy.Kind);
        ClassicAssert.AreEqual(utc, SentPayload().DeliverBy);
    }

    // The launcher's #[serde(default)] covers an absent key, not an explicit null.
    [Test]
    public async Task Push_RunWithNullLists_SendsEmptyArraysNotNull()
    {
        _connections.Add("c1", new WebSocketUser { BattleTag = "Name#1234", ConnectionId = "c1" });

        await _delivery.PushAsync(Assignment(), UsersRun() with { Methods = null, ResolvedEndpoints = null, Targets = null });

        var spec = SentPayload().Spec;
        ClassicAssert.IsEmpty(spec.Methods);
        ClassicAssert.IsEmpty(spec.Endpoints);
        ClassicAssert.IsEmpty(spec.FloNodeIds);
    }

    [Test]
    public async Task OnConnected_FleetRunQueryThrows_StillPushesDueAssignments()
    {
        var log = new ListLogger<NetworkDiagnosticsDelivery>();
        var delivery = Delivery(log);
        _connections.Add("c1", new WebSocketUser { BattleTag = "Name#1234", ConnectionId = "c1" });
        _runs.Setup(r => r.ActiveFleetRunsAsync(Now)).ThrowsAsync(new TimeoutException("mongo hiccup"));
        var a = Assignment();
        _assignments.Setup(x => x.DueForAsync("Name#1234", Now)).ReturnsAsync([a]);
        _runs.Setup(r => r.GetAsync("run-1")).ReturnsAsync(UsersRun());

        await delivery.OnUserConnectedAsync("Name#1234");

        ClassicAssert.AreEqual(a.Id, SentPayload().MeasurementId);
        StringAssert.Contains("Name#1234", log.AllText);
    }

    [Test]
    public async Task OnConnected_LateJoiner_CounterUpdateThrows_TheCancelReCheckStillRuns()
    {
        var run = FleetRun(Now.AddMinutes(10));
        _runs.Setup(r => r.ActiveFleetRunsAsync(Now)).ReturnsAsync([run]);
        _runs.Setup(r => r.GetAsync("fleet-1")).ReturnsAsync(run with { CancelledAt = Now });
        _runs.Setup(r => r.IncrementCountersAsync("fleet-1", 1, 0, 0, 0)).ThrowsAsync(new TimeoutException("mongo hiccup"));
        _assignments.Setup(x => x.ExistsAsync("fleet-1", "Name#1234")).ReturnsAsync(false);
        _assignments.Setup(x => x.TryInsertAsync(It.IsAny<NetworkDiagnosticAssignment>())).ReturnsAsync(true);
        _assignments.Setup(x => x.ExpireAllPendingAsync("fleet-1")).ReturnsAsync(1);

        await _delivery.OnUserConnectedAsync("Name#1234");

        _assignments.Verify(x => x.ExpireAllPendingAsync("fleet-1"), Times.Once);
    }
}

[TestFixture]
public class NetworkDiagnosticsDeliveryRegistrationTests
{
    // The hub takes INetworkDiagnosticsDelivery in its constructor: if the container cannot build it, no launcher
    // can connect. It must also be the plain class, not a tracing proxy, because it handles tokens (A10).
    [Test]
    public void AddNetworkDiagnostics_ResolvesThePlainDeliveryService_AsASingleton()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSignalR();
        services.AddSingleton<ConnectionMapping>();
        services.AddNetworkDiagnostics();
        services.AddSingleton(new Mock<INetworkDiagnosticsRunRepository>().Object);
        services.AddSingleton(new Mock<INetworkDiagnosticsAssignmentRepository>().Object);
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        var delivery = provider.GetRequiredService<INetworkDiagnosticsDelivery>();

        ClassicAssert.AreEqual(typeof(NetworkDiagnosticsDelivery), delivery.GetType());
        ClassicAssert.AreSame(delivery, provider.GetRequiredService<INetworkDiagnosticsDelivery>());
        ClassicAssert.IsInstanceOf<SystemRandom>(provider.GetRequiredService<IRandom>());
    }
}
