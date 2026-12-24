using Atis.SqlExpressionEngine.SqlExpressions;
using System;

namespace Atis.SqlExpressionEngine.Visitors
{
    public class SqlExpressionHashGenerator : SqlExpressionVisitor
    {
        private HashCode hashCode;

        /// <inheritdoc />
        public override SqlExpression Visit(SqlExpression node)
        {
            if (node is null)
                this.hashCode.Add(0);
            else
                this.hashCode.Add(node.NodeType);
            return base.Visit(node);
        }

        public static int GenerateHash(SqlExpression sqlExpression)
        {
            if (sqlExpression is null)
                throw new ArgumentNullException(nameof(sqlExpression));
            var hashGenerator = new SqlExpressionHashGenerator();
            return hashGenerator.Generate(sqlExpression);
        }

        public int Generate(SqlExpression expression)
        {
            this.hashCode = new HashCode();
            Visit(expression);
            return hashCode.ToHashCode();
        }

        // The hash decides whether two expressions of one tree are the same expression (SubQueryProjectionReplacementVisitor
        // re-points an expression to a projected column whose hash matches). So a literal or a parameter must hash by
        // what it stands for: two values that only share a hash code (null, 0 and false; 1 and true) or two different
        // variables of the same type must not match, or a predicate would read another projected column.

        protected internal override SqlExpression VisitSqlLiteral(SqlLiteralExpression sqlLiteralExpression)
        {
            this.AddValue(sqlLiteralExpression.LiteralValue);
            return base.VisitSqlLiteral(sqlLiteralExpression);
        }

        protected internal override SqlExpression VisitSqlParameter(SqlParameterExpression sqlParameterExpression)
        {
            // The same variable read twice has the same identity (and so the same value); a different variable has
            // another identity even when its value is equal.
            this.hashCode.Add(sqlParameterExpression.Identity);
            this.hashCode.Add(sqlParameterExpression.ValueType);
            this.AddValue(sqlParameterExpression.Value);
            return base.VisitSqlParameter(sqlParameterExpression);
        }

        private void AddValue(object value)
        {
            this.hashCode.Add(value is null);
            if (value is null)
                return;
            this.hashCode.Add(value.GetType());
            // a list (IN values) hashes by its instance: two equal lists do not match, which only means no re-pointing
            this.hashCode.Add(value);
        }

        protected internal override SqlExpression VisitSqlFunction(SqlFunctionExpression node)
        {
            foreach (var component in node.GetHashComponents()) this.hashCode.Add(component);
            return base.VisitSqlFunction(node);
        }

        protected internal override SqlExpression VisitSqlAlias(SqlAliasExpression node)
        {
            this.hashCode.Add(node.ColumnAlias);
            return base.VisitSqlAlias(node);
        }

        protected internal override SqlExpression VisitSqlDelete(SqlDeleteExpression node)
        {
            this.hashCode.Add(node.DataSourceAlias);
            return base.VisitSqlDelete(node);
        }

        protected internal override SqlExpression VisitSqlStandaloneSelect(SqlStandaloneSelectExpression node)
        {
            return base.VisitSqlStandaloneSelect(node);
        }

        protected internal override SqlExpression VisitSqlAliasedCteSource(SqlAliasedCteSourceExpression node)
        {
            this.hashCode.Add(node.CteAlias);
            return base.VisitSqlAliasedCteSource(node);
        }

        protected internal override SqlExpression VisitSqlAliasedFromSource(SqlAliasedFromSourceExpression node)
        {
            this.hashCode.Add(node.Alias);
            return base.VisitSqlAliasedFromSource(node);
        }

        protected internal override SqlExpression VisitSqlAliasedJoinSource(SqlAliasedJoinSourceExpression node)
        {
            this.hashCode.Add(node.Alias);
            this.hashCode.Add(node.JoinName);
            this.hashCode.Add(node.JoinType);
            this.hashCode.Add(node.IsNavigationJoin);
            return base.VisitSqlAliasedJoinSource(node);
        }

        protected internal override SqlExpression VisitSqlCast(SqlCastExpression node)
        {
            this.hashCode.Add(node.SqlDataType);
            return base.VisitSqlCast(node);
        }

        protected internal override SqlExpression VisitSqlDataSourceColumn(SqlDataSourceColumnExpression node)
        {
            this.hashCode.Add(node.DataSourceAlias);
            this.hashCode.Add(node.ColumnName);
            return base.VisitSqlDataSourceColumn(node);
        }

        protected internal override SqlExpression VisitSqlDateAdd(SqlDateAddExpression node)
        {
            this.hashCode.Add(node.DatePart);
            return base.VisitSqlDateAdd(node);
        }

        protected internal override SqlExpression VisitSqlDatePart(SqlDatePartExpression node)
        {
            this.hashCode.Add(node.DatePart);
            return base.VisitSqlDatePart(node);
        }

        protected internal override SqlExpression VisitSqlDateSubtract(SqlDateSubtractExpression node)
        {
            this.hashCode.Add(node.DatePart);
            return base.VisitSqlDateSubtract(node);
        }

        protected internal override SqlExpression VisitSqlDerivedTable(SqlDerivedTableExpression node)
        {
            this.hashCode.Add(node.AutoProjection);
            this.hashCode.Add(node.IsCte);
            this.hashCode.Add(node.IsDistinct);
            this.hashCode.Add(node.RowOffset);
            this.hashCode.Add(node.RowsPerPage);
            this.hashCode.Add(node.Tag);
            this.hashCode.Add(node.Top);
            return base.VisitSqlDerivedTable(node);
        }

        protected internal override SqlExpression VisitSqlSelectList(SqlSelectListExpression node)
        {
            foreach (var selectItem in node.SelectColumns)
            {
                this.hashCode.Add(selectItem.Alias);
                this.hashCode.Add(selectItem.ScalarColumn);
                this.hashCode.Add(selectItem.HelperColumn);
            }
            return base.VisitSqlSelectList(node);
        }

        protected internal override SqlExpression VisitSqlStringFunction(SqlStringFunctionExpression node)
        {
            this.hashCode.Add(node.StringFunction);
            return base.VisitSqlStringFunction(node);
        }

        protected internal override SqlExpression VisitSqlTable(SqlTableExpression node)
        {
            this.hashCode.Add(node.SqlTable);
            foreach (var column in node.TableColumns)
            {
                this.hashCode.Add(column.DatabaseColumnName);
                this.hashCode.Add(column.ModelPropertyName);
            }
            return base.VisitSqlTable(node);
        }

        protected internal override SqlExpression VisitSqlUpdate(SqlUpdateExpression node)
        {
            foreach (var column in node.Columns)
            {
                this.hashCode.Add(column);
            }
            this.hashCode.Add(node.DataSource);
            return base.VisitSqlUpdate(node);
        }

        protected internal override SqlExpression VisitSqlInsert(SqlInsertExpression node)
        {
            // Neither the table nor the column list is a child expression, so visiting alone would let
            // two inserts that differ only in destination or column list hash the same.
            this.hashCode.Add(node.Table);
            foreach (var column in node.Columns)
            {
                this.hashCode.Add(column);
            }
            foreach (var output in node.Outputs)
            {
                this.hashCode.Add(output.Alias);
            }
            return base.VisitSqlInsert(node);
        }

        protected internal override SqlExpression VisitSqlFragment(SqlFragmentExpression node)
        {
            this.hashCode.Add(node.Fragment);
            return base.VisitSqlFragment(node);
        }

        protected internal override SqlExpression VisitDataSourceQueryShape(SqlDataSourceQueryShapeExpression node)
        {
            this.hashCode.Add(node.DataSourceAlias);
            return base.VisitDataSourceQueryShape(node);
        }
    }
}
