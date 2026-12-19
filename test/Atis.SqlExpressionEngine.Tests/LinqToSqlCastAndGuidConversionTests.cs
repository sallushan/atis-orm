using System.Linq.Expressions;
using Atis.Expressions;
using Atis.SqlExpressionEngine.Abstractions;
using Atis.SqlExpressionEngine.ExpressionConverters;
using Atis.SqlExpressionEngine.ExpressionExtensions;
using Atis.SqlExpressionEngine.Services;
using Atis.SqlExpressionEngine.SqlExpressions;
using Atis.SqlExpressionEngine.Visitors;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Atis.SqlExpressionEngine.Tests;

/// <summary>
///     Type conversion and generated values: <c>(T)x</c> and <c>x as T</c>, <c>Cast&lt;T&gt;()</c> on a query,
///     and <see cref="Guid.NewGuid"/>, plus the <see cref="SqlCastExpression"/> and
///     <see cref="SqlNewGuidExpression"/> nodes. Preprocessors that rewrite conversions are not under test here.
/// </summary>
public class LinqToSqlCastAndGuidConversionTests
{
    private static readonly EntityMetadata EmployeeMapping = new(
        typeof(Employee),
        new SqlTable("employees"),
        [
            new TableColumn("employee_id", nameof(Employee.Id)),
            new TableColumn("employee_name", nameof(Employee.Name))
        ],
        new Dictionary<string, NavigationInfo>(),
        new Dictionary<string, LambdaExpression>());

    private static readonly IConverterDependencies Dependencies = new FakeDependencies();

    private readonly VariableIdentityProvider identityProvider = new();

    // ---- (T)x and x as T: CastExpressionConverter ----

    [Fact]
    public void Convert_CastOfCapturedVariable_KeepsTheVariableAsTheSameParameter()
    {
        var amount = 5;
        Expression<Func<int>> plain = () => amount;
        Expression<Func<long>> widened = () => (long)amount;
        var cast = Assert.IsAssignableFrom<UnaryExpression>(widened.Body);
        Assert.Equal(ExpressionType.Convert, cast.NodeType);

        var parameter = Assert.IsType<SqlParameterExpression>(Convert(cast));

        // The cast is invisible in SQL: the value is bound as it was captured, under the operand's identity.
        Assert.Equal(5, parameter.Value);
        Assert.Equal(identityProvider.GetIdentity(cast.Operand), parameter.Identity);
        Assert.Equal(typeof(int), parameter.ValueType);
        Assert.Equal(identityProvider.GetIdentity(plain.Body), parameter.Identity);
    }

    [Fact]
    public void Convert_CastOfConstant_ReturnsTheLiteralUnchanged()
    {
        var literal = Assert.IsType<SqlLiteralExpression>(
            Convert(Expression.Convert(Expression.Constant(7), typeof(object))));

        Assert.Equal(7, literal.LiteralValue);
    }

    [Fact]
    public void Convert_AsOperatorOnCapturedVariable_ReturnsTheOperandBinding()
    {
        object boxed = "invoice";
        Expression<Func<string?>> expression = () => boxed as string;
        var asExpression = Assert.IsAssignableFrom<UnaryExpression>(expression.Body);
        Assert.Equal(ExpressionType.TypeAs, asExpression.NodeType);

        var parameter = Assert.IsType<SqlParameterExpression>(Convert(asExpression));

        Assert.Equal("invoice", parameter.Value);
        Assert.Equal(identityProvider.GetIdentity(asExpression.Operand), parameter.Identity);
    }

    [Fact]
    public void Convert_CastOfNullableToItsUnderlyingType_KeepsNullableValueBinding()
    {
        int? amount = null;
        Expression<Func<int>> expression = () => (int)amount!;
        var cast = Assert.IsAssignableFrom<UnaryExpression>(expression.Body);

        var parameter = Assert.IsType<SqlParameterExpression>(Convert(cast));

        Assert.Null(parameter.Value);
        Assert.Equal(typeof(int?), parameter.ValueType);
        Assert.Equal(identityProvider.GetIdentity(cast.Operand), parameter.Identity);
    }

    [Fact]
    public void Convert_NestedCasts_ReduceToTheInnermostOperand()
    {
        var amount = 5;
        Expression<Func<int>> source = () => amount;
        var nested = Expression.Convert(Expression.Convert(source.Body, typeof(long)), typeof(object));

        var parameter = Assert.IsType<SqlParameterExpression>(Convert(nested));

        Assert.Equal(5, parameter.Value);
        Assert.Equal(identityProvider.GetIdentity(source.Body), parameter.Identity);
    }

    [Fact]
    public void Convert_CastInsideBinaryOperand_LeavesTheComparisonShapeAlone()
    {
        var minimum = 3;
        var comparison = Expression.GreaterThan(
            Expression.Constant(10L),
            Expression.Convert(Expression.Constant(minimum), typeof(long)));

        var result = Assert.IsType<SqlBinaryExpression>(Convert(comparison));

        Assert.Equal(SqlExpressionType.GreaterThan, result.NodeType);
        Assert.Equal(10L, Assert.IsType<SqlLiteralExpression>(result.Left).LiteralValue);
        Assert.Equal(3, Assert.IsType<SqlLiteralExpression>(result.Right).LiteralValue);
    }

    [Theory]
    [InlineData(ExpressionType.Convert, true)]
    [InlineData(ExpressionType.TypeAs, true)]
    [InlineData(ExpressionType.ConvertChecked, false)]
    [InlineData(ExpressionType.Negate, false)]
    [InlineData(ExpressionType.Not, false)]
    [InlineData(ExpressionType.Quote, false)]
    public void CastExpressionConverterFactory_TryCreate_ClaimsOnlyConvertAndTypeAs(
        ExpressionType nodeType, bool expected)
    {
        var factory = new CastExpressionConverterFactory();
        var operand = nodeType == ExpressionType.Not
            ? (Expression)Expression.Constant(true)
            : Expression.Constant(1);
        var unary = nodeType switch
        {
            ExpressionType.Convert => Expression.Convert(operand, typeof(object)),
            ExpressionType.TypeAs => Expression.TypeAs(Expression.Constant("a", typeof(object)), typeof(string)),
            ExpressionType.ConvertChecked => Expression.ConvertChecked(operand, typeof(long)),
            ExpressionType.Negate => Expression.Negate(operand),
            ExpressionType.Not => Expression.Not(operand),
            _ => (Expression)Expression.Quote(Expression.Lambda<Func<int>>(operand))
        };

        var created = factory.TryCreate(Dependencies, unary, [], out var converter);

        Assert.Equal(expected, created);
        Assert.Equal(expected, converter is not null);
    }

    [Fact]
    public void CastExpressionConverterFactory_TryCreate_DeclinesNonUnaryExpressions()
    {
        var created = new CastExpressionConverterFactory().TryCreate(Dependencies, Expression.Constant(1), [], out var converter);

        Assert.False(created);
        Assert.Null(converter);
    }

    // ---- Cast<T>() on a query: CastQueryMethodExpressionConverter ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Convert_QueryCast_ReturnsTheSourceQueryUnchanged(bool useEnumerableCast)
    {
        var plain = Assert.IsType<SqlDerivedTableExpression>(
            LinqToSqlTestConverter.Convert(Employees().Expression, EmployeeMapping));
        var cast = useEnumerableCast
            ? Expression.Call(
                typeof(Enumerable).GetMethod(nameof(Enumerable.Cast))!.MakeGenericMethod(typeof(object)),
                Employees().Expression)
            : Employees().Cast<object>().Expression;

        var result = Assert.IsType<SqlDerivedTableExpression>(
            LinqToSqlTestConverter.Convert(cast, EmployeeMapping));

        // Cast is a CLR-only concept: no extra query level, no projection, no filter.
        Assert.Equal("employees", Assert.IsType<SqlTableExpression>(result.FromSource.QuerySource).SqlTable.TableName);
        Assert.Null(result.WhereClause);
        Assert.Equal(
            plain.SelectColumnCollection.SelectColumns.Select(column => column.Alias),
            result.SelectColumnCollection.SelectColumns.Select(column => column.Alias));
    }

    [Fact]
    public void Convert_QueryCastAfterWhere_KeepsThePredicateOnTheSameQuery()
    {
        var minimum = 10;
        var query = Employees().Where(employee => employee.Id > minimum).Cast<object>();

        var result = Assert.IsType<SqlDerivedTableExpression>(
            LinqToSqlTestConverter.Convert(query.Expression, EmployeeMapping));

        Assert.IsType<SqlTableExpression>(result.FromSource.QuerySource);
        var condition = Assert.Single(result.WhereClause.FilterConditions);
        var predicate = Assert.IsType<SqlBinaryExpression>(condition.Predicate);
        Assert.Equal(SqlExpressionType.GreaterThan, predicate.NodeType);
        Assert.Equal(10, Assert.IsType<SqlParameterExpression>(predicate.Right).Value);
    }

    [Fact]
    public void Convert_QueryCastOfNonQuerySource_IsRejected()
    {
        var numbers = new object[] { 1, 2 };
        var cast = Expression.Call(
            typeof(Enumerable).GetMethod(nameof(Enumerable.Cast))!.MakeGenericMethod(typeof(int)),
            Expression.Constant(numbers));

        var exception = Assert.Throws<InvalidOperationException>(() => Convert(cast));

        Assert.Contains(nameof(SqlSelectExpression), exception.Message);
    }

    [Theory]
    [InlineData(nameof(Queryable.Cast), typeof(Queryable), true)]
    [InlineData(nameof(Enumerable.Cast), typeof(Enumerable), true)]
    [InlineData(nameof(Queryable.OfType), typeof(Queryable), false)]
    [InlineData(nameof(Enumerable.OfType), typeof(Enumerable), false)]
    public void CastQueryMethodFactory_TryCreate_ClaimsOnlyCast(string name, Type declaringType, bool expected)
    {
        var method = declaringType.GetMethod(name)!.MakeGenericMethod(typeof(object));
        var argument = declaringType == typeof(Queryable)
            ? Employees().Expression
            : (Expression)Expression.Constant(Array.Empty<object>());
        var call = Expression.Call(method, argument);

        var created = new CastQueryMethodExpressionConverterFactory().TryCreate(Dependencies, call, [], out var converter);

        Assert.Equal(expected, created);
        Assert.Equal(expected, converter is not null);
    }

    [Fact]
    public void CastQueryMethodFactory_TryCreate_DeclinesAMethodNamedCastOnAnotherType()
    {
        var method = typeof(NotLinq).GetMethod(nameof(NotLinq.Cast))!;
        var call = Expression.Call(method, Expression.Constant(1));

        var created = new CastQueryMethodExpressionConverterFactory().TryCreate(Dependencies, call, [], out var converter);

        Assert.False(created);
        Assert.Null(converter);
    }

    // ---- Guid.NewGuid: GuidNewConverter ----

    [Fact]
    public void Convert_GuidNewGuid_ReturnsTheNewIdNode()
    {
        Expression<Func<Guid>> expression = () => Guid.NewGuid();

        var result = Assert.IsType<SqlNewGuidExpression>(Convert(expression.Body));

        Assert.Equal(SqlExpressionType.NewGuid, result.NodeType);
        Assert.Equal("newId()", result.ToString());
    }

    [Fact]
    public void Convert_GuidNewGuid_IsNeverEvaluatedOnTheClient()
    {
        Expression<Func<Guid>> expression = () => Guid.NewGuid();

        // Not a literal or a parameter: the database must generate one value per row.
        var result = Convert(expression.Body);

        Assert.IsNotType<SqlLiteralExpression>(result);
        Assert.IsNotType<SqlParameterExpression>(result);
    }

    [Fact]
    public void Convert_TwoGuidNewGuidCalls_ProduceIndependentNodes()
    {
        Expression<Func<bool>> expression = () => Guid.NewGuid() == Guid.NewGuid();

        var comparison = Assert.IsType<SqlBinaryExpression>(Convert(expression.Body));

        Assert.Equal(SqlExpressionType.Equal, comparison.NodeType);
        var left = Assert.IsType<SqlNewGuidExpression>(comparison.Left);
        var right = Assert.IsType<SqlNewGuidExpression>(comparison.Right);
        Assert.NotSame(left, right);
    }

    [Fact]
    public void Convert_GuidNewGuidInsideCast_StaysANewIdNode()
    {
        var cast = Expression.Convert(Expression.Call(typeof(Guid).GetMethod(nameof(Guid.NewGuid))!), typeof(object));

        Assert.IsType<SqlNewGuidExpression>(Convert(cast));
    }

    [Fact]
    public void GuidNewConverterFactory_TryCreate_ClaimsOnlyGuidNewGuid()
    {
        var factory = new GuidNewConverterFactory();
        var newGuid = Expression.Call(typeof(Guid).GetMethod(nameof(Guid.NewGuid))!);
        var parse = Expression.Call(typeof(Guid).GetMethod(nameof(Guid.Parse), [typeof(string)])!, Expression.Constant(Guid.Empty.ToString()));
        var lookalike = Expression.Call(typeof(NotGuid).GetMethod(nameof(NotGuid.NewGuid))!);

        Assert.True(factory.TryCreate(Dependencies, newGuid, [], out var converter));
        Assert.NotNull(converter);
        Assert.False(factory.TryCreate(Dependencies, parse, [], out var parseConverter));
        Assert.Null(parseConverter);
        Assert.False(factory.TryCreate(Dependencies, lookalike, [], out var lookalikeConverter));
        Assert.Null(lookalikeConverter);
        Assert.False(factory.TryCreate(Dependencies, Expression.Constant(Guid.Empty), [], out var constantConverter));
        Assert.Null(constantConverter);
    }

    // ---- SqlCastExpression and ISqlDataType ----

    [Fact]
    public void SqlCastExpression_ExposesOperandAndDataTypeMetadata()
    {
        var operand = new SqlLiteralExpression(1);
        var dataType = new SqlDataTypeFactory().CreateNonUnicodeString(20);

        var cast = new SqlCastExpression(operand, dataType);

        Assert.Equal(SqlExpressionType.Cast, cast.NodeType);
        Assert.Same(operand, cast.Expression);
        Assert.Same(dataType, cast.SqlDataType);
        Assert.Contains(" as NonUnicodeString)", cast.ToString());
        Assert.StartsWith("cast(", cast.ToString());
    }

    [Fact]
    public void SqlCastExpression_NullArguments_AreRejected()
    {
        var dataType = new SqlDataTypeFactory().CreateDate();

        Assert.Equal("expression",
            Assert.Throws<ArgumentNullException>(() => new SqlCastExpression(null!, dataType)).ParamName);
        Assert.Equal("sqlDataType",
            Assert.Throws<ArgumentNullException>(() => new SqlCastExpression(new SqlLiteralExpression(1), null!)).ParamName);
    }

    [Fact]
    public void SqlCastExpression_Update_ReturnsSameInstanceUnlessOperandChanged()
    {
        var operand = new SqlLiteralExpression(1);
        var dataType = new SqlDataTypeFactory().CreateDate();
        var cast = new SqlCastExpression(operand, dataType);

        Assert.Same(cast, cast.Update(operand));

        var replacement = new SqlLiteralExpression(2);
        var changed = cast.Update(replacement);
        Assert.NotSame(cast, changed);
        Assert.Same(replacement, changed.Expression);
        Assert.Same(dataType, changed.SqlDataType);
    }

    [Fact]
    public void SqlCastExpression_Update_NullOperandIsRejectedByTheConstructorGuard()
    {
        var cast = new SqlCastExpression(new SqlLiteralExpression(1), new SqlDataTypeFactory().CreateDate());

        Assert.Throws<ArgumentNullException>(() => cast.Update(null!));
    }

    [Fact]
    public void SqlCastExpression_Visitor_RebuildsOnlyWhenTheOperandIsReplaced()
    {
        var operand = new SqlLiteralExpression(1);
        var cast = new SqlCastExpression(operand, new SqlDataTypeFactory().CreateDate());
        var replacement = new SqlLiteralExpression(9);

        Assert.Same(cast, new IdentityVisitor().Visit(cast));

        var rewritten = Assert.IsType<SqlCastExpression>(new LiteralVisitor(replacement).Visit(cast));
        Assert.Same(replacement, rewritten.Expression);
        Assert.Same(cast.SqlDataType, rewritten.SqlDataType);
    }

    [Fact]
    public void SqlDataTypeFactory_CreateDate_DescribesANonNullableDateOnlyType()
    {
        var date = new SqlDataTypeFactory().CreateDate();

        Assert.Equal(typeof(DateTime), date.ClrType);
        Assert.Equal(SqlDataTypeNames.Date, date.DbType);
        Assert.False(date.IsNullable);
        Assert.False(date.IsUnicode);
        Assert.False(date.UseMaxLength);
        Assert.Null(date.Length);
        Assert.Null(date.Precision);
        Assert.Null(date.Scale);
    }

    [Theory]
    [InlineData(50, 50, false)]
    [InlineData(1, 1, false)]
    [InlineData(0, null, true)]
    [InlineData(-1, null, true)]
    public void SqlDataTypeFactory_CreateNonUnicodeString_UsesMaxLengthWhenLengthIsNotPositive(
        int requested, int? expectedLength, bool expectedMax)
    {
        var text = new SqlDataTypeFactory().CreateNonUnicodeString(requested);

        Assert.Equal(typeof(string), text.ClrType);
        Assert.Equal(SqlDataTypeNames.NonUnicodeString, text.DbType);
        Assert.Equal(expectedLength, text.Length);
        Assert.Equal(expectedMax, text.UseMaxLength);
        Assert.False(text.IsUnicode);
        Assert.False(text.IsNullable);
        Assert.Null(text.Precision);
        Assert.Null(text.Scale);
    }

    [Fact]
    public void SqlDataType_Equality_ComparesEveryDescribingProperty()
    {
        var factory = new SqlDataTypeFactory();
        var text = factory.CreateNonUnicodeString(10);

        Assert.Equal(text, factory.CreateNonUnicodeString(10));
        Assert.Equal(text.GetHashCode(), factory.CreateNonUnicodeString(10).GetHashCode());
        Assert.NotEqual(text, factory.CreateNonUnicodeString(11));
        Assert.NotEqual(text, factory.CreateNonUnicodeString(-1));
        Assert.NotEqual(text, factory.CreateDate());
        Assert.NotEqual(text, new SqlDataType(typeof(string), SqlDataTypeNames.NonUnicodeString, 10, true, false, null, null, false));
        Assert.NotEqual(text, new SqlDataType(typeof(string), SqlDataTypeNames.NonUnicodeString, 10, false, true, null, null, false));
        Assert.NotEqual(text, new SqlDataType(typeof(string), SqlDataTypeNames.NonUnicodeString, 10, false, false, 5, null, false));
        Assert.NotEqual(text, new SqlDataType(typeof(string), SqlDataTypeNames.NonUnicodeString, 10, false, false, null, 2, false));
        Assert.False(text.Equals(null));
        Assert.False(text.Equals("NonUnicodeString"));
    }

    // ---- SqlNewGuidExpression ----

    [Fact]
    public void SqlNewGuidExpression_Visitor_ReturnsTheSameLeafNode()
    {
        var node = new SqlNewGuidExpression();

        Assert.Same(node, new IdentityVisitor().Visit(node));
        Assert.Same(node, new LiteralVisitor(new SqlLiteralExpression(0)).Visit(node));
    }

    private SqlExpression Convert(Expression expression)
        => LinqToSqlTestConverter.Convert(expression, EmployeeMapping, identityProvider);

    private static IQueryable<Employee> Employees()
        => new EnumerableQuery<Employee>(new QueryRootExpression(typeof(Employee)));

    private sealed record Employee(int Id, string Name);

    /// <summary>Just enough of the dependency container for a factory to build a converter.</summary>
    private sealed class FakeDependencies : IConverterDependencies
    {
        private readonly Dictionary<Type, object> services = new()
        {
            [typeof(ISqlExpressionFactory)] = new SqlExpressionFactory(),
            [typeof(IReflectionService)] = new ReflectionService(),
            [typeof(ILambdaParameterToDataSourceMapper)] = new LambdaParameterToDataSourceMapper(),
            [typeof(ILogger)] = NullLogger.Instance
        };

        public T GetRequired<T>() where T : class => (T)services[typeof(T)];

        public bool TryGetValue<T>(out T value) where T : class
        {
            var found = services.TryGetValue(typeof(T), out var service);
            value = (T)service!;
            return found;
        }

        public bool ContainsType(Type type) => services.ContainsKey(type);
    }

    private static class NotLinq
    {
        public static int Cast(int value) => value;
    }

    private static class NotGuid
    {
        public static Guid NewGuid() => Guid.Empty;
    }

    private sealed class IdentityVisitor : SqlExpressionVisitor;

    private sealed class LiteralVisitor(SqlExpression replacement) : SqlExpressionVisitor
    {
        protected override SqlExpression VisitSqlLiteral(SqlLiteralExpression node) => replacement;
    }
}
