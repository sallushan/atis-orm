using System.Linq.Expressions;
using Atis.SqlExpressionEngine.ExpressionExtensions;
using Atis.SqlExpressionEngine.Services;
using Atis.SqlExpressionEngine.SqlExpressions;

namespace Atis.SqlExpressionEngine.Tests;

public class LinqToSqlStringConversionTests
{
    private readonly VariableIdentityProvider identityProvider = new();

    [Theory]
    [InlineData(nameof(string.Trim), SqlStringFunction.Trim)]
    [InlineData(nameof(string.TrimStart), SqlStringFunction.TrimStart)]
    [InlineData(nameof(string.TrimEnd), SqlStringFunction.TrimEnd)]
    [InlineData(nameof(string.ToUpper), SqlStringFunction.ToUpper)]
    [InlineData(nameof(string.ToLower), SqlStringFunction.ToLower)]
    public void Convert_ParameterlessStringMethod_PreservesFunctionAndSourceBinding(
        string methodName, SqlStringFunction expectedFunction)
    {
        var input = new StringInput("  Invoice  ", "voice", "receipt", Start: 2, Length: 4, Number: 42);
        var sourceOperand = Property(input, nameof(StringInput.Text));
        var method = typeof(string).GetMethod(methodName, Type.EmptyTypes)!;
        var expression = Expression.Call(sourceOperand, method);

        var function = Assert.IsType<SqlStringFunctionExpression>(Convert(expression));

        Assert.Equal(SqlExpressionType.StringFunction, function.NodeType);
        Assert.Equal(expectedFunction, function.StringFunction);
        AssertSourceBinding(function.StringExpression, input.Text, sourceOperand, typeof(string));
        Assert.Empty(function.Arguments);
    }

    [Theory]
    [InlineData(nameof(string.Contains), SqlExpressionType.Like)]
    [InlineData(nameof(string.StartsWith), SqlExpressionType.LikeStartsWith)]
    [InlineData(nameof(string.EndsWith), SqlExpressionType.LikeEndsWith)]
    public void Convert_StringPatternMethod_PreservesLikeKindAndOperandBindings(
        string methodName, SqlExpressionType expectedNodeType)
    {
        var input = new StringInput("invoice", "voice", "receipt", Start: 2, Length: 4, Number: 42);
        var sourceOperand = Property(input, nameof(StringInput.Text));
        var patternOperand = Property(input, nameof(StringInput.Pattern));
        var method = typeof(string).GetMethod(methodName, [typeof(string)])!;
        var expression = Expression.Call(sourceOperand, method, patternOperand);

        var like = Assert.IsType<SqlLikeExpression>(Convert(expression));

        Assert.Equal(expectedNodeType, like.NodeType);
        AssertSourceBinding(like.Expression, input.Text, sourceOperand, typeof(string));
        AssertSourceBinding(like.Pattern, input.Pattern, patternOperand, typeof(string));
    }

    [Fact]
    public void Convert_LikePattern_PreservesVerbatimPatternAndOperandBindings()
    {
        var input = new StringPatternInput("invoice", "%voice%", ["inv", "receipt"]);
        var sourceOperand = Property(input, nameof(StringPatternInput.Text));
        var patternOperand = Property(input, nameof(StringPatternInput.Pattern));

        var like = Assert.IsType<SqlLikeExpression>(
            Convert(new LikePatternExpression(sourceOperand, patternOperand)));

        Assert.Equal(SqlExpressionType.LikePattern, like.NodeType);
        AssertSourceBinding(like.Expression, input.Text, sourceOperand, typeof(string));
        AssertSourceBinding(like.Pattern, input.Pattern, patternOperand, typeof(string));
    }

    [Theory]
    [InlineData(LikeMatchMode.Contains)]
    [InlineData(LikeMatchMode.StartsWith)]
    [InlineData(LikeMatchMode.EndsWith)]
    [InlineData(LikeMatchMode.Pattern)]
    public void Convert_LikeAny_PreservesWholeCollectionBindingAndMatchMode(LikeMatchMode matchMode)
    {
        var input = new StringPatternInput("invoice", "%voice%", ["inv", "receipt"]);
        var sourceOperand = Property(input, nameof(StringPatternInput.Text));
        var valuesOperand = Property(input, nameof(StringPatternInput.Patterns));

        var likeAny = Assert.IsType<SqlLikeAnyExpression>(
            Convert(new LikeAnyExpression(sourceOperand, valuesOperand, matchMode)));

        Assert.Equal(SqlExpressionType.LikeAny, likeAny.NodeType);
        Assert.Equal(matchMode, likeAny.MatchMode);
        AssertSourceBinding(likeAny.Expression, input.Text, sourceOperand, typeof(string));
        AssertSourceBinding(likeAny.Values, input.Patterns, valuesOperand, typeof(string[]));
    }

    [Fact]
    public void Convert_StringLength_PreservesFunctionAndSourceBinding()
    {
        var input = new StringInput("invoice", "voice", "receipt", Start: 2, Length: 4, Number: 42);
        var sourceOperand = Property(input, nameof(StringInput.Text));
        var expression = Expression.Property(sourceOperand, nameof(string.Length));

        var function = Assert.IsType<SqlStringFunctionExpression>(Convert(expression));

        Assert.Equal(SqlStringFunction.CharLength, function.StringFunction);
        AssertSourceBinding(function.StringExpression, input.Text, sourceOperand, typeof(string));
        Assert.Empty(function.Arguments);
    }

    [Fact]
    public void Convert_StringIndexOf_PreservesFunctionAndOperandBindings()
    {
        var input = new StringInput("invoice", "voice", "receipt", Start: 2, Length: 4, Number: 42);
        var sourceOperand = Property(input, nameof(StringInput.Text));
        var patternOperand = Property(input, nameof(StringInput.Pattern));
        var method = typeof(string).GetMethod(nameof(string.IndexOf), [typeof(string)])!;

        var function = Assert.IsType<SqlStringFunctionExpression>(
            Convert(Expression.Call(sourceOperand, method, patternOperand)));

        Assert.Equal(SqlStringFunction.CharIndex, function.StringFunction);
        AssertSourceBinding(function.StringExpression, input.Text, sourceOperand, typeof(string));
        var argument = Assert.Single(function.Arguments);
        AssertSourceBinding(argument, input.Pattern, patternOperand, typeof(string));
    }

    [Fact]
    public void Convert_StringReplace_PreservesFunctionAndOperandOrder()
    {
        var input = new StringInput("invoice", "voice", "receipt", Start: 2, Length: 4, Number: 42);
        var sourceOperand = Property(input, nameof(StringInput.Text));
        var patternOperand = Property(input, nameof(StringInput.Pattern));
        var replacementOperand = Property(input, nameof(StringInput.Replacement));
        var method = typeof(string).GetMethod(nameof(string.Replace), [typeof(string), typeof(string)])!;

        var function = Assert.IsType<SqlStringFunctionExpression>(
            Convert(Expression.Call(sourceOperand, method, patternOperand, replacementOperand)));

        Assert.Equal(SqlStringFunction.Replace, function.StringFunction);
        AssertSourceBinding(function.StringExpression, input.Text, sourceOperand, typeof(string));
        Assert.Collection(function.Arguments,
            argument => AssertSourceBinding(argument, input.Pattern, patternOperand, typeof(string)),
            argument => AssertSourceBinding(argument, input.Replacement, replacementOperand, typeof(string)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Convert_StringSubstring_PreservesFunctionAndOperandOrder(bool includeLength)
    {
        var input = new StringInput("invoice", "voice", "receipt", Start: 2, Length: 4, Number: 42);
        var sourceOperand = Property(input, nameof(StringInput.Text));
        var startOperand = Property(input, nameof(StringInput.Start));
        var lengthOperand = Property(input, nameof(StringInput.Length));
        var argumentTypes = includeLength ? new[] { typeof(int), typeof(int) } : new[] { typeof(int) };
        var arguments = includeLength
            ? new Expression[] { startOperand, lengthOperand }
            : new Expression[] { startOperand };
        var method = typeof(string).GetMethod(nameof(string.Substring), argumentTypes)!;

        var function = Assert.IsType<SqlStringFunctionExpression>(
            Convert(Expression.Call(sourceOperand, method, arguments)));

        Assert.Equal(SqlStringFunction.SubString, function.StringFunction);
        AssertSourceBinding(function.StringExpression, input.Text, sourceOperand, typeof(string));
        AssertSourceBinding(function.Arguments[0], input.Start, startOperand, typeof(int));
        if (includeLength)
            AssertSourceBinding(function.Arguments[1], input.Length, lengthOperand, typeof(int));
        Assert.Equal(includeLength ? 2 : 1, function.Arguments.Count);
    }

    [Fact]
    public void Convert_StringConcatArguments_PreservesOperandOrder()
    {
        var input = new StringInput("invoice", "voice", "receipt", Start: 2, Length: 4, Number: 42);
        var firstOperand = Property(input, nameof(StringInput.Text));
        var secondOperand = Property(input, nameof(StringInput.Replacement));
        var method = typeof(string).GetMethod(nameof(string.Concat), [typeof(string), typeof(string)])!;

        var function = Assert.IsType<SqlStringFunctionExpression>(
            Convert(Expression.Call(method, firstOperand, secondOperand)));

        Assert.Equal(SqlStringFunction.Concat, function.StringFunction);
        AssertSourceBinding(function.StringExpression, input.Text, firstOperand, typeof(string));
        var argument = Assert.Single(function.Arguments);
        AssertSourceBinding(argument, input.Replacement, secondOperand, typeof(string));
    }

    [Fact]
    public void Convert_StringPlusANumber_CastsTheNumberToAString()
    {
        // C# writes `text + number + "@x"` as Add(Add(text, (object)number), "@x"), both with string.Concat as the
        // method. SQL '+' on a string and an int converts the STRING to int ('ann' + 1 fails), so the number is cast.
        var input = new StringInput("ann", "voice", "receipt", Start: 2, Length: 4, Number: 7);
        Expression<Func<string>> lambda = () => input.Text + input.Number + "@x";

        // a string '+' is the neutral Concat node, and the chain is one flat node: Concat(text, [cast, "@x"])
        var concat = Assert.IsType<SqlStringFunctionExpression>(Convert(lambda.Body));

        Assert.Equal(SqlStringFunction.Concat, concat.StringFunction);
        Assert.Equal("ann", Assert.IsType<SqlParameterExpression>(concat.StringExpression).Value);
        Assert.Equal(2, concat.Arguments.Count);
        var cast = Assert.IsType<SqlCastExpression>(concat.Arguments[0]);
        Assert.Equal(7, Assert.IsType<SqlParameterExpression>(cast.Expression).Value);
        AssertSqlStringType(cast.SqlDataType);
        Assert.Equal("@x", Assert.IsType<SqlLiteralExpression>(concat.Arguments[1]).LiteralValue);
    }

    [Fact]
    public void Convert_StringPlusString_IsConcat_AndNumberPlusNumber_StaysAdd_NeitherIsCast()
    {
        var input = new StringInput("ann", "voice", "receipt", Start: 2, Length: 4, Number: 7);
        Expression<Func<string>> strings = () => input.Text + input.Pattern;
        Expression<Func<int>> numbers = () => input.Start + input.Number;

        var joined = Assert.IsType<SqlStringFunctionExpression>(Convert(strings.Body));
        var sum = Assert.IsType<SqlBinaryExpression>(Convert(numbers.Body));

        Assert.Equal(SqlStringFunction.Concat, joined.StringFunction);
        Assert.IsType<SqlParameterExpression>(joined.StringExpression);
        Assert.IsType<SqlParameterExpression>(Assert.Single(joined.Arguments));
        Assert.Equal(SqlExpressionType.Add, sum.NodeType);
        Assert.IsType<SqlParameterExpression>(sum.Left);
        Assert.IsType<SqlParameterExpression>(sum.Right);
    }

    [Fact]
    public void Convert_StringPlusOnBothSides_FlattensIntoOneConcatInOrder()
    {
        // a + (b + c) is written as a right-nested Add; concatenation is associative, so it is still one node
        var input = new StringInput("a", "b", "c", Start: 2, Length: 4, Number: 7);
        Expression<Func<string>> lambda = () => input.Text + (input.Pattern + input.Replacement);

        var concat = Assert.IsType<SqlStringFunctionExpression>(Convert(lambda.Body));

        Assert.Equal("a", Assert.IsType<SqlParameterExpression>(concat.StringExpression).Value);
        Assert.Equal(["b", "c"], concat.Arguments.Select(x => Assert.IsType<SqlParameterExpression>(x).Value));
    }

    [Fact]
    public void Convert_StringPlusOntoAConcatOfAnArray_KeepsTheArrayConcatAsOneOperand()
    {
        // string.Concat(string[]) holds its values as one collection operand; spreading that into the outer
        // node would make a provider writing a || b read the collection as a single value
        var input = new StringInput("a", "b", "c", Start: 2, Length: 4, Number: 7);
        Expression<Func<string>> lambda = () => string.Concat(new[] { input.Text, input.Pattern }) + input.Replacement;

        var outer = Assert.IsType<SqlStringFunctionExpression>(Convert(lambda.Body));

        var inner = Assert.IsType<SqlStringFunctionExpression>(outer.StringExpression);
        Assert.IsType<SqlCollectionExpression>(inner.StringExpression);
        Assert.Equal("c", Assert.IsType<SqlParameterExpression>(Assert.Single(outer.Arguments)).Value);
    }

    [Fact]
    public void Convert_ObjectConcatArguments_PreservesBoxedOperandOrder()
    {
        var input = new StringInput("invoice", "voice", "receipt", Start: 2, Length: 4, Number: 42);
        var firstOperand = Property(input, nameof(StringInput.Text));
        var secondOperand = Property(input, nameof(StringInput.Number));
        var method = typeof(string).GetMethod(nameof(string.Concat), [typeof(object), typeof(object)])!;
        var expression = Expression.Call(
            method,
            Expression.Convert(firstOperand, typeof(object)),
            Expression.Convert(secondOperand, typeof(object)));

        var function = Assert.IsType<SqlStringFunctionExpression>(Convert(expression));

        Assert.Equal(SqlStringFunction.Concat, function.StringFunction);
        AssertSourceBinding(function.StringExpression, input.Text, firstOperand, typeof(string));
        var argument = Assert.Single(function.Arguments);
        AssertSourceBinding(argument, input.Number, secondOperand, typeof(int));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Convert_StringConcatArray_PreservesElementOrderAndBindings(bool useObjectArray)
    {
        var input = new StringInput("invoice", "voice", "receipt", Start: 2, Length: 4, Number: 42);
        var firstOperand = Property(input, nameof(StringInput.Text));
        var secondOperand = Property(input, nameof(StringInput.Replacement));
        var numberOperand = Property(input, nameof(StringInput.Number));
        var arrayType = useObjectArray ? typeof(object[]) : typeof(string[]);
        var elements = useObjectArray
            ? new Expression[]
            {
                Expression.Convert(firstOperand, typeof(object)),
                Expression.Convert(numberOperand, typeof(object)),
                Expression.Convert(secondOperand, typeof(object))
            }
            : new Expression[] { firstOperand, secondOperand };
        var array = Expression.NewArrayInit(arrayType.GetElementType()!, elements);
        var method = typeof(string).GetMethod(nameof(string.Concat), [arrayType])!;

        var function = Assert.IsType<SqlStringFunctionExpression>(Convert(Expression.Call(method, array)));

        Assert.Equal(SqlStringFunction.Concat, function.StringFunction);
        var collection = Assert.IsType<SqlCollectionExpression>(function.StringExpression);
        var convertedElements = collection.SqlExpressions.ToArray();
        AssertSourceBinding(convertedElements[0], input.Text, firstOperand, typeof(string));
        if (useObjectArray)
        {
            AssertSourceBinding(convertedElements[1], input.Number, numberOperand, typeof(int));
            AssertSourceBinding(convertedElements[2], input.Replacement, secondOperand, typeof(string));
        }
        else
        {
            AssertSourceBinding(convertedElements[1], input.Replacement, secondOperand, typeof(string));
        }
        Assert.Equal(useObjectArray ? 3 : 2, convertedElements.Length);
        Assert.Empty(function.Arguments);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Convert_StringJoinArray_PreservesElementsThenSeparator(bool useObjectArray)
    {
        var input = new StringInput("invoice", "voice", "receipt", Start: 2, Length: 4, Number: 42);
        var separatorOperand = Property(input, nameof(StringInput.Pattern));
        var firstOperand = Property(input, nameof(StringInput.Text));
        var secondOperand = Property(input, nameof(StringInput.Replacement));
        var numberOperand = Property(input, nameof(StringInput.Number));
        var arrayType = useObjectArray ? typeof(object[]) : typeof(string[]);
        var elements = useObjectArray
            ? new Expression[]
            {
                Expression.Convert(firstOperand, typeof(object)),
                Expression.Convert(numberOperand, typeof(object)),
                Expression.Convert(secondOperand, typeof(object))
            }
            : new Expression[] { firstOperand, secondOperand };
        var array = Expression.NewArrayInit(arrayType.GetElementType()!, elements);
        var method = typeof(string).GetMethod(nameof(string.Join), [typeof(string), arrayType])!;

        var function = Assert.IsType<SqlStringFunctionExpression>(
            Convert(Expression.Call(method, separatorOperand, array)));

        Assert.Equal(SqlStringFunction.Join, function.StringFunction);
        var collection = Assert.IsType<SqlCollectionExpression>(function.StringExpression);
        var convertedElements = collection.SqlExpressions.ToArray();
        AssertSourceBinding(convertedElements[0], input.Text, firstOperand, typeof(string));
        if (useObjectArray)
        {
            AssertSourceBinding(convertedElements[1], input.Number, numberOperand, typeof(int));
            AssertSourceBinding(convertedElements[2], input.Replacement, secondOperand, typeof(string));
        }
        else
        {
            AssertSourceBinding(convertedElements[1], input.Replacement, secondOperand, typeof(string));
        }
        var separator = Assert.Single(function.Arguments);
        AssertSourceBinding(separator, input.Pattern, separatorOperand, typeof(string));
    }

    [Theory]
    [InlineData(nameof(NumericInput.Integer))]
    [InlineData(nameof(NumericInput.FloatingPoint))]
    public void Convert_InstanceToString_PreservesSourceBindingAndSqlStringTypeMetadata(string propertyName)
    {
        var input = new NumericInput(Integer: 42, FloatingPoint: 123.456);
        var sourceOperand = Property(input, propertyName);
        var method = sourceOperand.Type.GetMethod(nameof(ToString), Type.EmptyTypes)!;

        var cast = Assert.IsType<SqlCastExpression>(Convert(Expression.Call(sourceOperand, method)));

        AssertSourceBinding(
            cast.Expression,
            input.GetType().GetProperty(propertyName)!.GetValue(input)!,
            sourceOperand,
            sourceOperand.Type);
        AssertSqlStringType(cast.SqlDataType);
    }

    [Fact]
    public void Convert_StaticToString_PreservesBoxedSourceBindingAndSqlStringTypeMetadata()
    {
        var input = new NumericInput(Integer: 42, FloatingPoint: 123.456);
        var sourceOperand = Property(input, nameof(NumericInput.Integer));
        var method = typeof(Convert).GetMethod(nameof(System.Convert.ToString), [typeof(object)])!;
        var expression = Expression.Call(method, Expression.Convert(sourceOperand, typeof(object)));

        var cast = Assert.IsType<SqlCastExpression>(Convert(expression));

        AssertSourceBinding(cast.Expression, input.Integer, sourceOperand, typeof(int));
        AssertSqlStringType(cast.SqlDataType);
    }

    [Theory]
    [InlineData(ExpressionType.GreaterThan, SqlExpressionType.GreaterThan)]
    [InlineData(ExpressionType.GreaterThanOrEqual, SqlExpressionType.GreaterThanOrEqual)]
    [InlineData(ExpressionType.LessThan, SqlExpressionType.LessThan)]
    [InlineData(ExpressionType.LessThanOrEqual, SqlExpressionType.LessThanOrEqual)]
    [InlineData(ExpressionType.Equal, SqlExpressionType.Equal)]
    [InlineData(ExpressionType.NotEqual, SqlExpressionType.NotEqual)]
    public void Convert_StringCompareAgainstZero_RewritesStaticAndInstanceForms(
        ExpressionType comparisonType, SqlExpressionType expectedNodeType)
    {
        var input = new StringComparisonInput("invoice", "receipt");
        var leftOperand = Property(input, nameof(StringComparisonInput.Left));
        var rightOperand = Property(input, nameof(StringComparisonInput.Right));
        var staticMethod = typeof(string).GetMethod(nameof(string.Compare), [typeof(string), typeof(string)])!;
        var instanceMethod = typeof(string).GetMethod(nameof(string.CompareTo), [typeof(string)])!;
        var staticComparison = Expression.MakeBinary(
            comparisonType,
            Expression.Call(staticMethod, leftOperand, rightOperand),
            Expression.Constant(0));
        var instanceComparison = Expression.MakeBinary(
            comparisonType,
            Expression.Call(leftOperand, instanceMethod, rightOperand),
            Expression.Constant(0));

        AssertComparison(Convert(staticComparison));
        AssertComparison(Convert(instanceComparison));

        void AssertComparison(SqlExpression sqlExpression)
        {
            var comparison = Assert.IsType<SqlBinaryExpression>(sqlExpression);
            Assert.Equal(expectedNodeType, comparison.NodeType);
            AssertSourceBinding(comparison.Left, input.Left, leftOperand, typeof(string));
            AssertSourceBinding(comparison.Right, input.Right, rightOperand, typeof(string));
        }
    }

    [Fact]
    public void Convert_StringCompareGreaterThanOrEqualOne_RewritesToGreaterThan()
    {
        var input = new StringComparisonInput("invoice", "receipt");
        var leftOperand = Property(input, nameof(StringComparisonInput.Left));
        var rightOperand = Property(input, nameof(StringComparisonInput.Right));
        var compareMethod = typeof(string).GetMethod(nameof(string.Compare), [typeof(string), typeof(string)])!;
        var expression = Expression.GreaterThanOrEqual(
            Expression.Call(compareMethod, leftOperand, rightOperand),
            Expression.Constant(1));

        var comparison = Assert.IsType<SqlBinaryExpression>(Convert(expression));

        Assert.Equal(SqlExpressionType.GreaterThan, comparison.NodeType);
        AssertSourceBinding(comparison.Left, input.Left, leftOperand, typeof(string));
        AssertSourceBinding(comparison.Right, input.Right, rightOperand, typeof(string));
    }

    private SqlExpression Convert(Expression expression)
        => LinqToSqlTestConverter.Convert(expression, identityProvider: identityProvider);

    private static MemberExpression Property<T>(T instance, string propertyName)
        => Expression.Property(Expression.Constant(instance), propertyName);

    private void AssertSourceBinding(
        SqlExpression sqlExpression, object value, Expression sourceOperand, Type valueType)
    {
        var parameter = Assert.IsType<SqlParameterExpression>(sqlExpression);
        Assert.Equal(value, parameter.Value);
        Assert.Equal(identityProvider.GetIdentity(sourceOperand), parameter.Identity);
        Assert.Equal(valueType, parameter.ValueType);
    }

    private static void AssertSqlStringType(ISqlDataType sqlDataType)
    {
        Assert.Equal(typeof(string), sqlDataType.ClrType);
        Assert.Equal(SqlDataTypeNames.NonUnicodeString, sqlDataType.DbType);
        Assert.False(sqlDataType.IsNullable);
        Assert.Null(sqlDataType.Length);
        Assert.Null(sqlDataType.Precision);
        Assert.Null(sqlDataType.Scale);
        Assert.False(sqlDataType.IsUnicode);
        Assert.True(sqlDataType.UseMaxLength);
    }

    private sealed record StringInput(
        string Text, string Pattern, string Replacement, int Start, int Length, int Number);

    private sealed record NumericInput(int Integer, double FloatingPoint);

    private sealed record StringComparisonInput(string Left, string Right);

    private sealed record StringPatternInput(string Text, string Pattern, string[] Patterns);
}
