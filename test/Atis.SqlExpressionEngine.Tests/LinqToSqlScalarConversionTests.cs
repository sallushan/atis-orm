using System.Linq.Expressions;
using Atis.SqlExpressionEngine.Services;
using Atis.SqlExpressionEngine.SqlExpressions;

namespace Atis.SqlExpressionEngine.Tests;

public class LinqToSqlScalarConversionTests
{
    private readonly VariableIdentityProvider identityProvider = new();

    [Theory]
    [InlineData(42)]
    [InlineData("invoice")]
    [InlineData(null)]
    public void Convert_Constant_ReturnsLiteralWithOriginalValue(object? value)
    {
        var literal = Assert.IsType<SqlLiteralExpression>(Convert(Expression.Constant(value)));

        Assert.Equal(value, literal.LiteralValue);
    }

    [Theory]
    [InlineData(42)]
    [InlineData(null)]
    public void Convert_CapturedNullableMember_PreservesValueIdentityAndDeclaredType(int? value)
    {
        var captured = new Filter(value);
        Expression<Func<int?>> expression = () => captured.Minimum;

        var parameter = Assert.IsType<SqlParameterExpression>(Convert(expression.Body));

        Assert.Equal((object?)value, parameter.Value);
        Assert.Equal(identityProvider.GetIdentity(expression.Body), parameter.Identity);
        Assert.Equal(typeof(int?), parameter.ValueType);
    }

    [Fact]
    public void Convert_NullableValue_PreservesSourceOperandBinding()
    {
        int? amount = 9;
        Expression<Func<int>> expression = () => amount.Value;
        var sourceOperand = Assert.IsAssignableFrom<MemberExpression>(expression.Body).Expression!;

        var parameter = Assert.IsType<SqlParameterExpression>(Convert(expression.Body));

        Assert.Equal(SqlExpressionType.Parameter, parameter.NodeType);
        Assert.Equal(amount, parameter.Value);
        Assert.Equal(identityProvider.GetIdentity(sourceOperand), parameter.Identity);
        Assert.Equal(typeof(int?), parameter.ValueType);
    }

    [Fact]
    public void Convert_NumericGetValueOrDefault_CoalescesSourceBindingWithZero()
    {
        int? amount = 9;
        Expression<Func<int>> expression = () => amount.GetValueOrDefault();
        var sourceOperand = Assert.IsAssignableFrom<MethodCallExpression>(expression.Body).Object!;

        var coalesce = Assert.IsType<SqlBinaryExpression>(Convert(expression.Body));

        Assert.Equal(SqlExpressionType.Coalesce, coalesce.NodeType);
        var operand = Assert.IsType<SqlParameterExpression>(coalesce.Left);
        Assert.Equal(amount, operand.Value);
        Assert.Equal(identityProvider.GetIdentity(sourceOperand), operand.Identity);
        Assert.Equal(typeof(int?), operand.ValueType);
        Assert.Equal(0, Assert.IsType<SqlLiteralExpression>(coalesce.Right).LiteralValue);
    }

    [Fact]
    public void Convert_BooleanGetValueOrDefault_CoalescesSourceBindingWithFalse()
    {
        bool? enabled = true;
        Expression<Func<bool>> expression = () => enabled.GetValueOrDefault();
        var sourceOperand = Assert.IsAssignableFrom<MethodCallExpression>(expression.Body).Object!;

        var coalesce = Assert.IsType<SqlBinaryExpression>(Convert(expression.Body));

        Assert.Equal(SqlExpressionType.Coalesce, coalesce.NodeType);
        var operand = Assert.IsType<SqlParameterExpression>(coalesce.Left);
        Assert.Equal(enabled, operand.Value);
        Assert.Equal(identityProvider.GetIdentity(sourceOperand), operand.Identity);
        Assert.Equal(typeof(bool?), operand.ValueType);
        Assert.Equal(false, Assert.IsType<SqlLiteralExpression>(coalesce.Right).LiteralValue);
    }

    [Theory]
    [InlineData(42)]
    [InlineData(null)]
    public void Convert_NamedParameter_PreservesValueIdentityAndDeclaredType(int? value)
    {
        var source = SqlParam.Create<int?>("tenantId", value);

        var parameter = Assert.IsType<SqlParameterExpression>(Convert(source));

        Assert.Equal((object?)value, parameter.Value);
        Assert.Equal(source.Identity, parameter.Identity);
        Assert.Equal(typeof(int?), parameter.ValueType);
        Assert.Null(parameter.ContextKey);
    }

    [Fact]
    public void Convert_ContextualParameter_PreservesKeyIdentityAndDeclaredTypeWithoutBindingValue()
    {
        var source = SqlContext.Create<int>("tenantId");

        var parameter = Assert.IsType<SqlParameterExpression>(Convert(source));

        Assert.Equal("tenantId", parameter.ContextKey);
        Assert.Equal(source.Identity, parameter.Identity);
        Assert.Equal(typeof(int), parameter.ValueType);
        Assert.Null(parameter.Value);
    }

    [Fact]
    public void Convert_NamedAndContextualParametersWithSameKey_PreservesSeparateBindings()
    {
        var named = SqlParam.Create<int?>("tenantId", 42);
        var contextual = SqlContext.Create<int?>("tenantId");

        var comparison = Assert.IsType<SqlBinaryExpression>(Convert(Expression.Equal(named, contextual)));

        var namedParameter = Assert.IsType<SqlParameterExpression>(comparison.Left);
        var contextualParameter = Assert.IsType<SqlParameterExpression>(comparison.Right);
        Assert.NotEqual(namedParameter.Identity, contextualParameter.Identity);
        Assert.Equal(42, namedParameter.Value);
        Assert.Null(namedParameter.ContextKey);
        Assert.Null(contextualParameter.Value);
        Assert.Equal("tenantId", contextualParameter.ContextKey);
        Assert.Equal(typeof(int?), contextualParameter.ValueType);
    }

    [Theory]
    [InlineData(ExpressionType.Subtract, SqlExpressionType.Subtract)]
    [InlineData(ExpressionType.Modulo, SqlExpressionType.Modulus)]
    [InlineData(ExpressionType.GreaterThan, SqlExpressionType.GreaterThan)]
    public void Convert_BinaryOperator_PreservesOperatorAndOperandOrder(
        ExpressionType inputType, SqlExpressionType expectedType)
    {
        var expression = Expression.MakeBinary(inputType, Expression.Constant(9), Expression.Constant(4));

        var binary = Assert.IsType<SqlBinaryExpression>(Convert(expression));

        Assert.Equal(expectedType, binary.NodeType);
        Assert.Equal(9, Assert.IsType<SqlLiteralExpression>(binary.Left).LiteralValue);
        Assert.Equal(4, Assert.IsType<SqlLiteralExpression>(binary.Right).LiteralValue);
    }

    [Fact]
    public void Convert_LogicalNot_PreservesOperatorAndOperandBinding()
    {
        var enabled = true;
        Expression<Func<bool>> expression = () => !enabled;
        var sourceOperand = Assert.IsType<UnaryExpression>(expression.Body).Operand;

        var not = Assert.IsType<SqlNotExpression>(Convert(expression.Body));

        Assert.Equal(SqlExpressionType.Not, not.NodeType);
        var operand = Assert.IsType<SqlParameterExpression>(not.Operand);
        Assert.Equal(enabled, operand.Value);
        Assert.Equal(identityProvider.GetIdentity(sourceOperand), operand.Identity);
        Assert.Equal(typeof(bool), operand.ValueType);
    }

    [Fact]
    public void Convert_NumericNegation_PreservesOperatorAndOperandBinding()
    {
        var amount = 9;
        Expression<Func<int>> expression = () => -amount;
        var sourceOperand = Assert.IsType<UnaryExpression>(expression.Body).Operand;

        var negate = Assert.IsType<SqlNegateExpression>(Convert(expression.Body));

        Assert.Equal(SqlExpressionType.Negate, negate.NodeType);
        var operand = Assert.IsType<SqlParameterExpression>(negate.Operand);
        Assert.Equal(amount, operand.Value);
        Assert.Equal(identityProvider.GetIdentity(sourceOperand), operand.Identity);
        Assert.Equal(typeof(int), operand.ValueType);
    }

    [Fact]
    public void Convert_Conditional_PreservesTestAndBothBranches()
    {
        var score = 9;
        Expression<Func<string>> expression = () => score > 4 ? "high" : "low";

        var conditional = Assert.IsType<SqlConditionalExpression>(Convert(expression.Body));

        var test = Assert.IsType<SqlBinaryExpression>(conditional.Test);
        Assert.Equal(SqlExpressionType.GreaterThan, test.NodeType);
        Assert.Equal(9, Assert.IsType<SqlParameterExpression>(test.Left).Value);
        Assert.Equal(4, Assert.IsType<SqlLiteralExpression>(test.Right).LiteralValue);
        Assert.Equal("high", Assert.IsType<SqlLiteralExpression>(conditional.IfTrue).LiteralValue);
        Assert.Equal("low", Assert.IsType<SqlLiteralExpression>(conditional.IfFalse).LiteralValue);
    }

    [Fact]
    public void Convert_DateTimeYear_PreservesDatePartAndSourceOperandBinding()
    {
        var date = new DateTime(2024, 1, 1, 10, 5, 30);
        Expression<Func<int>> expression = () => date.Year;
        var sourceOperand = Assert.IsAssignableFrom<MemberExpression>(expression.Body).Expression!;

        var datePart = Assert.IsType<SqlDatePartExpression>(Convert(expression.Body));

        Assert.Equal(SqlExpressionType.DatePart, datePart.NodeType);
        Assert.Equal(SqlDatePart.Year, datePart.DatePart);
        AssertDateTimeSourceBinding(datePart.DateExpression, date, sourceOperand);
    }

    [Fact]
    public void Convert_DateTimeDayOfWeek_PreservesWeekDayPartAndSourceOperandBinding()
    {
        var date = new DateTime(2024, 1, 1, 10, 5, 30);
        Expression<Func<DayOfWeek>> expression = () => date.DayOfWeek;
        var sourceOperand = Assert.IsAssignableFrom<MemberExpression>(expression.Body).Expression!;

        var datePart = Assert.IsType<SqlDatePartExpression>(Convert(expression.Body));

        Assert.Equal(SqlExpressionType.DatePart, datePart.NodeType);
        Assert.Equal(SqlDatePart.WeekDay, datePart.DatePart);
        AssertDateTimeSourceBinding(datePart.DateExpression, date, sourceOperand);
    }

    [Fact]
    public void Convert_DateTimeDate_PreservesSourceOperandBindingAndDateTypeMetadata()
    {
        var date = new DateTime(2024, 1, 1, 10, 5, 30);
        Expression<Func<DateTime>> expression = () => date.Date;
        var sourceOperand = Assert.IsAssignableFrom<MemberExpression>(expression.Body).Expression!;

        var cast = Assert.IsType<SqlCastExpression>(Convert(expression.Body));

        Assert.Equal(SqlExpressionType.Cast, cast.NodeType);
        AssertDateTimeSourceBinding(cast.Expression, date, sourceOperand);
        Assert.Equal(typeof(DateTime), cast.SqlDataType.ClrType);
        Assert.Equal(SqlDataTypeNames.Date, cast.SqlDataType.DbType);
        Assert.False(cast.SqlDataType.IsNullable);
        Assert.Null(cast.SqlDataType.Length);
        Assert.Null(cast.SqlDataType.Precision);
        Assert.Null(cast.SqlDataType.Scale);
        Assert.False(cast.SqlDataType.IsUnicode);
        Assert.False(cast.SqlDataType.UseMaxLength);
    }

    [Theory]
    [InlineData(nameof(DateTime.AddYears), SqlDatePart.Year, nameof(DateAddInput.IntegerInterval))]
    [InlineData(nameof(DateTime.AddMonths), SqlDatePart.Month, nameof(DateAddInput.IntegerInterval))]
    [InlineData(nameof(DateTime.AddDays), SqlDatePart.Day, nameof(DateAddInput.FloatingInterval))]
    [InlineData(nameof(DateTime.AddHours), SqlDatePart.Hour, nameof(DateAddInput.FloatingInterval))]
    [InlineData(nameof(DateTime.AddMinutes), SqlDatePart.Minute, nameof(DateAddInput.FloatingInterval))]
    [InlineData(nameof(DateTime.AddSeconds), SqlDatePart.Second, nameof(DateAddInput.FloatingInterval))]
    [InlineData(nameof(DateTime.AddMilliseconds), SqlDatePart.Millisecond, nameof(DateAddInput.FloatingInterval))]
    [InlineData(nameof(DateTime.AddTicks), SqlDatePart.Tick, nameof(DateAddInput.TickInterval))]
    public void Convert_DateTimeAddMethod_PreservesDatePartOperandOrderAndSourceBindings(
        string methodName, SqlDatePart expectedDatePart, string intervalPropertyName)
    {
        var input = new DateAddInput(
            new DateTime(2024, 1, 1, 10, 5, 30),
            IntegerInterval: 2,
            FloatingInterval: 2.5,
            TickInterval: 25L);
        var inputExpression = Expression.Constant(input);
        var dateOperand = Expression.Property(inputExpression, nameof(DateAddInput.Date));
        var intervalProperty = input.GetType().GetProperty(intervalPropertyName)!;
        var intervalOperand = Expression.Property(inputExpression, intervalProperty);
        var method = typeof(DateTime).GetMethod(methodName, [intervalOperand.Type])!;
        var expression = Expression.Call(dateOperand, method, intervalOperand);

        var dateAdd = Assert.IsType<SqlDateAddExpression>(Convert(expression));

        Assert.Equal(SqlExpressionType.DateAdd, dateAdd.NodeType);
        Assert.Equal(expectedDatePart, dateAdd.DatePart);
        AssertSourceBinding(dateAdd.DateExpression, input.Date, dateOperand, typeof(DateTime));
        AssertSourceBinding(
            dateAdd.Interval,
            intervalProperty.GetValue(input)!,
            intervalOperand,
            intervalOperand.Type);
    }

    [Fact]
    public void Convert_ArrayInitializer_PreservesLiteralAndCapturedElementsInOrder()
    {
        var captured = 12;
        Expression<Func<int[]>> expression = () => new[] { 7, captured };

        var collection = Assert.IsType<SqlCollectionExpression>(Convert(expression.Body));

        Assert.Collection(collection.SqlExpressions,
            element => Assert.Equal(7, Assert.IsType<SqlLiteralExpression>(element).LiteralValue),
            element => Assert.Equal(12, Assert.IsType<SqlParameterExpression>(element).Value));
    }

    [Fact]
    public void Convert_ArrayByLength_RejectsBoundsAsCollectionValues()
    {
        Expression<Func<int[]>> expression = () => new int[3];

        var exception = Assert.Throws<InvalidOperationException>(() => Convert(expression.Body));

        Assert.Contains("creates an array by length", exception.Message);
    }

    private SqlExpression Convert(Expression expression)
        => LinqToSqlTestConverter.Convert(expression, identityProvider: identityProvider);

    private void AssertDateTimeSourceBinding(
        SqlExpression sqlExpression, DateTime value, Expression sourceOperand)
        => AssertSourceBinding(sqlExpression, value, sourceOperand, typeof(DateTime));

    private void AssertSourceBinding(
        SqlExpression sqlExpression, object value, Expression sourceOperand, Type valueType)
    {
        var parameter = Assert.IsType<SqlParameterExpression>(sqlExpression);
        Assert.Equal(value, parameter.Value);
        Assert.Equal(identityProvider.GetIdentity(sourceOperand), parameter.Identity);
        Assert.Equal(valueType, parameter.ValueType);
    }

    private sealed record Filter(int? Minimum);

    private sealed record DateAddInput(
        DateTime Date, int IntegerInterval, double FloatingInterval, long TickInterval);
}
