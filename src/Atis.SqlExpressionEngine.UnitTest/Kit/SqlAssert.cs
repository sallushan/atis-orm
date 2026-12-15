using System.Linq.Expressions;
using System.Text;
using System.Text.RegularExpressions;
using Atis.Orm;

namespace Atis.SqlExpressionEngine.UnitTest
{
    /// <summary>
    ///     <para>
    ///         The one way to write a translation test: say what query you wrote and what SQL you expect.
    ///     </para>
    ///     <code>
    ///     SqlAssert.Query(db => db.CreateQuery&lt;Employee&gt;().Where(x => x.Salary > 100).Take(5),
    ///                "SELECT TOP (5) ... FROM Employee AS t1 WHERE (t1.Salary > @p0)");
    ///     </code>
    ///     <para>
    ///         The query runs against every dialect in <see cref="Dialect"/> (no database is touched), and each
    ///         result is compared with <c>expected</c>. A dialect whose SQL really is different gets its own
    ///         string through its named argument (<c>sqlServer:</c>, later <c>postgreSql:</c>); a dialect without
    ///         one must produce <c>expected</c> exactly, so inheriting is a check, never a skip.
    ///     </para>
    ///     <para>
    ///         Two things are ignored when comparing, so tests stay readable: runs of whitespace, and
    ///         identifier quoting (<c>[Employee]</c> against <c>Employee</c>). Quoting is each provider's own
    ///         business and is tested in that provider's naming tests.
    ///     </para>
    /// </summary>
    public static class SqlAssert
    {
        /// <summary>For a query: anything that is still an <see cref="IQueryable"/> when the lambda returns.</summary>
        /// <param name="query">Builds the query from the context it is given. May be a block with several statements.</param>
        /// <param name="expected">The SQL every dialect produces unless it has its own string below.</param>
        /// <param name="sqlServer">SQL Server's SQL, only where it differs from <paramref name="expected"/>.</param>
        public static void Query(Func<DataContext, IQueryable> query, string expected, string sqlServer = null)
            => Run(db => ((ITranslatingContext)db).TranslateExpression(new ReplaceParameter(null, null).Visit(query(db).Expression)), expected, sqlServer);

        /// <summary>
        ///     For a call that ends the query instead of returning one, such as <c>.Single()</c>, <c>.First()</c>,
        ///     <c>.Count()</c> or <c>.Any()</c>. It has to be an expression because running it would execute it.
        /// </summary>
        public static void Call<TResult>(Expression<Func<DataContext, TResult>> call, string expected, string sqlServer = null)
            => Run(db =>
            {
                var body = new ReplaceParameter(call.Parameters[0], db).Visit(call.Body);
                return ((ITranslatingContext)db).TranslateExpression(body);
            }, expected, sqlServer);

        /// <summary>
        ///     For an expression that already exists, such as the one a service hands to the query provider
        ///     (the entity persister submits an insert or update this way). It is translated as it stands.
        /// </summary>
        public static void Captured(System.Linq.Expressions.Expression captured, string expected, string sqlServer = null)
            => Run(db => ((ITranslatingContext)db).TranslateExpression(new ReplaceParameter(null, null).Visit(captured)), expected, sqlServer);

        /// <summary>
        ///     For a query the engine must refuse. Every dialect has to throw <typeparamref name="TException"/>, and the
        ///     message has to contain each of <paramref name="messageContains"/>, so a refusal that loses its explanation fails.
        /// </summary>
        public static void Fails<TException>(Func<DataContext, IQueryable> query, params string[] messageContains)
            where TException : Exception
        {
            foreach (var dialect in Enum.GetValues<Dialect>())
            {
                using var db = DialectContexts.Create(dialect);
                var thrown = Microsoft.VisualStudio.TestTools.UnitTesting.Assert.Throws<TException>(
                    () => ((ITranslatingContext)db).TranslateExpression(new ReplaceParameter(null, null).Visit(query(db).Expression)));
                foreach (var part in messageContains)
                    Microsoft.VisualStudio.TestTools.UnitTesting.StringAssert.Contains(thrown.Message, part, $"[{dialect}] the refusal message");
            }
        }

        /// <summary>
        ///     For a query with child collections (<c>ToList()</c> / <c>ToArray()</c> of a sub-query in the projection). The ORM
        ///     runs the main rows first and each child collection as its own statement, so the expectation is a list: the main
        ///     query, then the child queries in the order the ORM runs them.
        /// </summary>
        public static void QueryWithChildren(Func<DataContext, IQueryable> query, string expectedMain, params string[] expectedChildren)
        {
            var expected = new[] { expectedMain }.Concat(expectedChildren).Select(Normalize).ToList();
            var failures = new StringBuilder();
            foreach (var dialect in Enum.GetValues<Dialect>())
            {
                using var db = DialectContexts.Create(dialect);
                var actual = ((ITranslatingContext)db).TranslateAll(new ReplaceParameter(null, null).Visit(query(db).Expression)).Select(Normalize).ToList();
                if (!actual.SequenceEqual(expected))
                    failures.AppendLine($"[{dialect}] statements did not match.")
                            .AppendLine("  expected: " + string.Join("  ||  ", expected))
                            .AppendLine("  actual:   " + string.Join("  ||  ", actual))
                            .AppendLine();
            }
            if (failures.Length > 0)
                Microsoft.VisualStudio.TestTools.UnitTesting.Assert.Fail(failures.ToString());
        }

        private static void Run(Func<DataContext, string> translate, string expected, string sqlServer)
        {
            var expectedByDialect = new Dictionary<Dialect, string>
            {
                [Dialect.Base] = expected,
                [Dialect.SqlServer] = sqlServer ?? expected,
            };

            var failures = new StringBuilder();
            foreach (var dialect in Enum.GetValues<Dialect>())
            {
                using var db = DialectContexts.Create(dialect);
                var actual = translate(db);

                if (Normalize(actual) != Normalize(expectedByDialect[dialect]))
                {
                    failures.AppendLine($"[{dialect}] SQL did not match.")
                            .AppendLine("  expected: " + Normalize(expectedByDialect[dialect]))
                            .AppendLine("  actual:   " + Normalize(actual))
                            .AppendLine();
                }
            }

            if (failures.Length > 0)
                Microsoft.VisualStudio.TestTools.UnitTesting.Assert.Fail(failures.ToString());
        }

        /// <summary>Collapses whitespace and drops identifier quoting, so only the shape of the SQL is compared.</summary>
        internal static string Normalize(string sql)
        {
            var noQuotes = sql.Replace("[", "").Replace("]", "");
            return Regex.Replace(noQuotes, @"\s+", " ").Trim();
        }

        private sealed class ReplaceParameter : ExpressionVisitor
        {
            private readonly ParameterExpression parameter;
            private readonly object value;

            public ReplaceParameter(ParameterExpression parameter, object value)
            {
                this.parameter = parameter;
                this.value = value;
            }

            protected override Expression VisitParameter(ParameterExpression node)
                => node == this.parameter && node != null ? Expression.Constant(this.value, node.Type) : node;

            private static bool IsEvaluable(Expression e) => e is ConstantExpression || (e is MemberExpression m && (m.Expression == null || IsEvaluable(m.Expression)));

            // `db.CreateQuery<T>()` is how a test names its table. The translator wants the query itself at the root,
            // not a call that produces one, so build it here and put its expression in the tree.
            protected override Expression VisitMethodCall(MethodCallExpression node)
            {
                var visited = (MethodCallExpression)base.VisitMethodCall(node);
                if (visited.Method.DeclaringType == typeof(QuerySource) && visited.Arguments.Count == 1 && IsEvaluable(visited.Arguments[0]))
                    return Expression.Constant(Expression.Lambda(visited).Compile().DynamicInvoke(), typeof(IQueryProvider));
                if (visited.Object != null && typeof(DataContext).IsAssignableFrom(visited.Object.Type) && visited.Method.Name == nameof(DataContext.CreateQuery) && IsEvaluable(visited.Object))
                    return ((IQueryable)Expression.Lambda(visited).Compile().DynamicInvoke()).Expression;
                return visited;
            }
        }
    }
}
