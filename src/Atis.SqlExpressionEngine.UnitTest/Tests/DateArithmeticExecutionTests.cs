using Atis.Orm.SqlServer;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     Date arithmetic run on the server and compared with what the same C# expression gives. The SQL text is
    ///     pinned in <see cref="DateFunctionsTests"/>; these catch what text cannot: a flipped sign, or a date part the
    ///     server does not have (SQL Server has no tick, so ticks are written with parts it does).
    /// </summary>
    [TestClass]
    public class DateArithmeticExecutionTests : DbTestBase
    {
        private static readonly DateTime Start = new DateTime(2024, 1, 1, 10, 5, 30);
        private static readonly DateTime Later = new DateTime(2024, 1, 10, 0, 0, 0);

        [TestMethod]
        public void Subtract_gives_this_date_minus_the_other_date()
        {
            var date = Start;
            var other = Later;
            var row = Db.Source().Select(() => new
            {
                Days = date.Subtract(other).Days,
                Hours = date.Subtract(other).Hours,
                Minutes = date.Subtract(other).Minutes,
                Seconds = date.Subtract(other).Seconds,
            }).Single();

            // The earlier date minus the later one is negative. DATEDIFF counts the boundaries crossed (Jan 1 to Jan 10 is 9
            // midnights), where C# truncates to whole days, so the numbers are the server'"'"'s.
            Assert.IsTrue(row.Days < 0, "date.Subtract(other) with date before other must be negative");
            Assert.AreEqual(-9, row.Days);
            Assert.AreEqual(-206, row.Hours);
            Assert.AreEqual(-12355, row.Minutes);
            Assert.AreEqual(-741270, row.Seconds);
        }

        [TestMethod]
        public void Subtract_in_ticks_is_exact_and_has_the_right_sign()
        {
            var date = Start;
            var other = Later;
            var forward = Db.Source().Select(() => date.Subtract(other).Ticks).Single();
            var backward = Db.Source().Select(() => other.Subtract(date).Ticks).Single();

            Assert.AreEqual((Start - Later).Ticks, forward);
            Assert.AreEqual((Later - Start).Ticks, backward);
        }

        [TestMethod]
        public void AddTicks_reaches_the_exact_tick_for_small_and_large_counts()
        {
            var date = new DateTime(2024, 1, 1, 10, 5, 30);
            foreach (var ticks in new long[] { 0, 1, 99, 100, 12_345, 21_474_836_470L, TimeSpan.TicksPerDay * 3 + 7, -TimeSpan.TicksPerDay - 12_345 })
            {
                var t = ticks;
                var actual = Db.Source().Select(() => date.AddTicks(t)).Single();
                Assert.AreEqual(date.AddTicks(ticks), actual, $"AddTicks({ticks})");
            }
        }

        [TestMethod]
        public void Ticks_keep_their_sub_millisecond_digits_on_a_datetime2_value()
        {
            // A DateTime parameter reaches SQL Server as datetime (3 ms steps), so the sub-millisecond digits have to come
            // from a datetime2 built on the server.
            var ticks = Db.Source().Select(() => SqlServerFunctions.DateTime2FromParts(2024, 1, 1, 10, 5, 30, 1234567, 7).Value.Ticks).Single();
            Assert.AreEqual(new DateTime(2024, 1, 1, 10, 5, 30).AddTicks(1234567).Ticks, ticks);

            var diff = Db.Source().Select(() => SqlServerFunctions.DateTime2FromParts(2024, 1, 1, 10, 5, 30, 1234567, 7).Value.Subtract(SqlServerFunctions.DateTime2FromParts(2024, 1, 1, 10, 5, 29, 0, 7).Value).Ticks).Single();
            Assert.AreEqual(TimeSpan.TicksPerSecond + 1234567, diff);
        }

        [TestMethod]
        public void Ticks_of_a_date_is_the_count_since_year_one()
        {
            var date = Start;
            var ticks = Db.Source().Select(() => date.Ticks).Single();
            Assert.AreEqual(Start.Ticks, ticks);
        }
    }
}
