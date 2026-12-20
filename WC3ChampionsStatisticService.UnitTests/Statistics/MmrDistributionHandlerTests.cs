using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;
using NUnit.Framework.Legacy;
using W3ChampionsStatisticService.W3ChampionsStats.MmrDistribution;
using W3ChampionsStatisticService.Ports;
using W3C.Contracts.Matchmaking;
using Moq;

namespace WC3ChampionsStatisticService.Statistics;

[TestFixture]
public class MmrDistributionHandlerTests
{
    private Mock<IPlayerRepository> _playerRepoMock;
    private MmrDistributionHandler _handler;

    [SetUp]
    public void Setup()
    {
        _playerRepoMock = new Mock<IPlayerRepository>();
        _handler = new MmrDistributionHandler(_playerRepoMock.Object);
    }
    [Test]
    public async Task GetDistributions_ReturnsCorrectStats()
    {
        var mmrs = new List<int> { 3000, 2500, 2000, 1500, 1000, 500 };
        _playerRepoMock.Setup(r => r.LoadMmrs(It.IsAny<int>(), It.IsAny<GateWay>(), It.IsAny<GameMode>()))
            .ReturnsAsync(mmrs);

        var stats = await _handler.GetDistributions(1, GateWay.Europe, GameMode.GM_1v1);

        ClassicAssert.IsNotNull(stats);
        ClassicAssert.IsTrue(stats.DistributedMmrs.Count > 0);
        ClassicAssert.AreEqual(mmrs.Count, stats.StandardDeviation > 0 ? mmrs.Count : 0);
    }

    [Test]
    public async Task GetDistributions_CacheIsUsed()
    {
        var mmrs = new List<int> { 3000, 2500, 2000 };
        _playerRepoMock.Setup(r => r.LoadMmrs(It.IsAny<int>(), It.IsAny<GateWay>(), It.IsAny<GameMode>()))
            .ReturnsAsync(mmrs);

        var stats1 = await _handler.GetDistributions(1, GateWay.Europe, GameMode.GM_1v1);
        var stats2 = await _handler.GetDistributions(1, GateWay.Europe, GameMode.GM_1v1);

        // Should not call repository again, so change the mock return and verify cache is used
        _playerRepoMock.Setup(r => r.LoadMmrs(It.IsAny<int>(), It.IsAny<GateWay>(), It.IsAny<GameMode>()))
            .ReturnsAsync(new List<int> { 100 });
        var stats3 = await _handler.GetDistributions(1, GateWay.Europe, GameMode.GM_1v1);

        ClassicAssert.IsNotNull(stats1);
        ClassicAssert.IsTrue(stats1.DistributedMmrs.Count > 0);
        ClassicAssert.AreSame(stats1, stats2);
        ClassicAssert.AreSame(stats1, stats3);
    }

    [Test]
    public async Task GetDistributions_CacheExpires()
    {
        // Use a short TTL for this test
        var shortTtlHandler = new MmrDistributionHandler(_playerRepoMock.Object, TimeSpan.FromSeconds(1));
        var mmrs = new List<int> { 3000, 2500, 2000 };
        _playerRepoMock.Setup(r => r.LoadMmrs(It.IsAny<int>(), It.IsAny<GateWay>(), It.IsAny<GameMode>()))
            .ReturnsAsync(mmrs);

        var stats1 = await shortTtlHandler.GetDistributions(2, GateWay.Europe, GameMode.GM_1v1);

        // Wait for cache to expire
        await Task.Delay(TimeSpan.FromSeconds(2));
        _playerRepoMock.Setup(r => r.LoadMmrs(It.IsAny<int>(), It.IsAny<GateWay>(), It.IsAny<GameMode>()))
            .ReturnsAsync(new List<int> { 100 });

        var stats2 = await shortTtlHandler.GetDistributions(2, GateWay.Europe, GameMode.GM_1v1);

        ClassicAssert.AreNotSame(stats1, stats2);
    }

    [Test]
    public async Task GetPercentileMmr_ReturnsHighestForTop2Percentile()
    {
        var mmrs = new List<int> { 3000, 2500, 2000, 1500, 1000, 500 };
        _playerRepoMock.Setup(r => r.LoadMmrs(It.IsAny<int>(), It.IsAny<GateWay>(), It.IsAny<GameMode>()))
            .ReturnsAsync(mmrs);

        var result1 = await _handler.GetPercentileMmr(1, GateWay.Europe, GameMode.GM_1v1, 0, 2);
        ClassicAssert.AreEqual(3000, result1.maxMmr);
        ClassicAssert.AreEqual(3000, result1.minMmr); // Only one value in top 2% for 6 items

        var result2 = await _handler.GetPercentileMmr(1, GateWay.Europe, GameMode.GM_1v1, 50, 100);
        ClassicAssert.AreEqual(500, result2.minMmr);
        ClassicAssert.AreEqual(1500, result2.maxMmr);
    }

    [Test]
    public async Task GetPercentileMmr_ReturnsMaxMmrForEmptyList()
    {
        _playerRepoMock.Setup(r => r.LoadMmrs(It.IsAny<int>(), It.IsAny<GateWay>(), It.IsAny<GameMode>()))
            .ReturnsAsync(new List<int>());

        var (minMmr, maxMmr) = await _handler.GetPercentileMmr(1, GateWay.Europe, GameMode.GM_1v1, 0, 2);
        ClassicAssert.AreEqual(0, minMmr);
        ClassicAssert.AreEqual(W3ChampionsStatisticService.Common.Constants.MmrConstants.MaxMmr, maxMmr);
    }
}
