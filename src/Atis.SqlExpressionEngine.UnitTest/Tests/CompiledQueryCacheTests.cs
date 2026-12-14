using System.Linq.Expressions;

using Atis.Orm.Abstractions;
using Atis.Orm.Querying;
using Atis.Orm.Services;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     The compiled-query cache key is text that describes the whole tree, and the cache drops entries that sit
    ///     idle or that pass a size limit. The key tests pin what is part of the key and what is not; the eviction
    ///     tests move a fake clock.
    /// </summary>
    [TestClass]
    public class CompiledQueryCacheTests
    {
        private static readonly Queryable<Employee> Employees = new Queryable<Employee>(new QueryProvider());
        private static readonly ExpressionCacheKeyProvider KeyProvider = new ExpressionCacheKeyProvider();

        private static string Key(Expression expression) => (string)KeyProvider.GetCacheKey(expression);

        private static Expression Concat(string a, string b)
            => Expression.Call(typeof(string).GetMethod(nameof(string.Concat), new[] { typeof(string), typeof(string) })!, Expression.Constant(a), Expression.Constant(b));

        // --- What is in the key ---------------------------------------------------------------------------

        [TestMethod]
        public void Literals_are_part_of_the_key_by_type_and_value()
        {
            // The literal is frozen into the compiled query, so 3 and 4 must be two entries.
            var three = Employees.Where(e => e.Name == "3").Expression;
            var four = Employees.Where(e => e.Name == "4").Expression;
            var threeAgain = Employees.Where(e => e.Name == "3").Expression;

            Assert.AreNotEqual(Key(three), Key(four));
            Assert.AreEqual(Key(three), Key(threeAgain));
        }

        [TestMethod]
        public void A_number_and_a_string_with_the_same_digits_are_not_the_same_literal()
        {
            var number = Expression.Equal(Expression.Constant(1), Expression.Constant(1));
            var text = Expression.Equal(Expression.Constant("1"), Expression.Constant("1"));

            Assert.AreNotEqual(Key(number), Key(text));
        }

        [TestMethod]
        public void Different_string_literals_never_run_together_into_the_same_text()
        {
            // "ab" + "c" against "a" + "bc": length prefixes keep the boundary.
            var first = Concat("ab", "c");
            var second = Concat("a", "bc");
            var third = Concat("1,", "2");
            var fourth = Concat("1", ",2");

            Assert.AreNotEqual(Key(first), Key(second));
            Assert.AreNotEqual(Key(third), Key(fourth));
        }

        [TestMethod]
        public void A_captured_variable_is_identity_only_so_a_new_value_keeps_the_key()
        {
            string name = "x";
            var first = Employees.Where(e => e.Name == name).Expression;
            name = "y";
            var second = Employees.Where(e => e.Name == name).Expression;

            // Two separate lambdas share one closure class here, so they are the same variable.
            Assert.AreEqual(Key(first), Key(second));
        }

        [TestMethod]
        public void Two_different_captured_variables_get_different_keys()
        {
            string a = "x";
            string b = "x";
            var usingA = Employees.Where(e => e.Name == a).Expression;
            var usingB = Employees.Where(e => e.Name == b).Expression;

            Assert.AreNotEqual(Key(usingA), Key(usingB));
        }

        [TestMethod]
        public void Dates_guids_enums_and_decimals_are_written_by_value()
        {
            var date1 = Expression.Constant(new DateTime(2020, 1, 1));
            var date2 = Expression.Constant(new DateTime(2020, 1, 2));
            Assert.AreNotEqual(Key(date1), Key(date2));

            var guid1 = Expression.Constant(Guid.Parse("11111111-1111-1111-1111-111111111111"));
            var guid2 = Expression.Constant(Guid.Parse("22222222-2222-2222-2222-222222222222"));
            Assert.AreNotEqual(Key(guid1), Key(guid2));

            Assert.AreNotEqual(Key(Expression.Constant(DayOfWeek.Monday)), Key(Expression.Constant(DayOfWeek.Tuesday)));
            Assert.AreNotEqual(Key(Expression.Constant(1.5m)), Key(Expression.Constant(2.5m)));
            Assert.AreNotEqual(Key(Expression.Constant(0.1)), Key(Expression.Constant(0.2)));
        }

        // --- What cannot be cached ------------------------------------------------------------------------

        private sealed class Rules
        {
            public string Region { get; set; }
        }

        [TestMethod]
        public void A_constant_that_is_not_a_plain_value_gets_no_key()
        {
            var tree = Expression.Call(
                Expression.Constant(new Rules { Region = "EU" }),
                typeof(object).GetMethod(nameof(object.ToString)));

            Assert.IsNull(KeyProvider.GetCacheKey(tree));
        }

        [TestMethod]
        public void A_query_with_no_key_is_never_stored_or_found()
        {
            var tree = Expression.Call(
                Expression.Constant(new Rules { Region = "EU" }),
                typeof(object).GetMethod(nameof(object.ToString)));
            var cache = new CompiledQueryCacheProvider(KeyProvider);

            cache.Add(tree, new FakeCompiledQuery());

            Assert.AreEqual(0, cache.Count);
            Assert.IsFalse(cache.TryGet(tree, out _));
        }

        private sealed class TupleKeyProvider : IExpressionCacheKeyProvider
        {
            public object GetCacheKey(Expression expression) => (expression.NodeType, expression.Type);
        }

        [TestMethod]
        public void A_non_string_key_is_stored_and_found_by_its_own_equality()
        {
            var cache = new CompiledQueryCacheProvider(new TupleKeyProvider());
            var tree = Expression.Constant(1);
            var query = new FakeCompiledQuery();

            cache.Add(tree, query);

            Assert.AreEqual(1, cache.Count);
            // A different tree object with an equal key finds the same entry.
            Assert.IsTrue(cache.TryGet(Expression.Constant(2), out var found));
            Assert.AreSame(query, found);
        }

        // --- The key against the comparer -----------------------------------------------------------------

        [TestMethod]
        public void Trees_with_the_same_key_are_equal_to_the_comparer()
        {
            // The safe direction: a shared key must never join two trees the comparer tells apart.
            string n = "x";
            int id = 5;
            var trees = new List<Expression>
            {
                Employees.Expression,
                Employees.Where(e => e.Name == "a").Expression,
                Employees.Where(e => e.Name == "b").Expression,
                Employees.Where(e => e.Name == n).Expression,
                Employees.Where(e => e.Name == n && e.Name != "q").Expression,
                Employees.Where(e => e.Name == n || e.Name != "q").Expression,
                Employees.Where(e => e.Name.Length > id).Expression,
                Employees.Where(e => e.Name.Length > 6).Expression,
                Employees.Select(e => e.Name).Expression,
                Employees.Select(e => new { e.Name, Len = e.Name.Length }).Expression,
                Employees.Select(e => new { e.Name, Len = e.Name.Length + 1 }).Expression,
                Employees.OrderBy(e => e.Name).Expression,
                Employees.OrderByDescending(e => e.Name).Expression,
                Employees.Where(e => e.Name.StartsWith("a")).Expression,
                Employees.Where(e => e.Name.EndsWith("a")).Expression,
                Employees.Where(e => e.Name == (n != null ? "t" : "f")).Expression,
                Employees.Where(e => new[] { "a", "b" }.Contains(e.Name)).Expression,
                Employees.Where(e => new[] { "a", "c" }.Contains(e.Name)).Expression,
                Employees.Take(5).Expression,
                Employees.Take(6).Expression,
            };

            var comparer = ExpressionEqualityComparer.Instance;
            for (var i = 0; i < trees.Count; i++)
            {
                for (var j = 0; j < trees.Count; j++)
                {
                    if (Key(trees[i]) == Key(trees[j]))
                        Assert.IsTrue(comparer.Equals(trees[i], trees[j]), $"Trees {i} and {j} share a key but the comparer tells them apart.");
                }
            }
        }

        // --- Eviction -------------------------------------------------------------------------------------

        private sealed class FakeCompiledQuery : ICompiledQuery
        {
            public string Id => null;
            public IExecutionContext GetExecutionContext(IReadOnlyDictionary<string, object> parameterValuesByIdentity, bool useInitialValues, IQueryContext queryContext = null)
                => throw new NotSupportedException();
        }

        /// <summary>A tree that is distinct per number, so each one is its own cache entry.</summary>
        private static Expression Query(int n) => Expression.Constant(n);

        private sealed class Clock
        {
            public long Now;
            public long Read() => this.Now;
        }

        private const long TicksPerSecond = 1;
        private const long Hour = 3600;

        private static CompiledQueryCacheProvider NewCache(Clock clock, TimeSpan idle, int max)
            => new CompiledQueryCacheProvider(KeyProvider, new CompiledQueryCacheOptions { IdleLifetime = idle, MaxEntries = max }, clock.Read, TicksPerSecond);

        [TestMethod]
        public void An_entry_that_is_not_used_for_the_idle_time_is_dropped_on_the_next_miss()
        {
            var clock = new Clock();
            var cache = NewCache(clock, TimeSpan.FromHours(24), 0);
            cache.Add(Query(1), new FakeCompiledQuery());

            clock.Now = 25 * Hour;
            cache.Add(Query(2), new FakeCompiledQuery());

            Assert.IsFalse(cache.TryGet(Query(1), out _), "The idle entry should be gone.");
            Assert.IsTrue(cache.TryGet(Query(2), out _));
            Assert.AreEqual(1, cache.Count);
        }

        [TestMethod]
        public void A_hit_keeps_an_entry_alive()
        {
            var clock = new Clock();
            var cache = NewCache(clock, TimeSpan.FromHours(24), 0);
            cache.Add(Query(1), new FakeCompiledQuery());
            cache.Add(Query(2), new FakeCompiledQuery());

            clock.Now = 20 * Hour;
            Assert.IsTrue(cache.TryGet(Query(1), out _));

            clock.Now = 30 * Hour;
            cache.Add(Query(3), new FakeCompiledQuery());

            Assert.IsTrue(cache.TryGet(Query(1), out _), "Used 10 hours ago, so still alive.");
            Assert.IsFalse(cache.TryGet(Query(2), out _), "Not used for 30 hours.");
        }

        [TestMethod]
        public void Passing_the_limit_drops_the_entries_used_longest_ago()
        {
            var clock = new Clock();
            var cache = NewCache(clock, Timeout.InfiniteTimeSpan, 10);
            for (var i = 1; i <= 10; i++)
            {
                clock.Now = i;
                cache.Add(Query(i), new FakeCompiledQuery());
            }

            // Query 1 is the oldest; touch it so query 2 becomes the oldest.
            clock.Now = 11;
            Assert.IsTrue(cache.TryGet(Query(1), out _));

            clock.Now = 12;
            cache.Add(Query(11), new FakeCompiledQuery());   // 11 entries: over the limit, sweeps down to 9

            Assert.AreEqual(9, cache.Count);
            Assert.IsTrue(cache.TryGet(Query(1), out _), "Recently used.");
            Assert.IsTrue(cache.TryGet(Query(11), out _), "Just added.");
            Assert.IsFalse(cache.TryGet(Query(2), out _), "Used longest ago.");
            Assert.IsFalse(cache.TryGet(Query(3), out _));
        }

        [TestMethod]
        public void With_both_limits_off_nothing_is_ever_dropped()
        {
            var clock = new Clock();
            var cache = NewCache(clock, Timeout.InfiniteTimeSpan, 0);
            for (var i = 0; i < 200; i++)
                cache.Add(Query(i), new FakeCompiledQuery());

            clock.Now = 1000 * Hour;
            cache.Add(Query(1000), new FakeCompiledQuery());

            Assert.AreEqual(201, cache.Count);
        }

        [TestMethod]
        public void A_dropped_query_can_be_added_again()
        {
            var clock = new Clock();
            var cache = NewCache(clock, TimeSpan.FromHours(1), 0);
            cache.Add(Query(1), new FakeCompiledQuery());

            clock.Now = 5 * Hour;
            cache.Add(Query(2), new FakeCompiledQuery());
            Assert.IsFalse(cache.TryGet(Query(1), out _));

            cache.Add(Query(1), new FakeCompiledQuery());
            Assert.IsTrue(cache.TryGet(Query(1), out _));
        }
    }
}
