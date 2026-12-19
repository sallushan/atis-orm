using System.Linq.Expressions;
using Atis.SqlExpressionEngine.ExpressionExtensions;
using Atis.SqlExpressionEngine.SqlExpressions;

namespace Atis.SqlExpressionEngine.Tests;

public class LinqToSqlDeleteConversionTests
{
    private static readonly EntityMetadata AssetMapping = new(
        typeof(Asset),
        new SqlTable("assets", schema: "inventory", database: null, server: null),
        [new TableColumn("serial_number", nameof(Asset.SerialNumber))],
        new Dictionary<string, NavigationInfo>(),
        new Dictionary<string, LambdaExpression>());

    [Fact]
    public void Convert_Delete_BindsMappedTargetAndWherePredicateToSameAlias()
    {
        Expression<Func<IQueryable<Asset>, int>> command =
            assets => assets.Delete(asset => asset.SerialNumber == "SN-123");
        var call = (MethodCallExpression)command.Body;
        var expression = call.Update(null, [new QueryRootExpression(typeof(Asset)), call.Arguments[1]]);

        var delete = Assert.IsType<SqlDeleteExpression>(LinqToSqlTestConverter.Convert(expression, AssetMapping));

        var target = delete.Source.FromSource;
        Assert.Equal(target.Alias, delete.DataSourceAlias);
        Assert.Empty(delete.Source.Joins);
        var table = Assert.IsType<SqlTableExpression>(target.QuerySource).SqlTable;
        Assert.Equal("inventory", table.Schema);
        Assert.Equal("assets", table.TableName);

        var where = Assert.IsType<SqlFilterClauseExpression>(delete.Source.WhereClause);
        Assert.Equal(SqlExpressionType.WhereClause, where.NodeType);
        var condition = Assert.Single(where.FilterConditions);
        Assert.False(condition.UseOrOperator);
        var predicate = Assert.IsType<SqlBinaryExpression>(condition.Predicate);
        Assert.Equal(SqlExpressionType.Equal, predicate.NodeType);
        var column = Assert.IsType<SqlDataSourceColumnExpression>(predicate.Left);
        Assert.Equal(delete.DataSourceAlias, column.DataSourceAlias);
        Assert.Equal("serial_number", column.ColumnName);
        Assert.Equal("SN-123", Assert.IsType<SqlLiteralExpression>(predicate.Right).LiteralValue);
    }

    private sealed class Asset
    {
        public string SerialNumber { get; set; } = "";
    }
}
