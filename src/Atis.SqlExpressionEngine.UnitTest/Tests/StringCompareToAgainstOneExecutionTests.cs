using Atis.Orm;
using Atis.SqlExpressionEngine;
using System;
using System.Linq;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     <para>
    ///         <c>a.CompareTo(b)</c> compared with the constant 1. The engine reads the result as -1, 0 or 1 (the sign,
    ///         which is all SQL can give), so <c>&lt; 1</c> means <c>a &lt;= b</c>, <c>&lt;= 1</c> always holds and
    ///         <c>&gt; 1</c> never holds. These used to be written as <c>&lt;</c>, <c>&lt;</c> and <c>&gt;</c>, so rows were
    ///         lost or added. They run on SQL Server because the bug only shows in the rows returned.
    ///     </para>
    /// </summary>
    [TestClass]
    public class StringCompareToAgainstOneExecutionTests
    {
        private const string ServerConnectionString =
            "Server=.;Integrated Security=true;Encrypt=True;TrustServerCertificate=True";

        private const string Marker = "CompareToOne";

        [TestInitialize]
        public void EnsureDatabase() => new TestDatabaseSetup(ServerConnectionString).Setup();

        private static void Seed(OrmDbContext db, params string[] firstNames)
        {
            foreach (var firstName in firstNames)
            {
                db.InsertEntity<TestEntities.Employee>()
                  .Value(x => x.FirstName, () => firstName)
                  .Value(x => x.LastName, () => Marker)
                  .Value(x => x.Email, () => firstName.ToLower() + "@comparetoone.test")
                  .Value(x => x.Salary, () => 1m)
                  .Execute();
            }
        }

        private static string[] Names(IQueryable<TestEntities.Employee> query)
            => query.Select(e => e.FirstName).ToList().OrderBy(x => x, StringComparer.Ordinal).ToArray();

        [TestMethod]
        public void Less_than_one_keeps_the_equal_row()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                Seed(db, "Ann", "Bob", "Cid");
                var employees = db.CreateQuery<TestEntities.Employee>();

                var names = Names(employees.Where(e => e.LastName == Marker && e.FirstName.CompareTo("Bob") < 1));

                // before the fix: only Ann ('<' lost Bob)
                CollectionAssert.AreEqual(new[] { "Ann", "Bob" }, names);
            });
        }

        [TestMethod]
        public void Less_than_or_equal_to_one_keeps_every_row()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                Seed(db, "Ann", "Bob", "Cid");
                var employees = db.CreateQuery<TestEntities.Employee>();

                var names = Names(employees.Where(e => e.LastName == Marker && e.FirstName.CompareTo("Bob") <= 1));

                // before the fix: only Ann ('<')
                CollectionAssert.AreEqual(new[] { "Ann", "Bob", "Cid" }, names);
            });
        }

        [TestMethod]
        public void Greater_than_one_keeps_no_row()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                Seed(db, "Ann", "Bob", "Cid");
                var employees = db.CreateQuery<TestEntities.Employee>();

                var names = Names(employees.Where(e => e.LastName == Marker && e.FirstName.CompareTo("Bob") > 1));

                // before the fix: Cid ('>')
                CollectionAssert.AreEqual(Array.Empty<string>(), names);
            });
        }
    }
}
