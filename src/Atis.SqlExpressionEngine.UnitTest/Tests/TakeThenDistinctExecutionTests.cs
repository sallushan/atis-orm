using Atis.Orm;
using Atis.SqlExpressionEngine;
using System;
using System.Linq;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     <para>
    ///         <c>Take(n).Distinct()</c> on SQL Server. C# takes n rows first and then drops the repeats among them.
    ///         SQL runs DISTINCT before TOP, so the query used to be written as <c>select distinct top (n)</c>, which
    ///         returns n distinct values instead (more rows than C# gives). The rows are now taken in a sub query first.
    ///     </para>
    /// </summary>
    [TestClass]
    public class TakeThenDistinctExecutionTests
    {
        private const string ServerConnectionString =
            "Server=.;Integrated Security=true;Encrypt=True;TrustServerCertificate=True";

        private const string Marker = "TakeDistinct";

        [TestInitialize]
        public void EnsureDatabase() => new TestDatabaseSetup(ServerConnectionString).Setup();

        private static void Seed(OrmDbContext db, string firstName, int number)
        {
            var email = "e" + number + "@takedistinct.test";
            db.InsertEntity<TestEntities.Employee>()
              .Value(x => x.FirstName, () => firstName)
              .Value(x => x.LastName, () => Marker)
              .Value(x => x.Email, () => email)
              .Value(x => x.Salary, () => 1m)
              .Execute();
        }

        // Ann, Ann, Bob, Cy
        private static void SeedAll(OrmDbContext db)
        {
            Seed(db, "Ann", 1);
            Seed(db, "Ann", 2);
            Seed(db, "Bob", 3);
            Seed(db, "Cy", 4);
        }

        private static IQueryable<TestEntities.Employee> Rows(OrmDbContext db)
            => db.CreateQuery<TestEntities.Employee>().Where(e => e.LastName == Marker);

        [TestMethod]
        public void Distinct_after_Take_keeps_the_distinct_values_of_the_taken_rows()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                SeedAll(db);

                var names = Rows(db).Select(e => e.FirstName).OrderBy(n => n).Take(3).Distinct().ToList()
                                    .OrderBy(x => x, StringComparer.Ordinal).ToArray();

                // the first 3 names are Ann, Ann, Bob; "select distinct top (3) .. order by" gave Ann, Bob, Cy
                CollectionAssert.AreEqual(new[] { "Ann", "Bob" }, names);
            });
        }

        [TestMethod]
        public void Take_after_Distinct_takes_from_the_distinct_values()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                SeedAll(db);

                var count = Rows(db).Select(e => e.FirstName).Distinct().Take(3).ToList().Count;

                Assert.AreEqual(3, count);
            });
        }

        [TestMethod]
        public void Distinct_count_after_Take_counts_the_distinct_values_of_the_taken_rows()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                SeedAll(db);

                var count = Rows(db).Select(e => e.FirstName).OrderBy(n => n).Take(3).Distinct().Count();

                Assert.AreEqual(2, count);
            });
        }
    }
}
