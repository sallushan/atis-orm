using Atis.Orm;
using Atis.SqlExpressionEngine;
using System;
using System.Linq;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     <para>
    ///         <c>query.All(pred)</c> as the whole query. It is rewritten to <c>!query.Any(!pred)</c>, so the converted
    ///         root is <c>NOT EXISTS (...)</c>. Only a root <c>EXISTS</c> used to be put into a one-column query, so
    ///         the reader got a bare condition and failed with "SqlNotExpression is not supported".
    ///     </para>
    /// </summary>
    [TestClass]
    public class TopLevelAllExecutionTests
    {
        private const string ServerConnectionString =
            "Server=.;Integrated Security=true;Encrypt=True;TrustServerCertificate=True";

        private const string Marker = "TopLevelAll";

        [TestInitialize]
        public void EnsureDatabase() => new TestDatabaseSetup(ServerConnectionString).Setup();

        private static void Seed(OrmDbContext db, string firstName, decimal salary, int number, int? managerId)
        {
            var email = firstName.ToLower() + number + "@toplevelall.test";
            db.InsertEntity<TestEntities.Employee>()
              .Value(x => x.FirstName, () => firstName)
              .Value(x => x.LastName, () => Marker)
              .Value(x => x.Email, () => email)
              .Value(x => x.Salary, () => salary)
              .Value(x => x.ManagerId, () => managerId)
              .Execute();
        }

        // Ann 100 (manager 1), Ann 200 (manager 2), Bob 50 (no manager)
        private static IQueryable<TestEntities.Employee> SeedRows(OrmDbContext db)
        {
            Seed(db, "Ann", 100m, 1, 1);
            Seed(db, "Ann", 200m, 2, 2);
            Seed(db, "Bob", 50m, 3, null);
            return db.CreateQuery<TestEntities.Employee>().Where(e => e.LastName == Marker);
        }

        [TestMethod]
        public void All_as_the_whole_query_checks_every_row()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                var rows = SeedRows(db);

                Assert.IsTrue(rows.All(e => e.Salary >= 50m));
                Assert.IsFalse(rows.All(e => e.Salary > 50m));
            });
        }

        [TestMethod]
        public void All_over_no_rows_is_true()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                var rows = SeedRows(db).Where(e => e.FirstName == "nobody");

                Assert.IsTrue(rows.All(e => e.Salary > 1000m));
            });
        }

        [TestMethod]
        public void All_over_groups_checks_every_group()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                var groups = SeedRows(db).GroupBy(e => e.FirstName);

                Assert.IsTrue(groups.All(g => g.Count() >= 1));
                Assert.IsFalse(groups.All(g => g.Count() >= 2));
            });
        }
    }
}
