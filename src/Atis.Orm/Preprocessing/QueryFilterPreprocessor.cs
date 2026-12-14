using Atis.Expressions;
using Atis.Orm.Filters;
using Atis.SqlExpressionEngine;
using Atis.SqlExpressionEngine.ExpressionExtensions;
using System;
using System.Linq;
using System.Linq.Expressions;

namespace Atis.Orm.Preprocessing
{
    /// <summary>
    ///     <para>
    ///         Adds the global query filters: every <see cref="QueryRootExpression"/> of an entity that has a filter
    ///         becomes <c>QueryRoot(T).Where(filter)</c>.
    ///     </para>
    ///     <para>
    ///         The filter goes on each table, not on the finished query. That is what keeps a LEFT JOIN a left join
    ///         (a filter written after it would drop the unmatched rows), filters both sides of a FULL OUTER JOIN, and
    ///         covers subqueries and navigations alike. It must run after the navigation preprocessors have produced
    ///         their tables; the preprocessing loop repeats until nothing changes, so it sees them on a later pass.
    ///     </para>
    ///     <para>
    ///         Each root it has dealt with is marked (<see cref="QueryRootExpression.IsFiltered"/>), so the next pass
    ///         does not wrap it again. It reads no variable's value and the result depends only on the tree and on
    ///         the registered filters, so it meets the contract on <see cref="IExpressionPreprocessor"/>.
    ///     </para>
    ///     <para>
    ///         The target of an <c>Insert</c> is left alone: a new row has nothing to be filtered out of.
    ///     </para>
    /// </summary>
    public sealed class QueryFilterPreprocessor : ExpressionVisitor, IExpressionPreprocessor
    {
        private readonly IQueryFilterProvider filters;

        /// <summary>Creates the preprocessor over the filters registered in the model.</summary>
        public QueryFilterPreprocessor(IQueryFilterProvider filters)
        {
            this.filters = filters ?? throw new ArgumentNullException(nameof(filters));
        }

        /// <inheritdoc />
        public void Initialize()
        {
        }

        /// <inheritdoc />
        public Expression Preprocess(Expression expression)
        {
            // one check, and nothing else happens, when no filter was registered
            if (!this.filters.HasFilters)
                return expression;
            return this.Visit(expression);
        }

        /// <inheritdoc />
        protected override Expression VisitExtension(Expression node)
        {
            if (node is QueryRootExpression root && !root.IsFiltered)
            {
                if (!this.filters.TryGetFilter(root.EntityType, out var filter))
                    return root;
                return Expression.Call(
                    typeof(Queryable),
                    nameof(Queryable.Where),
                    new[] { root.EntityType },
                    root.AsFiltered(),
                    Expression.Quote(filter));
            }
            return base.VisitExtension(node);
        }

        /// <inheritdoc />
        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.DeclaringType == typeof(QueryExtensions) &&
                node.Method.Name == nameof(QueryExtensions.Insert) &&
                node.Arguments[0] is QueryRootExpression)
            {
                var arguments = node.Arguments.Select((a, i) => i == 0 ? a : this.Visit(a)).ToArray();
                return arguments.SequenceEqual(node.Arguments) ? node : Expression.Call(node.Method, arguments);
            }
            return base.VisitMethodCall(node);
        }
    }
}
