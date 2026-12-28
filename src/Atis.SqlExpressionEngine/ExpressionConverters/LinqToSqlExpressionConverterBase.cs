using Atis.Expressions;
using Atis.SqlExpressionEngine.Abstractions;
using Atis.SqlExpressionEngine.ExpressionExtensions;
using Atis.SqlExpressionEngine.SqlExpressions;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using Microsoft.Extensions.Logging;

namespace Atis.SqlExpressionEngine.ExpressionConverters
{
    public class LinqToSqlExpressionConverterDependencies
    {
        public LinqToSqlExpressionConverterDependencies(ISqlExpressionFactory sqlFactory, IReflectionService reflectionService, ILambdaParameterToDataSourceMapper lambdaParamMapper, ILogger logger)
        {
            this.SqlFactory = sqlFactory ?? throw new ArgumentNullException(nameof(sqlFactory));
            this.ReflectionService = reflectionService ?? throw new ArgumentNullException(nameof(reflectionService));
            this.LambdaParameterMapper = lambdaParamMapper ?? throw new ArgumentNullException(nameof(lambdaParamMapper));
            this.Logger = logger;
        }
        public ISqlExpressionFactory SqlFactory { get; }
        public IReflectionService ReflectionService { get; }
        public ILambdaParameterToDataSourceMapper LambdaParameterMapper { get; }
        public ILogger Logger { get; }
    }

    public interface ILinqToSqlExpressionConverterBase
    {
        bool IsQueryConverter { get; }
        bool IsChainedQueryArgument(Expression childNode);
    }

    /// <summary>
    ///     <para>
    ///         Abstract base class for converting LINQ expressions to SQL expressions.
    ///     </para>
    /// </summary>
    /// <typeparam name="TSource">The type of the source expression to be converted.</typeparam>
    public abstract class LinqToSqlExpressionConverterBase<TSource> : ExpressionConverterBase<Expression, SqlExpression>, ILinqToSqlExpressionConverterBase where TSource : Expression
    {
        /// <summary>
        ///     <para>
        ///         Initializes a new instance of the <see cref="LinqToNonSqlQueryConverterBase{TSource}"/> class.
        ///     </para>
        /// </summary>
        /// <param name="dependencies">The conversion context.</param>
        /// <param name="expression">The source expression to be converted.</param>
        /// <param name="converters">The stack of converters representing the parent chain for context-aware conversion.</param>
        protected LinqToSqlExpressionConverterBase(LinqToSqlExpressionConverterDependencies dependencies, TSource expression, ExpressionConverterBase<Expression, SqlExpression>[] converters)
            : base(expression, converters)
        {
            this.ConverterDependencies = dependencies ?? throw new ArgumentNullException(nameof(dependencies));
        }

        // The translation trace. Everything here is Trace level and does nothing unless the consumer's
        // logging setup lets Trace through for the Atis.Orm.Translation category, so the callers test
        // IsTraceEnabled before building any text -- the text is the expensive part.
        private IDisposable traceScope;

        /// <summary>Whether anyone is listening to the translation trace.</summary>
        protected bool IsTraceEnabled => this.Logger != null && this.Logger.IsEnabled(LogLevel.Trace);

        /// <summary>Writes one trace line. Callers check <see cref="IsTraceEnabled"/> first.</summary>
        protected void Log(string text) => this.Logger?.LogTrace("{TraceText}", text);

        /// <summary>
        ///     Opens a logging scope named after the converter being entered, so a log provider that shows
        ///     scopes prints the path taken (Select => Where => ...) in front of every line written inside.
        /// </summary>
        protected void LogIndent(string scopeName)
        {
            this.traceScope = this.Logger?.BeginScope(scopeName);
        }

        /// <summary>Closes the scope <see cref="LogIndent"/> opened.</summary>
        protected void LogUnindent()
        {
            this.traceScope?.Dispose();
            this.traceScope = null;
        }

        protected LinqToSqlExpressionConverterDependencies ConverterDependencies { get; }


        ///// <summary>
        /////     <para>
        /////         Gets the conversion context for the current conversion process.
        /////     </para>
        ///// </summary>
        //public IConversionContext Context { get; }
        /// <summary>
        /// 
        /// </summary>
        public ISqlExpressionFactory SqlFactory => this.ConverterDependencies.SqlFactory;
        public IReflectionService ReflectionService => this.ConverterDependencies.ReflectionService;
        public ILambdaParameterToDataSourceMapper ParameterMapper => this.ConverterDependencies.LambdaParameterMapper;
        public ILogger Logger => this.ConverterDependencies.Logger;
        protected HashSet<ParameterExpression> MappedParameters { get; } = new HashSet<ParameterExpression>();

        /// <summary>
        ///     <para>
        ///         Gets the source expression that is currently being converted.
        ///     </para>
        /// </summary>
        public new TSource Expression => (TSource)base.Expression;

        public abstract bool IsQueryConverter { get; }
        public abstract bool IsChainedQueryArgument(Expression childNode);
        public abstract SqlExpression Convert(SqlExpression[] convertedChildren);

        //public void UpdateQueryShape(SqlSelectExpression selectQuery, SqlExpression newQueryShape)
        //{
        //    if (selectQuery is null)
        //        throw new ArgumentNullException(nameof(selectQuery));
        //    if (newQueryShape is null)
        //        throw new ArgumentNullException(nameof(newQueryShape));

        //    this.UpdateQueryShape(selectQuery.QueryShape, newQueryShape, selectQuery);
        //}

        //public void UpdateQueryShape(SqlExpression oldQueryShape, SqlExpression newQueryShape, SqlSelectExpression selectQuery)
        //{
        //    if (oldQueryShape is null)
        //        throw new ArgumentNullException(nameof(oldQueryShape));
        //    if (newQueryShape is null)
        //        throw new ArgumentNullException(nameof(newQueryShape));

        //    this.ParameterMapper.UpdateExpression(oldQueryShape, newQueryShape);
        //    selectQuery?.UpdateModelBinding(newQueryShape);
        //}

        /// <summary>
        ///     <para>
        ///         Maps a parameter expression to a SQL expression extractor function. 
        ///         This method removes any existing mapping for the specified parameter expression 
        ///         and sets a new mapping using the provided SQL expression extractor function. 
        ///         The mapped parameter is also added to the <see cref="MappedParameters"/> collection for tracking.
        ///     </para>    
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         Method argument <paramref name="sqlExpressionExtractor"/> is a function because this is possible that at the time of calling
        ///         this method the shape is not finalized, therefore, we need to defer the extraction of the SQL expression 
        ///         until it's actually needed.
        ///     </para>
        ///     <para>
        ///         This method adds the given <paramref name="parameterExpression"/> in <see cref="MappedParameters"/> so that
        ///         later on when the conversion is completed we can remove the mapping for this parameter expression from the <see cref="ParameterMapper"/>.
        ///         Child classes calling this method don't need to worry about removing the mapping for the parameter expression, as it will be handled automatically 
        ///         in the <see cref="OnAfterVisit"/> method.
        ///     </para>
        /// </remarks>
        /// <param name="parameterExpression">The parameter expression to map.</param>
        /// <param name="sqlExpressionExtractor">A function that extracts the corresponding SQL expression.</param>
        protected void MapParameter(ParameterExpression parameterExpression, Func<SqlExpression> sqlExpressionExtractor)
        {
            this.ParameterMapper.RemoveParameterMap(parameterExpression);
            this.ParameterMapper.TrySetParameterMap(parameterExpression, sqlExpressionExtractor);
            this.MappedParameters.Add(parameterExpression);
        }

        public virtual void OnConversionCompletedByChild(ExpressionConverterBase<Expression, SqlExpression> childConverter, Expression childNode, SqlExpression convertedExpression)
        {
            // no default implementation
        }

        /// <inheritdoc />
        public sealed override SqlExpression TransformConvertedChild(ExpressionConverterBase<Expression, SqlExpression> childConverter, Expression childNode, SqlExpression convertedExpression)
        {
            if (this.IsQueryConverter)      // if this method is a query converter e.g. Select
            {
                // the child that returned the conversion might return a SqlSelectExpression or might NOT return a SqlSelectExpression
                // Case: the argument that is returning the result is a Chained Query Argument
                //          in this case the result must be a SqlSelectExpression if it's NOT then we'll convert it to SqlSelectExpression
                // Case: the child converter that is returning the SqlSelectExpression is a Query Converter? if NOT
                //          then we'll check if convertedExpression is a SqlSelectExpression then we'll convert it to SqlDerivedTable

                // as expected the resulting expression is SqlSelectExpression but
                if (convertedExpression is SqlSelectExpression selectQuery)
                {
                    // if child converter is NOT a query converter then it should NOT be sending the SqlSelectExpression
                    if (!(childConverter is ILinqToSqlExpressionConverterBase)
                        ||
                        (childConverter is ILinqToSqlExpressionConverterBase cc && !cc.IsQueryConverter))
                    {
                        var selectCopy = selectQuery.CreateCopy();

                        var childNodeType = childNode.ExtractLambda()?.Body.Type ?? childNode.Type;
                        if (this.ReflectionService.IsGroupingType(childNodeType))
                        {
                            // it means we are coming from GroupBy method
                            // we are going to map the select query itself
                            // need to convert the source query to derived table with grouping removed
                            var groupingExpression = selectCopy.GroupByClause;
                            selectCopy.RemoveGrouping();
                            var keyType = childNodeType.GetGenericArguments()[0];
                            selectCopy.ApplyWhere(this.CreateGroupKeyLink(selectQuery.GroupByClause, groupingExpression, keyType), useOrOperator: false);
                        }
                        var derivedTable = this.SqlFactory.ConvertSelectQueryToDeriveTable(selectCopy);
                        convertedExpression = derivedTable;
                    }
                }

                // if converted child is a Chained Query Argument usually the 1st one
                if (this.IsChainedQueryArgument(childNode))
                {
                    if (!(convertedExpression is SqlSelectExpression))
                    {
                        // the converted result should be a SqlSelectExpression so we'll convert it to SqlSelectExpression
                        if (convertedExpression is SqlQuerySourceExpression querySource)
                        {
                            convertedExpression = this.SqlFactory.CreateSelectQuery(querySource);
                        }
                        else if (convertedExpression is SqlQueryableExpression queryable)
                        {
                            convertedExpression = this.SqlFactory.CreateSelectQuery(queryable.Query);
                        }
                        else
                            throw new InvalidOperationException($"Converter '{this.GetType().Name}' has been marked as Query Converter, also the converter is suggesting that childNode '{childNode}' will be a '{nameof(SqlSelectExpression)}' but it's not, so the core engine is trying to create '{nameof(SqlSelectExpression)}' from converted child '{convertedExpression.GetType().Name}' but it's not '{nameof(SqlQuerySourceExpression)}'. The child converter '{childConverter.GetType().Name}' should convert the node '{childNode}' to either '{nameof(SqlSelectExpression)}' or '{nameof(SqlQuerySourceExpression)}'.");
                    }
                }
                else
                    if (this.IsTraceEnabled)
                        this.Log($"Child converted ({convertedExpression.NodeType}): {childNode}");
            }
            this.OnConversionCompletedByChild(childConverter, childNode, convertedExpression);
            return convertedExpression;
        }

        /// <summary>
        ///     <para>
        ///         Links the rows of a group read as a query to the outer group row: one condition per key member.
        ///     </para>
        ///     <para>
        ///         In C# the rows whose key is null form a group of their own. In SQL <c>NULL = NULL</c> is not true,
        ///         so a plain <c>=</c> would give that group no rows at all. A key member whose C# type can hold null
        ///         is therefore linked with <see cref="SqlExpressionType.NullSafeEqual"/> (the translator picks how to
        ///         write it); a member that cannot (e.g. <c>int</c>) keeps the plain <c>=</c>, which is simpler for the
        ///         database to seek on. Only the AST knows the C# type, so this choice is made here.
        ///     </para>
        /// </summary>
        private SqlExpression CreateGroupKeyLink(SqlExpression outerKey, SqlExpression innerKey, Type keyType)
        {
            var outerMembers = FlattenKey(outerKey, keyType);
            var innerMembers = FlattenKey(innerKey, keyType);
            if (outerMembers.Count != innerMembers.Count)
                throw new InvalidOperationException($"Group key columns count {outerMembers.Count} does not match the group rows key columns count {innerMembers.Count}.");

            SqlExpression link = null;
            for (var i = 0; i < outerMembers.Count; i++)
            {
                var comparison = outerMembers[i].CanBeNull ? SqlExpressionType.NullSafeEqual : SqlExpressionType.Equal;
                var condition = this.SqlFactory.CreateBinary(outerMembers[i].Expression, innerMembers[i].Expression, comparison);
                link = link == null ? condition : this.SqlFactory.CreateBinary(link, condition, SqlExpressionType.AndAlso);
            }
            return link;
        }

        // the key shape's leaves in order, each with whether its C# member type can hold null; a member whose type
        // cannot be found is treated as one that can (the null-safe link is correct either way, only longer)
        private static List<(SqlExpression Expression, bool CanBeNull)> FlattenKey(SqlExpression keyShape, Type keyType)
        {
            var list = new List<(SqlExpression, bool)>();
            Add(keyShape, keyType);
            return list;

            void Add(SqlExpression shape, Type type)
            {
                if (shape is SqlMemberInitExpression memberInit)
                {
                    foreach (var binding in memberInit.Bindings)
                    {
                        var memberType = type?.GetProperty(binding.MemberName)?.PropertyType
                                         ?? type?.GetField(binding.MemberName)?.FieldType;
                        Add(binding.SqlExpression, memberType);
                    }
                }
                else
                {
                    var canBeNull = type == null || !type.IsValueType || Nullable.GetUnderlyingType(type) != null;
                    list.Add((shape, canBeNull));
                }
            }
        }

        /// <inheritdoc />
        public sealed override SqlExpression CreateFromChildren(SqlExpression[] convertedChildren)
        {
            var convertedResult = this.Convert(convertedChildren);

            if (this.IsQueryConverter)
            {
                this.LogUnindent();
                if (this.IsTraceEnabled)
                    this.Log($"Exiting Converter ({convertedResult.NodeType}): {GetStringRepresentation()}");
            }

            // the ToList() marker must reach the projection (CompositeMemberAssignmentConverterBase) intact
            if (convertedResult is SqlQueryableExpression queryable && !(queryable is SqlProjectedSubQueryExpression && (this.ParentConverter is NewExpressionConverter || this.ParentConverter is MemberInitExpressionConverter)))
                convertedResult = queryable.Query;
            if (this.ParentConverter is null        // if this is the top-most node
                ||                                  //  or
                                                    // if the parent is not a query converter
                this.ParentConverter is ILinqToSqlExpressionConverterBase parentConverter &&
                    (
                        !parentConverter.IsQueryConverter ||
                        // it means parentConverter is a query converter but we cannot treat this child
                        // as chained query if it's not the one which should be converted
                        !parentConverter.IsChainedQueryArgument(this.Expression)
                    )
                )
            {
                // if this converter is a Query Converter e.g. Select method
                if (this.IsQueryConverter)
                {
                    // now we need to close the query, because either this is the top-most node or
                    // parent is not a query converter or parent is the query converter but this
                    // child is not the chained query parameter
                    // e.g. Join(querySource, otherDataSource, PK selection, FK selection, new shape)
                    // in above call `otherDataSource` will also be translated to SqlSelectExpression but
                    // it should be closed after conversion of that node because `otherDataSource` is not the
                    // chained argument to parent (Join)
                    if (convertedResult is SqlSelectExpression selectQuery)
                    {
                        var derivedTable = this.SqlFactory.ConvertSelectQueryToDeriveTable(selectQuery);
                        convertedResult = derivedTable;
                    }
                }
            }
            return convertedResult;
        }


        private string GetStringRepresentation()
        {
            if (this.Expression is QueryRootExpression)
            {
                var type = this.Expression.Type.GetGenericArguments().FirstOrDefault();
                return $"QueryRoot<{type?.Name ?? "Unknown"}>";
            }
            else if (this.Expression is MethodCallExpression methodCall)
                return methodCall.Method.Name;
            else if (this.Expression is NavigationJoinCallExpression navJoin)
                return "NavJoin";
            else if (this.Expression is ParameterExpression paramExpression)
                return $"ParamExpression {paramExpression.Name}";
            else if (this.Expression is MemberExpression memberExpression)
                return memberExpression.ToString();
            else
                return this.GetType().Name;
        }

        /// <inheritdoc />
        public override void OnBeforeVisit()
        {
            if (this.IsQueryConverter)
            {
                if (this.IsTraceEnabled)
                {
                    var name = GetStringRepresentation();
                    this.Log($"Entering Converter: {name}");
                    this.LogIndent(name);
                }
            }
            base.OnBeforeVisit();
        }

        /// <inheritdoc />
        public override void OnAfterVisit()
        {
            foreach (var mappedParameter in this.MappedParameters)
            {
                this.ParameterMapper.RemoveParameterMap(mappedParameter);
            }
            base.OnAfterVisit();
        }
    }

    public abstract class LinqToSqlQueryConverterBase<TSource> : LinqToSqlExpressionConverterBase<TSource> where TSource : Expression
    {
        protected LinqToSqlQueryConverterBase(LinqToSqlExpressionConverterDependencies dependencies, TSource expression, ExpressionConverterBase<Expression, SqlExpression>[] converters) : base(dependencies, expression, converters)
        {
        }

        public sealed override bool IsQueryConverter => true;
    }

    public abstract class LinqToNonSqlQueryConverterBase<TSource> : LinqToSqlExpressionConverterBase<TSource> where TSource : Expression
    {
        protected LinqToNonSqlQueryConverterBase(LinqToSqlExpressionConverterDependencies dependencies, TSource expression, ExpressionConverterBase<Expression, SqlExpression>[] converters) : base(dependencies, expression, converters)
        {
        }

        public sealed override bool IsQueryConverter => false;
        public sealed override bool IsChainedQueryArgument(Expression childNode) => false;
    }
}
