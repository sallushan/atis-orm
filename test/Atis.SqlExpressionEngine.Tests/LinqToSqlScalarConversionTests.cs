using System.Linq.Expressions;
using Atis.Expressions;
using Atis.SqlExpressionEngine.Abstractions;
using Atis.SqlExpressionEngine.ExpressionConverters;
using Atis.SqlExpressionEngine.Services;
using Atis.SqlExpressionEngine.SqlExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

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
    {
        var reflection = new ReflectionService();
        var evaluator = new ExpressionEvaluator();
        var services = new ConverterServices(new Dictionary<Type, object>
        {
            [typeof(IReflectionService)] = reflection,
            [typeof(IExpressionEvaluator)] = evaluator,
            [typeof(ISqlExpressionFactory)] = new SqlExpressionFactory(),
            [typeof(ISqlDataTypeFactory)] = new SqlDataTypeFactory(),
            [typeof(ILambdaParameterToDataSourceMapper)] = new LambdaParameterToDataSourceMapper(),
            [typeof(ILogger)] = NullLogger.Instance,
            [typeof(IModel)] = new ScalarTestModel()
        });
        var factories = new LinqToSqlConverterFactoryProvider(reflection, evaluator, identityProvider, []);
        var treeConverter = new LinqToSqlExpressionTreeConverter(services, factories);
        return new LinqToSqlConverter(treeConverter, postProcessorProvider: null).Convert(expression);
    }

    private sealed record Filter(int? Minimum);

    private sealed class ConverterServices(IReadOnlyDictionary<Type, object> services)
        : IExpressionConverterDependencyProvider
    {
        public object GetDependencyRequired(Type type) => services[type];

        public T GetDependencyRequired<T>() => (T)GetDependencyRequired(typeof(T));
    }

    private sealed class ScalarTestModel : IModel
    {
        public bool CanBeEntity(Type type) => false;

        public EntityMetadata GetRequiredEntity(Type type)
            => throw new InvalidOperationException($"Scalar conversion unexpectedly requested an entity mapping for {type}.");
    }
}
