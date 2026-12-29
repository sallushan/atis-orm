using Atis.Orm;
using Atis.SqlExpressionEngine;
using System;
using System.Linq;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     <para>
    ///         A query method whose lambda reads the groups, e.g. <c>groups.Count(g =&gt; g.Count() &gt; 1)</c> or
    ///         <c>groups.Max(g =&gt; g.Count())</c>. These converters read their lambda parameter as a row, so
    ///         <c>g.Count()</c> failed to convert, and a condition on the groups went to WHERE, which SQL Server
    ///         refuses ("An aggregate may not appear in the WHERE clause"). <c>GroupLambdaRewriterPreprocessor</c> turns
    ///         them into <c>groups.Where(g =&gt; ...).Count()</c> / <c>groups.Select(g =&gt; ...).Max()</c>, and
    ///         <c>Where</c> on groups now goes to HAVING also after an <c>OrderBy</c>.
    ///     </para>
    /// </summary>
    [TestClass]
    public class GroupLambdaQueryMethodExecutionTests
    {
        private const string ServerConnectionString =
            "Server=.;Integrated Security=true;Encrypt=True;TrustServerCertificate=True";

        private const string Marker = "GroupLambda";

        [TestInitialize]
        public void EnsureDatabase() => new TestDatabaseSetup(ServerConnectionString).Setup();

        private static void Seed(OrmDbContext db, string firstName, decimal salary, int number)
        {
            var email = firstName.ToLower() + number + "@grouplambda.test";
            db.InsertEntity<TestEntities.Employee>()
              .Value(x => x.FirstName, () => firstName)
              .Value(x => x.LastName, () => Marker)
              .Value(x => x.Email, () => email)
              .Value(x => x.Salary, () => salary)
              .Execute();
        }

        // Ann: 100, 200, 300 / Bob: 50 / Cy: 10, 20 -> group sizes 3, 1, 2
        private static IQueryable<IGrouping<string, TestEntities.Employee>> SeedGroups(OrmDbContext db)
        {
            Seed(db, "Ann", 100m, 1);
            Seed(db, "Ann", 200m, 2);
            Seed(db, "Ann", 300m, 3);
            Seed(db, "Bob", 50m, 4);
            Seed(db, "Cy", 10m, 5);
            Seed(db, "Cy", 20m, 6);
            return db.CreateQuery<TestEntities.Employee>()
                     .Where(e => e.LastName == Marker)
                     .GroupBy(e => e.FirstName);
        }

        [TestMethod]
        public void Count_with_a_condition_on_the_groups_counts_the_matching_groups()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                var groups = SeedGroups(db);

                Assert.AreEqual(2, groups.Count(g => g.Count() > 1));
                Assert.AreEqual(2L, groups.LongCount(g => g.Count() > 1));
            });
        }

        [TestMethod]
        public void Any_with_a_condition_on_the_groups_checks_the_groups()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                var groups = SeedGroups(db);

                Assert.IsTrue(groups.Any(g => g.Count() > 2));
                Assert.IsFalse(groups.Any(g => g.Count() > 3));
            });
        }

        [TestMethod]
        public void Aggregates_over_a_value_per_group_use_one_value_per_group()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                var groups = SeedGroups(db);

                Assert.AreEqual(3, groups.Max(g => g.Count()));
                Assert.AreEqual(1, groups.Min(g => g.Count()));
                Assert.AreEqual(6, groups.Sum(g => g.Count()));
                Assert.AreEqual(2.0, groups.Average(g => g.Count()));
                Assert.AreEqual(600m, groups.Max(g => g.Sum(x => x.Salary)));
            });
        }

        [TestMethod]
        public void A_condition_on_ordered_groups_goes_to_having()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                var groups = SeedGroups(db);

                var names = groups.OrderBy(g => g.Key).Where(g => g.Count() > 1).Select(g => g.Key).ToList();

                CollectionAssert.AreEqual(new[] { "Ann", "Cy" }, names);
            });
        }

        [TestMethod]
        public void A_count_of_groups_inside_a_projection_counts_per_outer_row()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                var groups = SeedGroups(db);
                var employees = db.CreateQuery<TestEntities.Employee>();

                // for each Ann row: how many first-name groups (of this marker) have more rows than this salary / 100
                var rows = employees.Where(e => e.LastName == Marker && e.FirstName == "Ann")
                                    .OrderBy(e => e.Salary)
                                    .Select(e => new
                                    {
                                        e.Salary,
                                        Bigger = employees.Where(x => x.LastName == Marker)
                                                          .GroupBy(x => x.FirstName)
                                                          .Count(g => g.Count() > e.Salary / 100m)
                                    })
                                    .ToList()
                                    .Select(x => $"{x.Salary:0}:{x.Bigger}")
                                    .ToArray();

                // 100 -> groups with more than 1 row (Ann, Cy) = 2; 200 -> more than 2 (Ann) = 1; 300 -> more than 3 = 0
                CollectionAssert.AreEqual(new[] { "100:2", "200:1", "300:0" }, rows);
            });
        }

        [TestMethod]
        public void A_let_over_a_group_gives_the_same_rows_as_CSharp()
        {
            // query syntax "let" over a group compiles to Select(g => new { g, c }) ... x.g.Key; it is inlined to
            // Where(g => g.Count() > 1) ... (HAVING), the anonymous object never reaches the converters
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                var groups = SeedGroups(db);
                var rows = db.CreateQuery<TestEntities.Employee>().Where(e => e.LastName == Marker).ToList();

                var expected = (from e in rows
                                group e by e.FirstName into g
                                let c = g.Count()
                                let top = g.Max(x => x.Salary)
                                where c > 1 && top > 25m
                                orderby c descending
                                select $"{g.Key}:{c}:{top:0}").ToArray();

                var actual = (from g in groups
                              let c = g.Count()
                              let top = g.Max(x => x.Salary)
                              where c > 1 && top > 25m
                              orderby c descending
                              select new { g.Key, c, top })
                             .ToList()
                             .Select(x => $"{x.Key}:{x.c}:{x.top:0}")
                             .ToArray();

                CollectionAssert.AreEqual(new[] { "Ann:3:300" }, expected);
                CollectionAssert.AreEqual(expected, actual);
                Assert.AreEqual(2, (from g in groups let c = g.Count() where c > 1 select g.Key).Count());
            });
        }
    }
}
