using Atis.Orm;
using Atis.SqlExpressionEngine;
using System;
using System.Linq;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     <para>
    ///         Skip, Take and Paging written inside a lambda (a sub query) with a count read from a variable. The same
    ///         query runs twice from one call site with a different count; the second run must use its own count.
    ///         These run on SQL Server because a wrong count only shows in the rows.
    ///     </para>
    /// </summary>
    [TestClass]
    public class SubQueryPagingCountExecutionTests
    {
        private const string ServerConnectionString =
            "Server=.;Integrated Security=true;Encrypt=True;TrustServerCertificate=True";

        private const string Marker = "SubQueryPaging";

        [TestInitialize]
        public void EnsureDatabase() => new TestDatabaseSetup(ServerConnectionString).Setup();

        private static void Seed(OrmDbContext db, params string[] firstNames)
        {
            foreach (var firstName in firstNames)
            {
                db.InsertEntity<TestEntities.Employee>()
                  .Value(x => x.FirstName, () => firstName)
                  .Value(x => x.LastName, () => Marker)
                  .Value(x => x.Email, () => firstName.ToLower() + "@subquerypaging.test")
                  .Value(x => x.Salary, () => 1m)
                  .Execute();
            }
        }

        [TestMethod]
        public void Skip_inside_a_sub_query_uses_the_count_of_each_run()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                Seed(db, "Ann", "Bob", "Cid");
                var employees = db.CreateQuery<TestEntities.Employee>();
                int Run(int skip) =>
                    employees.Where(e => e.LastName == Marker && e.FirstName == "Ann")
                             .Select(e => employees.Where(x => x.LastName == Marker).OrderBy(x => x.EmployeeId).Skip(skip).Count())
                             .ToList().Single();

                Assert.AreEqual(2, Run(1));
                Assert.AreEqual(1, Run(2));
            });
        }

        [TestMethod]
        public void Take_inside_a_sub_query_uses_the_count_of_each_run()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                Seed(db, "Ann", "Bob", "Cid");
                var employees = db.CreateQuery<TestEntities.Employee>();
                int Run(int take) =>
                    employees.Where(e => e.LastName == Marker && e.FirstName == "Ann")
                             .Select(e => employees.Where(x => x.LastName == Marker).OrderBy(x => x.EmployeeId).Take(take).Count())
                             .ToList().Single();

                Assert.AreEqual(1, Run(1));
                Assert.AreEqual(2, Run(2));
            });
        }

        [TestMethod]
        public void Take_after_Skip_inside_a_sub_query_uses_the_counts_of_each_run()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                Seed(db, "Ann", "Bob", "Cid");
                var employees = db.CreateQuery<TestEntities.Employee>();
                int Run(int skip, int take) =>
                    employees.Where(e => e.LastName == Marker && e.FirstName == "Ann")
                             .Select(e => employees.Where(x => x.LastName == Marker).OrderBy(x => x.EmployeeId).Skip(skip).Take(take).Count())
                             .ToList().Single();

                Assert.AreEqual(1, Run(2, 5));
                Assert.AreEqual(2, Run(0, 2));
            });
        }

        [TestMethod]
        public void Paging_inside_a_sub_query_uses_the_page_of_each_run()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                Seed(db, "Ann", "Bob", "Cid");
                var employees = db.CreateQuery<TestEntities.Employee>();
                int Run(int page, int size) =>
                    employees.Where(e => e.LastName == Marker && e.FirstName == "Ann")
                             .Select(e => employees.Where(x => x.LastName == Marker).OrderBy(x => x.EmployeeId).Paging(page, size).Count())
                             .ToList().Single();

                Assert.AreEqual(2, Run(1, 2));
                Assert.AreEqual(1, Run(2, 2));
            });
        }
    }
}
