namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    [TestClass]
    public class DirectSelectCallTests : TestBase
    {
        [TestMethod]
        public void Direct_Select_method_call()
        {
            SqlAssert.Query(db => db.Source().Select(() => new { n = 1 })
                            .Where(x => x.n > 5),
                @"
SELECT t1.n AS n
FROM (SELECT @p0 AS n) AS t1
WHERE (t1.n > @p1)");
        }

        [TestMethod]
        public void Direct_Select_method_call_with_scalar_value()
        {
            SqlAssert.Query(db => db.Source().Select(() => 1)
                            .Where(x => x > 5),
                @"
SELECT t1.Col1 AS Col1
FROM (SELECT @p0 AS Col1) AS t1
WHERE (t1.Col1 > @p1)");
        }

        [TestMethod]
        public void Direct_Select_method_call_with_sub_query_as_scalar_column()
        {
            SqlAssert.Query(db =>
            {
                var invoices = db.CreateQuery<Invoice>();
                var q = db.Source().Select(() => invoices.Count())
                .Where(x => x > 5);
                return q;
            },
                @"
SELECT t1.Col1 AS Col1
FROM (SELECT (
SELECT Count(1) AS Col1
FROM Invoice AS t2
) AS Col1) AS t1
WHERE (t1.Col1 > @p0)");
        }

        [TestMethod]
        public void Direct_Select_method_call_with_sub_query_as_projection()
        {
            SqlAssert.Query(db =>
            {
                var invoices = db.CreateQuery<Invoice>();
                var q = db.Source().Select(() => new { InvoiceCount = invoices.Count() })
                .Where(x => x.InvoiceCount > 5);
                return q;
            },
                @"
SELECT t1.InvoiceCount AS InvoiceCount
FROM (SELECT (
SELECT Count(1) AS Col1
FROM Invoice AS t2
) AS InvoiceCount) AS t1
WHERE (t1.InvoiceCount > @p0)");
        }

        [TestMethod]
        public void Direct_Select_with_recursive_query_to_generate_sequence()
        {
            SqlAssert.Query(db => db.Source().Select(() => new { n = 1 })
                           .RecursiveUnion(
                                anchor => anchor
                                            .Where(anchorMember => anchorMember.n < 10)
                                            .Select(anchorMember => new { n = anchorMember.n + 1 })
                            ),
                @"
WITH cte1 AS
(
SELECT t2.n AS n
FROM (SELECT @p0 AS n) AS t2
UNION ALL
SELECT (t3.n + @p1) AS n
FROM cte1 AS t3
WHERE (t3.n < @p2)
)
SELECT t4.n AS n
FROM cte1 AS t4");
        }

        [TestMethod]
        public void Direct_Select_with_recursive_query_generate_missing_dates()
        {
            SqlAssert.Query(db =>
            {
                var start = new DateTime(2024, 1, 1);
                var end = new DateTime(2024, 1, 31);
                var days = (end - start).Days;

                var dateSequence = db.Source().Select(() => new { DayOffset = 0 })
                .RecursiveUnion(anchor =>
                anchor
                .Where(x => x.DayOffset < days)
                .Select(x => new { DayOffset = x.DayOffset + 1 })
                )
                .Select(x => new { Date = start.AddDays(x.DayOffset) });

                var invoices = db.CreateQuery<Invoice>();
                var q = from date in dateSequence
                join invoice in invoices on date.Date equals invoice.InvoiceDate into invoiceGroup
                select new { date.Date, InvoiceCount = invoiceGroup.Count(), TotalSales = invoiceGroup.SelectMany(x => x.NavLines).Sum(y => y.LineTotal) };
                return q;
            },
                @"
WITH cte1 AS
(
SELECT t2.DayOffset AS DayOffset
FROM (SELECT @p0 AS DayOffset) AS t2
UNION ALL
SELECT (t3.DayOffset + @p1) AS DayOffset
FROM cte1 AS t3
WHERE (t3.DayOffset < @p2)
)
SELECT t4.Date AS Date, (
SELECT Count(1) AS Col1
FROM Invoice AS t5
WHERE (t4.Date = t5.InvoiceDate)
) AS InvoiceCount, (
SELECT Sum(t6.LineTotal) AS Col1
FROM Invoice AS t7
INNER JOIN InvoiceDetail AS t6 ON (t7.RowId = t6.InvoiceId)
WHERE (t4.Date = t7.InvoiceDate)
) AS TotalSales
FROM (
SELECT DATEADD(Day, t8.DayOffset, @p3) AS Date
FROM cte1 AS t8
) AS t4");
        }

        [TestMethod]
        public void CrossApply_over_UnionAll_of_standalone_selects_replaces_a_VALUES_list()
        {
            SqlAssert.Query(db =>
            {
                var invoices = db.CreateQuery<Invoice>();
                var q = invoices
                .CrossApply(
                i => db.Source().Select(() => new { Label = "Active" })
                .UnionAll(db.Source().Select(() => new { Label = i.Description == null ? "NoDesc" : (string)null }))
                .UnionAll(db.Source().Select(() => new { Label = i.InvoiceId })),
                (i, v) => new { i.InvoiceId, v.Label })
                .Where(x => x.Label != null);
                return q;
            },
                @"
SELECT t1.InvoiceId AS InvoiceId, t2.Label AS Label
FROM Invoice AS t1
CROSS APPLY (
SELECT t3.Label AS Label
FROM (SELECT @p0 AS Label) AS t3
UNION ALL
SELECT t4.Label AS Label
FROM (SELECT CASE WHEN (t1.Description IS NULL) THEN @p1 ELSE @p2 END AS Label) AS t4
UNION ALL
SELECT t5.Label AS Label
FROM (SELECT t1.InvoiceId AS Label) AS t5
) AS t2
WHERE (t2.Label IS NOT NULL)");
        }
    }
}
