using Atis.Orm;
using Atis.SqlExpressionEngine;
using System;
using System.Linq;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     <para>
    ///         <c>Skip</c> with no <c>Take</c> after it. The translator wrote <c>OFFSET ... FETCH NEXT ...</c> only when
    ///         both counts were set, so a lone Skip lost its OFFSET: the rows were not skipped, and wherever the query
    ///         became a sub query SQL Server refused its ORDER BY ("invalid in ... subqueries ... unless TOP, OFFSET").
    ///         These run on SQL Server because only the server says whether the SQL is valid and which rows it gives.
    ///     </para>
    /// </summary>
    [TestClass]
    public class SkipWithoutTakeExecutionTests
    {
        private const string ServerConnectionString =
            "Server=.;Integrated Security=true;Encrypt=True;TrustServerCertificate=True";

        private const string Marker = "SkipWithoutTake";

        [TestInitialize]
        public void EnsureDatabase() => new TestDatabaseSetup(ServerConnectionString).Setup();

        private static void Seed(OrmDbContext db, params string[] firstNames)
        {
            foreach (var firstName in firstNames)
            {
                db.InsertEntity<TestEntities.Employee>()
                  .Value(x => x.FirstName, () => firstName)
                  .Value(x => x.LastName, () => Marker)
                  .Value(x => x.Email, () => firstName.ToLower() + "@skipwithouttake.test")
                  .Value(x => x.Salary, () => 1m)
                  .Execute();
            }
        }

        [TestMethod]
        public void Skip_without_Take_skips_the_rows()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                Seed(db, "Ann", "Bob", "Cid");
                var names = db.CreateQuery<TestEntities.Employee>()
                              .Where(x => x.LastName == Marker)
                              .OrderBy(x => x.EmployeeId)
                              .Skip(1)
                              .Select(x => x.FirstName)
                              .ToList();

                Assert.AreEqual("Bob,Cid", string.Join(",", names));
            });
        }

        [TestMethod]
        public void Skip_zero_without_Take_keeps_every_row()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                Seed(db, "Ann", "Bob");
                var names = db.CreateQuery<TestEntities.Employee>()
                              .Where(x => x.LastName == Marker)
                              .OrderBy(x => x.EmployeeId)
                              .Skip(0)
                              .Select(x => x.FirstName)
                              .ToList();

                Assert.AreEqual("Ann,Bob", string.Join(",", names));
            });
        }

        [TestMethod]
        public void Skip_without_Take_inside_a_sub_query_skips_the_rows()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                Seed(db, "Ann", "Bob", "Cid");
                var employees = db.CreateQuery<TestEntities.Employee>();
                var count = employees.Where(e => e.LastName == Marker && e.FirstName == "Ann")
                                     .Select(e => employees.Where(x => x.LastName == Marker).OrderBy(x => x.EmployeeId).Skip(1).Count())
                                     .ToList()
                                     .Single();

                Assert.AreEqual(2, count);
            });
        }
    }
}
