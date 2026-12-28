using Atis.Orm;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     <para>
    ///         <c>All(p)</c> when <c>p</c> reads a column that is NULL on some row. In C# such a row fails the check
    ///         (<c>null &gt; 0</c> is false), so <c>All</c> is false. <c>All(p)</c> is run as
    ///         <c>NOT EXISTS (... WHERE NOT p)</c>, and in SQL <c>NOT (NULL &gt; 0)</c> is not true either, so the
    ///         row was skipped and <c>All</c> came out true. Each test compares with the same query run in C#.
    ///     </para>
    /// </summary>
    [TestClass]
    public class AllWithNullsExecutionTests
    {
        private const string ServerConnectionString =
            "Server=.;Integrated Security=true;Encrypt=True;TrustServerCertificate=True";

        private const string Marker = "AllWithNulls";

        [TestInitialize]
        public void EnsureDatabase() => new TestDatabaseSetup(ServerConnectionString).Setup();

        private static void Seed(OrmDbContext db, string firstName, decimal salary, int number, int? managerId)
        {
            var email = firstName.ToLower() + number + "@allwithnulls.test";
            db.InsertEntity<TestEntities.Employee>()
              .Value(x => x.FirstName, () => firstName)
              .Value(x => x.LastName, () => Marker)
              .Value(x => x.Email, () => email)
              .Value(x => x.Salary, () => salary)
              .Value(x => x.ManagerId, () => managerId)
              .Execute();
        }

        // Ann: managers 1 and 2 / Bob: no manager / Cy: manager 3 and no manager
        private static IQueryable<TestEntities.Employee> SeedRows(OrmDbContext db)
        {
            Seed(db, "Ann", 100m, 1, 1);
            Seed(db, "Ann", 200m, 2, 2);
            Seed(db, "Bob", 50m, 3, null);
            Seed(db, "Cy", 10m, 4, 3);
            Seed(db, "Cy", 20m, 5, null);
            return db.CreateQuery<TestEntities.Employee>().Where(e => e.LastName == Marker);
        }

        [TestMethod]
        public void A_row_whose_check_reads_a_NULL_makes_All_false()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                var rows = SeedRows(db);
                var inMemory = rows.ToList();

                Assert.IsFalse(inMemory.All(e => e.ManagerId > 0));
                Assert.AreEqual(inMemory.All(e => e.ManagerId > 0), rows.All(e => e.ManagerId > 0));
                // without the NULL rows it is true
                Assert.IsTrue(rows.Where(e => e.FirstName == "Ann").All(e => e.ManagerId > 0));
            });
        }

        [TestMethod]
        public void All_on_groups_counts_a_NULL_row_as_failing()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                var rows = SeedRows(db);
                var expected = rows.ToList().GroupBy(e => e.FirstName)
                                   .Select(g => $"{g.Key}:{g.All(x => x.ManagerId > 0)}")
                                   .OrderBy(x => x, StringComparer.Ordinal).ToArray();

                var actual = rows.GroupBy(e => e.FirstName)
                                 .Select(g => new { g.Key, AllManaged = g.All(x => x.ManagerId > 0) })
                                 .ToList()
                                 .Select(x => $"{x.Key}:{x.AllManaged}")
                                 .OrderBy(x => x, StringComparer.Ordinal).ToArray();

                CollectionAssert.AreEqual(new[] { "Ann:True", "Bob:False", "Cy:False" }, expected);
                CollectionAssert.AreEqual(expected, actual);
            });
        }

        [TestMethod]
        public void All_inside_a_Where_counts_a_NULL_row_as_failing()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                var rows = SeedRows(db);

                // names whose every row has a manager: only Ann
                var names = rows.Select(e => e.FirstName).Distinct()
                                .Where(n => rows.Where(e => e.FirstName == n).All(e => e.ManagerId > 0))
                                .ToList();

                CollectionAssert.AreEqual(new[] { "Ann" }, names);
            });
        }

        [TestMethod]
        public void A_check_that_cannot_read_a_NULL_keeps_the_plain_NOT()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                var rows = SeedRows(db);

                var sql = db.TranslateToSql(rows.Select(e => rows.All(x => x.Salary > 0m)));

                StringAssert.Contains(sql, "NOT (");
                Assert.IsFalse(sql.Contains("CASE WHEN (t"), sql);
                Assert.IsTrue(rows.All(e => e.Salary > 5m));
                Assert.IsFalse(rows.All(e => e.Salary > 10m));
            });
        }
    }
}
