using Atis.Orm;
using Atis.SqlExpressionEngine;
using System;
using System.Linq;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     <para>
    ///         A recursive sub-query whose anchor reads the outer row: for each manager, the chain of everyone below
    ///         them. A CTE cannot read the outer row, so the engine moves the outer query into a CTE that the anchor
    ///         cross joins, and the recursive CTE then holds the chains of all managers together.
    ///     </para>
    ///     <para>
    ///         The bug pinned here: the sub-query read that CTE with no link back to its own manager, so every
    ///         manager got the count of all chains. Now the outer value is carried through the CTE as a hidden
    ///         <c>OuterKey</c> column and matched to the outer row. This runs on SQL Server because the bug only shows
    ///         in the numbers.
    ///     </para>
    /// </summary>
    [TestClass]
    public class CorrelatedRecursiveQueryExecutionTests
    {
        private const string ServerConnectionString =
            "Server=.;Integrated Security=true;Encrypt=True;TrustServerCertificate=True";

        private const string Marker = "CorrelatedRecursive";

        [TestInitialize]
        public void EnsureDatabase() => new TestDatabaseSetup(ServerConnectionString).Setup();

        private static int Seed(OrmDbContext db, string firstName, int? managerId = null)
        {
            var rows = db.InsertEntity<TestEntities.Employee>()
                         .Value(x => x.FirstName, () => firstName)
                         .Value(x => x.LastName, () => Marker)
                         .Value(x => x.Email, () => firstName.ToLower() + "@correlatedrecursive.test")
                         .Value(x => x.Salary, () => 1m)
                         .Value(x => x.ManagerId, () => managerId)
                         .Output(x => x.EmployeeId)
                         .ExecuteDictionary();
            return (int)rows[0]["EmployeeId"];
        }

        [TestMethod]
        public void Each_manager_counts_only_the_people_below_them()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                // Ann -> Bob -> Cid, and Dee -> Eve
                var ann = Seed(db, "Ann");
                var bob = Seed(db, "Bob", ann);
                Seed(db, "Cid", bob);
                var dee = Seed(db, "Dee");
                Seed(db, "Eve", dee);

                var employees = db.CreateQuery<TestEntities.Employee>();
                var rows = employees
                             .Where(m => m.LastName == Marker)
                             .Select(m => new
                             {
                                 m.FirstName,
                                 Below = employees.Where(x => x.ManagerId == m.EmployeeId)
                                                  .RecursiveUnion(previous => from s in employees
                                                                              join p in previous on s.ManagerId equals p.EmployeeId
                                                                              select s)
                                                  .Count()
                             })
                             .ToList()
                             .OrderBy(x => x.FirstName, StringComparer.Ordinal)
                             .Select(x => x.FirstName + ":" + x.Below)
                             .ToArray();

                // Before the fix every manager got 4 (all chains together).
                CollectionAssert.AreEqual(new[] { "Ann:2", "Bob:1", "Cid:0", "Dee:1", "Eve:0" }, rows);
            });
        }

        [TestMethod]
        public void A_manager_is_kept_only_when_their_own_chain_has_the_person()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                var ann = Seed(db, "Ann");
                var bob = Seed(db, "Bob", ann);
                Seed(db, "Cid", bob);
                var dee = Seed(db, "Dee");
                Seed(db, "Eve", dee);

                var employees = db.CreateQuery<TestEntities.Employee>();
                var rows = employees
                             .Where(m => m.LastName == Marker &&
                                         employees.Where(x => x.ManagerId == m.EmployeeId)
                                                  .RecursiveUnion(previous => from s in employees
                                                                              join p in previous on s.ManagerId equals p.EmployeeId
                                                                              select s)
                                                  .Any(x => x.FirstName == "Cid"))
                             .Select(m => m.FirstName)
                             .ToList()
                             .OrderBy(x => x, StringComparer.Ordinal)
                             .ToArray();

                // Before the fix every row was kept, because some chain has Cid.
                CollectionAssert.AreEqual(new[] { "Ann", "Bob" }, rows);
            });
        }
    }
}
