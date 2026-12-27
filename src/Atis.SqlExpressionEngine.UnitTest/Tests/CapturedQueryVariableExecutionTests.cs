using Atis.Orm;
using Atis.SqlExpressionEngine;
using System;
using System.Linq;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     <para>
    ///         A query captured in a variable and used inside another query, directly (<c>q.Any(...)</c>) or
    ///         through a captured object (<c>holder.Q.Any(...)</c>, which is how <c>dbc.Customers</c> is written).
    ///         The preprocessor puts the held query's own expression in place of the variable, so the compiled
    ///         query depends on what the variable holds.
    ///     </para>
    ///     <para>
    ///         Two bugs are pinned here: the holder form did not translate at all, and the direct form reused the
    ///         SQL of the first query it held for every later one, because the cache key only had the variable's
    ///         name. These run on a real SQL Server because the second bug only shows in the rows.
    ///     </para>
    /// </summary>
    [TestClass]
    public class CapturedQueryVariableExecutionTests
    {
        private const string ServerConnectionString =
            "Server=.;Integrated Security=true;Encrypt=True;TrustServerCertificate=True";

        private const string Marker = "CapturedQuery";

        [TestInitialize]
        public void EnsureDatabase() => new TestDatabaseSetup(ServerConnectionString).Setup();

        private sealed class Holder
        {
            public IQueryable<TestEntities.Employee> Q { get; set; }
        }

        private static void Seed(OrmDbContext db, string firstName)
        {
            db.InsertEntity<TestEntities.Employee>()
              .Value(x => x.FirstName, () => firstName)
              .Value(x => x.LastName, () => Marker)
              .Value(x => x.Email, () => firstName.ToLower() + "@capturedquery.test")
              .Value(x => x.Salary, () => 1m)
              .Execute();
        }

        [TestMethod]
        public void A_query_captured_directly_runs_what_it_holds_on_every_execution()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                Seed(db, "Ann");
                Seed(db, "Bob");
                var employees = db.CreateQuery<TestEntities.Employee>();
                string Run(IQueryable<TestEntities.Employee> q) =>
                    string.Join(",", employees.Where(e => e.LastName == Marker && q.Any(x => x.EmployeeId == e.EmployeeId))
                                              .Select(e => e.FirstName).ToList().OrderBy(s => s, StringComparer.Ordinal));

                Assert.AreEqual("Ann,Bob", Run(employees));
                // Same call site, so the same cache key as before the fix: it reused the first SQL and gave "Ann,Bob".
                Assert.AreEqual("Ann", Run(employees.Where(x => x.FirstName == "Ann")));
                Assert.AreEqual("Ann,Bob", Run(employees));
            });
        }

        [TestMethod]
        public void A_query_held_by_a_captured_object_is_translated_and_runs_what_it_holds()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                Seed(db, "Ann");
                Seed(db, "Bob");
                var employees = db.CreateQuery<TestEntities.Employee>();
                string Run(Holder holder) =>
                    string.Join(",", employees.Where(e => e.LastName == Marker && holder.Q.Any(x => x.EmployeeId == e.EmployeeId))
                                              .Select(e => e.FirstName).ToList().OrderBy(s => s, StringComparer.Ordinal));

                // Before the fix this threw: the converter got a parameter where it needed a query.
                Assert.AreEqual("Ann,Bob", Run(new Holder { Q = employees }));
                Assert.AreEqual("Bob", Run(new Holder { Q = employees.Where(x => x.FirstName == "Bob") }));
            });
        }

        [TestMethod]
        public void A_variable_inside_the_captured_query_is_rebound_on_a_cache_hit()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                Seed(db, "Ann");
                Seed(db, "Bob");
                var employees = db.CreateQuery<TestEntities.Employee>();
                IQueryable<TestEntities.Employee> ByName(string name) => employees.Where(x => x.FirstName == name);
                string Run(Holder holder) =>
                    string.Join(",", employees.Where(e => e.LastName == Marker && holder.Q.Any(x => x.EmployeeId == e.EmployeeId))
                                              .Select(e => e.FirstName).ToList());

                // Same shape twice, so the second run is a cache hit and must read the new name.
                Assert.AreEqual("Ann", Run(new Holder { Q = ByName("Ann") }));
                Assert.AreEqual("Bob", Run(new Holder { Q = ByName("Bob") }));
            });
        }
    }
}
