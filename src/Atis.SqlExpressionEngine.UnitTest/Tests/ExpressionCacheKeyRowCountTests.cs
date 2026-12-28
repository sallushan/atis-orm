using Atis.Orm.Services;
using System.Linq.Expressions;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     The counts of Skip, Take, Top and Paging are copied into the compiled query as plain numbers, so they are
    ///     never rebound on a cache hit. Written inside a lambda, a count stays a captured variable (not a constant),
    ///     and the key wrote only the variable's identity: every value then shared the SQL of the first one.
    ///     The key now holds the count's value too; see <see cref="SubQueryPagingCountExecutionTests"/> for the rows.
    /// </summary>
    [TestClass]
    public class ExpressionCacheKeyRowCountTests
    {
        private static readonly Queryable<Student> Students = new Queryable<Student>(new QueryProvider());

        private static string Key(Expression expression) => (string)new ExpressionCacheKeyProvider().GetCacheKey(expression);

        private static Expression SkipInside(int skip) => Students.Select(s => Students.OrderBy(x => x.Name).Skip(skip).Count()).Expression;

        private static Expression TakeInside(int take) => Students.Select(s => Students.OrderBy(x => x.Name).Take(take).Count()).Expression;

        private static Expression TopInside(int top) => Students.Select(s => Students.OrderBy(x => x.Name).Top(top).Count()).Expression;

        private static Expression PagingInside(int page, int size) => Students.Select(s => Students.OrderBy(x => x.Name).Paging(page, size).Count()).Expression;

        private static Expression ComputedSkipInside(int page, int size) => Students.Select(s => Students.OrderBy(x => x.Name).Skip((page - 1) * size).Count()).Expression;

        private static int CountFromAMethod() => 3;

        [TestMethod]
        public void A_count_read_from_a_variable_inside_a_lambda_is_part_of_the_key()
        {
            Assert.AreNotEqual(Key(SkipInside(1)), Key(SkipInside(2)));
            Assert.AreNotEqual(Key(TakeInside(1)), Key(TakeInside(2)));
            Assert.AreNotEqual(Key(TopInside(1)), Key(TopInside(2)));
            Assert.AreNotEqual(Key(PagingInside(1, 10)), Key(PagingInside(2, 10)));
            Assert.AreNotEqual(Key(PagingInside(1, 10)), Key(PagingInside(1, 20)));
        }

        [TestMethod]
        public void The_same_count_keeps_its_key()
        {
            Assert.AreEqual(Key(SkipInside(2)), Key(SkipInside(2)));
            Assert.AreEqual(Key(PagingInside(3, 10)), Key(PagingInside(3, 10)));
        }

        [TestMethod]
        public void A_count_computed_from_variables_is_written_by_its_result()
        {
            // the converter folds (page - 1) * size into one number, so the key must follow the result
            Assert.AreNotEqual(Key(ComputedSkipInside(1, 10)), Key(ComputedSkipInside(2, 10)));
            Assert.AreEqual(Key(ComputedSkipInside(2, 10)), Key(ComputedSkipInside(2, 10)));
        }

        [TestMethod]
        public void A_count_that_cannot_be_read_makes_the_query_not_cacheable()
        {
            var expression = Students.Select(s => Students.OrderBy(x => x.Name).Skip(CountFromAMethod()).Count()).Expression;

            Assert.IsNull(Key(expression));
        }

        [TestMethod]
        public void A_count_that_reads_a_column_stays_cacheable()
        {
            var expression = Students.Select(s => Students.OrderBy(x => x.Name).Skip(s.Age ?? 0).Count()).Expression;

            Assert.IsNotNull(Key(expression));
        }

        [TestMethod]
        public void A_top_level_count_is_still_a_constant_in_the_key()
        {
            Assert.AreNotEqual(Key(Students.OrderBy(x => x.Name).Skip(1).Expression), Key(Students.OrderBy(x => x.Name).Skip(2).Expression));
        }
    }
}
