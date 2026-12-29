using Atis.Orm;
using Atis.SqlExpressionEngine;
using System;
using System.Linq;
using System.Linq.Expressions;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     <para>
    ///         <c>a.CompareTo(b)</c> compared with -1, and comparisons written with the constant first
    ///         (<c>0 &lt; a.CompareTo(b)</c>). Both are plain C# but used to fail with "No Converter Factory has been
    ///         defined". Each query runs on SQL Server and its rows are checked against the same predicate run in memory.
    ///     </para>
    /// </summary>
    [TestClass]
    public class StringCompareToAgainstMinusOneExecutionTests
    {
        private const string ServerConnectionString =
            "Server=.;Integrated Security=true;Encrypt=True;TrustServerCertificate=True";

        private const string Marker = "CompareToMinusOne";

        private static readonly string[] Seeded = { "Ann", "Bob", "Cid" };

        [TestInitialize]
        public void EnsureDatabase() => new TestDatabaseSetup(ServerConnectionString).Setup();

        private static void Seed(OrmDbContext db)
        {
            foreach (var firstName in Seeded)
            {
                db.InsertEntity<TestEntities.Employee>()
                  .Value(x => x.FirstName, () => firstName)
                  .Value(x => x.LastName, () => Marker)
                  .Value(x => x.Email, () => firstName.ToLower() + "@comparetominusone.test")
                  .Value(x => x.Salary, () => 1m)
                  .Execute();
            }
        }

        private static void AssertSameAsInMemory(Expression<Func<TestEntities.Employee, bool>> predicate, string[] expected)
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                Seed(db);

                var names = db.CreateQuery<TestEntities.Employee>()
                              .Where(e => e.LastName == Marker)
                              .Where(predicate)
                              .Select(e => e.FirstName)
                              .ToList()
                              .OrderBy(x => x, StringComparer.Ordinal)
                              .ToArray();

                var compiled = predicate.Compile();
                var inMemory = Seeded.Select(n => new TestEntities.Employee { FirstName = n }).Where(compiled)
                                     .Select(e => e.FirstName).ToArray();
                CollectionAssert.AreEqual(inMemory, expected, "the expected rows do not match C#");
                CollectionAssert.AreEqual(expected, names);
            });
        }

        [TestMethod]
        public void Equal_to_minus_one_keeps_the_smaller_rows()
            => AssertSameAsInMemory(e => e.FirstName.CompareTo("Bob") == -1, new[] { "Ann" });

        [TestMethod]
        public void Not_equal_to_minus_one_keeps_the_equal_and_greater_rows()
            => AssertSameAsInMemory(e => e.FirstName.CompareTo("Bob") != -1, new[] { "Bob", "Cid" });

        [TestMethod]
        public void Greater_than_minus_one_keeps_the_equal_and_greater_rows()
            => AssertSameAsInMemory(e => e.FirstName.CompareTo("Bob") > -1, new[] { "Bob", "Cid" });

        [TestMethod]
        public void Less_than_minus_one_keeps_no_row()
            => AssertSameAsInMemory(e => e.FirstName.CompareTo("Bob") < -1, Array.Empty<string>());

        [TestMethod]
        public void Constant_first_is_read_the_other_way_round()
            => AssertSameAsInMemory(e => 0 < e.FirstName.CompareTo("Bob"), new[] { "Cid" });

        [TestMethod]
        public void Constant_first_with_static_Compare()
            => AssertSameAsInMemory(e => -1 == string.Compare(e.FirstName, "Bob"), new[] { "Ann" });
    }
}
