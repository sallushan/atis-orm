namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    [TestClass]
    public class DateFunctionsTests : TestBase
    {
        [TestMethod]
        public void Date_properties_test()
        {
            SqlAssert.Query(db =>
            {
                var date = new DateTime(2024, 1, 1, 10, 5, 30);
                var q = db.Source().Select(() => new { date.Year, date.Month, date.Day, date.Hour, date.Minute, date.Second, date.Millisecond, date.Ticks });
                return q;
            },
                @"
SELECT t1.Year AS Year, t1.Month AS Month, t1.Day AS Day, t1.Hour AS Hour, t1.Minute AS Minute, t1.Second AS Second, t1.Millisecond AS Millisecond, t1.Ticks AS Ticks
FROM (SELECT DATEPART(Year, @p0) AS Year, DATEPART(Month, @p1) AS Month, DATEPART(Day, @p2) AS Day, DATEPART(Hour, @p3) AS Hour, DATEPART(Minute, @p4) AS Minute, DATEPART(Second, @p5) AS Second, DATEPART(Millisecond, @p6) AS Millisecond, DATEPART(Tick, @p7) AS Ticks) AS t1",
                sqlServer: @"
SELECT t1.Year AS Year, t1.Month AS Month, t1.Day AS Day, t1.Hour AS Hour, t1.Minute AS Minute, t1.Second AS Second, t1.Millisecond AS Millisecond, t1.Ticks AS Ticks
FROM (SELECT DATEPART(Year, @p0) AS Year, DATEPART(Month, @p1) AS Month, DATEPART(Day, @p2) AS Day, DATEPART(Hour, @p3) AS Hour, DATEPART(Minute, @p4) AS Minute, DATEPART(Second, @p5) AS Second, DATEPART(Millisecond, @p6) AS Millisecond, (DATEDIFF_BIG(MICROSECOND, CAST('00010101' AS datetime2(7)), CAST(@p7 AS datetime2(7))) * 10 + DATEPART(NANOSECOND, CAST(@p8 AS datetime2(7))) % 1000 / 100) AS Ticks) AS t1");
        }

        [TestMethod]
        public void Date_functions_test()
        {
            // Subtract(d2) is date - d2, and DATEDIFF(part, start, end) is end - start, so the date is the END argument.
            // Which argument is which shows in the parameter order, not in this text; DateArithmeticExecutionTests runs it.
            // SQL Server has no tick date part, so there ticks are written with nanoseconds and microseconds.
            SqlAssert.Query(db =>
            {
            var date = new DateTime(2024, 1, 1, 10, 5, 30);
            var d2 = new DateTime(2024, 1, 10, 0, 0, 0);
                var q = db.Source().Select(() => new
            {
                Y = date.AddYears(1),
                M = date.AddMonths(1),
                D = date.AddDays(1),
                H = date.AddHours(1),
                MN = date.AddMinutes(1),
                S = date.AddSeconds(1),
                MS = date.AddMilliseconds(1),
                NS = date.AddTicks(1),
                S1 = date.Subtract(d2).Days,
                S2 = date.Subtract(d2).Hours,
                S3 = date.Subtract(d2).Minutes,
                S4 = date.Subtract(d2).Seconds,
                S5 = date.Subtract(d2).Milliseconds,
                S6 = date.Subtract(d2).Ticks,
            });
                return q;
            },
                @"
SELECT t1.Y AS Y, t1.M AS M, t1.D AS D, t1.H AS H, t1.MN AS MN, t1.S AS S, t1.MS AS MS, t1.NS AS NS, t1.S1 AS S1, t1.S2 AS S2, t1.S3 AS S3, t1.S4 AS S4, t1.S5 AS S5, t1.S6 AS S6
FROM (SELECT DATEADD(Year, @p0, @p1) AS Y, DATEADD(Month, @p2, @p3) AS M, DATEADD(Day, @p4, @p5) AS D, DATEADD(Hour, @p6, @p7) AS H, DATEADD(Minute, @p8, @p9) AS MN, DATEADD(Second, @p10, @p11) AS S, DATEADD(Millisecond, @p12, @p13) AS MS, DATEADD(Tick, @p14, @p15) AS NS, DATEDIFF(Day, @p16, @p17) AS S1, DATEDIFF(Hour, @p18, @p19) AS S2, DATEDIFF(Minute, @p20, @p21) AS S3, DATEDIFF(Second, @p22, @p23) AS S4, DATEDIFF(Millisecond, @p24, @p25) AS S5, DATEDIFF(Tick, @p26, @p27) AS S6) AS t1",
                sqlServer: @"
SELECT t1.Y AS Y, t1.M AS M, t1.D AS D, t1.H AS H, t1.MN AS MN, t1.S AS S, t1.MS AS MS, t1.NS AS NS, t1.S1 AS S1, t1.S2 AS S2, t1.S3 AS S3, t1.S4 AS S4, t1.S5 AS S5, t1.S6 AS S6
FROM (SELECT DATEADD(Year, @p0, @p1) AS Y, DATEADD(Month, @p2, @p3) AS M, DATEADD(Day, @p4, @p5) AS D, DATEADD(Hour, @p6, @p7) AS H, DATEADD(Minute, @p8, @p9) AS MN, DATEADD(Second, @p10, @p11) AS S, DATEADD(Millisecond, @p12, @p13) AS MS, DATEADD(NANOSECOND, CAST((@p14) % 10000000 * 100 AS int), DATEADD(SECOND, CAST((@p15) % 864000000000 / 10000000 AS int), DATEADD(DAY, CAST((@p16) / 864000000000 AS int), CAST(@p17 AS datetime2(7))))) AS NS, DATEDIFF(Day, @p18, @p19) AS S1, DATEDIFF(Hour, @p20, @p21) AS S2, DATEDIFF(Minute, @p22, @p23) AS S3, DATEDIFF(Second, @p24, @p25) AS S4, DATEDIFF(Millisecond, @p26, @p27) AS S5, (DATEDIFF_BIG(MICROSECOND, CAST(@p28 AS datetime2(7)), CAST(@p29 AS datetime2(7))) * 10 + (DATEPART(NANOSECOND, CAST(@p30 AS datetime2(7))) % 1000 - DATEPART(NANOSECOND, CAST(@p31 AS datetime2(7))) % 1000) / 100) AS S6) AS t1");
        }

        [TestMethod]
        public void Select_nullable_DateTime_property_with_Date_property_selected_should_translate_to_cast()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<Student>();
                var q = students.Select(x => new { C1 = x.RecordUpdateDate.Value.Date, C2 = x.RecordUpdateDate.Value.AddDays(3) });
                return q;
            },
                @"
SELECT CAST(t1.RecordUpdateDate AS Date) AS C1, DATEADD(Day, @p0, t1.RecordUpdateDate) AS C2
FROM Student AS t1");
        }

    }
}
