using Atis.Orm;
using Atis.SqlExpressionEngine;
using System;
using System.Linq;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     <para>
    ///         <c>g.All(x =&gt; ...)</c> on a group. On a group <c>All</c> is <c>Enumerable.All</c>, whose lambda is not
    ///         quoted, and <c>AllToAnyRewriterPreprocessor</c> only rewrote the quoted <c>Queryable.All</c>, so no
    ///         converter was found ("No Converter Factory has been defined for ... g.All(...)"). <c>g.Any(..)</c>
    ///         already worked; <c>g.All(p)</c> is now <c>!g.Any(!p)</c> like a query's <c>All</c>.
    ///     </para>
    /// </summary>
    [TestClass]
    public class GroupAllExecutionTests
    {
        private const string ServerConnectionString =
            "Server=.;Integrated Security=true;Encrypt=True;TrustServerCertificate=True";

        private const string Marker = "GroupAll";

        [TestInitialize]
        public void EnsureDatabase() => new TestDatabaseSetup(ServerConnectionString).Setup();

        private static void Seed(OrmDbContext db, string firstName, decimal salary, int number)
        {
            var email = firstName.ToLower() + number + "@groupall.test";
            db.InsertEntity<TestEntities.Employee>()
              .Value(x => x.FirstName, () => firstName)
              .Value(x => x.LastName, () => Marker)
              .Value(x => x.Email, () => email)
              .Value(x => x.Salary, () => salary)
              .Execute();
        }

        // Ann: 100, 200, 300 / Bob: 50 / Cy: 10, 200
        private static IQueryable<IGrouping<string, TestEntities.Employee>> SeedGroups(OrmDbContext db)
        {
            Seed(db, "Ann", 100m, 1);
            Seed(db, "Ann", 200m, 2);
            Seed(db, "Ann", 300m, 3);
            Seed(db, "Bob", 50m, 4);
            Seed(db, "Cy", 10m, 5);
            Seed(db, "Cy", 200m, 6);
            return db.CreateQuery<TestEntities.Employee>()
                     .Where(e => e.LastName == Marker)
                     .GroupBy(e => e.FirstName);
        }

        [TestMethod]
        public void All_on_a_group_checks_every_row_of_that_group()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                var rows = SeedGroups(db)
                    .Select(g => new { g.Key, AllPaid = g.All(x => x.Salary >= 50m) })
                    .ToList()
                    .Select(x => $"{x.Key}:{x.AllPaid}")
                    .OrderBy(x => x, StringComparer.Ordinal)
                    .ToArray();

                CollectionAssert.AreEqual(new[] { "Ann:True", "Bob:True", "Cy:False" }, rows);
            });
        }

        [TestMethod]
        public void All_on_a_filtered_group_checks_only_the_filtered_rows()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                // rows of 100 or more only; Bob has none, and All over no rows is true
                var rows = SeedGroups(db)
                    .Select(g => new { g.Key, AllBig = g.Where(x => x.Salary >= 100m).All(x => x.Salary >= 200m) })
                    .ToList()
                    .Select(x => $"{x.Key}:{x.AllBig}")
                    .OrderBy(x => x, StringComparer.Ordinal)
                    .ToArray();

                CollectionAssert.AreEqual(new[] { "Ann:False", "Bob:True", "Cy:True" }, rows);
            });
        }

        [TestMethod]
        public void All_on_a_group_can_choose_groups()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                var names = SeedGroups(db).Where(g => g.All(x => x.Salary >= 50m)).Select(g => g.Key).ToList()
                                          .OrderBy(x => x, StringComparer.Ordinal).ToArray();

                CollectionAssert.AreEqual(new[] { "Ann", "Bob" }, names);
            });
        }
    }
}
