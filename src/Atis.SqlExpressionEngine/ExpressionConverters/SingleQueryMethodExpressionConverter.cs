using Atis.Expressions;
using Atis.SqlExpressionEngine.Abstractions;
using Atis.SqlExpressionEngine.SqlExpressions;
using System.Linq;
using System.Linq.Expressions;

namespace Atis.SqlExpressionEngine.ExpressionConverters
{
    /// <summary>
    ///     <para>
    ///         Factory class for creating converters for Single and SingleOrDefault query method expressions.
    ///     </para>
    /// </summary>
    public class SingleQueryMethodExpressionConverterFactory : QueryMethodExpressionConverterFactoryBase
    {
        /// <summary>
        ///     <para>
        ///         Initializes a new instance of the <see cref="SingleQueryMethodExpressionConverterFactory"/> class.
        ///     </para>
        /// </summary>
        public SingleQueryMethodExpressionConverterFactory() : base()
        {
        }

        /// <inheritdoc />
        protected override bool IsQueryMethodCall(MethodCallExpression methodCallExpression)
        {
            return methodCallExpression.Method.Name == nameof(Queryable.Single) ||
                   methodCallExpression.Method.Name == nameof(Queryable.SingleOrDefault);
        }

        /// <inheritdoc />
        protected override ExpressionConverterBase<Expression, SqlExpression> CreateConverter(IConverterDependencies converterDependencies, MethodCallExpression methodCallExpression, ExpressionConverterBase<Expression, SqlExpression>[] converterStack)
        {
            var dependencies = this.GetConverterDependencies(converterDependencies);
            return new SingleQueryMethodExpressionConverter(dependencies, methodCallExpression, converterStack);
        }
    }

    /// <summary>
    ///     <para>
    ///         Converter class for converting Single and SingleOrDefault query method expressions to SQL expressions.
    ///     </para>
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         At the top level the query gets <c>TOP 2</c>: one row is the answer, a second row proves the
    ///         sequence was not single, and the caller (which counts the rows) throws. Two rows is all that is
    ///         ever needed, so the whole table never travels.
    ///     </para>
    ///     <para>
    ///         Nested inside another query (a scalar sub query) no <c>TOP</c> is added. SQL Server itself raises
    ///         "Subquery returned more than 1 value" when a scalar sub query yields two rows, so leaving the
    ///         limit out keeps that error visible; <c>TOP 2</c> would hide it. Zero rows gives <c>NULL</c> for
    ///         both <c>Single</c> and <c>SingleOrDefault</c>, because the server cannot throw on none.
    ///     </para>
    /// </remarks>
    public class SingleQueryMethodExpressionConverter : QueryMethodExpressionConverterBase
    {
        /// <summary>
        ///     <para>
        ///         Initializes a new instance of the <see cref="SingleQueryMethodExpressionConverter"/> class.
        ///     </para>
        /// </summary>
        /// <param name="converterDependencies">The conversion context.</param>
        /// <param name="expression">The method call expression to be converted.</param>
        /// <param name="converterStack">The stack of converters representing the parent chain for context-aware conversion.</param>
        public SingleQueryMethodExpressionConverter(LinqToSqlExpressionConverterDependencies converterDependencies, MethodCallExpression expression, ExpressionConverterBase<Expression, SqlExpression>[] converterStack)
            : base(converterDependencies, expression, converterStack)
        {
        }

        /// <inheritdoc />
        protected override SqlExpression Convert(SqlSelectExpression sqlQuery, SqlExpression[] arguments)
        {
            if (arguments.Length > 0)
            {
                var whereCondition = arguments[0];
                sqlQuery.ApplyWhere(whereCondition, useOrOperator: false);
            }
            if (this.ParentConverter is null)
                sqlQuery.ApplyTop(2);
            return sqlQuery;
        }
    }
}
