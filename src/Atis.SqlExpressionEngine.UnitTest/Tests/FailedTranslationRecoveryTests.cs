using Atis.Orm;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     <para>
    ///         A query that cannot be translated must not break the data context for the queries after it. The
    ///         expression tree converter lives as long as the context and keeps a stack of the converters it has
    ///         started; a conversion that threw left its converters on that stack, and the next conversion took them as
    ///         its parents. Depending on what was left, the next new query came out as a single parameter
    ///         (<c>SELECT ... </c> became <c>@p0</c>) and running it failed with "SQL expression of type
    ///         SqlLiteralExpression is not supported". A query already in the cache still worked, which hid it.
    ///     </para>
    /// </summary>
    [TestClass]
    public class FailedTranslationRecoveryTests
    {
        private const string ServerConnectionString =
            "Server=.;Integrated Security=true;Encrypt=True;TrustServerCertificate=True";

        private static readonly List<int> Ids = new List<int> { 1, 2 };

        // List<T>.Exists has no converter: the conversion stops inside the Where lambda, on a captured list
        private static void FailToTranslate(OrmDbContext db)
            => Assert.Throws<InvalidOperationException>(
                () => db.TranslateToSql(db.CreateQuery<TestEntities.Employee>().Where(e => Ids.Exists(id => e.EmployeeId == id))));

        [TestMethod]
        public void A_query_after_one_that_failed_to_translate_is_translated_normally()
        {
            var db = new OrmDbContext();

            FailToTranslate(db);
            var sql = db.TranslateToSql(db.CreateQuery<TestEntities.Employee>().Where(e => e.Salary > 0m));

            StringAssert.StartsWith(sql, "SELECT");
            StringAssert.Contains(sql, "FROM [Employee]");
        }

        [TestMethod]
        public void A_query_after_one_that_failed_to_translate_runs()
        {
            new TestDatabaseSetup(ServerConnectionString).Setup();
            var db = new OrmDbContext();

            FailToTranslate(db);
            var count = db.CreateQuery<TestEntities.Employee>().Where(e => e.Salary > 0m).Count();

            Assert.IsTrue(count > 0);
        }

        [TestMethod]
        public void The_same_failing_query_fails_the_same_way_again_and_then_others_still_work()
        {
            var db = new OrmDbContext();

            FailToTranslate(db);
            FailToTranslate(db);
            var sql = db.TranslateToSql(db.CreateQuery<TestEntities.Employee>().GroupBy(e => e.LastName).Select(g => new { g.Key, N = g.Count() }));

            StringAssert.Contains(sql, "GROUP BY");
        }
    }
}
