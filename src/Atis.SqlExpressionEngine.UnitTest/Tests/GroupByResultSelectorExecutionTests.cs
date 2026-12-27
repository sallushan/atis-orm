using Atis.Orm;
using Atis.SqlExpressionEngine;
using System;
using System.Linq;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     <para>
    ///         <c>GroupBy(key, (key, group) =&gt; result)</c> and <c>GroupBy(key, element, (key, group) =&gt; result)</c>:
    ///         the overloads that take a result selector. They used to fail with "No Parameter Mapping found" as
    ///         soon as the result selector read the group. These run on SQL Server to check the rows, not only the SQL.
    ///     </para>
    /// </summary>
    [TestClass]
    public class GroupByResultSelectorExecutionTests
    {
        private const string ServerConnectionString =
            "Server=.;Integrated Security=true;Encrypt=True;TrustServerCertificate=True";

        private const string Marker = "GroupByResult";

        [TestInitialize]
        public void EnsureDatabase() => new TestDatabaseSetup(ServerConnectionString).Setup();

        private static void Seed(OrmDbContext db, string firstName, decimal salary, int number)
        {
            var email = firstName.ToLower() + number + "@groupbyresult.test";
            db.InsertEntity<TestEntities.Employee>()
              .Value(x => x.FirstName, () => firstName)
              .Value(x => x.LastName, () => Marker)
              .Value(x => x.Email, () => email)
              .Value(x => x.Salary, () => salary)
              .Execute();
        }

        private static void SeedAll(OrmDbContext db)
        {
            Seed(db, "Ann", 100m, 1);
            Seed(db, "Ann", 200m, 2);
            Seed(db, "Bob", 50m, 3);
        }

        [TestMethod]
        public void The_result_selector_reads_the_key_and_aggregates_the_group()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                SeedAll(db);

                var rows = db.CreateQuery<TestEntities.Employee>()
                             .Where(e => e.LastName == Marker)
                             .GroupBy(e => e.FirstName, (name, people) => new { Name = name, Total = people.Sum(p => p.Salary), Size = people.Count() })
                             .ToList()
                             .OrderBy(x => x.Name, StringComparer.Ordinal)
                             .Select(x => $"{x.Name}:{x.Total:0}:{x.Size}")
                             .ToArray();

                CollectionAssert.AreEqual(new[] { "Ann:300:2", "Bob:50:1" }, rows);
            });
        }

        [TestMethod]
        public void With_an_element_selector_the_group_holds_the_elements()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                SeedAll(db);

                var rows = db.CreateQuery<TestEntities.Employee>()
                             .Where(e => e.LastName == Marker)
                             .GroupBy(e => e.FirstName, e => e.Salary, (name, salaries) => new { Name = name, Top = salaries.Max(s => s) })
                             .ToList()
                             .OrderBy(x => x.Name, StringComparer.Ordinal)
                             .Select(x => $"{x.Name}:{x.Top:0}")
                             .ToArray();

                CollectionAssert.AreEqual(new[] { "Ann:200", "Bob:50" }, rows);
            });
        }
    }
}
