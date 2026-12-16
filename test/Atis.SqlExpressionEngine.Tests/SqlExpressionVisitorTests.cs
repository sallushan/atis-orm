using Atis.SqlExpressionEngine.SqlExpressions;
using Atis.SqlExpressionEngine.Visitors;

namespace Atis.SqlExpressionEngine.Tests;

public class SqlExpressionVisitorTests
{
    [Fact]
    public void Visit_UnchangedTree_ReturnsOriginalRoot()
    {
        var argument = new SqlLiteralExpression(10);
        var function = new SqlFunctionExpression("ABS", argument);
        var root = new SqlBinaryExpression(function, new SqlParameterExpression(3), SqlExpressionType.Add);

        Assert.Same(root, new IdentityVisitor().Visit(root));
    }

    [Fact]
    public void Visit_ChangedProjectionChild_RebuildsItsPathAndPreservesColumnMetadata()
    {
        var literal = new SqlLiteralExpression(10);
        var replacement = new SqlParameterExpression(20);
        var function = new SqlFunctionExpression("ABS", literal);
        var helper = new SelectColumn(new SqlParameterExpression(1), "helper", scalarColumn: false, helperColumn: true);
        var root = new SqlSelectListExpression(new[]
        {
            new SelectColumn(function, "value", scalarColumn: true),
            helper
        });

        var result = Assert.IsType<SqlSelectListExpression>(new LiteralVisitor(replacement).Visit(root));

        Assert.NotSame(root, result);
        Assert.Same(helper, result.SelectColumns[1]);
        var column = result.SelectColumns[0];
        Assert.Equal("value", column.Alias);
        Assert.True(column.ScalarColumn);
        Assert.False(column.HelperColumn);
        var rewritten = Assert.IsType<SqlFunctionExpression>(column.ColumnExpression);
        Assert.Equal("ABS", rewritten.FunctionName);
        Assert.Same(replacement, Assert.Single(rewritten.Arguments));
        Assert.Same(literal, Assert.Single(function.Arguments));
    }

    private sealed class IdentityVisitor : SqlExpressionVisitor
    {
    }

    private sealed class LiteralVisitor(SqlExpression replacement) : SqlExpressionVisitor
    {
        protected override SqlExpression VisitSqlLiteral(SqlLiteralExpression node) => replacement;
    }
}
