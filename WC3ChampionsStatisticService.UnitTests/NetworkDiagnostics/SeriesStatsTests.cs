using System.Collections.Generic;
using NUnit.Framework;
using NUnit.Framework.Legacy;
using W3ChampionsStatisticService.NetworkDiagnostics;

namespace WC3ChampionsStatisticService.Tests.NetworkDiagnostics;

[TestFixture]
public class SeriesStatsTests
{
    private static ProbeSample Ok(uint offset, double ms) => new(offset, (uint)(ms * 1000));
    private static ProbeSample Lost(uint offset) => new(offset, null);

    [Test]
    public void Compute_FourOkOneLost()
    {
        var stats = SeriesStats.Compute(new List<ProbeSample> { Ok(0, 10), Ok(1000, 20), Lost(2000), Ok(3000, 30), Ok(4000, 40) });

        ClassicAssert.AreEqual(5, stats.Sent);
        ClassicAssert.AreEqual(4, stats.Received);
        ClassicAssert.AreEqual(20.0, stats.LossPct);
        ClassicAssert.AreEqual(40.0, stats.LastMs);
        ClassicAssert.AreEqual(10.0, stats.MinMs);
        ClassicAssert.AreEqual(25.0, stats.AvgMs);
        ClassicAssert.AreEqual(40.0, stats.MaxMs);
        ClassicAssert.AreEqual(11.18, stats.StddevMs!.Value, 0.001);   // population stddev
        ClassicAssert.AreEqual(20.0, stats.P50Ms);                    // nearest rank: ceil(0.5*4)=2
        ClassicAssert.AreEqual(40.0, stats.P90Ms);                    // ceil(0.9*4)=4
        ClassicAssert.AreEqual(40.0, stats.P95Ms);
        ClassicAssert.AreEqual(40.0, stats.P99Ms);
        ClassicAssert.AreEqual(10.0, stats.JitterMs);                 // |20-10|,|30-20|,|40-30| skipping the lost one
    }

    [Test]
    public void Compute_SortsByOffset_BeforeLastAndJitter()
    {
        var stats = SeriesStats.Compute(new List<ProbeSample> { Ok(2000, 30), Ok(0, 10), Ok(1000, 50) });

        ClassicAssert.AreEqual(30.0, stats.LastMs);
        ClassicAssert.AreEqual(30.0, stats.JitterMs); // (40 + 20) / 2
    }

    [Test]
    public void Compute_AllLost_MsFieldsNull_LossHundred()
    {
        var stats = SeriesStats.Compute(new List<ProbeSample> { Lost(0), Lost(1000) });

        ClassicAssert.AreEqual(2, stats.Sent);
        ClassicAssert.AreEqual(0, stats.Received);
        ClassicAssert.AreEqual(100.0, stats.LossPct);
        ClassicAssert.IsNull(stats.MinMs);
        ClassicAssert.IsNull(stats.P50Ms);
        ClassicAssert.IsNull(stats.JitterMs);
        ClassicAssert.IsNull(stats.LastMs);
    }

    [Test]
    public void Compute_Empty_LossNull()
    {
        var stats = SeriesStats.Compute(new List<ProbeSample>());
        ClassicAssert.AreEqual(0, stats.Sent);
        ClassicAssert.IsNull(stats.LossPct);
    }

    [Test]
    public void Compute_SingleSample_JitterNull()
    {
        var stats = SeriesStats.Compute(new List<ProbeSample> { new(0, 12345) }); // µs, exact
        ClassicAssert.AreEqual(12.345, stats.P99Ms);
        ClassicAssert.AreEqual(0.0, stats.StddevMs);
        ClassicAssert.IsNull(stats.JitterMs);
    }

    [TestCase(50, 5.0)]
    [TestCase(90, 9.0)]
    [TestCase(95, 10.0)]
    [TestCase(99, 10.0)]
    public void NearestRank_TenValues(int p, double expected)
    {
        var sorted = new List<double> { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 };
        ClassicAssert.AreEqual(expected, SeriesStats.NearestRank(sorted, p));
    }

    [Test]
    public void NearestRank_Empty_IsNull() => ClassicAssert.IsNull(SeriesStats.NearestRank(new List<double>(), 50));
}
