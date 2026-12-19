using System.Linq.Expressions;
using Atis.SqlExpressionEngine.ExpressionExtensions;
using Atis.SqlExpressionEngine.Services;
using Atis.SqlExpressionEngine.SqlExpressions;

namespace Atis.SqlExpressionEngine.Tests;

/// <summary>
///     Collection membership: <see cref="InValuesExpression"/> (IN lists) and
///     <see cref="DelimitedValuesExpression"/> (one delimited string used as a list), plus the SQL nodes
///     they produce. The preprocessors that create these nodes are not under test here, so the nodes are
///     built by hand and only the conversion is checked.
/// </summary>
public class LinqToSqlCollectionMembershipConversionTests
{
    private readonly VariableIdentityProvider identityProvider = new();

    // ---- InValuesExpression -> SqlInValuesExpression ----

    [Fact]
    public void Convert_InValuesWithInlineArray_KeepsEachElementAsItsOwnNodeInOrder()
    {
        var department = "IT";
        Expression<Func<string>> tested = () => department;
        Expression<Func<string[]>> values = () => new[] { "HR", department, "Finance" };

        var result = Assert.IsType<SqlInValuesExpression>(
            Convert(new InValuesExpression(tested.Body, values.Body)));

        var testedParameter = Assert.IsType<SqlParameterExpression>(result.Expression);
        Assert.Equal(department, testedParameter.Value);
        Assert.Equal(identityProvider.GetIdentity(tested.Body), testedParameter.Identity);

        var collection = Assert.IsType<SqlCollectionExpression>(result.Values);
        Assert.Collection(collection.SqlExpressions,
            element => Assert.Equal("HR", Assert.IsType<SqlLiteralExpression>(element).LiteralValue),
            // A variable inside the array stays a parameter: that is what lets a cache hit rebind it.
            element => Assert.Equal("IT", Assert.IsType<SqlParameterExpression>(element).Value),
            element => Assert.Equal("Finance", Assert.IsType<SqlLiteralExpression>(element).LiteralValue));
    }

    [Fact]
    public void Convert_InValuesWithCapturedCollection_KeepsTheWholeCollectionAsOneParameter()
    {
        var department = "IT";
        var departments = new List<string> { "HR", "IT" };
        Expression<Func<string>> tested = () => department;
        Expression<Func<List<string>>> values = () => departments;

        var result = Assert.IsType<SqlInValuesExpression>(
            Convert(new InValuesExpression(tested.Body, values.Body)));

        // Never flattened: the number of values is only known per execution.
        var parameter = Assert.IsType<SqlParameterExpression>(result.Values);
        Assert.Same(departments, parameter.Value);
        Assert.Equal(identityProvider.GetIdentity(values.Body), parameter.Identity);
    }

    [Fact]
    public void Convert_InValuesWithEmptyCapturedCollection_IsAccepted()
    {
        var department = "IT";
        var departments = new List<string>();
        Expression<Func<string>> tested = () => department;
        Expression<Func<List<string>>> values = () => departments;

        var result = Assert.IsType<SqlInValuesExpression>(
            Convert(new InValuesExpression(tested.Body, values.Body)));

        // An empty variable is legal: the renderer substitutes a list that matches nothing at execution time.
        Assert.Empty(Assert.IsType<List<string>>(Assert.IsType<SqlParameterExpression>(result.Values).Value));
    }

    [Fact]
    public void Convert_InValuesWithEmptyInlineArray_IsRejectedWithGuidance()
    {
        var department = "IT";
        Expression<Func<string>> tested = () => department;
        var emptyArray = Expression.NewArrayInit(typeof(string));

        var exception = Assert.Throws<InvalidOperationException>(
            () => Convert(new InValuesExpression(tested.Body, emptyArray)));

        Assert.Contains("inline empty array", exception.Message);
        Assert.Contains("collection variable", exception.Message);
    }

    [Fact]
    public void Convert_InValuesWithLiteralTestedValue_ConvertsItToLiteral()
    {
        Expression<Func<int[]>> values = () => new[] { 1, 2 };

        var result = Assert.IsType<SqlInValuesExpression>(
            Convert(new InValuesExpression(Expression.Constant(2), values.Body)));

        Assert.Equal(2, Assert.IsType<SqlLiteralExpression>(result.Expression).LiteralValue);
        Assert.Equal(SqlExpressionType.InValues, result.NodeType);
    }

    // ---- DelimitedValuesExpression -> SqlDelimitedValuesExpression ----

    [Theory]
    [InlineData(",")]
    [InlineData(";")]
    [InlineData("\r\n")]
    [InlineData(" | ")]
    public void Convert_DelimitedValuesWithCapturedString_KeepsTheStringWholeAndCarriesTheDelimiter(string delimiter)
    {
        var list = "HR,IT,Finance";
        Expression<Func<string>> values = () => list;

        var result = Assert.IsType<SqlDelimitedValuesExpression>(
            Convert(new DelimitedValuesExpression(values.Body, delimiter)));

        // Not split at conversion time: the same compiled query is reused with strings of any length.
        var parameter = Assert.IsType<SqlParameterExpression>(result.Values);
        Assert.Equal(list, parameter.Value);
        Assert.Equal(identityProvider.GetIdentity(values.Body), parameter.Identity);
        Assert.Equal(delimiter, result.Delimiter);
        Assert.Equal(SqlExpressionType.DelimitedValues, result.NodeType);
    }

    [Fact]
    public void Convert_DelimitedValuesWithConstantString_KeepsTheLiteral()
    {
        var result = Assert.IsType<SqlDelimitedValuesExpression>(
            Convert(new DelimitedValuesExpression(Expression.Constant("A,B"), ",")));

        Assert.Equal("A,B", Assert.IsType<SqlLiteralExpression>(result.Values).LiteralValue);
    }

    [Fact]
    public void Convert_DelimitedValuesWithComputedString_IsRejected()
    {
        var prefix = "HR";
        Expression<Func<string>> computed = () => prefix + ",IT";

        var exception = Assert.Throws<InvalidOperationException>(
            () => Convert(new DelimitedValuesExpression(computed.Body, ",")));

        Assert.Contains("needs a value", exception.Message);
        Assert.Contains("decides the shape of the statement", exception.Message);
    }

    // ---- Extension expression nodes ----

    [Fact]
    public void InValuesExpression_ExposesBoolTypeAndBothOperands()
    {
        var tested = Expression.Constant("IT");
        var values = Expression.Constant(new[] { "IT" });

        var node = new InValuesExpression(tested, values);

        Assert.Equal(typeof(bool), node.Type);
        Assert.Equal(ExpressionType.Extension, node.NodeType);
        Assert.Same(tested, node.Expression);
        Assert.Same(values, node.Values);
    }

    [Fact]
    public void InValuesExpression_NullTestedExpression_IsRejected()
        => Assert.Throws<ArgumentNullException>(
            () => new InValuesExpression(null!, Expression.Constant(new[] { 1 })));

    [Fact]
    public void InValuesExpression_VisitChildren_ReturnsSameNodeWhenNothingChanges()
    {
        var node = new InValuesExpression(Expression.Constant(1), Expression.Constant(new[] { 1 }));

        Assert.Same(node, new ExpressionVisitorProbe().Visit(node));
    }

    [Fact]
    public void InValuesExpression_VisitChildren_RebuildsWhenAChildIsReplaced()
    {
        var node = new InValuesExpression(Expression.Constant(1), Expression.Constant(new[] { 1 }));

        var rewritten = Assert.IsType<InValuesExpression>(
            new ExpressionVisitorProbe(replace: Expression.Constant(1), with: Expression.Constant(5)).Visit(node));

        Assert.NotSame(node, rewritten);
        Assert.Equal(5, Assert.IsType<ConstantExpression>(rewritten.Expression).Value);
        Assert.Same(node.Values, rewritten.Values);
    }

    [Fact]
    public void DelimitedValuesExpression_ExposesStringSequenceTypeAndRejectsBadArguments()
    {
        var values = Expression.Constant("a,b");

        var node = new DelimitedValuesExpression(values, ",");

        Assert.Equal(typeof(IEnumerable<string>), node.Type);
        Assert.Same(values, node.Values);
        Assert.Throws<ArgumentNullException>(() => new DelimitedValuesExpression(null!, ","));
        Assert.Throws<ArgumentNullException>(() => new DelimitedValuesExpression(values, null!));
        Assert.Throws<ArgumentException>(() => new DelimitedValuesExpression(values, ""));
    }

    [Fact]
    public void DelimitedValuesExpression_VisitChildren_KeepsDelimiterWhenValuesAreReplaced()
    {
        var original = Expression.Constant("a,b");
        var replacement = Expression.Constant("c;d");
        var node = new DelimitedValuesExpression(original, ";");

        var same = new ExpressionVisitorProbe().Visit(node);
        var rewritten = Assert.IsType<DelimitedValuesExpression>(
            new ExpressionVisitorProbe(original, replacement).Visit(node));

        Assert.Same(node, same);
        Assert.Same(replacement, rewritten.Values);
        Assert.Equal(";", rewritten.Delimiter);
    }

    // ---- SQL nodes ----

    [Fact]
    public void SqlInValuesExpression_Update_ReturnsSameInstanceUnlessAnOperandChanged()
    {
        var tested = new SqlLiteralExpression(1);
        var values = new SqlCollectionExpression([new SqlLiteralExpression(1)]);
        var node = new SqlInValuesExpression(tested, values);

        Assert.Same(node, node.Update(tested, values));

        var changed = Assert.IsType<SqlInValuesExpression>(node.Update(new SqlLiteralExpression(2), values));
        Assert.NotSame(node, changed);
        Assert.Same(values, changed.Values);
    }

    [Fact]
    public void SqlInValuesExpression_NullOperands_AreRejected()
    {
        var literal = new SqlLiteralExpression(1);

        Assert.Throws<ArgumentNullException>(() => new SqlInValuesExpression(null!, literal));
        Assert.Throws<ArgumentNullException>(() => new SqlInValuesExpression(literal, null!));
    }

    [Fact]
    public void SqlDelimitedValuesExpression_Update_ReturnsSameInstanceUnlessValuesChanged()
    {
        var values = new SqlLiteralExpression("a,b");
        var node = new SqlDelimitedValuesExpression(values, ",");

        Assert.Same(node, node.Update(values));

        var changed = Assert.IsType<SqlDelimitedValuesExpression>(node.Update(new SqlLiteralExpression("c")));
        Assert.Equal(",", changed.Delimiter);
    }

    [Fact]
    public void SqlDelimitedValuesExpression_BadArguments_AreRejected()
    {
        var values = new SqlLiteralExpression("a");

        Assert.Throws<ArgumentNullException>(() => new SqlDelimitedValuesExpression(null!, ","));
        Assert.Throws<ArgumentNullException>(() => new SqlDelimitedValuesExpression(values, null!));
        Assert.Throws<ArgumentException>(() => new SqlDelimitedValuesExpression(values, ""));
    }

    [Theory]
    [InlineData("HR,IT,Finance", ",", new[] { "HR", "IT", "Finance" })]
    [InlineData(" HR , IT ,, ,Finance ", ",", new[] { "HR", "IT", "Finance" })]
    [InlineData("a||b||c", "||", new[] { "a", "b", "c" })]
    [InlineData("a\r\nb\r\n", "\r\n", new[] { "a", "b" })]
    [InlineData("single", ",", new[] { "single" })]
    [InlineData("", ",", new string[0])]
    [InlineData(" , ,", ",", new string[0])]
    public void SqlDelimitedValuesExpression_Split_TrimsEntriesAndDropsEmptyOnes(
        string text, string delimiter, string[] expected)
        => Assert.Equal(expected, SqlDelimitedValuesExpression.Split(text, delimiter));

    [Fact]
    public void SqlDelimitedValuesExpression_Split_TreatsNullAndDbNullAsAnEmptyList()
    {
        Assert.Empty(SqlDelimitedValuesExpression.Split(null!, ","));
        Assert.Empty(SqlDelimitedValuesExpression.Split(DBNull.Value, ","));
    }

    [Fact]
    public void SqlDelimitedValuesExpression_Split_RejectsNonStringValues()
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => SqlDelimitedValuesExpression.Split(new[] { "a", "b" }, ","));

        Assert.Contains("must be bound to a string", exception.Message);
    }

    [Fact]
    public void SqlCollectionExpression_Update_RejectsEmptyAndKeepsIdentityForSameItems()
    {
        var items = new SqlExpression[] { new SqlLiteralExpression(1), new SqlLiteralExpression(2) };
        var collection = new SqlCollectionExpression(items);

        Assert.Same(collection, collection.Update(items));
        Assert.NotSame(collection, collection.Update([items[0]]));
        Assert.Throws<ArgumentNullException>(() => collection.Update(null!));
        Assert.Throws<ArgumentException>(() => collection.Update([]));
    }

    private SqlExpression Convert(Expression expression)
        => LinqToSqlTestConverter.Convert(expression, identityProvider: identityProvider);

    /// <summary>A visitor that changes nothing, or swaps one constant for another.</summary>
    private sealed class ExpressionVisitorProbe(Expression? replace = null, Expression? with = null) : ExpressionVisitor
    {
        public override Expression? Visit(Expression? node)
            => replace is ConstantExpression target && node is ConstantExpression constant
                && Equals(constant.Value, target.Value) && constant.Type == target.Type
                    ? with
                    : base.Visit(node);
    }
}
