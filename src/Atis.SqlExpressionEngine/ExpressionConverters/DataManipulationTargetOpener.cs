using Atis.SqlExpressionEngine.Abstractions;
using Atis.SqlExpressionEngine.Internal;
using Atis.SqlExpressionEngine.SqlExpressions;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Atis.SqlExpressionEngine.ExpressionConverters
{
    /// <summary>
    ///     <para>
    ///         An update or delete can only change a real table. When the table to change is reached through a join
    ///         and that join's source is a derived table that only adds a filter to one table
    ///         (<c>(select ... from T where f) as x</c>), this opens it up again: the join goes straight to <c>T</c>
    ///         and the filter moves into the join condition. The rows that take part are exactly the same.
    ///     </para>
    ///     <para>
    ///         Anything that is not a plain filtered table (grouping, a projection of its own, other joins, ordering,
    ///         <c>TOP</c> and so on) is left alone, and the update or delete then refuses it as before.
    ///     </para>
    /// </summary>
    internal static class DataManipulationTargetOpener
    {
        public static SqlDerivedTableExpression Open(SqlDerivedTableExpression dmTable, Guid targetAlias, ISqlExpressionFactory sqlFactory)
        {
            var joins = dmTable.Joins;
            var targetIndex = -1;
            for (var i = 0; i < joins.Count; i++)
            {
                if (joins[i].Alias == targetAlias)
                {
                    targetIndex = i;
                    break;
                }
            }
            if (targetIndex < 0)
                return dmTable;

            var join = joins[targetIndex];
            if (!(join.QuerySource is SqlDerivedTableExpression inner) || !IsPlainFilteredTable(inner))
                return dmTable;

            // the filter was written against the inner table's alias; in the join it is the join's alias
            var aliasMap = new Dictionary<Guid, Guid> { { inner.FromSource.Alias, join.Alias } };
            var condition = join.JoinCondition;
            foreach (var filter in inner.WhereClause.FilterConditions)
            {
                var predicate = ReplaceDataSourceAliasVisitor.FindAndReplace(aliasMap, filter.Predicate);
                condition = condition == null ? predicate : sqlFactory.CreateBinary(condition, predicate, SqlExpressionType.AndAlso);
            }

            var openedJoin = new SqlAliasedJoinSourceExpression(join.JoinType, inner.FromSource.QuerySource, join.Alias, condition, join.JoinName, join.IsNavigationJoin);
            var newJoins = joins.ToList();
            newJoins[targetIndex] = openedJoin;
            return dmTable.Update(dmTable.CteDataSources, dmTable.FromSource, newJoins, dmTable.WhereClause, dmTable.GroupByClause, dmTable.HavingClause, dmTable.OrderByClause, dmTable.SelectColumnCollection);
        }

        private static bool IsPlainFilteredTable(SqlDerivedTableExpression inner)
        {
            return inner.AutoProjection &&
                   inner.FromSource.QuerySource is SqlTableExpression &&
                   inner.Joins.Count == 0 &&
                   inner.CteDataSources.Count == 0 &&
                   inner.GroupByClause.Count == 0 &&
                   !(inner.HavingClause?.FilterConditions.Count > 0) &&
                   !(inner.OrderByClause?.OrderByColumns.Count > 0) &&
                   inner.Top == null && !inner.IsDistinct && inner.RowOffset == null && inner.RowsPerPage == null &&
                   inner.WhereClause != null &&
                   inner.WhereClause.FilterConditions.Count > 0 &&
                   inner.WhereClause.FilterConditions.All(x => !x.UseOrOperator);
        }
    }
}
