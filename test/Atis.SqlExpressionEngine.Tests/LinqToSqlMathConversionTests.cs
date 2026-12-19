using System.Linq.Expressions;
using Atis.SqlExpressionEngine.Services;
using Atis.SqlExpressionEngine.SqlExpressions;

namespace Atis.SqlExpressionEngine.Tests;

public class LinqToSqlMathConversionTests
{
    private readonly VariableIdentityProvider identityProvider = new();

    [Theory]
    [InlineData(nameof(Math.Abs), SqlMathFunction.Abs, nameof(NumericInput.Int32))]
    [InlineData(nameof(Math.Abs), SqlMathFunction.Abs, nameof(NumericInput.Int64))]
    [InlineData(nameof(Math.Abs), SqlMathFunction.Abs, nameof(NumericInput.Int16))]
    [InlineData(nameof(Math.Abs), SqlMathFunction.Abs, nameof(NumericInput.Decimal))]
    [InlineData(nameof(Math.Abs), SqlMathFunction.Abs, nameof(NumericInput.Double))]
    [InlineData(nameof(Math.Sign), SqlMathFunction.Sign, nameof(NumericInput.Int32))]
    [InlineData(nameof(Math.Sign), SqlMathFunction.Sign, nameof(NumericInput.Int64))]
    [InlineData(nameof(Math.Sign), SqlMathFunction.Sign, nameof(NumericInput.Int16))]
    [InlineData(nameof(Math.Sign), SqlMathFunction.Sign, nameof(NumericInput.Decimal))]
    [InlineData(nameof(Math.Sign), SqlMathFunction.Sign, nameof(NumericInput.Double))]
    public void Convert_SignedMathMethod_PreservesFunctionOverloadAndSourceBinding(
        string methodName, SqlMathFunction expectedFunction, string propertyName)
    {
        var input = CreateNumericInput();
        var sourceOperand = Property(input, propertyName);
        var method = typeof(Math).GetMethod(methodName, [sourceOperand.Type])!;

        var function = Assert.IsType<SqlMathFunctionExpression>(
            Convert(Expression.Call(method, sourceOperand)));

        AssertMathFunction(function, expectedFunction, [sourceOperand.Type], roundingMode: null);
        var argument = Assert.Single(function.Arguments);
        AssertSourceBinding(
            argument,
            input.GetType().GetProperty(propertyName)!.GetValue(input)!,
            sourceOperand,
            sourceOperand.Type);
    }

    [Theory]
    [InlineData(nameof(Math.Ceiling), SqlMathFunction.Ceiling, nameof(NumericInput.Decimal))]
    [InlineData(nameof(Math.Ceiling), SqlMathFunction.Ceiling, nameof(NumericInput.Double))]
    [InlineData(nameof(Math.Floor), SqlMathFunction.Floor, nameof(NumericInput.Decimal))]
    [InlineData(nameof(Math.Floor), SqlMathFunction.Floor, nameof(NumericInput.Double))]
    [InlineData(nameof(Math.Truncate), SqlMathFunction.Truncate, nameof(NumericInput.Decimal))]
    [InlineData(nameof(Math.Truncate), SqlMathFunction.Truncate, nameof(NumericInput.Double))]
    public void Convert_FractionalMathMethod_PreservesFunctionOverloadAndSourceBinding(
        string methodName, SqlMathFunction expectedFunction, string propertyName)
    {
        var input = CreateNumericInput();
        var sourceOperand = Property(input, propertyName);
        var method = typeof(Math).GetMethod(methodName, [sourceOperand.Type])!;

        var function = Assert.IsType<SqlMathFunctionExpression>(
            Convert(Expression.Call(method, sourceOperand)));

        AssertMathFunction(function, expectedFunction, [sourceOperand.Type], roundingMode: null);
        var argument = Assert.Single(function.Arguments);
        AssertSourceBinding(
            argument,
            input.GetType().GetProperty(propertyName)!.GetValue(input)!,
            sourceOperand,
            sourceOperand.Type);
    }

    [Theory]
    [InlineData(nameof(Math.Sqrt), SqlMathFunction.Sqrt, 1)]
    [InlineData(nameof(Math.Pow), SqlMathFunction.Power, 2)]
    [InlineData(nameof(Math.Exp), SqlMathFunction.Exp, 1)]
    [InlineData(nameof(Math.Log), SqlMathFunction.Log, 1)]
    [InlineData(nameof(Math.Log), SqlMathFunction.Log, 2)]
    [InlineData(nameof(Math.Log10), SqlMathFunction.Log10, 1)]
    [InlineData(nameof(Math.Sin), SqlMathFunction.Sin, 1)]
    [InlineData(nameof(Math.Cos), SqlMathFunction.Cos, 1)]
    [InlineData(nameof(Math.Tan), SqlMathFunction.Tan, 1)]
    [InlineData(nameof(Math.Asin), SqlMathFunction.Asin, 1)]
    [InlineData(nameof(Math.Acos), SqlMathFunction.Acos, 1)]
    [InlineData(nameof(Math.Atan), SqlMathFunction.Atan, 1)]
    [InlineData(nameof(Math.Atan2), SqlMathFunction.Atan2, 2)]
    public void Convert_DoubleMathMethod_PreservesFunctionAndOperandOrder(
        string methodName, SqlMathFunction expectedFunction, int argumentCount)
    {
        var input = new DoubleInput(First: 2.5, Second: 3.5);
        var firstOperand = Property(input, nameof(DoubleInput.First));
        var secondOperand = Property(input, nameof(DoubleInput.Second));
        var operands = argumentCount == 1
            ? new Expression[] { firstOperand }
            : new Expression[] { firstOperand, secondOperand };
        var method = typeof(Math).GetMethod(methodName, Enumerable.Repeat(typeof(double), argumentCount).ToArray())!;

        var function = Assert.IsType<SqlMathFunctionExpression>(
            Convert(Expression.Call(method, operands)));

        AssertMathFunction(
            function,
            expectedFunction,
            Enumerable.Repeat(typeof(double), argumentCount).ToArray(),
            roundingMode: null);
        AssertSourceBinding(function.Arguments[0], input.First, firstOperand, typeof(double));
        if (argumentCount == 2)
            AssertSourceBinding(function.Arguments[1], input.Second, secondOperand, typeof(double));
        Assert.Equal(argumentCount, function.Arguments.Count);
    }

    [Theory]
    [InlineData(nameof(NumericInput.Decimal), false, false)]
    [InlineData(nameof(NumericInput.Decimal), true, false)]
    [InlineData(nameof(NumericInput.Decimal), false, true)]
    [InlineData(nameof(NumericInput.Decimal), true, true)]
    [InlineData(nameof(NumericInput.Double), false, false)]
    [InlineData(nameof(NumericInput.Double), true, false)]
    [InlineData(nameof(NumericInput.Double), false, true)]
    [InlineData(nameof(NumericInput.Double), true, true)]
    public void Convert_MathRoundOverload_PreservesSqlArgumentsTypesAndMode(
        string propertyName, bool includeDigits, bool includeMode)
    {
        var input = CreateNumericInput();
        var valueOperand = Property(input, propertyName);
        var digitsOperand = Property(input, nameof(NumericInput.Digits));
        var mode = MidpointRounding.AwayFromZero;
        var sourceArguments = new List<Expression> { valueOperand };
        var parameterTypes = new List<Type> { valueOperand.Type };
        if (includeDigits)
        {
            sourceArguments.Add(digitsOperand);
            parameterTypes.Add(typeof(int));
        }
        if (includeMode)
        {
            sourceArguments.Add(Expression.Constant(mode));
            parameterTypes.Add(typeof(MidpointRounding));
        }
        var method = typeof(Math).GetMethod(nameof(Math.Round), parameterTypes.ToArray())!;

        var function = Assert.IsType<SqlMathFunctionExpression>(
            Convert(Expression.Call(method, sourceArguments)));

        var expectedMode = includeMode ? mode : MidpointRounding.ToEven;
        var expectedArgumentTypes = includeDigits
            ? new[] { valueOperand.Type, typeof(int) }
            : new[] { valueOperand.Type };
        AssertMathFunction(function, SqlMathFunction.Round, expectedArgumentTypes, expectedMode);
        AssertSourceBinding(
            function.Arguments[0],
            input.GetType().GetProperty(propertyName)!.GetValue(input)!,
            valueOperand,
            valueOperand.Type);
        if (includeDigits)
            AssertSourceBinding(function.Arguments[1], input.Digits, digitsOperand, typeof(int));
        Assert.Equal(includeDigits ? 2 : 1, function.Arguments.Count);
    }

    [Theory]
    [InlineData(MidpointRounding.ToEven)]
    [InlineData(MidpointRounding.AwayFromZero)]
    [InlineData(MidpointRounding.ToZero)]
    [InlineData(MidpointRounding.ToNegativeInfinity)]
    [InlineData(MidpointRounding.ToPositiveInfinity)]
    public void Convert_MathRoundConstantMode_PreservesModeOutsideSqlArguments(MidpointRounding mode)
    {
        var input = CreateNumericInput();
        var valueOperand = Property(input, nameof(NumericInput.Double));
        var method = typeof(Math).GetMethod(
            nameof(Math.Round), [typeof(double), typeof(MidpointRounding)])!;

        var function = Assert.IsType<SqlMathFunctionExpression>(
            Convert(Expression.Call(method, valueOperand, Expression.Constant(mode))));

        AssertMathFunction(function, SqlMathFunction.Round, [typeof(double)], mode);
        var argument = Assert.Single(function.Arguments);
        AssertSourceBinding(argument, input.Double, valueOperand, typeof(double));
    }

    [Fact]
    public void Convert_MathRoundVariableMode_RejectsNonConstantMode()
    {
        var input = CreateNumericInput();
        var valueOperand = Property(input, nameof(NumericInput.Double));
        var digitsOperand = Property(input, nameof(NumericInput.Digits));
        var modeOperand = Property(input, nameof(NumericInput.Mode));
        var method = typeof(Math).GetMethod(
            nameof(Math.Round), [typeof(double), typeof(int), typeof(MidpointRounding)])!;
        var expression = Expression.Call(method, valueOperand, digitsOperand, modeOperand);

        var exception = Assert.Throws<InvalidOperationException>(() => Convert(expression));

        Assert.Equal(
            "The MidpointRounding argument of Math.Round must be a constant written in the query.",
            exception.Message);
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

    private static void AssertMathFunction(
        SqlMathFunctionExpression expression,
        SqlMathFunction expectedFunction,
        IReadOnlyList<Type> expectedArgumentTypes,
        MidpointRounding? roundingMode)
    {
        Assert.Equal(SqlExpressionType.FunctionCall, expression.NodeType);
        Assert.Equal(expectedFunction, expression.Function);
        Assert.Equal(expectedFunction.ToString(), expression.FunctionName);
        Assert.Equal(expectedArgumentTypes, expression.ArgumentTypes);
        Assert.Equal(roundingMode, expression.RoundingMode);
    }

    private static NumericInput CreateNumericInput()
        => new(
            Int32: -42,
            Int64: -4_200_000_000L,
            Int16: -12,
            Decimal: -123.45m,
            Double: -123.45,
            Digits: 2,
            Mode: MidpointRounding.AwayFromZero);

    private sealed record NumericInput(
        int Int32,
        long Int64,
        short Int16,
        decimal Decimal,
        double Double,
        int Digits,
        MidpointRounding Mode);

    private sealed record DoubleInput(double First, double Second);
}
