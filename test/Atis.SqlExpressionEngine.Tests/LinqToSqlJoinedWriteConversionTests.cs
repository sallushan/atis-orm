using System.Linq.Expressions;
using Atis.SqlExpressionEngine.ExpressionExtensions;
using Atis.SqlExpressionEngine.SqlExpressions;

namespace Atis.SqlExpressionEngine.Tests;

public class LinqToSqlJoinedWriteConversionTests
{
    private static readonly EntityMetadata AssetMapping = new(
        typeof(Asset),
        new SqlTable("assets", schema: "inventory", database: null, server: null),
        [
            new TableColumn("asset_item_id", nameof(Asset.ItemId)),
            new TableColumn("serial_number", nameof(Asset.SerialNumber)),
            new TableColumn("stock_adjustment", nameof(Asset.Adjustment))
        ],
        new Dictionary<string, NavigationInfo>(),
        new Dictionary<string, LambdaExpression>());

    private static readonly EntityMetadata ItemMapping = new(
        typeof(Item),
        new SqlTable("items", schema: "inventory", database: null, server: null),
        [
            new TableColumn("item_id", nameof(Item.Id)),
            new TableColumn("stock_quantity", nameof(Item.Quantity))
        ],
        new Dictionary<string, NavigationInfo>(),
        new Dictionary<string, LambdaExpression>());

    [Fact]
    public void Convert_JoinedUpdate_WritesToSelectedJoinAndBindsAssignmentsAcrossSources()
    {
        Expression<Func<IQueryable<Asset>, IQueryable<Item>, int>> command = (assets, items) =>
            assets.Join(items, asset => asset.ItemId, item => item.Id, (asset, item) => new { asset, item })
                .Update(
                    row => row.item,
                    row => new Item { Quantity = row.item.Quantity + row.asset.Adjustment },
                    row => row.asset.SerialNumber == "SN-123");

        var update = Assert.IsType<SqlUpdateExpression>(Convert(command));

        AssertJoinedTargetAndFilter(update.Source, update.DataSource);
        Assert.Equal("stock_quantity", Assert.Single(update.Columns));
        var assignment = Assert.IsType<SqlBinaryExpression>(Assert.Single(update.Values));
        Assert.Equal(SqlExpressionType.Add, assignment.NodeType);
        AssertColumn(assignment.Left, update.DataSource, "stock_quantity");
        AssertColumn(assignment.Right, update.Source.FromSource.Alias, "stock_adjustment");
    }

    [Fact]
    public void Convert_JoinedDelete_DeletesSelectedJoinAndKeepsFilterOnFromSource()
    {
        Expression<Func<IQueryable<Asset>, IQueryable<Item>, int>> command = (assets, items) =>
            assets.Join(items, asset => asset.ItemId, item => item.Id, (asset, item) => new { asset, item })
                .Delete(row => row.item, row => row.asset.SerialNumber == "SN-123");

        var delete = Assert.IsType<SqlDeleteExpression>(Convert(command));

        AssertJoinedTargetAndFilter(delete.Source, delete.DataSourceAlias);
    }

    private static SqlExpression Convert(Expression<Func<IQueryable<Asset>, IQueryable<Item>, int>> command)
    {
        var call = (MethodCallExpression)command.Body;
        var join = (MethodCallExpression)call.Arguments[0];
        var source = join.Update(null,
            [new QueryRootExpression(typeof(Asset)), new QueryRootExpression(typeof(Item)), .. join.Arguments.Skip(2)]);
        var expression = call.Update(null, [source, .. call.Arguments.Skip(1)]);
        return LinqToSqlTestConverter.ConvertWithMappings(expression, [AssetMapping, ItemMapping]);
    }

    private static void AssertJoinedTargetAndFilter(SqlDerivedTableExpression source, Guid targetAlias)
    {
        var from = source.FromSource;
        var join = Assert.Single(source.Joins);
        Assert.NotEqual(from.Alias, targetAlias);
        Assert.Equal(join.Alias, targetAlias);
        AssertTable(from.QuerySource, "assets");
        AssertTable(join.QuerySource, "items");
        Assert.Equal(SqlJoinType.Inner, join.JoinType);

        var joinPredicate = Assert.IsType<SqlBinaryExpression>(join.JoinCondition);
        Assert.Equal(SqlExpressionType.Equal, joinPredicate.NodeType);
        AssertColumn(joinPredicate.Left, from.Alias, "asset_item_id");
        AssertColumn(joinPredicate.Right, targetAlias, "item_id");

        var where = Assert.IsType<SqlFilterClauseExpression>(source.WhereClause);
        Assert.Equal(SqlExpressionType.WhereClause, where.NodeType);
        var filter = Assert.Single(where.FilterConditions);
        Assert.False(filter.UseOrOperator);
        var predicate = Assert.IsType<SqlBinaryExpression>(filter.Predicate);
        Assert.Equal(SqlExpressionType.Equal, predicate.NodeType);
        AssertColumn(predicate.Left, from.Alias, "serial_number");
        Assert.Equal("SN-123", Assert.IsType<SqlLiteralExpression>(predicate.Right).LiteralValue);
    }

    private static void AssertTable(SqlExpression expression, string tableName)
    {
        var table = Assert.IsType<SqlTableExpression>(expression).SqlTable;
        Assert.Equal("inventory", table.Schema);
        Assert.Equal(tableName, table.TableName);
    }

    private static void AssertColumn(SqlExpression expression, Guid alias, string columnName)
    {
        var column = Assert.IsType<SqlDataSourceColumnExpression>(expression);
        Assert.Equal(alias, column.DataSourceAlias);
        Assert.Equal(columnName, column.ColumnName);
    }

    private sealed class Asset
    {
        public int ItemId { get; set; }
        public string SerialNumber { get; set; } = "";
        public int Adjustment { get; set; }
    }

    private sealed class Item
    {
        public int Id { get; set; }
        public int Quantity { get; set; }
    }
}
