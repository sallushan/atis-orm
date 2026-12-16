using Atis.SqlExpressionEngine.SqlExpressions;
using Atis.SqlExpressionEngine.Visitors;

namespace Atis.SqlExpressionEngine.Tests;

public class SqlExpressionReplacementVisitorTests
{
    [Fact]
    public void ReplaceWith_SharedTarget_ReplacesEveryOccurrenceOfThatInstance()
    {
        var target = new SqlLiteralExpression(5);
        var equalValue = new SqlLiteralExpression(5);
        var replacement = new SqlParameterExpression(9);
        var root = new SqlConditionalExpression(new SqlBinaryExpression(target, equalValue, SqlExpressionType.Equal),
            target, equalValue);

        var result = Assert.IsType<SqlConditionalExpression>(
            SqlExpressionReplacementVisitor.Find(target).In(root).ReplaceWith(replacement));

        var test = Assert.IsType<SqlBinaryExpression>(result.Test);
        Assert.Same(replacement, test.Left);
        Assert.Same(equalValue, test.Right);
        Assert.Same(replacement, result.IfTrue);
        Assert.Same(equalValue, result.IfFalse);
        Assert.Same(target, root.IfTrue);
    }

    [Fact]
    public void FindAndReplace_TargetIsRoot_ReturnsReplacement()
    {
        var root = new SqlLiteralExpression(5);
        var replacement = new SqlParameterExpression(9);

        Assert.Same(replacement, SqlExpressionReplacementVisitor.FindAndReplace(root, root, replacement));
    }

    [Fact]
    public void FindAndReplace_TargetIsAbsent_ReturnsOriginalRoot()
    {
        var root = new SqlFunctionExpression("ABS", new SqlLiteralExpression(5));
        var target = new SqlLiteralExpression(5);

        Assert.Same(root, SqlExpressionReplacementVisitor.FindAndReplace(root, target, new SqlParameterExpression(9)));
    }
}
