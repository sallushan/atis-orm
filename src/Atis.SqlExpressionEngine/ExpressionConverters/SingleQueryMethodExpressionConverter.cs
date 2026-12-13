using Atis.Expressions;
using Atis.SqlExpressionEngine.Abstractions;
using Atis.SqlExpressionEngine.SqlExpressions;
using System;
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
    ///         The query gets <c>TOP 2</c>: one row is the answer, a second row proves the sequence was not
    ///         single, and the caller (which counts the rows) throws. Two rows is all that is ever needed, so the
    ///         whole table never travels.
    ///     </para>
    ///     <para>
    ///         Only the outermost call is supported. Inside another query (a scalar sub query) nobody counts the
    ///         rows: zero rows would give <c>NULL</c> instead of throwing, two rows would fail with SQL Server's
    ///         own error instead of LINQ's, and <c>Single</c> and <c>SingleOrDefault</c> would mean the same.
    ///         Rather than let it look like <c>Single</c> while behaving otherwise, it throws, and the caller
    ///         says what they mean (<c>FirstOrDefault</c> for "any one row").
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
            if (this.ParentConverter != null)
                throw new NotSupportedException(
                    $"{this.Expression.Method.Name} is only supported as the outermost call of a query, not inside another query " +
                    "(a sub query cannot check how many rows it returned). Use FirstOrDefault there if any one row will do.");

            if (arguments.Length > 0)
            {
                var whereCondition = arguments[0];
                sqlQuery.ApplyWhere(whereCondition, useOrOperator: false);
            }
            sqlQuery.ApplyTop(2);
            return sqlQuery;
        }
    }
}
