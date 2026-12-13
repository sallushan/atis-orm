using Atis.Expressions;
using Atis.SqlExpressionEngine.ExpressionExtensions;
using System;
using System.Linq;
using System.Linq.Expressions;

namespace Atis.SqlExpressionEngine.Preprocessors
{
    /// <summary>
    ///     <para>
    ///         Rewrites every way of writing a query root into one form, <see cref="QueryRootExpression"/>, so that
    ///         anything that has to find the roots of a query (global filters, for example) looks for one node only.
    ///     </para>
    ///     <list type="bullet">
    ///         <item><c>QueryExtensions.DataSet&lt;T&gt;(provider)</c> becomes <c>QueryRoot(T)</c>.</item>
    ///         <item>
    ///             <c>QueryExtensions.Table&lt;T&gt;()</c> (a row source inside <c>From</c>) becomes
    ///             <c>QueryRoot(T).Schema()</c>. The SQL is the same: a plain table, no derived table.
    ///         </item>
    ///     </list>
    ///     <para>
    ///         This is a pure shape rewrite. It reads no variable's value and adds no variable node, and a second run
    ///         finds nothing left to rewrite, so it meets the contract on <see cref="IExpressionPreprocessor"/>.
    ///     </para>
    ///     <para>
    ///         It does not look for queryable variables (<c>new OrmQueryable&lt;T&gt;(provider)</c>, <c>dbc.Customers</c>).
    ///         <see cref="QueryVariableReplacementPreprocessor"/> turns those into a <c>DataSet</c> call first, and the
    ///         preprocessor loop then runs this one on the result.
    ///     </para>
    /// </summary>
    public class QueryRootNormalizationPreprocessor : ExpressionVisitor, IExpressionPreprocessor
    {
        /// <inheritdoc />
        public void Initialize()
        {
            // do nothing
        }

        /// <inheritdoc />
        public Expression Preprocess(Expression expression)
        {
            return this.Visit(expression);
        }

        /// <inheritdoc />
        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            var method = node.Method;
            if (method.IsGenericMethod && method.DeclaringType == typeof(QueryExtensions))
            {
                if (method.Name == nameof(QueryExtensions.DataSet) && node.Arguments.Count == 1)
                {
                    var entityType = method.GetGenericArguments()[0];
                    return new QueryRootExpression(entityType);
                }

                if (method.Name == nameof(QueryExtensions.Table) && node.Arguments.Count == 0)
                {
                    var entityType = method.GetGenericArguments()[0];
                    return Expression.Call(
                        typeof(QueryExtensions),
                        nameof(QueryExtensions.Schema),
                        new Type[] { entityType },
                        new QueryRootExpression(entityType));
                }
            }

            return base.VisitMethodCall(node);
        }
    }
}
