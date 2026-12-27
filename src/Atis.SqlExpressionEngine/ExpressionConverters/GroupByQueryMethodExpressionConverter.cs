using Atis.Expressions;
using Atis.SqlExpressionEngine.Abstractions;
using Atis.SqlExpressionEngine.SqlExpressions;
using System.Linq;
using System.Linq.Expressions;

namespace Atis.SqlExpressionEngine.ExpressionConverters
{
    /// <summary>
    ///     <para>
    ///         Factory class for creating converters for GroupBy query method expressions.
    ///     </para>
    /// </summary>
    public class GroupByQueryMethodExpressionConverterFactory : QueryMethodExpressionConverterFactoryBase
    {
        /// <summary>
        ///     <para>
        ///         Initializes a new instance of the <see cref="GroupByQueryMethodExpressionConverterFactory"/> class.
        ///     </para>
        /// </summary>
        public GroupByQueryMethodExpressionConverterFactory() : base()
        {
        }

        /// <inheritdoc />
        protected override bool IsQueryMethodCall(MethodCallExpression methodCallExpression)
        {
            return methodCallExpression.Method.Name == nameof(Queryable.GroupBy);
        }

        /// <inheritdoc />
        protected override ExpressionConverterBase<Expression, SqlExpression> CreateConverter(IConverterDependencies converterDependencies, MethodCallExpression methodCallExpression, ExpressionConverterBase<Expression, SqlExpression>[] converterStack)
        {
            var dependencies = this.GetConverterDependencies(converterDependencies);
            return new GroupByQueryMethodExpressionConverter(dependencies, methodCallExpression, converterStack);
        }
    }

    /// <summary>
    ///     <para>
    ///         Converter class for converting GroupBy query method expressions to SQL expressions.
    ///     </para>
    /// </summary>
    public class GroupByQueryMethodExpressionConverter : QueryMethodExpressionConverterBase
    {
        /// <summary>
        ///     <para>
        ///         Initializes a new instance of the <see cref="GroupByQueryMethodExpressionConverter"/> class.
        ///     </para>
        /// </summary>
        /// <param name="dependencies">The converter dependencies.</param>
        /// <param name="expression">The method call expression to be converted.</param>
        /// <param name="converterStack">The stack of converters representing the parent chain for context-aware conversion.</param>
        public GroupByQueryMethodExpressionConverter(LinqToSqlExpressionConverterDependencies dependencies, MethodCallExpression expression, ExpressionConverterBase<Expression, SqlExpression>[] converterStack)
            : base(dependencies, expression, converterStack)
        {
        }

        /// <summary>
        ///     The <c>(key, group) =&gt; result</c> lambda of the result-selector overloads
        ///     (<c>GroupBy(key, result)</c> and <c>GroupBy(key, element, result)</c>), or <c>null</c>.
        /// </summary>
        private LambdaExpression ResultSelector
        {
            get
            {
                var lastIndex = this.Expression.Arguments.Count - 1;
                return lastIndex >= 2 && this.Expression.TryGetArgLambda(lastIndex, out var lambda) && lambda.Parameters.Count == 2
                        ? lambda
                        : null;
            }
        }

        /// <inheritdoc />
        protected override void OnArgumentConverted(ExpressionConverterBase<Expression, SqlExpression> childConverter, Expression argument, SqlExpression converterArgument)
        {
            var resultSelector = this.ResultSelector;
            if (argument == this.Expression.Arguments[1])   // group by selector done
            {
                if (resultSelector != null)
                {
                    // The result selector reads the group, so the grouping has to be in place before it is
                    // converted. Its parameters then mean what they mean in a Select after the GroupBy:
                    // the key is the grouping expression and the group is the grouped query itself.
                    this.SourceQuery.ApplyGroupBy(converterArgument);
                    this.MapParameter(resultSelector.Parameters[0], () => this.SourceQuery.GroupByClause);
                    this.MapParameter(resultSelector.Parameters[1], () => this.SourceQuery);
                }
                var hasElementSelector = this.Expression.Arguments.Count == 4 || (this.Expression.Arguments.Count == 3 && resultSelector == null);
                if (hasElementSelector)
                {
                    // the element selector
                    var arg2Param0 = this.Expression.GetArgLambdaParameterRequired(argIndex: 2, paramIndex: 0);
                    this.MapParameter(arg2Param0, () => this.SourceQuery.GetQueryShapeForDataSourceMapping());
                }
            }
            else if (resultSelector != null && this.Expression.Arguments.Count == 4 && argument == this.Expression.Arguments[2])
            {
                // GroupBy(key, element, result): the group holds the elements, so they are bound before the result
                this.SourceQuery.UpdateModelBinding(converterArgument);
            }
            base.OnArgumentConverted(childConverter, argument, converterArgument);
        }

        /// <inheritdoc />
        protected override SqlExpression Convert(SqlSelectExpression sqlQuery, SqlExpression[] arguments)
        {
            if (this.ResultSelector != null)
            {
                // the grouping (and the elements) were applied while the arguments were converted
                sqlQuery.ApplyProjection(arguments[arguments.Length - 1]);
                return sqlQuery;
            }
            var groupBy = arguments[0];
            sqlQuery.ApplyGroupBy(groupBy);
            if (arguments.Length > 1)
            {
                sqlQuery.UpdateModelBinding(arguments[1]);
            }
            return sqlQuery;
        }
    }
}
