using Atis.Orm;
using System;
using System.Linq;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     <para>
    ///         <c>later.Subtract(earlier).Days</c> is <c>later - earlier</c>. It was written as
    ///         <c>DATEDIFF(day, later, earlier)</c>, which is <c>earlier - later</c>, so every result had the
    ///         wrong sign. Each test compares with the same query run in C#.
    ///     </para>
    /// </summary>
    [TestClass]
    public class DateSubtractExecutionTests
    {
        private const string ServerConnectionString =
            "Server=.;Integrated Security=true;Encrypt=True;TrustServerCertificate=True";

        private const string Marker = "DateSubtract";

        [TestInitialize]
        public void EnsureDatabase() => new TestDatabaseSetup(ServerConnectionString).Setup();

        private static void Seed(OrmDbContext db, string firstName, DateTime hireDate)
        {
            var email = firstName.ToLower() + "@datesubtract.test";
            db.InsertEntity<TestEntities.Employee>()
              .Value(x => x.FirstName, () => firstName)
              .Value(x => x.LastName, () => Marker)
              .Value(x => x.Email, () => email)
              .Value(x => x.HireDate, () => hireDate)
              .Value(x => x.Salary, () => 1m)
              .Execute();
        }

        // Dates are whole days, so SQL's boundary counting and C#'s truncation agree.
        private static IQueryable<TestEntities.Employee> SeedRows(OrmDbContext db)
        {
            Seed(db, "Before", new DateTime(2024, 1, 1));
            Seed(db, "Same", new DateTime(2024, 1, 10));
            Seed(db, "After", new DateTime(2024, 3, 1));
            return db.CreateQuery<TestEntities.Employee>().Where(e => e.LastName == Marker);
        }

        [TestMethod]
        public void A_column_minus_a_parameter_gives_the_same_days_as_CSharp()
        {
            var since = new DateTime(2024, 1, 10);
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                var rows = SeedRows(db);
                var expected = rows.ToList()
                                   .Select(e => $"{e.FirstName}:{e.HireDate.Value.Subtract(since).Days}")
                                   .OrderBy(x => x, StringComparer.Ordinal).ToArray();

                var actual = rows.Select(e => new { e.FirstName, Days = e.HireDate.Value.Subtract(since).Days })
                                 .ToList()
                                 .Select(x => $"{x.FirstName}:{x.Days}")
                                 .OrderBy(x => x, StringComparer.Ordinal).ToArray();

                CollectionAssert.AreEqual(new[] { "After:51", "Before:-9", "Same:0" }, expected);
                CollectionAssert.AreEqual(expected, actual);
            });
        }

        [TestMethod]
        public void A_parameter_minus_a_column_gives_the_same_days_as_CSharp()
        {
            var since = new DateTime(2024, 1, 10);
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                var rows = SeedRows(db);
                var expected = rows.ToList()
                                   .Where(e => since.Subtract(e.HireDate.Value).Days > 0)
                                   .Select(e => e.FirstName).ToArray();

                var actual = rows.Where(e => since.Subtract(e.HireDate.Value).Days > 0)
                                 .Select(e => e.FirstName).ToArray();

                CollectionAssert.AreEqual(new[] { "Before" }, expected);
                CollectionAssert.AreEqual(expected, actual);
            });
        }
    }
}
