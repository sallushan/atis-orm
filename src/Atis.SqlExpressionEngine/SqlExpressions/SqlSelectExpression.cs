using Atis.SqlExpressionEngine.Abstractions;
using Atis.SqlExpressionEngine.Exceptions;
using Atis.SqlExpressionEngine.Internal;
using Atis.SqlExpressionEngine.Visitors;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Runtime.CompilerServices;

namespace Atis.SqlExpressionEngine.SqlExpressions
{
    /// <summary>
    /// 
    /// </summary>
    public partial class SqlSelectExpression : SqlExpression
    {
        /// <inheritdoc />
        public override SqlExpressionType NodeType => SqlExpressionType.Select;

        private readonly List<AliasedDataSource> dataSources = new List<AliasedDataSource>();
        internal IReadOnlyCollection<AliasedDataSource> DataSources => dataSources;
        private readonly List<CteDataSource> cteDataSources = new List<CteDataSource>();
        internal IReadOnlyCollection<CteDataSource> CteDataSources => cteDataSources;
        private readonly List<SelectColumn> selectList = new List<SelectColumn>();
        internal IReadOnlyList<SelectColumn> SelectList => selectList;
        private readonly List<FilterCondition> whereClause = new List<FilterCondition>();
        internal IReadOnlyCollection<FilterCondition> WhereClause => whereClause;
        /// <summary>
        ///     The grouping expression of this query (the group key), or null if the query is not grouped.
        /// </summary>
        public SqlExpression GroupByClause { get; private set; }
        private readonly List<FilterCondition> havingClause = new List<FilterCondition>();
        internal IReadOnlyCollection<FilterCondition> HavingClause => havingClause;
        private readonly List<OrderByColumn> orderByClause = new List<OrderByColumn>();
        internal IReadOnlyCollection<OrderByColumn> OrderByClause => orderByClause;
        internal int? Top { get; private set; }
        internal bool IsDistinct { get; private set; }
        internal int? RowOffset { get; private set; }
        internal int? RowsPerPage { get; private set; }
        internal bool AutoProjection { get; private set; }
        /// <summary>
        ///     The name of the navigation this query was reached through, if any.
        /// </summary>
        public string Tag { get; set; }
        private ISqlExpressionFactory SqlFactory { get; }
        // QueryShape property cannot be other than SqlExpression because
        //      db.Table1.GroupBy(x => x.Field1).Select(x => x.Key).Select(g => g + 1)
        // In above case `g` parameter must be resolved to a SqlDataSourceColumnExpression not anything else.
        // So default mapping of a ParameterExpression would be directly to QueryShape property
        // because most of the time this will be true, except for certain cases where we need to
        // map it a bit differently for example,
        //      db.Table1.GroupBy(x => x.Field1).Select(x => x.Key).LeftJoin(db.Table2, (o, j) => new { o, j }, ...)
        // In above example, `o` in the NewExpression must NOT be resolved as SqlDataSourceColumnExpression, so in
        // these specific cases during the LambdaExpression Parameter mapping we will NOT map the QuerySource
        // property with ParameterExpression, rather we will create another expression on the fly to map.
        private SqlExpression QueryShape { get; set; }

        private SqlSelectExpression(IEnumerable<CteDataSource> cteDataSources, IEnumerable<AliasedDataSource> dataSources, IEnumerable<SelectColumn> selectList, IEnumerable<FilterCondition> whereClause, SqlExpression groupByClause, IEnumerable<FilterCondition> havingClause, IEnumerable<OrderByColumn> orderByClause, int? top, bool isDistinct, int? rowOffset, int? rowsPerPage, bool autoProjection, string tag, SqlExpression queryShape, ISqlExpressionFactory sqlFactory)
        {
            if (cteDataSources != null)
                this.cteDataSources.AddRange(cteDataSources);
            if (dataSources != null)
                this.dataSources.AddRange(dataSources);
            if (selectList != null)
                this.selectList.AddRange(selectList);
            if (whereClause != null)
                this.whereClause.AddRange(whereClause);
            this.GroupByClause = groupByClause;
            if (havingClause != null)
                this.havingClause.AddRange(havingClause);
            if (orderByClause != null)
                this.orderByClause.AddRange(orderByClause);
            this.Top = top;
            this.IsDistinct = isDistinct;
            this.RowOffset = rowOffset;
            this.RowsPerPage = rowsPerPage;
            this.AutoProjection = autoProjection;
            this.Tag = tag;
            this.QueryShape = queryShape;
            this.SqlFactory = sqlFactory ?? throw new ArgumentNullException(nameof(sqlFactory));
        }

        public SqlSelectExpression(CteDataSource[] cteDataSources, SqlExpression selectedSource, ISqlExpressionFactory sqlFactory)
        {
            if (selectedSource is null)
                throw new ArgumentNullException(nameof(selectedSource));
            this.SqlFactory = sqlFactory ?? throw new ArgumentNullException(nameof(sqlFactory));

            if (cteDataSources?.Length > 0)
            {
                this.cteDataSources.AddRange(cteDataSources);
            }

            var queryShapeComposer = new QueryShapeComposer(this);
            this.QueryShape = queryShapeComposer.ComposeQueryShape(selectedSource);
        }

        public SqlSelectExpression CreateCopy()
        {
            return SqlSelectExpressionCopyMaker.CreateCopy(this);
        }

        /// <summary>
        ///     The alias of the data source this query selects from (the first one, before any join).
        /// </summary>
        public Guid FromDataSourceAlias => this.dataSources.First().Alias;

        /// <summary>
        ///     Returns true if this query is nothing but one mapped table: no CTE, projection, filter, grouping,
        ///     ordering, paging, distinct or join. Used by operations that need a bare table, such as Insert.
        /// </summary>
        public bool TryGetUncomposedTable(out SqlTableExpression table, out Guid dataSourceAlias)
        {
            table = null;
            dataSourceAlias = Guid.Empty;

            if (this.dataSources.Count != 1 || !(this.dataSources[0].QuerySource is SqlTableExpression singleTable))
                return false;

            var isUncomposed = this.cteDataSources.Count == 0
                && this.selectList.Count == 0
                && this.whereClause.Count == 0
                && this.GroupByClause is null
                && this.havingClause.Count == 0
                && this.orderByClause.Count == 0
                && this.Top is null
                && !this.IsDistinct
                && this.RowOffset is null
                && this.RowsPerPage is null;
            if (!isUncomposed)
                return false;

            table = singleTable;
            dataSourceAlias = this.dataSources[0].Alias;
            return true;
        }

        /// <summary>
        ///     <para>
        ///         Turns a grouped query back into the rows its groups were made from, e.g. when a group is read as a
        ///         query (<c>g.Where(...).Count()</c>). Removes the GROUP BY and every clause written on the groups:
        ///         HAVING, ORDER BY, TOP, DISTINCT, OFFSET and page size. They choose or order groups, not rows, so kept
        ///         in the rows query they would be wrong: SQL Server refuses HAVING without GROUP BY and ORDER BY in a
        ///         sub query, and TOP / OFFSET would cut the rows being read.
        ///     </para>
        ///     <para>
        ///         The WHERE, the joins and the CTEs stay: they chose the rows before the grouping.
        ///     </para>
        /// </summary>
        public void RemoveGrouping()
        {
            if (this.HasProjectionApplied)
                throw new InvalidOperationException($"Projection has been applied, cannot remove grouping.");
            this.GroupByClause = null;
            this.havingClause.Clear();
            this.orderByClause.Clear();
            this.Top = null;
            this.IsDistinct = false;
            this.RowOffset = null;
            this.RowsPerPage = null;
            this.AssertValidIfOutermost(nameof(RemoveGrouping));
        }

        // TODO: we haven't finalized but we are making this class as non-visitable
        /// <inheritdoc />
        protected internal override SqlExpression Accept(SqlExpressionVisitor visitor)
        {
            // we are NOT doing any further visiting
            return this;
            //throw new InvalidOperationException($"{this.GetType().Name} does not support visitor pattern.");
        }

        public void ApplyWhere(SqlExpression predicate, bool useOrOperator)
        {
            if (predicate is null)
                throw new ArgumentNullException(nameof(predicate));
            predicate = this.RepointStale(nameof(ApplyWhere), "predicate", predicate);

            this.EnterOperation();
            predicate = this.WrapIfRequiredSingle(SqlQueryOperation.Where, predicate);
            this.whereClause.Add(new FilterCondition(predicate, useOrOperator));
            this.OnAfterApply(SqlQueryOperation.Where);
            this.LeaveOperation(nameof(ApplyWhere));
        }

        public void ApplyWhereMultipleFields(SqlExpression predicateShapeLeft, SqlExpression predicateShapeRight)
        {
            if (predicateShapeLeft is null)
                throw new ArgumentNullException(nameof(predicateShapeLeft));
            if (predicateShapeRight is null)
                throw new ArgumentNullException(nameof(predicateShapeRight));
            var joinCondition = this.SqlFactory.CreateJoinCondition(predicateShapeLeft, predicateShapeRight);
            this.ApplyWhere(joinCondition, useOrOperator: false);
        }

        public void ApplyHaving(SqlExpression predicate, bool useOrOperator)
        {
            if (predicate is null)
                throw new ArgumentNullException(nameof(predicate));
            predicate = this.RepointStale(nameof(ApplyHaving), "predicate", predicate);

            this.EnterOperation();
            predicate = this.WrapIfRequiredSingle(SqlQueryOperation.Where, predicate);
            this.havingClause.Add(new FilterCondition(predicate, useOrOperator));
            this.OnAfterApply(SqlQueryOperation.Where);
            this.LeaveOperation(nameof(ApplyHaving));
        }

        public void ApplyGroupBy(SqlExpression sqlExpression)
        {
            if (sqlExpression is null)
                throw new ArgumentNullException(nameof(sqlExpression));
            sqlExpression = this.RepointStale(nameof(ApplyGroupBy), "group by", sqlExpression);

            this.EnterOperation();
            sqlExpression = this.WrapIfRequiredSingle(SqlQueryOperation.GroupBy, sqlExpression);
            this.GroupByClause = sqlExpression;
            this.OnAfterApply(SqlQueryOperation.GroupBy);
            this.LeaveOperation(nameof(ApplyGroupBy));
        }

        public void ApplyProjection(SqlExpression projection)
        {
            if (projection is null)
                throw new ArgumentNullException(nameof(projection));
            projection = this.RepointStale(nameof(ApplyProjection), "projection", projection);

            projection = this.WrapIfRequiredSingle(SqlQueryOperation.Select, projection);

            if (this.selectList.Count > 0)
                throw new InvalidOperationException("Select list already has been defined.");

            this.EnterOperation();

            // A sub-query selected in the projection becomes an OUTER APPLY, which is a join, and a join can wrap
            // this query (for example when a Where is already applied). The projection is held in 'inFlight' so
            // that a wrap inside the join re-points the projection to the new outer query as well.
            var inFlight = new InFlight(projection);
            this.AddProjectedApplies(inFlight);
            projection = inFlight[0];

            this.QueryShape = projection;
            this.ApplyProjectionFromQueryShape(this.QueryShape, applyAll: false);
            this.LeaveOperation(nameof(ApplyProjection));
        }

        public SqlExpression GetQueryShapeForFieldMapping() 
            => this.QueryShape is SqlQueryShapeExpression qs ? new SqlQueryShapeFieldResolverExpression(qs, this) : this.QueryShape;

        public SqlQueryShapeExpression GetQueryShapeForDataSourceMapping()
        {
            if (this.HasProjectionApplied)
                throw new InvalidOperationException($"Projection has been applied, query should be wrapped before calling this method.");
            // we are NOT returning the query shape directly because this is possible that the 
            // QueryShape is a QueryDataSourceShapeExpression, so we are creating one
            if (this.dataSources.Count == 1)
            {
                if (this.QueryShape is SqlDataSourceQueryShapeExpression qds)
                    return qds;
                else
                    return new SqlDataSourceQueryShapeExpression(this.QueryShape, this.dataSources[0].Alias);
            }
            // if there are more than 1 data sources and QueryShape is something else then it's a problem
            // and must be looked into and see what are the cases
            return this.QueryShape as SqlQueryShapeExpression
                    ??
                     throw new InvalidOperationException($"QueryShape is not a {nameof(SqlQueryShapeExpression)}.");

            //      db.From(() => new { t1 = db.Table1, t2 = db.Table2 })
            //           .Select(x => new { x.t1.Field1, x.t2.Field2 } )
            //           .LeftJoin(db.Table3, (o, j) => new { o, j }, s => s.o.t1.Field1 == s.j.FieldX)
            // 
            // In above example, before we can convert 2nd argument of LeftJoin, previous query must be wrapped.
            // Assuming query is wrapped, so when we will reach in the 2nd argument, the `o` needs to be mapped with
            // a SqlExpression, so we'll reach in this method, and at that time the HasProjectionApplied will be false
            // and DataSources.Count = 1, so we'll return, this.QueryShape [SqlMemberInitExpression] along with 1st data source alias
            //
            //      db.Table1.GroupBy(x => x.Field1).Select(x => x.Key)
            //                .LeftJoin(db.Table2, (o, j) => new { o, j }, s => s.o == s.j.FieldX)
            // 
            // In above example, again the query will be wrapped and we'll reach up to `o` for 2nd argument,
            // and we'll land in this method, HasProjectionApplied = false and DataSourcesCount = 1, so we'll return
            // this.QueryShape [SqlDataSourceColumnExpression] along with 1st data source alias,
            // and when 2nd argument is completed the QueryShape will be changed to
            //
            //  SqlMemberInitExpression [Bindings[0] = { "o", SqlDataSourceQueryShapeExpression }, Bindings[1] = { "j", SqlDataSourceQueryShapeExpression } ]
            //
            // Then we'll move to 3rd argument and we'll face s which will return MemberInitExpression (QueryShape) and then
            // we'll receive `s.o` in MemberExpressionConverter which will resolve `o` from previous expression and will return
            // SqlDataSourceColumnExpression. <- this is a problem because s.o will NOT be resolved to SqlDataSourceColumnExpression
            // it will be resolved to SqlDataSourceQueryShapeExpression, we thought we could change the MemberExpressionConverter to
            // check if it's a SqlDataSourceQueryShapeExpression then check if it's scalar then return the underlying ShapeExpression
            // but this is wrong, because we might be using similar MemberExpression as 1st arg of Join, e.g. LeftJoin(x => x.o, ...),
            // In this case it should be resolved to SqlDataSourceQueryShapeExpression.
            // So to handle above problem we have GetQueryShapeForFieldMapping() method above, that method returns a special SqlQueryShapeExpression
            // that always resolve to internal leaf node expression for scalar query shape.
        }

        /// <summary>
        ///     Adds a join for every sub-query in the projection that has to be an OUTER APPLY, and replaces
        ///     that sub-query in the projection with the shape of the new data source.
        /// </summary>
        /// <remarks>
        ///     A wrap inside one of the joins re-points <paramref name="inFlight"/> (the projection), so the
        ///     next sub-query is always read from an up-to-date projection. A sub-query is found by its member
        ///     path, not by instance, because re-pointing builds new nodes. Each sub-query is handled once;
        ///     what replaces it is not searched again.
        /// </remarks>
        private void AddProjectedApplies(InFlight inFlight)
        {
            var handledPaths = new HashSet<string>();
            while (this.TryFindProjectedApply(inFlight[0], new List<string>(), handledPaths, out var path))
            {
                handledPaths.Add(PathKey(path));
                var derivedTable = GetExpressionAtPath(inFlight[0], path) as SqlDerivedTableExpression
                                    ??
                                    throw new InvalidOperationException($"Expected a {nameof(SqlDerivedTableExpression)} at the path of the projected sub-query.");
                var memberName = path.Count > 0 ? path[path.Count - 1] : null;
                var dsShape = this.AddDataSourceWithJoinResolutionCore(derivedTable, isDefaultIfEmpty: true, memberName, inFlight);
                inFlight.Set(0, ReplaceExpressionAtPath(inFlight[0], path, 0, dsShape.ShapeExpression));
            }
        }

        private bool TryFindProjectedApply(SqlExpression projection, List<string> currentPath, HashSet<string> handledPaths, out List<string> foundPath)
        {
            if (handledPaths.Contains(PathKey(currentPath)))
            {
                foundPath = null;
                return false;
            }
            if (projection is SqlMemberInitExpression memberInit)
            {
                foreach (var binding in memberInit.Bindings)
                {
                    currentPath.Add(binding.MemberName);
                    if (this.TryFindProjectedApply(binding.SqlExpression, currentPath, handledPaths, out foundPath))
                        return true;
                    currentPath.RemoveAt(currentPath.Count - 1);
                }
            }
            else if (projection is SqlDerivedTableExpression derivedTable && this.ShouldSubQueryBeProjectedAsJoin(derivedTable))
            {
                foundPath = currentPath.ToList();
                return true;
            }
            foundPath = null;
            return false;
        }

        private static string PathKey(IReadOnlyList<string> path) => string.Join("\u0001", path);

        private static SqlExpression GetExpressionAtPath(SqlExpression root, IReadOnlyList<string> path)
        {
            var current = root;
            foreach (var memberName in path)
            {
                var memberInit = current as SqlMemberInitExpression
                                    ??
                                    throw new InvalidOperationException($"Expected a {nameof(SqlMemberInitExpression)} while looking for member '{memberName}'.");
                current = memberInit.Bindings.First(x => x.MemberName == memberName).SqlExpression;
            }
            return current;
        }

        private static SqlExpression ReplaceExpressionAtPath(SqlExpression root, IReadOnlyList<string> path, int depth, SqlExpression replacement)
        {
            if (depth == path.Count)
                return replacement;
            var memberInit = root as SqlMemberInitExpression
                                ??
                                throw new InvalidOperationException($"Expected a {nameof(SqlMemberInitExpression)} while replacing member '{path[depth]}'.");
            var memberAssignments = memberInit.Bindings
                                        .Select(x => new SqlMemberAssignment(
                                                x.MemberName,
                                                x.MemberName == path[depth]
                                                    ? ReplaceExpressionAtPath(x.SqlExpression, path, depth + 1, replacement)
                                                    : x.SqlExpression))
                                        .ToList();
            return new SqlMemberInitExpression(memberAssignments);
        }

        /// <summary>
        ///     The expressions an operation is holding while it runs steps that can wrap this query. A wrap
        ///     re-points all of them (<see cref="Apply"/>), so a step does not have to know what the operation
        ///     around it is holding.
        /// </summary>
        private sealed class InFlight
        {
            private readonly SqlExpression[] items;

            public InFlight(params SqlExpression[] items)
            {
                this.items = items.ToArray();
            }

            public SqlExpression this[int index] => this.items[index];

            public void Set(int index, SqlExpression value)
            {
                this.items[index] = value ?? throw new ArgumentNullException(nameof(value));
            }

            public void Apply(WrapResult wrapResult)
            {
                for (var i = 0; i < this.items.Length; i++)
                    this.items[i] = wrapResult.Rewrite(this.items[i]);
            }
        }

        private bool ShouldSubQueryBeProjectedAsJoin(SqlDerivedTableExpression derivedTable)
        {
            if (derivedTable.NodeType == SqlExpressionType.DataManipulationDerivedTable)
                return false;
            if (derivedTable.SelectColumnCollection?.IsScalar ?? false)
                // if all are scalar columns then cannot be outer apply
                return false;
            else
                // if there are no scalar columns then it must be outer apply
                return true;
        }

        public void ApplyOrderBy(SqlExpression orderByExpression, SortDirection direction)
        {
            if (orderByExpression is null)
                throw new ArgumentNullException(nameof(orderByExpression));
            orderByExpression = this.RepointStale(nameof(ApplyOrderBy), "order by", orderByExpression);

            this.EnterOperation();
            orderByExpression = this.WrapIfRequiredSingle(SqlQueryOperation.OrderBy, orderByExpression);
            var matchedExpression = this.selectList.Where(x => x.ColumnExpression == orderByExpression).FirstOrDefault();
            if (matchedExpression != null)
                orderByExpression = this.SqlFactory.CreateAlias(matchedExpression.Alias);
            this.orderByClause.Add(new OrderByColumn(orderByExpression, direction));
            this.OnAfterApply(SqlQueryOperation.OrderBy);
            this.LeaveOperation(nameof(ApplyOrderBy));
        }

        public void ApplyTop(int top)
        {
            this.EnterOperation();
            this.WrapIfRequired(SqlQueryOperation.Top, null);
            this.Top = top;
            this.OnAfterApply(SqlQueryOperation.Top);
            this.LeaveOperation(nameof(ApplyTop));
        }

        public void ApplyDistinct()
        {
            this.ThrowIfProjectionHasProjectedSubQuery(nameof(SqlQueryOperation.Distinct));
            this.EnterOperation();
            this.WrapIfRequired(SqlQueryOperation.Distinct, null);
            this.IsDistinct = true;
            this.OnAfterApply(SqlQueryOperation.Distinct);
            this.LeaveOperation(nameof(ApplyDistinct));
        }

        public void ApplyPaging(int pageNumber, int pageSize)
        {
            this.EnterOperation();
            if (!this.HasOrderByApplied)
                this.ApplyOrderBy(new SqlLiteralExpression(1), SortDirection.Ascending);
            this.WrapIfRequired(SqlQueryOperation.RowsPerPage, null);
            this.RowOffset = (pageNumber - 1) * pageSize;
            this.RowsPerPage = pageSize;
            this.OnAfterApply(SqlQueryOperation.RowsPerPage);
            this.LeaveOperation(nameof(ApplyPaging));
        }

        public void ApplyRowsPerPage(int rowsPerPage)
        {
            this.EnterOperation();
            this.WrapIfRequired(SqlQueryOperation.RowsPerPage, null);
            this.RowsPerPage = rowsPerPage;
            this.OnAfterApply(SqlQueryOperation.RowsPerPage);
            this.LeaveOperation(nameof(ApplyRowsPerPage));
        }

        public void ApplyRowOffset(int rowOffset)
        {
            this.EnterOperation();
            this.WrapIfRequired(SqlQueryOperation.RowOffset, null);
            this.RowOffset = rowOffset;
            this.OnAfterApply(SqlQueryOperation.RowOffset);
            this.LeaveOperation(nameof(ApplyRowOffset));
        }

        public SqlDataSourceQueryShapeExpression AddJoin(SqlQuerySourceExpression querySource, SqlJoinType joinType)
        {
            return this.AddJoinedSource(SqlQueryOperation.Join, querySource, joinType);
        }

        public bool TryResolveNavigationDataSource(SqlQueryShapeExpression parentQueryShape, string memberName, out SqlExpression assignment)
        {
            return parentQueryShape.TryResolveMember(memberName, out assignment);
        }

        //public SqlExpression GetDataSourceQueryShape(Guid dataSourceAlias)
        //{
        //    var (dataSource, _) = this.GetAliasedDataSourceRequired(dataSourceAlias);
        //    return dataSource.CreateQueryShape();
        //}

        public SqlDataSourceQueryShapeExpression AddNavigationJoin(SqlQueryShapeExpression navigationParent, SqlExpression joinedSource, SqlJoinType joinType, string navigationName)
        {
            if (navigationParent is null)
                throw new ArgumentNullException(nameof(navigationParent));
            if (joinedSource is null)
                throw new ArgumentNullException(nameof(joinedSource));
            if (string.IsNullOrWhiteSpace(navigationName))
                throw new ArgumentException($"Navigation Name cannot be empty.", nameof(navigationName));
            
            if (this.TryResolveNavigationDataSource(navigationParent, navigationName, out _))
                throw new InvalidOperationException($"Navigation join already exists for the given navigation name '{navigationName}'.");

            SqlQuerySourceExpression sqlQuerySource;
            if (joinedSource is SqlTableExpression table)
            {
                sqlQuerySource = table;
            }
            else
            {
                var derivedTable = joinedSource as SqlDerivedTableExpression
                                         ??
                                         throw new InvalidOperationException($"Expected a {nameof(SqlDerivedTableExpression)} but got {joinedSource.GetType().Name}");

                if (joinType != SqlJoinType.CrossApply && joinType != SqlJoinType.OuterApply)
                    sqlQuerySource = derivedTable.ConvertToTableIfPossible();
                else
                    sqlQuerySource = derivedTable;
            }
            var dataSource = this.AddJoinedSource(SqlQueryOperation.NavigationJoin, sqlQuerySource, joinType, navigationParent, navigationName: navigationName, joinName: navigationName);
            return dataSource;
        }

        /// <summary>
        ///     A member of the query shape is a sub-query (a LINQ <c>let</c> keeps one there until a member of it is read).
        ///     When a member of it is read, the sub-query is added to this query as an OUTER APPLY and the member is
        ///     replaced by the shape of that new data source. This is the only place that does it.
        /// </summary>
        /// <param name="shapeOwner">The shape that holds <paramref name="memberName"/>.</param>
        /// <param name="memberName">Name of the member that holds the sub-query.</param>
        /// <param name="subQuery">The sub-query. If this query has to be wrapped to add the join, the sub-query is re-pointed to the new outer data source.</param>
        /// <param name="joinedShape">Shape of the new data source, when the query was changed.</param>
        /// <returns>
        ///     <c>true</c> if the query was changed (the join was added). <c>false</c> if it was not: once a projection is
        ///     applied, a selected sub-query stays a sub-query and cannot become an outer apply.
        /// </returns>
        public bool TryJoinSubQueryMember(SqlQueryShapeExpression shapeOwner, string memberName, SqlDerivedTableExpression subQuery, out SqlDataSourceQueryShapeExpression joinedShape)
        {
            if (shapeOwner is null)
                throw new ArgumentNullException(nameof(shapeOwner));
            if (subQuery is null)
                throw new ArgumentNullException(nameof(subQuery));
            if (this.HasProjectionApplied)
            {
                joinedShape = null;
                return false;
            }
            // the member is being replaced by the joined data source, so the sub-query is taken out of the shape
            shapeOwner.RemoveMember(memberName);
            joinedShape = this.AddNavigationJoin(shapeOwner, subQuery, SqlJoinType.OuterApply, memberName);
            return true;
        }

        // TODO: check if we can move isDefaultEmpty logic inside here as well
        public SqlDataSourceQueryShapeExpression AddDataSourceWithJoinResolution(SqlQuerySourceExpression newQuerySource, bool isDefaultIfEmpty, string tag = null)
            => this.AddDataSourceWithJoinResolutionCore(newQuerySource, isDefaultIfEmpty, tag, inFlight: null);

        private SqlDataSourceQueryShapeExpression AddDataSourceWithJoinResolutionCore(SqlQuerySourceExpression newQuerySource, bool isDefaultIfEmpty, string tag, InFlight inFlight)
        {
            // This method is called through SelectMany converter where SelectMany has received an external query
            // and it is sending that external query to this method.
            SqlJoinType joinType = SqlJoinType.Cross;
            SqlExpression joinCondition = null;
            Guid? newDataSourceAlias = null;
            SqlQueryOperation newOperation = SqlQueryOperation.Join;

            // This method is being called from SelectMany Converter and if this is the case that before SelectMany there
            // was GroupJoin present, then we are removing the separate derived table that was added as a result of GroupJoin
            // from the modelBinding.
            //
            //      from t1 in table1
            //      join t2 in table2 on t1.Id equals t2.Id into g
            //      from t2 in g.DefaultIfEmpty()
            //      select new { t1.Id, t1.Field1, t2.Field2 }
            //

            // TODO: see if we can come up with non-projectable modelBinding so that we don't have to remove this
            //var tableUsedInModelBinding = this.modelBinding.GetBindings().Where(x => x.SqlExpression == newQuerySource).FirstOrDefault();
            //if (tableUsedInModelBinding != null)
            //    this.modelBinding.Remove(tableUsedInModelBinding);

            // if external query is a derived table
            if (newQuerySource is SqlDerivedTableExpression derivedTable)
            {
                // Use the same alias for the new join source and its extracted predicate.
                var tempAlias = Guid.NewGuid();
                var joinableQueryBuilder = new JoinableQueryBuilder(derivedTable, new HashSet<Guid>(this.dataSources.Select(x => x.Alias)), this.SqlFactory, tempAlias);
                if (joinableQueryBuilder.TryBuild(collapseTableOnlySource: true, out var builderResult))
                {
                    newQuerySource = builderResult.JoinSource;
                    joinCondition = builderResult.JoinCondition;
                    newDataSourceAlias = tempAlias;
                    joinType = joinCondition != null ? SqlJoinType.Inner : SqlJoinType.Cross;
                    tag = tag ?? derivedTable.Tag;
                    newOperation = string.IsNullOrWhiteSpace(derivedTable.Tag) ? SqlQueryOperation.Join : SqlQueryOperation.NavigationJoin;
                }
                else
                {
                    if (ExternalDataSourceUsageVisitor.HasExternalDataSourceBeenUsed(derivedTable))
                        joinType = SqlJoinType.CrossApply;
                    if (joinType != SqlJoinType.CrossApply)
                        newQuerySource = derivedTable.ConvertToTableIfPossible();
                }
            }

            if (isDefaultIfEmpty)
            {
                switch (joinType)
                {
                    case SqlJoinType.Inner:
                        joinType = SqlJoinType.Left;
                        break;
                    case SqlJoinType.CrossApply:
                        joinType = SqlJoinType.OuterApply;
                        break;
                }
            }

            // We are passing `newDataSourceAlias` in below method which will be null in normal scenarios,
            // however, in-case if the given `newQuerySource` can be inner joined in this SqlSelectExpression
            // then `newDataSourceAlias` will be set above and will not be null in that case.

            // `joinCondition` will not be null if `newQuerySource` can be added as inner join.
            //var queryShape = this.QueryShape as SqlDataSourceQueryShapeExpression
            //                    ??
            //                    throw new InvalidOperationException($"QueryShape is not a {nameof(SqlDataSourceQueryShapeExpression)}.");
            var dataSource = this.AddJoinedSource(newOperation, newQuerySource, joinType, parentShape: null, navigationName: null, dataSourceAlias: newDataSourceAlias, joinCondition: joinCondition, joinName: tag, inFlight: inFlight);
            return dataSource;
        }

        public void ConvertToRecursiveQuery(SqlDerivedTableExpression anchorDerivedTable, SqlDerivedTableExpression recursiveDerivedTable)
        {
            anchorDerivedTable = this.RepointStale(nameof(ConvertToRecursiveQuery), "anchor query", anchorDerivedTable) as SqlDerivedTableExpression;
            recursiveDerivedTable = this.RepointStale(nameof(ConvertToRecursiveQuery), "recursive query", recursiveDerivedTable) as SqlDerivedTableExpression;
            var cteAlias = Guid.NewGuid();
            var cteReference = new SqlCteReferenceExpression(cteAlias);
            recursiveDerivedTable = SqlExpressionReplacementVisitor.Find(anchorDerivedTable).In(recursiveDerivedTable).ReplaceWith(cteReference) as SqlDerivedTableExpression
                                    ??
                                    throw new InvalidOperationException($"Replacement Visitor didn't convert back to {nameof(SqlDerivedTableExpression)}.");
            var unionItem1 = new UnionItem(anchorDerivedTable, SqlUnionType.UnionAll);  // 1st UnionAll is not really used
            var unionItem2 = new UnionItem(recursiveDerivedTable, SqlUnionType.UnionAll);
            var unionAll = this.SqlFactory.CreateUnionQuery(new[] { unionItem1, unionItem2 });

            this.EnterOperation();
            this.InitializeCteQuery(cteReference, unionAll);
            this.LeaveOperation(nameof(ConvertToRecursiveQuery));
        }

        private void InitializeCteQuery(SqlCteReferenceExpression cteReference, SqlSubQuerySourceExpression querySource)
        {
            this.Initialize();

            var cteDataSource = new CteDataSource(querySource, cteReference.CteAlias);
            this.cteDataSources.Add(cteDataSource);

            var fromSource = new AliasedDataSource(cteReference, Guid.NewGuid());
            AddAliasedDataSource(fromSource);

            this.QueryShape = querySource.CreateQueryShape(fromSource.Alias);
        }

        public void SwitchBindingToLastDataSource()
        {
            this.EnterOperation();
            var lastDataSource = this.dataSources.Last();
            this.QueryShape = this.CreateDataSourceQueryShape(lastDataSource);
            this.LeaveOperation(nameof(SwitchBindingToLastDataSource));
        }

        public void UpdateJoin(Guid joinDataSourceAlias, SqlJoinType joinType, SqlExpression joinCondition, string joinName, bool navigationJoin)
        {
            joinCondition = this.RepointStale(nameof(UpdateJoin), "join condition", joinCondition);
            var (dataSource, indexOfDataSource) = this.GetAliasedDataSourceRequired(joinDataSourceAlias);
            this.dataSources[indexOfDataSource] = new JoinDataSource(joinType, dataSource.QuerySource, joinDataSourceAlias, joinCondition: joinCondition, joinName: joinName, isNavigationJoin: navigationJoin);
            this.AssertValidIfOutermost(nameof(UpdateJoin));
        }

        public void UpdateJoinCondition(Guid joinDataSourceAlias, SqlExpression joinCondition)
        {
            joinCondition = this.RepointStale(nameof(UpdateJoinCondition), "join condition", joinCondition);
            var (dataSource, indexOfDataSource) = this.GetAliasedDataSourceRequired(joinDataSourceAlias);
            if (dataSource is JoinDataSource joinDataSource)
            {
                this.dataSources[indexOfDataSource] = new JoinDataSource(joinDataSource.JoinType, joinDataSource.QuerySource, joinDataSource.Alias, joinCondition: joinCondition, joinName: joinDataSource.JoinName, isNavigationJoin: joinDataSource.IsNavigationJoin);
                this.AssertValidIfOutermost(nameof(UpdateJoinCondition));
            }
            else
                throw new InvalidOperationException($"Join data source with alias {joinDataSourceAlias} is not a join data source.");
        }

        private SqlExpression WrapIfRequiredSingle(SqlQueryOperation newOperation, SqlExpression sqlExpression)
        {
            if (sqlExpression is null)
            {
                this.WrapIfRequired(newOperation, null);
                return null;
            }
            else
            {
                return this.WrapIfRequired(newOperation, new[] { sqlExpression })?.FirstOrDefault()
                       ??
                       throw new InvalidOperationException($"WrapIfRequired didn't return any expression.");
            }
        }

        /// <summary>
        ///     Wraps this query into a sub-query if the given operation cannot be added to it as it is.
        ///     Call this before you convert expressions against the query shape, because a wrap changes the
        ///     aliases. The returned <see cref="WrapResult"/> re-points expressions you already hold.
        /// </summary>
        public WrapResult WrapIfRequired(SqlQueryOperation newOperation)
        {
            this.EnterOperation();
            SqlExpression[] noExpressions = null;
            var wrapResult = this.WrapIfRequiredCore(newOperation, ref noExpressions);
            this.LeaveOperation(nameof(WrapIfRequired));
            return wrapResult;
        }

        private SqlExpression[] WrapIfRequired(SqlQueryOperation newOperation, SqlExpression[] sqlExpressions)
        {
            this.WrapIfRequiredCore(newOperation, ref sqlExpressions);
            return sqlExpressions;
        }

        /// <summary>
        ///     Wraps if required and re-points <paramref name="sqlExpressions"/> right after each wrap.
        ///     When a CTE wrap and a normal wrap both happen, the expressions go through both, in order.
        /// </summary>
        private WrapResult WrapIfRequiredCore(SqlQueryOperation newOperation, ref SqlExpression[] sqlExpressions, InFlight inFlight = null)
        {
            if (sqlExpressions?.Length > 0)
            {
                // below method will check if given expression is a sub-query (SqlDerivedTableExpression)
                // and it is CTE then it modifies the current query and extract the CTE data sources
                // from sub-query and it in this query and make this query as CTE query.
                sqlExpressions = this.WrapQueryIfCteReferencesExist(sqlExpressions, inFlight);
            }

            if (this.IsWrapRequired(newOperation))
            {
                this.ThrowIfProjectionHasProjectedSubQuery(newOperation.ToString());
                this.ThrowIfOrderByWouldBeLeftInDerivedTable(newOperation);
                var wrapResult = this.WrapQuery();

                if (sqlExpressions?.Length > 0)
                    sqlExpressions = wrapResult.RewriteAll(sqlExpressions);
                inFlight?.Apply(wrapResult);

                return wrapResult;
            }

            return WrapResult.NotWrapped;
        }

        /// <summary>
        ///     A child collection (<c>ToList()</c> / <c>ToArray()</c> on a sub-query in a projection) is split off
        ///     from the final query, using the link column and the paging key of that query. An operation that
        ///     wraps the query, or that changes which rows the projection returns, would hide them.
        /// </summary>
        private void ThrowIfProjectionHasProjectedSubQuery(string followedBy)
        {
            var marker = this.selectList.FirstOrDefault(x => x.ColumnExpression is SqlProjectedSubQueryExpression);
            if (marker != null)
            {
                var follow = followedBy is null ? string.Empty : $" It is followed by '{followedBy}'.";
                throw new NotSupportedException(
                    $"A child collection ('{marker.Alias}', selected with ToList()/ToArray()) must be selected in the last Select of the query.{follow} " +
                    "Move that Select to the end, after the Where and Join steps. Only OrderBy, Skip, Take and Paging may follow it.");
            }
        }

        /// <summary>
        ///     Wrapping moves this query into a derived table. SQL Server only accepts an ORDER BY inside a derived table
        ///     together with TOP, OFFSET or FETCH, and without one the order would not reach the outer query anyway.
        ///     The wrap is the engine's own decision (see <see cref="IsWrapRequired"/>), so instead of producing SQL that
        ///     the database rejects later, the consumer is told which operation caused it and how to avoid it.
        /// </summary>
        private void ThrowIfOrderByWouldBeLeftInDerivedTable(SqlQueryOperation causedBy)
        {
            if (!this.HasOrderByApplied || this.HasTopApplied || this.HasRowOffsetApplied || this.HasRowsPerPageApplied)
                return;

            throw new NotSupportedException(
                $"The query has an OrderBy and then '{causedBy}', which makes the query a derived table (a sub-query in FROM). " +
                "SQL Server does not allow an ORDER BY inside a derived table unless it has Take (TOP) or Skip/Paging (OFFSET), " +
                "and the order would not be kept. Move OrderBy to the end of the query, after that step, or add Take/Skip to the query that is ordered.");
        }

        private WrapResult WrapQuery()
        {
            this.ApplyAutoProjectionIfPossible(applyAll: false);

            var currentCteDataSources = this.cteDataSources.ToArray();
            for (var i = 0; i < currentCteDataSources.Length; i++)
                this.cteDataSources.Remove(currentCteDataSources[i]);

            this.AppendSelectListWithColumnsUsedInSubQuery();

            var queryableSelectedInProjection = this.selectList.Where(x => x.ColumnExpression is SqlQueryableExpression).ToArray();

            this.ThrowIfProjectionHasProjectedSubQuery(null);

            foreach (var queryable in queryableSelectedInProjection)
                this.selectList.Remove(queryable);

            var derivedTable = this.SqlFactory.ConvertSelectQueryToDeriveTable(this);

            this.wrapsInOperation++;
            this.Initialize();
            
            var derivedTableDataSource = new AliasedDataSource(derivedTable, Guid.NewGuid());
            AddAliasedDataSource(derivedTableDataSource);
            var wrapResult = this.CaptureWrap();

            this.QueryShape = this.CreateDataSourceQueryShape(derivedTableDataSource);

            if (queryableSelectedInProjection.Length > 0 &&
                    this.QueryShape is SqlQueryShapeExpression queryShape)
            {
                SqlMemberInitExpression memberInit;
                if (queryShape is SqlDataSourceQueryShapeExpression dsQs)
                    memberInit = dsQs.ShapeExpression as SqlMemberInitExpression
                                ??
                                throw new InvalidOperationException($"QueryShape is not a {nameof(SqlMemberInitExpression)}.");
                else if (queryShape is SqlMemberInitExpression mi)
                    memberInit = mi;
                else
                    throw new InvalidOperationException($"QueryShape is not a {nameof(SqlMemberInitExpression)}.");

                foreach (var queryable in queryableSelectedInProjection)
                {
                    var updatedExpression = wrapResult.Rewrite(queryable.ColumnExpression);
                    memberInit.AddMemberAssignment(queryable.Alias, updatedExpression, projectable: true);
                }
            }

            for (var i = 0; i < currentCteDataSources.Length; i++)
                this.cteDataSources.Add(currentCteDataSources[i]);

            return wrapResult;
        }

        private void OnAfterApply(SqlQueryOperation operationApplied)
        {
            // Since navigation is added to the query and the binding remains in the modelBinding,
            // which causes problem in next apply, for example, Navigation is used in Where
            // and then Top is applied, after than Select is applied which will cause the 
            // query to wrap, but it will again find the Navigation in modelBinding so
            // it will NOT add navigation, that's why we are removing the navigation data source from
            // modelBinding if NavigationJoin will cause the wrapping.
            if (this.IsWrapRequired(SqlQueryOperation.NavigationJoin))      // if next navigation join will cause the wrapping
            {
                // TODO: check if we need to remove non-projectable members from QueryShape
            }
        }

        private bool HasJoinApplied => this.dataSources.Where(x => x is JoinDataSource).Any();
        internal bool HasProjectionApplied => this.selectList.Count > 0;
        private bool HasWhereApplied => this.whereClause.Count > 0;
        private bool HasGroupByApplied => this.GroupByClause != null;
        private bool HasHavingApplied => this.havingClause.Count > 0;
        private bool HasOrderByApplied => this.orderByClause.Count > 0;
        private bool HasTopApplied => this.Top.HasValue;
        private bool HasDistinctApplied => this.IsDistinct;
        private bool HasRowOffsetApplied => this.RowOffset.HasValue;
        private bool HasRowsPerPageApplied => this.RowsPerPage.HasValue;

        private bool IsWrapRequired(SqlQueryOperation newOperation)
        {
            var performWrap = false;
            switch (newOperation)
            {
                case SqlQueryOperation.Select:
                    performWrap = this.HasProjectionApplied || this.HasDistinctApplied || this.HasTopApplied || this.HasRowOffsetApplied || this.HasRowsPerPageApplied;
                    break;
                case SqlQueryOperation.Join:
                    performWrap = this.HasProjectionApplied || this.HasWhereApplied || this.HasGroupByApplied || this.HasHavingApplied || this.HasDistinctApplied || this.HasTopApplied || this.HasRowOffsetApplied || this.HasRowsPerPageApplied
                        || this.HasOrderByApplied;
                    break;
                case SqlQueryOperation.NavigationJoin:
                    performWrap = this.HasProjectionApplied || this.HasGroupByApplied || this.HasHavingApplied || this.HasDistinctApplied || this.HasTopApplied || this.HasRowOffsetApplied || this.HasRowsPerPageApplied;
                    break;
                case SqlQueryOperation.Where:
                    performWrap = this.HasProjectionApplied || this.HasDistinctApplied || this.HasTopApplied || this.HasRowOffsetApplied || this.HasRowsPerPageApplied;
                    break;
                case SqlQueryOperation.OrderBy:
                    performWrap = this.HasDistinctApplied || this.HasTopApplied || this.HasRowOffsetApplied || this.HasRowsPerPageApplied;
                    break;
                case SqlQueryOperation.GroupBy:
                    performWrap = this.HasProjectionApplied || this.HasDistinctApplied || this.HasTopApplied || this.HasRowOffsetApplied || this.HasRowsPerPageApplied;
                    break;
                case SqlQueryOperation.Top:
                    // no Distinct check: SQL applies DISTINCT before TOP, so Distinct().Take(3) is already "distinct top (3)"
                    performWrap = this.HasTopApplied || this.HasRowOffsetApplied || this.HasRowsPerPageApplied;
                    break;
                case SqlQueryOperation.Distinct:
                    // SQL applies DISTINCT before TOP / OFFSET / FETCH, so rows already cut by Take / Skip must be
                    // wrapped first: Take(3).Distinct() is "3 rows, then their distinct values", not "distinct top (3)"
                    performWrap = this.HasDistinctApplied || this.HasTopApplied || this.HasRowOffsetApplied || this.HasRowsPerPageApplied;
                    break;
                case SqlQueryOperation.RowOffset:
                    performWrap = this.HasTopApplied || this.HasRowOffsetApplied || this.HasRowsPerPageApplied;
                    break;
                case SqlQueryOperation.RowsPerPage:
                    performWrap = this.HasTopApplied || this.HasRowsPerPageApplied;
                    break;
            }
            return performWrap;
        }

        private void Initialize()
        {
            this.RetireDataSources();
            this.dataSources.Clear();
            this.selectList.Clear();
            this.whereClause.Clear();
            this.havingClause.Clear();
            this.orderByClause.Clear();
            this.GroupByClause = null;
            this.Top = null;
            this.IsDistinct = false;
            this.RowOffset = null;
            this.RowsPerPage = null;
            this.AutoProjection = false;
            // TODO: check if it's ok
            this.QueryShape = null;
        }


        public void UpdateModelBinding(SqlExpression newQueryShape)
        {
            if (newQueryShape is null)
                throw new ArgumentNullException(nameof(newQueryShape));
            newQueryShape = this.RepointStale(nameof(UpdateModelBinding), "query shape", newQueryShape);

            // TODO: check if below will work, because we are NOT using QueryShapeComposer
            //var queryShape = this.QueryShape as SqlQueryShapeExpression
            //                    ??
            //                    throw new InvalidOperationException($"{nameof(SqlSelectExpression)}.{nameof(QueryShape)} is not of type {nameof(SqlQueryShapeExpression)}");
            //queryShape.Reset(newQueryShape);
            this.QueryShape = newQueryShape;
            this.AssertValidIfOutermost(nameof(UpdateModelBinding));
        }




        private SqlDataSourceQueryShapeExpression AddJoinedSource(SqlQueryOperation newOperation, SqlQuerySourceExpression querySource, SqlJoinType joinType, SqlQueryShapeExpression parentShape = null, string navigationName = null, Guid? dataSourceAlias = null, SqlExpression joinCondition = null, string joinName = null, InFlight inFlight = null)
        {
            if (querySource is null)
                throw new ArgumentNullException(nameof(querySource));
            querySource = this.RepointStale(nameof(AddJoinedSource), "join source", querySource) as SqlQuerySourceExpression;
            joinCondition = this.RepointStale(nameof(AddJoinedSource), "join condition", joinCondition);

            // It is important that we pass `NavigationJoin` as the next operation instead of `Join` when `navigationName`
            // is provided. This handles cases where a "Where" clause is applied to the query, followed by a projection
            // that involves navigation.
            // Example:
            //      var q = dbc.Table1.Where(x => x.Field1 == "123").Select(x => new { x.NavProp1().FieldX, x.Field2 });
            // In the above case, if we treat the navigation as a normal join, the Navigation Property in Select
            // would cause the query to wrap unnecessarily. By treating it as a navigation join, the wrapping mechanism
            // ensures that the Join is applied without additional wrapping.

            this.EnterOperation();

            SqlExpression[] expressionsToCheckIfWrappingOccurs;
            if (joinCondition != null)
                expressionsToCheckIfWrappingOccurs = new[] { querySource, joinCondition };
            else
                expressionsToCheckIfWrappingOccurs = new[] { querySource };
            this.WrapIfRequiredCore(newOperation, ref expressionsToCheckIfWrappingOccurs, inFlight);

            // EXTREMELY IMPORTANT:
            //  below we are setting back `querySource` and `joinCondition` from `sqlExpressionsToPass`
            //  this is extremely important, otherwise the provided parameters will NOT be replaced
            //  if wrapping happened

            querySource = expressionsToCheckIfWrappingOccurs[0] as SqlQuerySourceExpression
                                ??
                                throw new InvalidOperationException($"Expected expression type is '{nameof(SqlQuerySourceExpression)}'.");
            joinCondition = expressionsToCheckIfWrappingOccurs.Length > 1 ? expressionsToCheckIfWrappingOccurs[1] : null;

            var aliasedDataSource = new JoinDataSource(joinType, querySource, dataSourceAlias ?? Guid.NewGuid(), joinCondition: joinCondition, joinName: joinName, isNavigationJoin: newOperation == SqlQueryOperation.NavigationJoin);            
            // here we will initialize new QueryModelBinding for the aliased data source and
            // add the data source's columns in it
            this.AddAliasedDataSource(aliasedDataSource);

            var dsQueryShape = this.CreateDataSourceQueryShape(aliasedDataSource);

            if (!string.IsNullOrWhiteSpace(navigationName))
            {
                if (parentShape is null)
                    throw new InvalidOperationException($"Action is NavigationJoin, parentShape is required");
                parentShape.AddMemberAssignment(navigationName, dsQueryShape, projectable: false);
            }

            this.OnAfterApply(newOperation);

            this.LeaveOperation(nameof(AddJoinedSource));
            return dsQueryShape;
        }

        /// <summary>
        ///     Call this right after this query has been wrapped (or turned into a CTE query). It remembers how the
        ///     old query maps to the new outer data source, so the result can re-point expressions later.
        /// </summary>
        private WrapResult CaptureWrap()
        {
            // Right after a wrap there is exactly one data source (plus the CTE sources, which are
            // listed separately). More than that means something else changed the query first.
            if (this.dataSources.Count > 1)
            {
                var cteDataSourceCount = this.cteDataSources.Count();
                if (cteDataSourceCount + 1 != this.dataSources.Count)
                    throw new InvalidOperationException($"{nameof(CaptureWrap)} must be called right after the wrapping is done, currently we are seeing more than 1 data sources which means some other operation has also been performed before calling this method.");
            }

            var ds = this.dataSources.First();
            SqlDerivedTableExpression derivedTable;
            if (ds.QuerySource is SqlDerivedTableExpression dv)
            {
                derivedTable = dv;
            }
            else if (ds.QuerySource is SqlCteReferenceExpression cteRef)
            {
                var cteDataSource = this.cteDataSources.Where(x => x.CteAlias == cteRef.CteAlias).First();

                // TODO: probably need to see other cases where CTE contains a Union maybe
                derivedTable = cteDataSource.CteBody as SqlDerivedTableExpression
                                ??
                                throw new InvalidOperationException($"CTE Data Source body does not contain {nameof(SqlDerivedTableExpression)}.");
            }
            else
                throw new InvalidOperationException($"Data source is neither a derived table nor CTE reference.");

            var derivedTableProjections = derivedTable.SelectColumnCollection.SelectColumns.Where(x => !(x.ColumnExpression is SqlQueryableExpression)).ToArray();
            // Since SqlDerivedTableExpression has this condition that it's SelectList cannot be null / empty, therefore,
            // we are guaranteed that we will have at least 1 column in the derivedTable.
            // This query has been wrapped, so the actual query has been moved inside as derived table,
            // so the select list expression should have same expressions as the expressions that will be re-pointed.
            var wrapResult = new WrapResult(derivedTableProjections, ds);
            this.wrapHistory.Add(wrapResult);
            return wrapResult;
        }

        private SqlDataSourceQueryShapeExpression CreateDataSourceQueryShape(AliasedDataSource aliasedDataSource)
        {
            if (aliasedDataSource is null)
                throw new ArgumentNullException(nameof(aliasedDataSource));
            if (aliasedDataSource.QuerySource is SqlCteReferenceExpression cteRef)
            {
                var cteDataSource = this.cteDataSources.Where(x => x.CteAlias == cteRef.CteAlias).FirstOrDefault()
                                    ??
                                    throw new InvalidOperationException($"CTE Data Source with alias {cteRef.CteAlias} not found.");
                return cteDataSource.CteBody.CreateQueryShape(aliasedDataSource.Alias);
            }
            else
                return aliasedDataSource.QuerySource.CreateQueryShape(aliasedDataSource.Alias);
        }

        
        private (AliasedDataSource DataSource, int Index) GetAliasedDataSourceRequired(Guid dataSourceAlias)
        {
            var indexOfDataSource = this.dataSources.FindIndex(x => x.Alias == dataSourceAlias);
            if (indexOfDataSource < 0)
                throw new ArgumentException($"Data Source with alias {dataSourceAlias} not found.", nameof(dataSourceAlias));
            return (this.dataSources[indexOfDataSource], indexOfDataSource);
        }

        private void AddAliasedDataSource(AliasedDataSource aliasedDataSource)
        {
            // add newly created aliased data source in our data source collection
            this.dataSources.Add(aliasedDataSource);
        }

        private bool ApplyAutoProjectionIfPossible(bool applyAll)
        {
            if (this.selectList.Count > 0)
                return false;
            this.ApplyProjectionFromQueryShape(this.GroupByClause ?? this.QueryShape, applyAll: applyAll);
            this.AutoProjection = true;
            return true;
        }

        private void ApplyProjectionFromQueryShape(SqlExpression queryShape, bool applyAll)
        {
            if (this.selectList.Count != 0)
                throw new InvalidOperationException($"Projection has already been applied");
            var selectList = ExtensionMethods.ConvertQueryShapeToSelectList(queryShape, applyAll);
            // after this we must NOT have any SqlMemberInitExpression and SqlDataSourceQueryShapeExpression
            // within select expression
            this.selectList.AddRange(selectList);
            this.OnAfterApply(SqlQueryOperation.Select);
        }

        //public IReadOnlyList<SelectColumn> GetProjection()
        //{
        //    if (this.HasProjectionApplied || this.GroupByClause == null)
        //        return ExtensionMethods.ConvertQueryShapeToSelectList(this.QueryShape, applyAll: false);
        //    else
        //    {
        //        return ExtensionMethods.ConvertQueryShapeToSelectList(this.GroupByClause, applyAll: false);
        //    }
        //}


        private void AppendSelectListWithColumnsUsedInSubQuery()
        {
            // Step 1: Skip if no projection exists
            if (this.selectList.Count == 0)
                return;

            // Step 2: Identify our own data source aliases
            var myDataSourceAliases = new HashSet<Guid>(this.dataSources.Select(x => x.Alias));

            // Step 3: Collect already projected data source columns
            var alreadyProjectedColumns = new HashSet<SqlDataSourceColumnExpression>(
                this.selectList
                    .Select(x => x.ColumnExpression)
                    .OfType<SqlDataSourceColumnExpression>()
            );

            // Step 4: Track our own data source's columns used in sub-queries
            var newEntries = new HashSet<SqlDataSourceColumnExpression>();
            foreach (var selectItem in this.selectList)
            {
                if (selectItem.ColumnExpression is SqlQueryableExpression subQuery)
                {
                    var usedColumns = DataSourceColumnUsageExtractor
                        .FindDataSources(myDataSourceAliases)
                        .In(subQuery)
                        .ExtractDataSourceColumnExpressions();

                    foreach (var column in usedColumns)
                    {
                        if (!alreadyProjectedColumns.Contains(column))
                            newEntries.Add(column);
                    }
                }
            }

            // Step 5: Append missing columns to select list
            int colIndex = 1;
            foreach (var col in newEntries)
            {
                string alias = $"SubQueryCol{colIndex++}";
                var selectItem = new SelectColumn(col, alias, scalarColumn: false, helperColumn: true);
                this.selectList.Add(selectItem);
            }
        }

        private SqlExpression[] WrapQueryIfCteReferencesExist(SqlExpression[] sqlExpressions, InFlight inFlight)
        {
            if (sqlExpressions is null)
                throw new ArgumentNullException(nameof(sqlExpressions));

            var localDataSources = this.dataSources.Select(x => x.Alias).ToArray();
            // we are passing local data sources because CteDataSourceExtractor not only extracts the CTE data sources
            // from `sqlExpression` but also will find the given local data sources in the `sqlExpression` so that
            // we know that local data sources were referenced in `sqlExpression`

            // after below visit sqlExpression may modify because CteDataSourceExtractor will remove the CTE
            // from sqlExpression while extracting them in CteDataSources list
            List<SqlAliasedCteSourceExpression> extractedCteDataSources = new List<SqlAliasedCteSourceExpression>();
            HashSet<Guid> outerDataSourceUsed = new HashSet<Guid>();
            for (var i = 0; i < sqlExpressions.Length; i++)
            {
                var cteDataSourceExtractor = new CteReferenceAnalyzer(localDataSources);
                sqlExpressions[i] = cteDataSourceExtractor.Visit(sqlExpressions[i]);
                extractedCteDataSources.AddRange(cteDataSourceExtractor.CteDataSources);
                foreach (var outerDataSource in cteDataSourceExtractor.OuterDataSourcesUsed)
                    outerDataSourceUsed.Add(outerDataSource);
            }

            // if we find CTE data sources in `sqlExpression` it means it contains recursive CTE,
            // as we have already removed them from `sqlExpression` and extracted them, if below
            // condition is true then we'll proceed further to add them in this SqlSelectExpression
            if (extractedCteDataSources.Count > 0)
            {
                // IMPORTANT: we have extracted the external CTE data sources and we'll add them in 
                // this SqlSelectExpression but we don't have to mark this instance as CTE because
                // it will become CTE automatically once external CTE data sources are added,
                // however, we need to move the data sources of this SqlSelectExpression to it's local
                // CTE data source if one of local non-cte data sources were used in external CTE data source

                var localNonCteDataSources = this.dataSources.Where(x => !(x.QuerySource is SqlCteReferenceExpression));
                var anyLocalNonCteDataSourceReferenceIsGivenSqlExpression = localNonCteDataSources.Any(localCteDataSource => outerDataSourceUsed.Contains(localCteDataSource.Alias));
                if (anyLocalNonCteDataSourceReferenceIsGivenSqlExpression)
                {
                    // First we need to convert the whole query into CTE and while converting
                    // make sure we apply all the projections when converting below to derived table.

                    // As we found that local non-cte data source was used in the `sqlExpression` so we need to
                    // move current SqlSelectExpression to CTE
                    this.ApplyAutoProjectionIfPossible(applyAll: true);
                    var thisQueryToDeriveTable = this.SqlFactory.ConvertSelectQueryToDeriveTable(this);

                    var fromSource = new SqlCteReferenceExpression(Guid.NewGuid());

                    this.wrapsInOperation++;
                    this.InitializeCteQuery(fromSource, thisQueryToDeriveTable);
                    var cteWrapResult = this.CaptureWrap();
                    inFlight?.Apply(cteWrapResult);

                    // it means local non-cte data source was used in the `sqlExpression`
                    sqlExpressions = cteWrapResult.RewriteAll(sqlExpressions);
                    for (var i = 0; i < extractedCteDataSources.Count; i++)
                    {
                        // IMPORTANT: below we are passing the extractedCteDataSources[i] instead of extractedCteDataSources[i].CteBody
                        // this is because the replacement system checks if it's inside a CTE data source that's when it puts adds the
                        // cross join otherwise not.
                        var sqlAliasedCteDataSource = cteWrapResult.Rewrite(extractedCteDataSources[i] /*do NOT pass .CteBody*/) as SqlAliasedCteSourceExpression
                                                    ??
                                                    throw new InvalidOperationException($"Expected expression type is '{nameof(SqlAliasedCteSourceExpression)}'.");
                        var querySourceUpdated = sqlAliasedCteDataSource.CteBody;
                        if (querySourceUpdated != extractedCteDataSources[i].CteBody)
                        {
                            extractedCteDataSources[i] = new SqlAliasedCteSourceExpression(querySourceUpdated, extractedCteDataSources[i].CteAlias);
                        }
                    }

                    var outerAlias = this.dataSources.Single(x => x.QuerySource == fromSource).Alias;
                    sqlExpressions = this.LinkRecursiveCtesToTheOuterRow(extractedCteDataSources, sqlExpressions, outerAlias);
                }

                this.cteDataSources.AddRange(extractedCteDataSources.Select(x => new CteDataSource(x.CteBody, x.CteAlias)));
            }

            return sqlExpressions;
        }

        /// <summary>
        ///     Prefix of the hidden columns that carry the outer row's values through a recursive CTE.
        /// </summary>
        internal const string OuterKeyColumnPrefix = "OuterKey";

        /// <summary>
        ///     <para>
        ///         A recursive sub-query whose anchor reads the outer row (<c>e =&gt; ...Where(x =&gt; x.DepartmentId ==
        ///         e.DepartmentId).RecursiveUnion(...)</c>) is one chain per outer row. A CTE cannot read the outer row,
        ///         so the outer query was moved into a CTE of its own that the anchor cross joins: the CTE now holds the
        ///         chains of <b>all</b> outer rows together.
        ///     </para>
        ///     <para>
        ///         To tell them apart, every outer column the anchor reads is selected again as a hidden
        ///         <c>OuterKey</c> column, each recursive member passes it on unchanged, and every read of the CTE
        ///         in <paramref name="sqlExpressions"/> keeps only the rows whose <c>OuterKey</c> values are the
        ///         current outer row's. Outer rows with the same values share a chain, which is right, because the
        ///         anchor only depends on those values.
        ///     </para>
        /// </summary>
        private SqlExpression[] LinkRecursiveCtesToTheOuterRow(List<SqlAliasedCteSourceExpression> ctes, SqlExpression[] sqlExpressions, Guid outerAlias)
        {
            var outerColumnsByCte = new Dictionary<Guid, SqlDataSourceColumnExpression[]>();
            var outerAliasSet = new HashSet<Guid> { outerAlias };
            for (var i = 0; i < ctes.Count; i++)
            {
                if (!(ctes[i].CteBody is SqlUnionQueryExpression union) || union.Unions.Count < 2)
                    continue;

                // checked before the anchor: a member that reads the outer row is refused even when the anchor does
                // not, because then nothing links the CTE to the outer row and every outer row reads all the chains
                for (var u = 1; u < union.Unions.Count; u++)
                {
                    if (DataSourceColumnUsageExtractor.FindDataSources(outerAliasSet).In(union.Unions[u].DerivedTable).ExtractDataSourceColumnExpressions().Count > 0)
                        throw new NotSupportedException("A recursive member that reads the outer row is not supported. Only the anchor (the query before RecursiveUnion) may read the outer row.");
                }

                var anchor = union.Unions[0].DerivedTable;
                var outerColumns = DataSourceColumnUsageExtractor.FindDataSources(outerAliasSet).In(anchor)
                                        .ExtractDataSourceColumnExpressions().Distinct().ToArray();
                if (outerColumns.Length == 0)
                    continue;

                var unionItems = new List<UnionItem> { new UnionItem(AddOuterKeyColumns(anchor, k => outerColumns[k], outerColumns.Length), union.Unions[0].UnionType) };
                for (var u = 1; u < union.Unions.Count; u++)
                {
                    var member = union.Unions[u].DerivedTable;
                    // the previous rows: the FROM or a join of the recursive member, whichever reads the CTE itself
                    var cteAlias = ctes[i].CteAlias;
                    var previous = new SqlAliasedDataSourceExpression[] { member.FromSource }.Concat(member.Joins)
                                    .FirstOrDefault(x => x.QuerySource is SqlCteReferenceExpression reference && reference.CteAlias == cteAlias)
                                    ?? throw new NotSupportedException("A recursive sub-query that reads the outer row needs a recursive member that reads the previous rows directly, in its FROM or in a join, e.g. 'previous => previous.Select(...)' or 'previous => employees.InnerJoin(previous, ...)'.");
                    unionItems.Add(new UnionItem(AddOuterKeyColumns(member, k => new SqlDataSourceColumnExpression(previous.Alias, OuterKeyColumnPrefix + (k + 1)), outerColumns.Length), union.Unions[u].UnionType));
                }

                ctes[i] = new SqlAliasedCteSourceExpression(union.Update(unionItems), ctes[i].CteAlias);
                outerColumnsByCte.Add(ctes[i].CteAlias, outerColumns);
            }

            if (outerColumnsByCte.Count == 0)
                return sqlExpressions;

            var linker = new RecursiveCteReadLinker(outerColumnsByCte, this.SqlFactory);
            for (var i = 0; i < sqlExpressions.Length; i++)
                sqlExpressions[i] = linker.Visit(sqlExpressions[i]);
            return sqlExpressions;
        }

        private static SqlDerivedTableExpression AddOuterKeyColumns(SqlDerivedTableExpression query, Func<int, SqlExpression> valueOf, int count)
        {
            var columns = query.SelectColumnCollection.SelectColumns.ToList();
            for (var k = 0; k < count; k++)
                columns.Add(new SelectColumn(valueOf(k), OuterKeyColumnPrefix + (k + 1), scalarColumn: false, helperColumn: true));
            return query.Update(query.CteDataSources, query.FromSource, query.Joins, query.WhereClause, query.GroupByClause,
                                query.HavingClause, query.OrderByClause, new SqlSelectListExpression(columns));
        }

        /// <summary>
        ///     Adds <c>cte.OuterKeyN = outerColumnN</c> to every query that reads one of the linked CTEs.
        /// </summary>
        private sealed class RecursiveCteReadLinker : SqlExpressionVisitor
        {
            private readonly IReadOnlyDictionary<Guid, SqlDataSourceColumnExpression[]> outerColumnsByCte;
            private readonly ISqlExpressionFactory sqlFactory;

            public RecursiveCteReadLinker(IReadOnlyDictionary<Guid, SqlDataSourceColumnExpression[]> outerColumnsByCte, ISqlExpressionFactory sqlFactory)
            {
                this.outerColumnsByCte = outerColumnsByCte;
                this.sqlFactory = sqlFactory;
            }

            protected internal override SqlExpression VisitSqlDerivedTable(SqlDerivedTableExpression node)
            {
                var visited = base.VisitSqlDerivedTable(node);
                if (!(visited is SqlDerivedTableExpression query))
                    return visited;

                foreach (var join in query.Joins)
                {
                    if (join.QuerySource is SqlCteReferenceExpression joined && this.outerColumnsByCte.ContainsKey(joined.CteAlias))
                        throw new NotSupportedException("A recursive sub-query that reads the outer row cannot be joined directly; read it through a sub-query, e.g. with Any, Count or a Select.");
                }

                if (!(query.FromSource.QuerySource is SqlCteReferenceExpression reference) ||
                    !this.outerColumnsByCte.TryGetValue(reference.CteAlias, out var outerColumns))
                    return query;

                var conditions = query.WhereClause?.FilterConditions.ToList() ?? new List<FilterCondition>();
                for (var k = 0; k < outerColumns.Length; k++)
                {
                    var carried = new SqlDataSourceColumnExpression(query.FromSource.Alias, OuterKeyColumnPrefix + (k + 1));
                    conditions.Add(new FilterCondition(this.sqlFactory.CreateBinary(carried, outerColumns[k], SqlExpressionType.Equal), useOrOperator: false));
                }
                var whereClause = query.WhereClause?.Update(conditions) ?? new SqlFilterClauseExpression(conditions, SqlExpressionType.WhereClause);
                return query.Update(query.CteDataSources, query.FromSource, query.Joins, whereClause, query.GroupByClause,
                                    query.HavingClause, query.OrderByClause, query.SelectColumnCollection);
            }
        }

        private class CteReferenceAnalyzer : SqlExpressionVisitor
        {
            private readonly List<SqlAliasedCteSourceExpression> cteDataSources = new List<SqlAliasedCteSourceExpression>();
            private readonly HashSet<Guid> outerQueryDataSources;
            private readonly HashSet<Guid> outerDataSourcesUsed = new HashSet<Guid>();
            private readonly Stack<bool> cteDataSourceVisiting = new Stack<bool>();

            public IReadOnlyCollection<SqlAliasedCteSourceExpression> CteDataSources => this.cteDataSources;
            public IReadOnlyCollection<Guid> OuterDataSourcesUsed => this.outerDataSourcesUsed;

            public CteReferenceAnalyzer(Guid[] outerQueryDataSources)
            {
                this.outerQueryDataSources = new HashSet<Guid>(outerQueryDataSources) ?? throw new ArgumentNullException(nameof(outerQueryDataSources));
            }

            public override SqlExpression Visit(SqlExpression node)
            {
                return base.Visit(node);
            }

            protected internal override SqlExpression VisitSqlDataSourceColumn(SqlDataSourceColumnExpression node)
            {
                if (this.cteDataSourceVisiting.Count > 0 && this.cteDataSourceVisiting.Peek())
                {
                    if (this.outerQueryDataSources.Contains(node.DataSourceAlias))
                        this.outerDataSourcesUsed.Add(node.DataSourceAlias);
                }
                return base.VisitSqlDataSourceColumn(node);
            }

            protected internal override SqlExpression VisitSqlDerivedTable(SqlDerivedTableExpression node)
            {
                var visitedNode = base.VisitSqlDerivedTable(node);
                if (node.IsCte)
                {
                    this.cteDataSources.AddRange(node.CteDataSources);
                    visitedNode = node.Update(null, node.FromSource, node.Joins, node.WhereClause, node.GroupByClause, node.HavingClause, node.OrderByClause, node.SelectColumnCollection);
                }
                return visitedNode;
            }

            protected internal override SqlExpression VisitSqlAliasedCteSource(SqlAliasedCteSourceExpression node)
            {
                this.cteDataSourceVisiting.Push(true);
                var visitedNode = base.VisitSqlAliasedCteSource(node);
                this.cteDataSourceVisiting.Pop();
                return visitedNode;
            }
        }

        // This class is only intended to be used on the SqlSelectExpression's constructor
        // when we receive the Sql Sub-Queries / Tables to create the SqlSelectExpression.
        // It adds the given sub-query as join in the given `selectQuery` while in normal
        // cases we don't add the data source as joined because it usually has already
        // been added
        private class QueryShapeComposer
        {
            private readonly SqlSelectExpression selectQuery;

            public QueryShapeComposer(SqlSelectExpression selectQuery)
            {
                this.selectQuery = selectQuery;
            }

            public SqlQueryShapeExpression ComposeQueryShape(SqlExpression sqlExpression)
            {
                if (sqlExpression is SqlMemberInitExpression queryShape)
                {
                    return this.ComposeQueryShapeByMemberInit(queryShape);
                }
                else if (sqlExpression is SqlQuerySourceExpression querySource)
                {
                    return this.ComposeQueryShapeByQuerySource(querySource);
                }
                else
                {
                    throw new InvalidOperationException($"Cannot compose query shape for '{sqlExpression.GetType().Name}' expression.");
                }
            }

            private SqlMemberInitExpression ComposeQueryShapeByMemberInit(SqlMemberInitExpression queryShape)
            {
                if (queryShape is null)
                    throw new ArgumentNullException(nameof(queryShape));
                var expandedBindings = new List<SqlMemberAssignment>();
                foreach (var binding in queryShape.Bindings)
                {
                    SqlExpression memberValue = this.ComposeQueryShape(binding.SqlExpression);
                    var memberAssignment = new SqlMemberAssignment(binding.MemberName, memberValue);
                    expandedBindings.Add(memberAssignment);
                }
                return new SqlMemberInitExpression(expandedBindings);
            }

            private SqlDataSourceQueryShapeExpression ComposeQueryShapeByQuerySource(SqlQuerySourceExpression dataSource)
            {
                if (dataSource is null)
                    throw new ArgumentNullException(nameof(dataSource));

                if (dataSource is SqlDerivedTableExpression derivedTable)
                {
                    derivedTable = this.ExtractCteSourcesFromDerivedTableIfAvailable(derivedTable);
                    dataSource = derivedTable.ConvertToTableIfPossible();
                }

                var dataSourceAlias = Guid.NewGuid();
                AliasedDataSource aliasedDataSource;
                var firstEntry = this.selectQuery.dataSources.Count == 0;
                if (firstEntry)
                    aliasedDataSource = new AliasedDataSource(dataSource, dataSourceAlias);
                else
                    aliasedDataSource = new JoinDataSource(SqlJoinType.Cross, dataSource, dataSourceAlias, joinCondition: null, joinName: null, isNavigationJoin: false);
                this.selectQuery.AddAliasedDataSource(aliasedDataSource);
                return this.selectQuery.CreateDataSourceQueryShape(aliasedDataSource);
            }

            private SqlDerivedTableExpression ExtractCteSourcesFromDerivedTableIfAvailable(SqlDerivedTableExpression derivedTableSource)
            {
                if (derivedTableSource is null)
                    throw new ArgumentNullException(nameof(derivedTableSource));
                if (derivedTableSource.CteDataSources.Count > 0)
                {
                    var cteDsList = derivedTableSource.CteDataSources;
                    foreach (var cteDs in cteDsList)
                    {
                        this.selectQuery.cteDataSources.Add(new CteDataSource(cteDs.CteBody, cteDs.CteAlias));
                    }
                    var d = derivedTableSource;
                    derivedTableSource = derivedTableSource.Update(null, d.FromSource, d.Joins, d.WhereClause, d.GroupByClause, d.HavingClause, d.OrderByClause, d.SelectColumnCollection);
                }
                return derivedTableSource;
            }
        }
    }
}
