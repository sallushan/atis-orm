using Atis.Orm;
using System;
using System.Linq;
using System.Linq.Expressions;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     <para>
    ///         <c>!=</c> and <c>!</c> over a value that can be NULL give C#'s answer. In C# <c>null != 1</c> is true
    ///         and <c>!(null &gt; 1)</c> is true; in SQL both were NULL, so <c>WHERE e.ManagerId &lt;&gt; 1</c> and
    ///         <c>WHERE NOT (e.ManagerId &gt; 1)</c> dropped the rows with no manager. Every test runs the same
    ///         predicate in C# over the same rows and compares.
    ///     </para>
    /// </summary>
    [TestClass]
    public class NullComparisonExecutionTests
    {
        private const string ServerConnectionString =
            "Server=.;Integrated Security=true;Encrypt=True;TrustServerCertificate=True";

        private const string Marker = "NullComparison";

        [TestInitialize]
        public void EnsureDatabase() => new TestDatabaseSetup(ServerConnectionString).Setup();

        private static void Seed(OrmDbContext db, string firstName, decimal salary, int number, int? managerId, int? departmentId)
        {
            var email = firstName.ToLower() + number + "@nullcomparison.test";
            DateTime? hireDate = managerId == null ? (DateTime?)null : new DateTime(2020, 1, number);
            db.InsertEntity<TestEntities.Employee>()
              .Value(x => x.FirstName, () => firstName)
              .Value(x => x.LastName, () => Marker)
              .Value(x => x.Email, () => email)
              .Value(x => x.Salary, () => salary)
              .Value(x => x.ManagerId, () => managerId)
              .Value(x => x.DepartmentId, () => departmentId)
              .Value(x => x.HireDate, () => hireDate)
              .Execute();
        }

        private static IQueryable<TestEntities.Employee> SeedRows(OrmDbContext db)
        {
            Seed(db, "Ann", 100m, 1, 1, 1);
            Seed(db, "Bob", 200m, 2, 2, null);
            Seed(db, "Cy", 300m, 3, null, 2);
            Seed(db, "Di", 400m, 4, null, null);
            Seed(db, "Ed", 500m, 5, 2, 2);
            return db.CreateQuery<TestEntities.Employee>().Where(e => e.LastName == Marker);
        }

        private static void AssertSameAsCSharp(IQueryable<TestEntities.Employee> rows, Expression<Func<TestEntities.Employee, bool>> predicate)
        {
            var expected = rows.ToList().Where(predicate.Compile()).Select(e => e.FirstName).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            var actual = rows.Where(predicate).Select(e => e.FirstName).ToList().OrderBy(x => x, StringComparer.Ordinal).ToArray();
            CollectionAssert.AreEqual(expected, actual, $"{predicate}: expected [{string.Join(", ", expected)}], got [{string.Join(", ", actual)}]");
        }

        private static void Run(Action<IQueryable<TestEntities.Employee>> test)
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() => test(SeedRows(db)));
        }

        [TestMethod]
        public void Not_equal_to_a_value_keeps_the_NULL_rows()
            => Run(rows =>
            {
                AssertSameAsCSharp(rows, e => e.ManagerId != 1);
                AssertSameAsCSharp(rows, e => e.Email != "ann1@nullcomparison.test");
                AssertSameAsCSharp(rows, e => e.HireDate != new DateTime(2020, 1, 1));
            });

        [TestMethod]
        public void Not_equal_to_a_variable_follows_the_value_on_every_execution()
            => Run(rows =>
            {
                // one cached query, run with a value and then with null
                int? managerId = 1;
                AssertSameAsCSharp(rows, e => e.ManagerId != managerId);
                managerId = null;
                AssertSameAsCSharp(rows, e => e.ManagerId != managerId);
                managerId = 2;
                AssertSameAsCSharp(rows, e => e.ManagerId != managerId);
            });

        [TestMethod]
        public void Not_equal_between_two_columns_that_can_be_NULL()
            => Run(rows =>
            {
                // Ann 1/1, Bob 2/-, Cy -/2, Di -/-, Ed 2/2: C# keeps Bob and Cy
                AssertSameAsCSharp(rows, e => e.ManagerId != e.DepartmentId);
            });

        [TestMethod]
        public void A_negated_comparison_keeps_the_NULL_rows()
            => Run(rows =>
            {
                AssertSameAsCSharp(rows, e => !(e.ManagerId > 1));
                AssertSameAsCSharp(rows, e => !(e.ManagerId <= 1));
                AssertSameAsCSharp(rows, e => !(e.ManagerId == 1));
                AssertSameAsCSharp(rows, e => !(e.ManagerId != 1));
                AssertSameAsCSharp(rows, e => !(e.ManagerId > 1 && e.Salary > 100m));
                AssertSameAsCSharp(rows, e => !(e.ManagerId > 1 || e.DepartmentId > 1));
                AssertSameAsCSharp(rows, e => !!(e.ManagerId > 1));
            });

        [TestMethod]
        public void A_comparison_in_the_select_list_gives_the_CSharp_value()
            => Run(rows =>
            {
                var expected = rows.ToList().Select(e => $"{e.FirstName}:{e.ManagerId != 1}:{!(e.ManagerId > 1)}")
                                   .OrderBy(x => x, StringComparer.Ordinal).ToArray();
                var actual = rows.Select(e => new { e.FirstName, NotOne = e.ManagerId != 1, NotAboveOne = !(e.ManagerId > 1) })
                                 .ToList().Select(x => $"{x.FirstName}:{x.NotOne}:{x.NotAboveOne}")
                                 .OrderBy(x => x, StringComparer.Ordinal).ToArray();
                CollectionAssert.AreEqual(expected, actual);
            });

        [TestMethod]
        public void All_with_not_equal_counts_a_NULL_row_as_passing()
            => Run(rows =>
            {
                var inMemory = rows.ToList();
                Assert.AreEqual(inMemory.All(e => e.ManagerId != 3), rows.All(e => e.ManagerId != 3));
                Assert.AreEqual(inMemory.All(e => e.ManagerId != 2), rows.All(e => e.ManagerId != 2));
            });

        [TestMethod]
        public void Comparisons_that_cannot_read_a_NULL_keep_their_SQL()
        {
            var db = new OrmDbContext();
            var q = db.CreateQuery<TestEntities.Employee>();

            var notEqual = db.TranslateToSql(q.Where(e => e.Salary != 1m));
            var negated = db.TranslateToSql(q.Where(e => !(e.Salary > 1m)));
            var equal = db.TranslateToSql(q.Where(e => e.ManagerId == 1));

            Assert.IsFalse(notEqual.Contains("IS NULL"), notEqual);
            StringAssert.Contains(negated, "NOT (");
            Assert.IsFalse(equal.Contains("IS NULL"), equal);
        }
    }
}
