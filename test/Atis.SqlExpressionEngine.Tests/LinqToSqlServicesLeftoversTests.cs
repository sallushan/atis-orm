using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using Atis.Expressions;
using Atis.SqlExpressionEngine.Abstractions;
using Atis.SqlExpressionEngine.Exceptions;
using Atis.SqlExpressionEngine.ExpressionExtensions;
using Atis.SqlExpressionEngine.Internal;
using Atis.SqlExpressionEngine.Postprocessors;
using Atis.SqlExpressionEngine.Preprocessors;
using Atis.SqlExpressionEngine.Services;
using Atis.SqlExpressionEngine.SqlExpressions;

namespace Atis.SqlExpressionEngine.Tests;

/// <summary>
///     The paths under <c>Services/</c>, <c>Internal/</c>, <c>Postprocessors/</c>, <c>ExpressionExtensions/</c>,
///     <c>Exceptions/</c> and the root helpers (<see cref="ExtensionMethods"/>, <see cref="WhereBuilder"/>,
///     <see cref="QueryExtensions"/>) that no other test file reached (found with a line coverage run). The groups:
///     the postprocessor loop and the EXISTS postprocessor, the convention <see cref="Model"/>,
///     <see cref="VariableIdentityProvider"/>, <see cref="ReflectionService"/>, the small services, the value object
///     paths of Insert/Update and <c>SelectFields</c>, the internal helpers, <see cref="NamedParameterExpression"/>,
///     the exceptions, the root extension methods, the marker methods, and the argument guards and call building of
///     <see cref="QueryExtensions"/> (through a provider that only records what it is given). Inputs come from
///     converting a real query where one produces them; the rest are built by hand.
/// </summary>
public class LinqToSqlServicesLeftoversTests
{
    private static readonly SqlTable EmployeesTable = new("employees");
    private static readonly SqlTable DepartmentsTable = new("departments");
    private static readonly SqlTable CustomersTable = new("customers");

    private static readonly TableColumn[] EmployeeColumns =
    [
        new("employee_id", nameof(Employee.Id), true),
        new("employee_name", nameof(Employee.Name)),
        new("department_id", nameof(Employee.DepartmentId))
    ];

    private static readonly TableColumn[] DepartmentColumns =
    [
        new("department_id", nameof(Department.Id), true),
        new("department_title", nameof(Department.Title))
    ];

    // A value object (Address) is stored as columns of the customer's own table, keyed by a dotted property name.
    private static readonly TableColumn[] CustomerColumns =
    [
        new("customer_id", nameof(Customer.Id), true),
        new("customer_name", nameof(Customer.Name)),
        new("address_city", "Address.City"),
        new("address_street", "Address.Street")
    ];

    private static readonly EntityMetadata EmployeeMapping = new(
        typeof(Employee), EmployeesTable, EmployeeColumns,
        new Dictionary<string, NavigationInfo>(), new Dictionary<string, LambdaExpression>());

    private static readonly EntityMetadata DepartmentMapping = new(
        typeof(Department), DepartmentsTable, DepartmentColumns,
        new Dictionary<string, NavigationInfo>(), new Dictionary<string, LambdaExpression>());

    private static readonly EntityMetadata CustomerMapping = new(
        typeof(Customer), CustomersTable, CustomerColumns,
        new Dictionary<string, NavigationInfo>(), new Dictionary<string, LambdaExpression>());

    private static readonly SqlExpressionFactory Factory = new();

    private static IQueryable<Employee> Employees()
        => new EnumerableQuery<Employee>(new QueryRootExpression(typeof(Employee)));

    private static IQueryable<Customer> Customers()
        => new EnumerableQuery<Customer>(new QueryRootExpression(typeof(Customer)));

    private static IQueryable<Department> Departments()
        => new EnumerableQuery<Department>(new QueryRootExpression(typeof(Department)));

    /// <summary>The provider a lambda body uses for <c>Db.DataSet&lt;T&gt;()</c>; the query root normalizer turns that into a root.</summary>
    private static IQueryProvider Db => Employees().Provider;

    // ---- SqlExpressionPostprocessorProvider ----

    [Fact]
    public void PostprocessorProvider_WithNoPostprocessors_ReturnsTheExpressionUnchanged()
    {
        var expression = new SqlLiteralExpression(1);

        Assert.Same(expression, new SqlExpressionPostprocessorProvider(postprocessors: null!).Postprocess(expression));
        Assert.Same(expression, new SqlExpressionPostprocessorProvider([]).Postprocess(expression));
    }

    [Fact]
    public void PostprocessorProvider_RunsEveryPostprocessorAgainUntilNoneChangesTheExpression_InitializingEachBeforeEveryRun()
    {
        var first = new CountdownPostprocessor(changes: 3);
        var second = new CountdownPostprocessor(changes: 1);
        var provider = new SqlExpressionPostprocessorProvider([first, second]);

        var result = provider.Postprocess(new SqlLiteralExpression(0));

        // Pass 1: both change. Pass 2 and 3: the first changes. Pass 4: nothing changes, so the loop ends.
        Assert.Equal(4, Assert.IsType<SqlLiteralExpression>(result).LiteralValue);
        Assert.Equal(4, first.Initialized);
        Assert.Equal(4, second.Initialized);
    }

    [Fact]
    public void PostprocessorProvider_WhenAPostprocessorNeverSettles_ThrowsWithTheLimit()
    {
        var provider = new SqlExpressionPostprocessorProvider([new CountdownPostprocessor(changes: int.MaxValue)], maxIterations: 3);

        var exception = Assert.Throws<PostprocessingThresholdExceededException>(() => provider.Postprocess(new SqlLiteralExpression(0)));

        Assert.Equal("Post processing of SqlExpression exceeded the maximum number of iterations (3).", exception.Message);
    }

    [Fact]
    public void PostprocessorProvider_WhenTheLastAllowedPassChangesNothing_ReturnsTheResult()
    {
        // Two changing passes and a third that changes nothing: the expression settled within three passes.
        var provider = new SqlExpressionPostprocessorProvider([new CountdownPostprocessor(changes: 2)], maxIterations: 3);

        var result = provider.Postprocess(new SqlLiteralExpression(0));

        Assert.Equal(2, Assert.IsType<SqlLiteralExpression>(result).LiteralValue);
    }

    // ---- ExistsToQueryPostprocessor ----

    [Fact]
    public void ExistsToQuery_Constructor_RejectsANullFactory()
    {
        Assert.Equal("sqlFactory", Assert.Throws<ArgumentNullException>(() => new ExistsToQueryPostprocessor(null!)).ParamName);
    }

    [Fact]
    public void ExistsToQuery_AnAnyAtTheTop_BecomesAQueryWithTheExistsAsItsOnlyColumn()
    {
        var any = Expression.Call(typeof(Queryable), nameof(Queryable.Any), [typeof(Employee)], Employees().Where(e => e.Id > 1).Expression);
        var exists = Assert.IsType<SqlExistsExpression>(ConvertExpression(any));
        var postprocessor = new ExistsToQueryPostprocessor(Factory);
        postprocessor.Initialize();

        var result = Assert.IsType<SqlDerivedTableExpression>(postprocessor.Postprocess(exists));

        // SELECT t.Col1 FROM (SELECT <exists> AS Col1) AS t
        var standalone = Assert.IsType<SqlStandaloneSelectExpression>(result.FromSource.QuerySource);
        Assert.Same(exists, Assert.Single(standalone.SelectList).ColumnExpression);
        var column = Assert.IsType<SqlDataSourceColumnExpression>(Assert.Single(result.SelectColumnCollection.SelectColumns).ColumnExpression);
        Assert.Equal(result.FromSource.Alias, column.DataSourceAlias);
        // Running it again changes nothing: the result is no longer an EXISTS.
        Assert.Same(result, postprocessor.Postprocess(result));
    }

    [Fact]
    public void ExistsToQuery_ANotExistsAtTheTop_BecomesAQueryWithTheConditionAsItsOnlyColumn()
    {
        // All(pred) at the top is !Any(!pred): the root is NOT EXISTS
        var any = Expression.Call(typeof(Queryable), nameof(Queryable.Any), [typeof(Employee)], Employees().Where(e => e.Id > 1).Expression);
        var notExists = new SqlNotExpression(Assert.IsType<SqlExistsExpression>(ConvertExpression(any)));
        var postprocessor = new ExistsToQueryPostprocessor(Factory);

        var result = Assert.IsType<SqlDerivedTableExpression>(postprocessor.Postprocess(notExists));

        var standalone = Assert.IsType<SqlStandaloneSelectExpression>(result.FromSource.QuerySource);
        Assert.Same(notExists, Assert.Single(standalone.SelectList).ColumnExpression);
        Assert.Same(result, postprocessor.Postprocess(result));
    }

    [Fact]
    public void ExistsToQuery_ADoubleNotOverExists_IsWrappedToo()
    {
        var any = Expression.Call(typeof(Queryable), nameof(Queryable.Any), [typeof(Employee)], Employees().Expression);
        var notNotExists = new SqlNotExpression(new SqlNotExpression(Assert.IsType<SqlExistsExpression>(ConvertExpression(any))));

        var result = Assert.IsType<SqlDerivedTableExpression>(new ExistsToQueryPostprocessor(Factory).Postprocess(notNotExists));

        var standalone = Assert.IsType<SqlStandaloneSelectExpression>(result.FromSource.QuerySource);
        Assert.Same(notNotExists, Assert.Single(standalone.SelectList).ColumnExpression);
    }

    [Fact]
    public void ExistsToQuery_ANotOverSomethingElse_IsLeftAlone()
    {
        var not = new SqlNotExpression(new SqlLiteralExpression(true));

        Assert.Same(not, new ExistsToQueryPostprocessor(Factory).Postprocess(not));
    }

    [Fact]
    public void ExistsToQuery_AQuery_IsLeftAlone()
    {
        var query = ConvertQuery(Employees().Where(e => e.Id > 1));

        Assert.Same(query, new ExistsToQueryPostprocessor(Factory).Postprocess(query));
    }

    [Fact]
    public void ExistsToQuery_ThroughTheProvider_SettlesAfterOneChange()
    {
        var any = Expression.Call(typeof(Queryable), nameof(Queryable.Any), [typeof(Employee)], Employees().Expression);
        var provider = new SqlExpressionPostprocessorProvider([new ExistsToQueryPostprocessor(Factory)]);

        var result = Assert.IsType<SqlDerivedTableExpression>(provider.Postprocess(ConvertExpression(any)));

        var standalone = Assert.IsType<SqlStandaloneSelectExpression>(result.FromSource.QuerySource);
        Assert.IsType<SqlExistsExpression>(Assert.Single(standalone.SelectList).ColumnExpression);
    }

    // ---- Model (the convention model) ----

    [Fact]
    public void Model_MapsATypeToATableOfItsNameWithAColumnPerProperty()
    {
        var model = new Model();

        var entity = model.GetRequiredEntity(typeof(Department));

        Assert.Equal(typeof(Department), entity.ClrType);
        Assert.Equal(nameof(Department), entity.Table.TableName);
        Assert.Equal([nameof(Department.Id), nameof(Department.Title)], entity.SqlColumns.Select(x => x.DatabaseColumnName));
        Assert.Equal([nameof(Department.Id), nameof(Department.Title)], entity.SqlColumns.Select(x => x.ModelPropertyName));
        Assert.Empty(entity.Navigations);
        Assert.Empty(entity.CalculatedProperties);
        Assert.Same(typeof(Department).GetProperty(nameof(Department.Title)), model.GetMember(entity, entity.SqlColumns[1]));
    }

    [Fact]
    public void Model_TakesEveryTypeAsAnEntity_ButRefusesANullType()
    {
        var model = new Model();

        Assert.True(model.CanBeEntity(typeof(int)));
        Assert.True(model.CanBeEntity(typeof(Department)));
        Assert.Equal("type", Assert.Throws<ArgumentNullException>(() => model.GetRequiredEntity(null!)).ParamName);
    }

    [Fact]
    public void Model_DoesNotMapAStaticPropertyAsAColumn()
    {
        var entity = new Model().GetRequiredEntity(typeof(WithStaticProperty));

        Assert.Equal([nameof(WithStaticProperty.Id)], entity.SqlColumns.Select(x => x.ModelPropertyName));
    }

    // ---- VariableIdentityProvider ----

    [Fact]
    public void VariableIdentity_ACapturedLocal_IsTheClosureTypeAndTheMemberPath()
    {
        var holder = new Holder { Inner = new Inner { Name = "a" } };
        Expression<Func<string>> read = () => holder.Inner.Name;
        var member = (MemberExpression)read.Body;

        var identity = new VariableIdentityProvider().GetIdentity(member);

        var closureType = ((ConstantExpression)((MemberExpression)((MemberExpression)member.Expression!).Expression!).Expression!).Type;
        Assert.Equal(closureType.FullName + ".holder.Inner.Name", identity);
    }

    [Fact]
    public void VariableIdentity_AStaticMember_IsRootedAtItsDeclaringType()
    {
        var member = Expression.Field(null, typeof(StaticA).GetField(nameof(StaticA.Number))!);

        Assert.Equal(typeof(StaticA).FullName + ".Number", new VariableIdentityProvider().GetIdentity(member));
    }

    [Fact]
    public void VariableIdentity_TwoStaticChainsFromDifferentClasses_AreDifferent()
    {
        Expression<Func<string>> fromA = () => StaticA.Current.Name;
        Expression<Func<string>> fromB = () => StaticB.Current.Name;
        var provider = new VariableIdentityProvider();

        Assert.NotEqual(provider.GetIdentity(fromA.Body), provider.GetIdentity(fromB.Body));
    }

    [Fact]
    public void VariableIdentity_AMemberOfAComputedValueOrANonMemberNode_FallsBackToTheNodeText()
    {
        var provider = new VariableIdentityProvider();
        var ofCall = Expression.Property(Expression.Call(typeof(StaticA).GetMethod(nameof(StaticA.Make))!), nameof(Inner.Name));
        var index = Expression.ArrayIndex(Expression.Constant(new[] { 1, 2 }), Expression.Constant(0));

        Assert.Equal("MemberAccess:" + ofCall, provider.GetIdentity(ofCall));
        Assert.Equal("ArrayIndex:" + index, provider.GetIdentity(index));
    }

    // ---- ReflectionService ----

    [Fact]
    public void Reflection_GetPropertyOrField_FindsAPropertyThenAField_AndNullForNeither()
    {
        var reflection = new ReflectionService();

        Assert.IsAssignableFrom<PropertyInfo>(reflection.GetPropertyOrField(typeof(WithField), nameof(WithField.Property)));
        Assert.IsAssignableFrom<FieldInfo>(reflection.GetPropertyOrField(typeof(WithField), nameof(WithField.Field)));
        Assert.Null(reflection.GetPropertyOrField(typeof(WithField), "Missing"));
    }

    [Fact]
    public void Reflection_GetPropertyOrFieldValue_ReadsAPropertyOrAField_AndGivesNullForAnyOtherMember()
    {
        var reflection = new ReflectionService();
        var instance = new WithField { Property = 1, Field = 2 };

        Assert.Equal(1, reflection.GetPropertyOrFieldValue(instance, typeof(WithField).GetProperty(nameof(WithField.Property))!));
        Assert.Equal(2L, reflection.GetPropertyOrFieldValue(instance, typeof(WithField).GetField(nameof(WithField.Field))!));
        Assert.Null(reflection.GetPropertyOrFieldValue(instance, typeof(WithField).GetMethod(nameof(ToString))!));
    }

    [Fact]
    public void Reflection_GetPropertyOrFieldType_GivesTheTypeOfAPropertyOrAField_AndRefusesAMethod()
    {
        var reflection = new ReflectionService();

        Assert.Equal(typeof(int), reflection.GetPropertyOrFieldType(typeof(WithField).GetProperty(nameof(WithField.Property))!));
        Assert.Equal(typeof(long), reflection.GetPropertyOrFieldType(typeof(WithField).GetField(nameof(WithField.Field))!));
        var exception = Assert.Throws<InvalidOperationException>(() => reflection.GetPropertyOrFieldType(typeof(WithField).GetMethod(nameof(ToString))!));
        Assert.Equal("Member is not a property or field.", exception.Message);
    }

    [Theory]
    [InlineData(typeof(int), true)]
    [InlineData(typeof(int?), true)]
    [InlineData(typeof(bool), true)]
    [InlineData(typeof(string), true)]
    [InlineData(typeof(decimal), true)]
    [InlineData(typeof(decimal?), true)]
    [InlineData(typeof(byte[]), true)]
    [InlineData(typeof(Guid), true)]
    [InlineData(typeof(DateTime), true)]
    [InlineData(typeof(TimeSpan), true)]
    [InlineData(typeof(DateTimeOffset), false)]
    [InlineData(typeof(object), false)]
    [InlineData(typeof(Department), false)]
    [InlineData(typeof(int[]), false)]
    public void Reflection_IsPrimitiveType_AcceptsTheScalarTypesAndTheirNullables(Type type, bool expected)
    {
        Assert.Equal(expected, new ReflectionService().IsPrimitiveType(type));
    }

    [Fact]
    public void Reflection_IsPrimitiveType_RefusesANullType()
    {
        Assert.Equal("type", Assert.Throws<ArgumentNullException>(() => new ReflectionService().IsPrimitiveType(null!)).ParamName);
    }

    [Fact]
    public void Reflection_IsEnumerable_IsTrueForAnyCollectionButAString()
    {
        var reflection = new ReflectionService();

        Assert.True(reflection.IsEnumerable(new[] { 1 }));
        Assert.True(reflection.IsEnumerable(new ArrayList()));
        Assert.False(reflection.IsEnumerable("text"));
        Assert.False(reflection.IsEnumerable(1));
        Assert.False(reflection.IsEnumerable(null!));
    }

    [Fact]
    public void Reflection_IsGroupingType_IsFalseForANullType()
    {
        Assert.False(new ReflectionService().IsGroupingType(null!));
    }

    // ---- Small services: ExpressionEvaluator, LambdaParameterToDataSourceMapper, NoContextualMembers, SqlExpressionFactory ----

    [Fact]
    public void Evaluator_CanEvaluate_ANewWithAConstructorAndEvaluableArguments_ButNotAStructDefault()
    {
        var evaluator = new ExpressionEvaluator();
        var withConstructor = Expression.New(typeof(DateTime).GetConstructor([typeof(long)])!, Expression.Constant(5L));
        var withParameter = Expression.New(typeof(DateTime).GetConstructor([typeof(long)])!, Expression.Parameter(typeof(long)));

        Assert.True(evaluator.CanEvaluate(withConstructor));
        Assert.Equal(new DateTime(5L), evaluator.Evaluate(withConstructor));
        Assert.False(evaluator.CanEvaluate(withParameter));
        Assert.False(evaluator.CanEvaluate(Expression.New(typeof(int))));
    }

    [Fact]
    public void ParameterMapper_ASecondMapForTheSameParameter_IsRefusedAndTheFirstIsKept()
    {
        var mapper = new LambdaParameterToDataSourceMapper();
        var parameter = Expression.Parameter(typeof(int), "x");
        var first = new SqlLiteralExpression(1);

        Assert.True(mapper.TrySetParameterMap(parameter, () => first));
        Assert.False(mapper.TrySetParameterMap(parameter, () => new SqlLiteralExpression(2)));

        Assert.Same(first, mapper.GetDataSourceByParameterExpression(parameter));
    }

    [Fact]
    public void NoContextualMembers_MarksNothing()
    {
        Assert.False(new NoContextualMembers().TryGetContextualKey(typeof(Department).GetProperty(nameof(Department.Id))!, out var key));
        Assert.Null(key);
    }

    [Fact]
    public void Factory_CreateFunctionCall_KeepsTheNameAndTheArguments()
    {
        var argument = new SqlLiteralExpression(1);

        var function = Factory.CreateFunctionCall("ABS", [argument]);

        Assert.Equal("ABS", function.FunctionName);
        Assert.Same(argument, Assert.Single(function.Arguments));
    }

    [Fact]
    public void Factory_SelectQueryBuilders_RejectANullInput()
    {
        Assert.Equal("standaloneSelect", Assert.Throws<ArgumentNullException>(() => Factory.CreateSelectQueryFromStandaloneSelect(null!)).ParamName);
        Assert.Equal("queryShape", Assert.Throws<ArgumentNullException>(() => Factory.CreateSelectQuery(null!)).ParamName);
    }

    [Fact]
    public void Factory_CreateJoinCondition_PairsTheColumnsOfTwoShapes_AndRefusesShapesOfDifferentSize()
    {
        var alias1 = Guid.NewGuid();
        var alias2 = Guid.NewGuid();
        var twoColumns = new SqlMemberInitExpression([
            new SqlMemberAssignment("A", new SqlDataSourceColumnExpression(alias1, "a")),
            new SqlMemberAssignment("B", new SqlDataSourceColumnExpression(alias1, "b"))]);
        var otherTwo = new SqlMemberInitExpression([
            new SqlMemberAssignment("A", new SqlDataSourceColumnExpression(alias2, "a")),
            new SqlMemberAssignment("B", new SqlDataSourceColumnExpression(alias2, "b"))]);

        var condition = Assert.IsType<SqlBinaryExpression>(Factory.CreateJoinCondition(twoColumns, otherTwo));

        Assert.Equal(SqlExpressionType.AndAlso, condition.NodeType);
        Assert.Equal(SqlExpressionType.Equal, condition.Left.NodeType);
        Assert.Equal(SqlExpressionType.Equal, condition.Right.NodeType);
        var exception = Assert.Throws<InvalidOperationException>(() => Factory.CreateJoinCondition(twoColumns, new SqlDataSourceColumnExpression(alias2, "a")));
        Assert.Equal("Source columns count 2 does not match other columns count 1.", exception.Message);
    }

    // ---- Value objects: Insert/Update flattening (MemberInitColumnFlattener) and SelectFields names (SelectedMemberAlias) ----

    [Fact]
    public void Insert_AValueObject_WritesOneColumnPerMemberOfIt()
    {
        Expression<Func<IQueryable<Customer>, int>> command =
            customers => customers.Insert(() => new Customer { Id = 1, Address = new Address { City = "Paris", Street = "Main" } });

        var insert = Assert.IsType<SqlInsertExpression>(ConvertCommand(command));

        Assert.Equal(["customer_id", "address_city", "address_street"], insert.Columns);
        Assert.Equal([1, "Paris", "Main"], insert.Values.Select(x => Assert.IsType<SqlLiteralExpression>(x).LiteralValue));
    }

    [Fact]
    public void Insert_ANullValueObject_WritesNullToEveryColumnItOwns()
    {
        Expression<Func<IQueryable<Customer>, int>> command =
            customers => customers.Insert(() => new Customer { Id = 1, Address = null! });

        var insert = Assert.IsType<SqlInsertExpression>(ConvertCommand(command));

        Assert.Equal(["customer_id", "address_city", "address_street"], insert.Columns);
        Assert.Equal([1, null, null], insert.Values.Select(x => Assert.IsType<SqlLiteralExpression>(x).LiteralValue));
    }

    [Fact]
    public void Insert_ANullOrdinaryMember_WritesOneNull()
    {
        // A null that is not a value object owns no dotted columns, so it is one ordinary column set to NULL.
        Expression<Func<IQueryable<Customer>, int>> command =
            customers => customers.Insert(() => new Customer { Id = 1, Name = null! });

        var insert = Assert.IsType<SqlInsertExpression>(ConvertCommand(command));

        Assert.Equal(["customer_id", "customer_name"], insert.Columns);
        Assert.Null(Assert.IsType<SqlLiteralExpression>(insert.Values[1]).LiteralValue);
    }

    [Fact]
    public void Update_ANullValueObject_SetsEveryColumnItOwnsToNull()
    {
        Expression<Func<IQueryable<Customer>, int>> command =
            customers => customers.Update(c => new Customer { Address = null! }, c => c.Id == 1);

        var update = Assert.IsType<SqlUpdateExpression>(ConvertCommand(command));

        Assert.Equal(["address_city", "address_street"], update.Columns);
        Assert.All(update.Values, x => Assert.Null(Assert.IsType<SqlLiteralExpression>(x).LiteralValue));
    }

    [Fact]
    public void SelectFields_AMemberOfAValueObject_IsNamedByItsWholePath()
    {
        var result = ConvertQuery(Customers().SelectFields(c => new object[] { c.Address.City, c.Id }));

        Assert.Equal(["Address_City", "Id"], result.SelectColumnCollection.SelectColumns.Select(x => x.Alias));
    }

    // ---- Internal helpers: DebugAliasGenerator, ExternalDataSourceUsageVisitor, JoinableQueryBuilder ----

    [Fact]
    public void DebugAlias_ForADataSource_UsesTheJoinNameAsPrefix_AndRefusesNull()
    {
        var alias = Guid.NewGuid();
        var named = new SqlAliasedJoinSourceExpression(SqlJoinType.Left, EmployeeTable(), alias, null!, "nav", isNavigationJoin: true);
        var unnamed = new SqlAliasedJoinSourceExpression(SqlJoinType.Left, EmployeeTable(), Guid.NewGuid(), null!, null!, isNavigationJoin: false);

        Assert.StartsWith("nav_", DebugAliasGenerator.GetAlias(named));
        Assert.StartsWith("t_", DebugAliasGenerator.GetAlias(unnamed));
        Assert.Equal(DebugAliasGenerator.GetAlias(named), DebugAliasGenerator.GetAlias(alias, "other"));
        Assert.Equal("dataSource", Assert.Throws<ArgumentNullException>(() => DebugAliasGenerator.GetAlias((SqlAliasedDataSourceExpression)null!)).ParamName);
    }

    [Fact]
    public void ExternalUsage_AColumnVisitedOutsideAnyQuery_IsNotCountedAsExternal()
    {
        var visitor = new ExternalDataSourceUsageVisitor();

        visitor.Visit(new SqlDataSourceColumnExpression(Guid.NewGuid(), "x"));

        Assert.False(visitor.OtherDataSourceHasBeenUsed);
    }

    [Fact]
    public void JoinableQueryBuilder_ACorrelatedQuery_IsTurnedIntoAJoinOnTheNewAlias()
    {
        var outerAlias = Guid.NewGuid();
        var newAlias = Guid.NewGuid();
        var subQuery = CorrelatedDepartments(outerAlias);

        Assert.True(new JoinableQueryBuilder(subQuery, [outerAlias], Factory, newAlias).TryBuild(out var result));

        Assert.NotNull(result.NormalizedDerivedTable);
        var condition = Assert.IsType<SqlBinaryExpression>(result.JoinCondition);
        var sides = new[] { condition.Left, condition.Right }.Cast<SqlDataSourceColumnExpression>().ToArray();
        Assert.Contains(sides, x => x.DataSourceAlias == outerAlias);
        Assert.Contains(sides, x => x.DataSourceAlias == newAlias);
        Assert.Single(result.OtherTablePredicateSides);
    }

    [Fact]
    public void JoinableQueryBuilder_ATakenQuery_IsNotJoinable_ButTheUnsafeBuildStillTries()
    {
        var outerAlias = Guid.NewGuid();
        var select = new SqlSelectExpression(null!, DepartmentTable(), Factory);
        select.ApplyWhere(Factory.CreateBinary(Column(select, nameof(Department.Id)), new SqlDataSourceColumnExpression(outerAlias, "department_id"), SqlExpressionType.Equal), false);
        select.ApplyTop(1);
        var subQuery = select.ToDerivedTable();
        var builder = new JoinableQueryBuilder(subQuery, [outerAlias], Factory, Guid.NewGuid());

        Assert.False(builder.TryBuild(out var refused));
        Assert.Null(refused);
        Assert.True(builder.TryBuildUnsafe(out var built));
        Assert.NotNull(built.JoinCondition);
    }

    [Fact]
    public void JoinableQueryBuilderResult_PublicConstructor_UsesTheDerivedTableAsTheJoinSource()
    {
        var table = CorrelatedDepartments(Guid.NewGuid());
        var condition = new SqlLiteralExpression(true);
        SqlExpression[] sides = [new SqlLiteralExpression(1)];

        var result = new JoinableQueryBuilderResult(table, condition, sides);

        Assert.Same(table, result.NormalizedDerivedTable);
        Assert.Same(condition, result.JoinCondition);
        Assert.Same(sides, result.OtherTablePredicateSides);
    }

    // ---- ChildQueryExtractor: splitting a query with ToList() in its projection ----

    private const string ArbitraryRowsMessage = "A sub-query is loaded as a separate query, which repeats the parent query, so the parent query must return the same rows both times. The parent query has Top / Skip without an OrderBy and its rows cannot be ordered by a primary key (it is not a single table with a primary key), so which rows it returns is arbitrary. Add an OrderBy to the parent query.";

    [Fact]
    public void ChildQuery_Constructors_RejectNullArguments()
    {
        var (root, split) = Split(Employees().Select(e => new { e.Name, Rows = Db.DataSet<Department>().Where(d => d.Id == e.DepartmentId).ToList() }));
        var child = Assert.Single(split.ChildQueries);

        Assert.Equal("sqlFactory", Assert.Throws<ArgumentNullException>(() => new ChildQueryExtractor(null!)).ParamName);
        Assert.Equal("root", Assert.Throws<ArgumentNullException>(() => new ChildQueryExtractor(Factory).Extract(null!)).ParamName);
        Assert.Equal("source", Assert.Throws<ArgumentNullException>(() => new ChildQuery(null!, child.Query, [])).ParamName);
        Assert.Equal("query", Assert.Throws<ArgumentNullException>(() => new ChildQuery(child.Source, null!, [])).ParamName);
        Assert.Equal("parentKeyColumns", Assert.Throws<ArgumentNullException>(() => new ChildQuery(child.Source, child.Query, null!)).ParamName);
        Assert.Equal("parentQuery", Assert.Throws<ArgumentNullException>(() => new ChildQueryExtractionResult(null!, [])).ParamName);
        Assert.Equal("childQueries", Assert.Throws<ArgumentNullException>(() => new ChildQueryExtractionResult(root, null!)).ParamName);
    }

    [Fact]
    public void ChildQueryExtractor_AQueryWithoutASubQueryColumn_IsReturnedAsItIs()
    {
        var (root, split) = Split(Employees().Take(3).Select(e => new { e.Name }));

        Assert.Same(root, split.ParentQuery);
        Assert.Empty(split.ChildQueries);
    }

    [Fact]
    public void ChildQueryExtractor_ALinkedSubQuery_TheParentSelectsTheLinkColumnFirst_AsAHiddenColumn()
    {
        var (root, split) = Split(Employees().Select(e => new { e.Name, Rows = Db.DataSet<Department>().Where(d => d.Id == e.DepartmentId).ToList() }));

        var parent = split.ParentQuery;
        Assert.Equal(["ChildKey1", "Name"], parent.SelectColumnCollection.SelectColumns.Select(x => x.Alias));
        var hidden = parent.SelectColumnCollection.SelectColumns[0];
        Assert.True(hidden.HelperColumn);
        Assert.False(hidden.ScalarColumn);
        var link = Assert.IsType<SqlDataSourceColumnExpression>(hidden.ColumnExpression);
        Assert.Equal(root.FromSource.Alias, link.DataSourceAlias);
        Assert.Equal("department_id", link.ColumnName);

        var child = Assert.Single(split.ChildQueries);
        // The child is matched to its member by the very sub-query instance of the final query.
        Assert.Same(root.SelectColumnCollection.SelectColumns[1].ColumnExpression, child.Source);
        Assert.Same(hidden.ColumnExpression, Assert.Single(child.ParentKeyColumns));
    }

    [Fact]
    public void ChildQueryExtractor_ALinkedSubQuery_IsJoinedToTheDistinctLinkValuesOfTheParent_WithoutTheParentsOrderBy()
    {
        var (_, split) = Split(Employees().Where(e => e.Id > 1).OrderBy(e => e.Name)
                                          .Select(e => new { e.Name, Rows = Db.DataSet<Department>().Where(d => d.Id == e.DepartmentId).ToList() }));
        var query = Assert.Single(split.ChildQueries).Query;

        // FROM (SELECT DISTINCT k.ChildKey1 FROM (<parent without ORDER BY>) k) keys INNER JOIN departments ON ...
        var keys = Assert.IsType<SqlDerivedTableExpression>(query.FromSource.QuerySource);
        Assert.True(keys.IsDistinct);
        Assert.Equal(["ChildKey1"], keys.SelectColumnCollection.SelectColumns.Select(x => x.Alias));
        var keysSource = Assert.IsType<SqlDerivedTableExpression>(keys.FromSource.QuerySource);
        Assert.Null(keysSource.OrderByClause);
        Assert.NotNull(keysSource.WhereClause);
        Assert.NotNull(split.ParentQuery.OrderByClause);
        AssertTable(Assert.Single(query.Joins).QuerySource, "departments");

        // The query shape: the child item, then the link value it belongs to.
        var shape = Assert.IsType<SqlMemberInitExpression>(query.QueryShape);
        Assert.Equal([ChildQuery.ItemMemberName, ChildQuery.KeyMemberNamePrefix + "1"], shape.Bindings.Select(x => x.MemberName));
        var key = Assert.IsType<SqlDataSourceColumnExpression>(shape.Bindings[1].SqlExpression);
        Assert.Equal(query.FromSource.Alias, key.DataSourceAlias);
        Assert.Equal("ChildKey1", key.ColumnName);
    }

    [Fact]
    public void ChildQueryExtractor_AHiddenLinkColumn_IsANewColumnEvenWhenTheParentAlreadySelectsIt()
    {
        var (_, split) = Split(Employees().Select(e => new { e.Name, e.DepartmentId, Rows = Db.DataSet<Department>().Where(d => d.Id == e.DepartmentId).ToList() }));

        var columns = split.ParentQuery.SelectColumnCollection.SelectColumns;
        Assert.Equal(["ChildKey1", "Name", "DepartmentId"], columns.Select(x => x.Alias));
        Assert.Equal(columns[0].ColumnExpression, columns[2].ColumnExpression);
        Assert.NotSame(columns[0].ColumnExpression, columns[2].ColumnExpression);
    }

    [Fact]
    public void ChildQueryExtractor_TwoSubQueries_ShareTheHiddenColumns_AndEachUsesOnlyItsOwnLinks()
    {
        var (_, split) = Split(Employees().Select(e => new
        {
            e.Name,
            Rows = Db.DataSet<Department>().Where(d => d.Id == e.DepartmentId).ToList(),
            Others = Db.DataSet<Employee>().Where(o => o.DepartmentId == e.DepartmentId && o.Id != e.Id).ToList()
        }));

        Assert.Equal(["ChildKey1", "ChildKey2", "Name"], split.ParentQuery.SelectColumnCollection.SelectColumns.Select(x => x.Alias));
        Assert.Collection(split.ChildQueries,
            first => Assert.Equal(["Item", "Key1"], Assert.IsType<SqlMemberInitExpression>(first.Query.QueryShape).Bindings.Select(x => x.MemberName)),
            second =>
            {
                Assert.Equal(2, second.ParentKeyColumns.Count);
                Assert.Equal(["Item", "Key1", "Key2"], Assert.IsType<SqlMemberInitExpression>(second.Query.QueryShape).Bindings.Select(x => x.MemberName));
            });
    }

    [Fact]
    public void ChildQueryExtractor_ASubQueryNotLinkedToTheParent_IsThePlainQuery_AndAddsNoHiddenColumn()
    {
        var (_, split) = Split(Employees().Select(e => new { e.Name, All = Db.DataSet<Department>().ToList() }));

        Assert.Equal(["Name"], split.ParentQuery.SelectColumnCollection.SelectColumns.Select(x => x.Alias));
        var child = Assert.Single(split.ChildQueries);
        Assert.Empty(child.ParentKeyColumns);
        AssertTable(child.Query.FromSource.QuerySource, "departments");
        Assert.Empty(child.Query.Joins);
        Assert.Equal([ChildQuery.ItemMemberName], Assert.IsType<SqlMemberInitExpression>(child.Query.QueryShape).Bindings.Select(x => x.MemberName));
    }

    [Fact]
    public void ChildQueryExtractor_TopWithoutAnOrderBy_IsOrderedByThePrimaryKey_InTheSplitButNotInTheInput()
    {
        var (root, split) = Split(Employees().Take(3).Select(e => new { e.Name, Rows = Db.DataSet<Department>().Where(d => d.Id == e.DepartmentId).ToList() }));

        Assert.Null(Assert.IsType<SqlDerivedTableExpression>(root.FromSource.QuerySource).OrderByClause);
        Assert.Equal(["employee_id Ascending"], OrderOf(Assert.IsType<SqlDerivedTableExpression>(split.ParentQuery.FromSource.QuerySource)));
    }

    [Fact]
    public void ChildQueryExtractor_TopOrSkipWithAnOrderBy_GetsThePrimaryKeyAsATieBreaker_OnlyOnce()
    {
        var (_, byName) = Split(Employees().OrderBy(e => e.Name).Take(3).Select(e => new { e.Name, Rows = Db.DataSet<Department>().Where(d => d.Id == e.DepartmentId).ToList() }));
        var (_, skipped) = Split(Employees().OrderByDescending(e => e.Name).Skip(2).Select(e => new { e.Name, Rows = Db.DataSet<Department>().Where(d => d.Id == e.DepartmentId).ToList() }));
        var (_, byKey) = Split(Employees().OrderByDescending(e => e.Id).Take(3).Select(e => new { e.Name, Rows = Db.DataSet<Department>().Where(d => d.Id == e.DepartmentId).ToList() }));

        Assert.Equal(["employee_name Ascending", "employee_id Ascending"], OrderOf(Assert.IsType<SqlDerivedTableExpression>(byName.ParentQuery.FromSource.QuerySource)));
        Assert.Equal(["employee_name Descending", "employee_id Ascending"], OrderOf(Assert.IsType<SqlDerivedTableExpression>(skipped.ParentQuery.FromSource.QuerySource)));
        Assert.Equal(["employee_id Descending"], OrderOf(Assert.IsType<SqlDerivedTableExpression>(byKey.ParentQuery.FromSource.QuerySource)));
    }

    [Fact]
    public void ChildQueryExtractor_TopOnTheFinalQuery_IsOrderedThere_AndTheKeysKeepThatOrderBy()
    {
        var (_, split) = Split(Employees().Select(e => new { e.Name, Rows = Db.DataSet<Department>().Where(d => d.Id == e.DepartmentId).ToList() }).Take(3));

        Assert.Equal(3, split.ParentQuery.Top);
        Assert.Equal(["employee_id Ascending"], OrderOf(split.ParentQuery));
        // An ORDER BY that comes with a row limit picks the rows, so the keys source keeps it.
        var keys = Assert.IsType<SqlDerivedTableExpression>(Assert.Single(split.ChildQueries).Query.FromSource.QuerySource);
        Assert.Equal(["employee_id Ascending"], OrderOf(Assert.IsType<SqlDerivedTableExpression>(keys.FromSource.QuerySource)));
    }

    [Fact]
    public void ChildQueryExtractor_ARowLimitedJoinedQuery_IsOrderedByItsPrimaryKeyToo()
    {
        var (_, split) = Split(Employees().Join(Departments().Take(2), e => e.DepartmentId, d => d.Id, (e, d) => new { e, d })
                                          .Select(x => new { x.e.Name, Rows = Db.DataSet<Employee>().Where(o => o.DepartmentId == x.d.Id).ToList() }));

        var joined = Assert.IsType<SqlDerivedTableExpression>(Assert.Single(split.ParentQuery.Joins).QuerySource);
        Assert.Equal(["department_id Ascending"], OrderOf(joined));
    }

    [Fact]
    public void ChildQueryExtractor_ARowLimitedQueryWithoutAKey_ButWithAnOrderBy_IsLeftAsWritten()
    {
        var (_, split) = Split(Employees().Join(Departments(), e => e.DepartmentId, d => d.Id, (e, d) => new { e, d })
                                          .OrderBy(x => x.d.Title).Take(3)
                                          .Select(x => new { x.e.Name, Rows = Db.DataSet<Department>().Where(d => d.Id == x.e.DepartmentId).ToList() }));

        Assert.Equal(["department_title Ascending"], OrderOf(Assert.IsType<SqlDerivedTableExpression>(split.ParentQuery.FromSource.QuerySource)));
    }

    public static TheoryData<string> RowLimitsThatCannotBeOrderedByAKey => ["join", "group", "distinct", "derived table"];

    [Theory]
    [MemberData(nameof(RowLimitsThatCannotBeOrderedByAKey))]
    public void ChildQueryExtractor_ARowLimitedQueryWithoutAnOrderByThatCannotBeOrderedByAKey_IsRefused(string kind)
    {
        IQueryable query = kind switch
        {
            "join" => Employees().Join(Departments(), e => e.DepartmentId, d => d.Id, (e, d) => new { e, d }).Take(3)
                                 .Select(x => new { x.e.Name, Rows = Db.DataSet<Department>().Where(d => d.Id == x.e.DepartmentId).ToList() }),
            "group" => Employees().GroupBy(e => e.DepartmentId).Select(g => new { g.Key }).Take(2)
                                  .Select(x => new { x.Key, Rows = Db.DataSet<Department>().Where(d => d.Id == x.Key).ToList() }),
            "distinct" => Employees().Select(e => new { e.DepartmentId }).Distinct().Take(2)
                                     .Select(x => new { x.DepartmentId, Rows = Db.DataSet<Department>().Where(d => d.Id == x.DepartmentId).ToList() }),
            _ => Employees().Take(5).Select(e => new { e.Id, e.DepartmentId }).Take(2)
                            .Select(x => new { x.Id, Rows = Db.DataSet<Department>().Where(d => d.Id == x.DepartmentId).ToList() }),
        };

        var exception = Assert.Throws<NotSupportedException>(() => Split(query));

        Assert.Equal(ArbitraryRowsMessage, exception.Message);
    }

    [Fact]
    public void ChildQueryExtractor_AGroupedQuery_IsRefused()
    {
        var query = Employees().GroupBy(e => e.DepartmentId)
                               .Select(g => new { g.Key, Rows = Db.DataSet<Department>().Where(d => d.Id == g.Key).ToList() });

        var exception = Assert.Throws<NotSupportedException>(() => Split(query));

        Assert.Equal("A sub-query selected in the projection of a grouped query cannot be loaded as a separate query.", exception.Message);
    }

    [Fact]
    public void ChildQueryExtractor_ADistinctQueryWithALinkedSubQuery_IsRefused()
    {
        // No query reaches this: the engine refuses Distinct after a ToList() projection first. Built by hand.
        var (root, _) = Split(Employees().Select(e => new { e.Name, Rows = Db.DataSet<Department>().Where(d => d.Id == e.DepartmentId).ToList() }));
        var distinct = new SqlDerivedTableExpression(root.CteDataSources, root.FromSource, root.Joins, root.WhereClause, root.GroupByClause,
            root.HavingClause, root.OrderByClause, root.SelectColumnCollection, isDistinct: true, root.Top, root.RowOffset, root.RowsPerPage,
            root.AutoProjection, root.Tag, root.QueryShape, root.NodeType);

        var exception = Assert.Throws<NotSupportedException>(() => new ChildQueryExtractor(Factory).Extract(distinct));

        Assert.StartsWith("A sub-query selected in the projection of a DISTINCT query cannot be loaded as a separate query", exception.Message);
    }

    // ---- NamedParameterExpression ----

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void NamedParameter_ABlankName_IsRejected(string? name)
    {
        var exception = Assert.Throws<ArgumentException>(() => new NamedParameterExpression(name!, 1, typeof(int)));

        Assert.Equal("name", exception.ParamName);
        Assert.StartsWith("A named parameter needs a non-blank name; the name is its identity for cache-hit rebinding.", exception.Message);
    }

    [Fact]
    public void NamedParameter_ANullType_IsRejected()
    {
        Assert.Equal("type", Assert.Throws<ArgumentNullException>(() => new NamedParameterExpression("x", 1, null!)).ParamName);
    }

    [Fact]
    public void NamedParameter_ShowsOnlyItsName_AndIsAnIrreducibleLeaf()
    {
        var parameter = SqlParam.Create("minimum", 42);

        Assert.Equal("@minimum", parameter.ToString());
        Assert.Equal("named:minimum", parameter.Identity);
        Assert.Equal("named:minimum", parameter.StructuralKey);
        Assert.Equal(ExpressionType.Extension, parameter.NodeType);
        Assert.Equal(typeof(int), parameter.Type);
        Assert.False(parameter.CanReduce);
        Assert.Same(parameter, new PlainExpressionVisitor().Visit(parameter));
    }

    [Fact]
    public void NamedParameter_IsEqualOnNameAndType_WhateverTheValue()
    {
        var parameter = SqlParam.Create("x", 1);

        Assert.Equal(parameter, SqlParam.Create("x", 2));
        Assert.Equal(parameter.GetHashCode(), SqlParam.Create("x", 2).GetHashCode());
        Assert.NotEqual(parameter, SqlParam.Create("y", 1));
        Assert.NotEqual(parameter, (object)SqlParam.Create("x", 1L));
        Assert.False(parameter.Equals(Expression.Constant(1)));
        Assert.False(parameter.Equals(null));
    }

    // ---- The preprocessor extension nodes: what they show and what kind of node they are ----

    [Fact]
    public void ExtensionNodes_ShowTheirParts_AndAreIrreducibleExtensions()
    {
        var text = Expression.Parameter(typeof(string), "name");
        var values = Expression.Constant(new[] { "a" });
        var day = Expression.Parameter(typeof(DateTime?), "to");
        var contextual = new ContextualExpression("tenant", typeof(int));
        var delimited = new DelimitedValuesExpression(Expression.Constant("a,b"), ",");
        var likeAny = new LikeAnyExpression(text, values, LikeMatchMode.StartsWith);
        var likePattern = new LikePatternExpression(text, Expression.Constant("a%"));
        var nextDay = new NextDayBoundaryExpression(day);

        Assert.Equal("DelimitedValuesExpression(',', \"a,b\")", delimited.ToString());
        Assert.Equal($"LikeAnyExpression(name, StartsWith, {values})", likeAny.ToString());
        Assert.Equal("LikePatternExpression(name, \"a%\")", likePattern.ToString());
        Assert.Equal("NextDayBoundaryExpression(to)", nextDay.ToString());
        Assert.False(contextual.CanReduce);
        Assert.Equal(ExpressionType.Extension, likeAny.NodeType);
        Assert.Equal(ExpressionType.Extension, likePattern.NodeType);
        Assert.Equal(typeof(bool), likePattern.Type);
    }

    // ---- Exceptions ----

    [Fact]
    public void UnresolvedMember_AMemberLeftOutOfTheProjection_IsReportedWithItsPath()
    {
        var query = Employees().Select(e => new Row { Id = e.Id }).OrderBy(r => r.DepartmentId);

        var exception = Assert.Throws<UnresolvedMemberAccessException>(() => ConvertQuery(query));

        Assert.StartsWith("Unable to resolve path 'DepartmentId'. This error can occur because not all the members of the class were selected in `Select`", exception.Message);
    }

    [Fact]
    public void DirectCallNotSupported_WithItsOwnMessage_KeepsTheMessageAndTheMethodName()
    {
        var exception = new DirectCallNotSupportedException("Sql.Over", "custom");

        Assert.Equal("custom", exception.Message);
        Assert.Equal("Sql.Over", exception.MethodName);
        Assert.IsAssignableFrom<NotSupportedException>(exception);
    }

    // ---- WhereBuilder: every method is a marker that refuses to run in memory ----

    public static TheoryData<string, Action> WhereBuilderCalls => new()
    {
        { nameof(WhereBuilder.Equal), () => WhereBuilder.Equal(1, 1) },
        { nameof(WhereBuilder.Contains), () => WhereBuilder.Contains("a", "a") },
        { nameof(WhereBuilder.LikePattern), () => WhereBuilder.LikePattern("a", "a%") },
        { nameof(WhereBuilder.StartsWith), () => WhereBuilder.StartsWith("a", "a") },
        { nameof(WhereBuilder.EndsWith), () => WhereBuilder.EndsWith("a", "a") },
        { nameof(WhereBuilder.ContainsAny), () => WhereBuilder.ContainsAny("a", ["a"]) },
        { nameof(WhereBuilder.LikePatternAny), () => WhereBuilder.LikePatternAny("a", ["a%"]) },
        { nameof(WhereBuilder.StartsWithAny), () => WhereBuilder.StartsWithAny("a", ["a"]) },
        { nameof(WhereBuilder.EndsWithAny), () => WhereBuilder.EndsWithAny("a", ["a"]) },
        { nameof(WhereBuilder.In), () => WhereBuilder.In(1, [1]) },
        { nameof(WhereBuilder.NotIn), () => WhereBuilder.NotIn(1, [1]) },
        { nameof(WhereBuilder.DateRange), () => WhereBuilder.DateRange(DateTime.Today, null, null) },
        { nameof(WhereBuilder.Delimited), () => WhereBuilder.Delimited("a,b") },
        { nameof(WhereBuilder.Delimited), () => WhereBuilder.Delimited("a|b", "|") }
    };

    [Theory]
    [MemberData(nameof(WhereBuilderCalls))]
    public void WhereBuilder_CalledInMemory_ThrowsNamingTheMethod(string method, Action call)
    {
        var exception = Assert.Throws<DirectCallNotSupportedException>(call);

        Assert.Equal("WhereBuilder." + method, exception.MethodName);
        Assert.StartsWith($"'WhereBuilder.{method}' is a marker method and cannot be called directly.", exception.Message);
    }

    // ---- ExtensionMethods ----

    [Fact]
    public void GetPath_JoinsTheMemberChain_AndRefusesNull()
    {
        Expression<Func<Holder, string>> read = h => h.Inner.Name;

        Assert.Equal("Inner.Name", ((MemberExpression)read.Body).GetPath());
        Assert.Equal("memberExpression", Assert.Throws<ArgumentNullException>(() => ((MemberExpression)null!).GetPath()).ParamName);
    }

    [Fact]
    public void ArgLambdaHelpers_RefuseANullCall_AndNameTheMethodAndIndexWhenTheArgumentIsNoLambda()
    {
        var call = (MethodCallExpression)Employees().Take(1).Expression;
        var where = (MethodCallExpression)Employees().Where(e => e.Id > 1).Expression;

        Assert.Equal("methodCall", Assert.Throws<ArgumentNullException>(() => ((MethodCallExpression)null!).TryGetArgLambda(1, out _)).ParamName);
        Assert.Equal(
            "Unable to extract LambdaExpression from method 'Take' at argument index 1, make sure argument is LambdaExpression.",
            Assert.Throws<ArgumentException>(() => call.GetArgLambdaRequired(1)).Message);
        Assert.Equal(
            "Unable to extract ParameterExpression from method 'Where' at argument index 1 and parameter index 1, make sure argument is LambdaExpression.",
            Assert.Throws<ArgumentException>(() => where.GetArgLambdaParameterRequired(1, 1)).Message);
        Assert.Equal("e", where.GetArgLambdaParameterRequired(1, 0).Name);
    }

    [Fact]
    public void SqlExpressionsAreEqual_ComparesByHash_AndTreatsTwoNullsAsEqual()
    {
        Assert.True(ExtensionMethods.SqlExpressionsAreEqual(null!, null!));
        Assert.False(ExtensionMethods.SqlExpressionsAreEqual(new SqlLiteralExpression(1), null!));
        Assert.False(ExtensionMethods.SqlExpressionsAreEqual(null!, new SqlLiteralExpression(1)));
        Assert.True(ExtensionMethods.SqlExpressionsAreEqual(new SqlLiteralExpression(1), new SqlLiteralExpression(1)));
        Assert.False(ExtensionMethods.SqlExpressionsAreEqual(new SqlLiteralExpression(1), new SqlLiteralExpression(2)));
    }

    [Fact]
    public void IsNullOrEmpty_HandlesNullCollectionsAndLazySequences()
    {
        Assert.True(((IEnumerable<int>)null!).IsNullOrEmpty());
        Assert.True(new List<int>().IsNullOrEmpty());
        Assert.False(new List<int> { 1 }.IsNullOrEmpty());
        Assert.True(Enumerable.Range(0, 0).Select(x => x).IsNullOrEmpty());
        Assert.False(Enumerable.Range(0, 1).Select(x => x).IsNullOrEmpty());
    }

    [Fact]
    public void ConvertQueryShapeToSelectList_ARepeatedName_GetsTheNextFreeNumber()
    {
        // One shape cannot repeat a name, but nested shapes are flattened by their inner names.
        var shape = new SqlMemberInitExpression([
            new SqlMemberAssignment("A", new SqlLiteralExpression(1)),
            new SqlMemberAssignment("B", new SqlMemberInitExpression([new SqlMemberAssignment("A", new SqlLiteralExpression(2))])),
            new SqlMemberAssignment("C", new SqlMemberInitExpression([new SqlMemberAssignment("A", new SqlLiteralExpression(3))]))]);

        var selectList = ExtensionMethods.ConvertQueryShapeToSelectList(shape, applyAll: true);

        Assert.Equal(["A", "A_1", "A_2"], selectList.Select(x => x.Alias));
    }

    [Fact]
    public void CastTo_RefusesNull()
    {
        Assert.Equal("sqlExpression", Assert.Throws<ArgumentNullException>(() => ((SqlExpression)null!).CastTo<SqlLiteralExpression>()).ParamName);
    }

    // ---- QueryExtensions: argument guards ----

    private static readonly IQueryable<Employee> NoQuery = null!;
    private static readonly IQueryProvider NoProvider = null!;

    private static readonly Dictionary<string, (string Parameter, Action Call)> NullArgumentCases = BuildNullArgumentCases();

    public static TheoryData<string> NullArgumentCaseNames => new(NullArgumentCases.Keys);

    [Theory]
    [MemberData(nameof(NullArgumentCaseNames))]
    public void QueryExtensions_ANullArgument_IsRejectedWithItsName(string caseName)
    {
        var (parameter, call) = NullArgumentCases[caseName];

        Assert.Equal(parameter, Assert.Throws<ArgumentNullException>(call).ParamName);
    }

    private static Dictionary<string, (string, Action)> BuildNullArgumentCases()
    {
        var q = new RecordingProvider().Query<Employee>();
        var d = q.Provider.CreateQuery<Department>(new QueryRootExpression(typeof(Department)));
        Expression<Func<Employee, Department, Pair>> shape = (e, x) => new Pair { E = e, D = x };
        Expression<Func<Pair, bool>> on = p => true;
        Expression<Func<Employee, Department>> pick = e => null!;
        Expression<Func<Employee, bool>> predicate = e => true;
        Expression<Func<Employee, IQueryable<Department>>> apply = e => null!;
        Expression<Func<IGrouping<Employee, Employee>, bool>> having = g => true;
        Expression<Func<IQueryable<Employee>, IQueryable<Employee>>> recursive = x => x;
        Expression<Func<Employee, int>> key = e => e.Id;
        Expression<Func<Employee, Employee>> set = e => new Employee();
        Expression<Func<Employee, object[]>> output = e => new object[] { e.Id };
        Expression<Func<Employee>> insert = () => new Employee();
        Expression<Func<Employee>> source = () => new Employee();

        return new()
        {
            ["From:provider"] = ("provider", () => NoProvider.From(source)),
            ["DataSet:provider"] = ("provider", () => NoProvider.DataSet<Employee>()),
            ["Select:db"] = ("db", () => NoProvider.Select(source)),
            ["Select:selector"] = ("selector", () => q.Provider.Select<Employee>(null!)),

            ["LeftJoin4:source"] = ("source", () => NoQuery.LeftJoin(d, shape, on)),
            ["LeftJoin4:otherSource"] = ("otherSource", () => q.LeftJoin((IQueryable<Department>)null!, shape, on)),
            ["LeftJoin4:newSourceFactory"] = ("newSourceFactory", () => q.LeftJoin(d, (Expression<Func<Employee, Department, Pair>>)null!, on)),
            ["LeftJoin4:joinPredicate"] = ("joinPredicate", () => q.LeftJoin(d, shape, null!)),
            ["RightJoin4:source"] = ("source", () => NoQuery.RightJoin(d, shape, on)),
            ["RightJoin4:otherSource"] = ("otherSource", () => q.RightJoin((IQueryable<Department>)null!, shape, on)),
            ["RightJoin4:newSourceFactory"] = ("newSourceFactory", () => q.RightJoin(d, (Expression<Func<Employee, Department, Pair>>)null!, on)),
            ["RightJoin4:joinPredicate"] = ("joinPredicate", () => q.RightJoin(d, shape, null!)),
            ["InnerJoin4:source"] = ("source", () => NoQuery.InnerJoin(d, shape, on)),
            ["InnerJoin4:otherSource"] = ("otherSource", () => q.InnerJoin((IQueryable<Department>)null!, shape, on)),
            ["InnerJoin4:newSourceFactory"] = ("newSourceFactory", () => q.InnerJoin(d, (Expression<Func<Employee, Department, Pair>>)null!, on)),
            ["InnerJoin4:joinPredicate"] = ("joinPredicate", () => q.InnerJoin(d, shape, null!)),
            ["FullOuterJoin4:source"] = ("source", () => NoQuery.FullOuterJoin(d, shape, on)),
            ["FullOuterJoin4:otherSource"] = ("otherSource", () => q.FullOuterJoin((IQueryable<Department>)null!, shape, on)),
            ["FullOuterJoin4:newSourceFactory"] = ("newSourceFactory", () => q.FullOuterJoin(d, (Expression<Func<Employee, Department, Pair>>)null!, on)),
            ["FullOuterJoin4:joinPredicate"] = ("joinPredicate", () => q.FullOuterJoin(d, shape, null!)),

            ["LeftJoin3:source"] = ("source", () => NoQuery.LeftJoin(pick, predicate)),
            ["LeftJoin3:otherSource"] = ("otherSource", () => q.LeftJoin((Expression<Func<Employee, Department>>)null!, predicate)),
            ["LeftJoin3:joinPredicate"] = ("joinPredicate", () => q.LeftJoin(pick, null!)),
            ["RightJoin3:source"] = ("source", () => NoQuery.RightJoin(pick, predicate)),
            ["RightJoin3:otherSource"] = ("otherSource", () => q.RightJoin((Expression<Func<Employee, Department>>)null!, predicate)),
            ["RightJoin3:joinPredicate"] = ("joinPredicate", () => q.RightJoin(pick, null!)),
            ["InnerJoin3:source"] = ("source", () => NoQuery.InnerJoin(pick, predicate)),
            ["InnerJoin3:otherSource"] = ("otherSource", () => q.InnerJoin((Expression<Func<Employee, Department>>)null!, predicate)),
            ["InnerJoin3:joinPredicate"] = ("joinPredicate", () => q.InnerJoin(pick, null!)),

            ["CrossApply:source"] = ("source", () => NoQuery.CrossApply(apply, shape)),
            ["CrossApply:otherSource"] = ("otherSource", () => q.CrossApply(null!, shape)),
            ["CrossApply:newSourceFactory"] = ("newSourceFactory", () => q.CrossApply(apply, (Expression<Func<Employee, Department, Pair>>)null!)),
            ["OuterApply:source"] = ("source", () => NoQuery.OuterApply(apply, shape)),
            ["OuterApply:otherSource"] = ("otherSource", () => q.OuterApply(null!, shape)),
            ["OuterApply:newSourceFactory"] = ("newSourceFactory", () => q.OuterApply(apply, (Expression<Func<Employee, Department, Pair>>)null!)),

            ["Having:grouping"] = ("grouping", () => NoQuery.Having(having)),
            ["Having:predicate"] = ("predicate", () => q.Having(null!)),
            ["HavingOr:source"] = ("source", () => NoQuery.HavingOr(having)),
            ["HavingOr:predicate"] = ("predicate", () => q.HavingOr(null!)),
            ["WhereOr:source"] = ("source", () => NoQuery.WhereOr(predicate)),
            ["WhereOr:predicate"] = ("predicate", () => q.WhereOr(null!)),
            ["Paging:source"] = ("source", () => NoQuery.Paging(1, 10)),
            ["Top:source"] = ("source", () => NoQuery.Top(1)),
            ["OrderByDesc:source"] = ("source", () => NoQuery.OrderByDesc(key)),
            ["OrderByDesc:keySelector"] = ("keySelector", () => q.OrderByDesc((Expression<Func<Employee, int>>)null!)),
            ["UnionAll:source"] = ("source", () => NoQuery.UnionAll(q)),
            ["UnionAll:otherSource"] = ("otherSource", () => q.UnionAll(null!)),
            ["RecursiveUnion:source"] = ("source", () => NoQuery.RecursiveUnion(recursive)),
            ["RecursiveUnion:recursiveMember"] = ("recursiveMember", () => q.RecursiveUnion(null!)),
            ["SelectFields:query"] = ("query", () => NoQuery.SelectFields(output)),
            ["SelectFields:fields"] = ("fields", () => q.SelectFields(null!)),

            ["Update3:query"] = ("query", () => NoQuery.Update(set, predicate)),
            ["Update3:tableUpdateFields"] = ("tableUpdateFields", () => q.Update((Expression<Func<Employee, Employee>>)null!, predicate)),
            ["Update3:predicate"] = ("predicate", () => q.Update(set, null!)),
            ["Update4:query"] = ("query", () => NoQuery.Update(pick, pick, predicate)),
            ["Update4:tableSelection"] = ("tableSelection", () => q.Update(null!, pick, predicate)),
            ["Update4:tableUpdateFields"] = ("tableUpdateFields", () => q.Update(pick, null!, predicate)),
            ["Update4:predicate"] = ("predicate", () => q.Update(pick, pick, null!)),
            ["UpdateOutput:query"] = ("query", () => NoQuery.Update(set, predicate, output)),
            ["UpdateOutput:tableUpdateFields"] = ("tableUpdateFields", () => q.Update((Expression<Func<Employee, Employee>>)null!, predicate, output)),
            ["UpdateOutput:predicate"] = ("predicate", () => q.Update(set, null!, output)),
            ["UpdateOutput:outputFields"] = ("outputFields", () => q.Update(set, predicate, (Expression<Func<Employee, object[]>>)null!)),
            ["UpdateOutput5:query"] = ("query", () => NoQuery.Update(pick, pick, predicate, output)),
            ["UpdateOutput5:tableSelection"] = ("tableSelection", () => q.Update(null!, pick, predicate, output)),
            ["UpdateOutput5:tableUpdateFields"] = ("tableUpdateFields", () => q.Update(pick, null!, predicate, output)),
            ["UpdateOutput5:predicate"] = ("predicate", () => q.Update(pick, pick, null!, output)),
            ["UpdateOutput5:outputFields"] = ("outputFields", () => q.Update(pick, pick, predicate, null!)),
            ["Delete2:query"] = ("query", () => NoQuery.Delete(predicate)),
            ["Delete2:predicate"] = ("predicate", () => q.Delete((Expression<Func<Employee, bool>>)null!)),
            ["Delete3:query"] = ("query", () => NoQuery.Delete(pick, predicate)),
            ["Delete3:tableSelection"] = ("tableSelection", () => q.Delete((Expression<Func<Employee, Department>>)null!, predicate)),
            ["Delete3:predicate"] = ("predicate", () => q.Delete(pick, null!)),
            ["Insert:query"] = ("query", () => NoQuery.Insert(insert)),
            ["Insert:insertFields"] = ("insertFields", () => q.Insert((Expression<Func<Employee>>)null!)),
            ["InsertOutput:query"] = ("query", () => NoQuery.Insert(insert, output)),
            ["InsertOutput:insertFields"] = ("insertFields", () => q.Insert(null!, output)),
            ["InsertOutput:outputFields"] = ("outputFields", () => q.Insert(insert, null!)),
            ["BulkInsert:query"] = ("query", () => NoQuery.BulkInsert())
        };
    }

    // ---- QueryExtensions: what each method hands to the provider ----

    [Fact]
    public void QueryExtensions_RootBuilders_PassTheProviderAsAConstant()
    {
        var provider = new RecordingProvider();
        Expression<Func<Employee>> source = () => new Employee();

        AssertCall(provider.DataSet<Employee>().Expression, nameof(QueryExtensions.DataSet), Expression.Constant(provider));
        AssertCall(provider.From(source).Expression, nameof(QueryExtensions.From), Expression.Constant(provider), source);
        AssertCall(provider.Select(source).Expression, nameof(QueryExtensions.Select), Expression.Constant(provider), source);
    }

    [Fact]
    public void QueryExtensions_JoinsWithoutASecondQuery_QuoteTheirLambdas()
    {
        var q = new RecordingProvider().Query<Employee>();
        Expression<Func<Employee, Department>> pick = e => null!;
        Expression<Func<Employee, bool>> on = e => true;

        AssertCall(q.LeftJoin(pick, on).Expression, nameof(QueryExtensions.LeftJoin), q.Expression, pick, on);
        AssertCall(q.RightJoin(pick, on).Expression, nameof(QueryExtensions.RightJoin), q.Expression, pick, on);
        AssertCall(q.InnerJoin(pick, on).Expression, nameof(QueryExtensions.InnerJoin), q.Expression, pick, on);
    }

    [Fact]
    public void QueryExtensions_JoinsWithASecondQuery_PassItsExpression()
    {
        var q = new RecordingProvider().Query<Employee>();
        var d = q.Provider.CreateQuery<Department>(new QueryRootExpression(typeof(Department)));
        Expression<Func<Employee, Department, Pair>> shape = (e, x) => new Pair { E = e, D = x };
        Expression<Func<Pair, bool>> on = p => true;

        AssertCall(q.RightJoin(d, shape, on).Expression, nameof(QueryExtensions.RightJoin), q.Expression, d.Expression, shape, on);
        AssertCall(q.FullOuterJoin(d, shape, on).Expression, nameof(QueryExtensions.FullOuterJoin), q.Expression, d.Expression, shape, on);
    }

    [Fact]
    public void QueryExtensions_Top_IsATakeOfAConstant()
    {
        var q = new RecordingProvider().Query<Employee>();

        var call = Assert.IsAssignableFrom<MethodCallExpression>(q.Top(5).Expression);

        Assert.Equal(typeof(Queryable), call.Method.DeclaringType);
        Assert.Equal(nameof(Queryable.Take), call.Method.Name);
        Assert.Same(q.Expression, call.Arguments[0]);
        Assert.Equal(5, Assert.IsType<ConstantExpression>(call.Arguments[1]).Value);
    }

    [Fact]
    public void QueryExtensions_OrderByDesc_QuotesTheKey()
    {
        var q = new RecordingProvider().Query<Employee>();
        Expression<Func<Employee, int>> key = e => e.Id;

        AssertCall(q.OrderByDesc(key).Expression, nameof(QueryExtensions.OrderByDesc), q.Expression, key);
    }

    [Fact]
    public void QueryExtensions_OrderByDesc_ReturnsAQueryOfTheSourceRows()
    {
        var method = typeof(QueryExtensions).GetMethod(nameof(QueryExtensions.OrderByDesc))!;

        Assert.Equal(method.GetGenericArguments()[0], method.ReturnType.GetGenericArguments()[0]);
    }

    [Fact]
    public void QueryExtensions_OrderByDesc_CanBeFollowedByRowOperators_AndSortsDescending()
    {
        // Before the fix this did not compile: OrderByDesc gave IQueryable<int>, which has no e.Name.
        var result = ConvertQuery(Employees().OrderByDesc(e => e.Id).Where(e => e.Name != null).Take(1));

        var order = Assert.Single(result.OrderByClause.OrderByColumns);
        Assert.Equal(SortDirection.Descending, order.Direction);
        var column = Assert.IsType<SqlDataSourceColumnExpression>(order.ColumnExpression);
        Assert.Equal("employee_id", column.ColumnName);
        Assert.Equal(1, result.Top);
    }

    [Fact]
    public void QueryExtensions_Commands_AreExecutedAndReturnWhatTheProviderReturns()
    {
        var provider = new RecordingProvider { ExecuteResult = 7 };
        var q = provider.Query<Employee>();
        Expression<Func<Employee, Employee>> set = e => new Employee { Name = "x" };
        Expression<Func<Employee, Department>> pick = e => null!;
        Expression<Func<Employee, bool>> predicate = e => e.Id == 1;
        Expression<Func<Employee>> insert = () => new Employee { Name = "x" };

        Assert.Equal(7, q.Update(set, predicate));
        AssertCall(provider.Executed[^1], nameof(QueryExtensions.Update), q.Expression, set, predicate);
        Assert.Equal(7, q.Update(pick, pick, predicate));
        AssertCall(provider.Executed[^1], nameof(QueryExtensions.Update), q.Expression, pick, pick, predicate);
        Assert.Equal(7, q.Delete(predicate));
        AssertCall(provider.Executed[^1], nameof(QueryExtensions.Delete), q.Expression, predicate);
        Assert.Equal(7, q.Delete(pick, predicate));
        AssertCall(provider.Executed[^1], nameof(QueryExtensions.Delete), q.Expression, pick, predicate);
        Assert.Equal(7, q.Insert(insert));
        AssertCall(provider.Executed[^1], nameof(QueryExtensions.Insert), q.Expression, insert);
        Assert.Equal(7, q.BulkInsert());
        AssertCall(provider.Executed[^1], nameof(QueryExtensions.BulkInsert), q.Expression);
    }

    [Fact]
    public void QueryExtensions_CommandsWithOutput_ReadTheRowsOfTheBuiltQuery()
    {
        var row = new Dictionary<string, object> { ["Id"] = 1 };
        var provider = new RecordingProvider { Rows = [row] };
        var q = provider.Query<Employee>();
        Expression<Func<Employee, Employee>> set = e => new Employee { Name = "x" };
        Expression<Func<Employee, Department>> pick = e => null!;
        Expression<Func<Employee, bool>> predicate = e => e.Id == 1;
        Expression<Func<Employee, object[]>> output = e => new object[] { e.Id };
        Expression<Func<Employee>> insert = () => new Employee { Name = "x" };

        Assert.Same(row, Assert.Single(q.Update(set, predicate, output)));
        AssertCall(provider.Created[^1], nameof(QueryExtensions.Update), q.Expression, set, predicate, output);
        Assert.Same(row, Assert.Single(q.Update(pick, pick, predicate, output)));
        AssertCall(provider.Created[^1], nameof(QueryExtensions.Update), q.Expression, pick, pick, predicate, output);
        Assert.Same(row, Assert.Single(q.Insert(insert, output)));
        AssertCall(provider.Created[^1], nameof(QueryExtensions.Insert), q.Expression, insert, output);
        Assert.Empty(provider.Executed);
    }

    // ---- helpers ----

    private static SqlTableExpression EmployeeTable() => new(EmployeesTable, EmployeeColumns);

    private static SqlTableExpression DepartmentTable() => new(DepartmentsTable, DepartmentColumns);

    private static SqlExpression Column(SqlSelectExpression select, string member)
    {
        Assert.True(select.GetQueryShapeForDataSourceMapping().TryResolveMember(member, out var column));
        return column;
    }

    private static SqlDerivedTableExpression CorrelatedDepartments(Guid outerAlias)
    {
        var select = new SqlSelectExpression(null!, DepartmentTable(), Factory);
        select.ApplyWhere(Factory.CreateBinary(Column(select, nameof(Department.Id)), new SqlDataSourceColumnExpression(outerAlias, "department_id"), SqlExpressionType.Equal), false);
        return select.ToDerivedTable();
    }

    /// <summary>
    ///     Checks a call built by <see cref="QueryExtensions"/>: the method, and each argument. A lambda is expected
    ///     quoted, a constant by its value, anything else as the very same node.
    /// </summary>
    private static void AssertCall(Expression actual, string method, params Expression[] arguments)
    {
        var call = Assert.IsAssignableFrom<MethodCallExpression>(actual);
        Assert.Equal(typeof(QueryExtensions), call.Method.DeclaringType);
        Assert.Equal(method, call.Method.Name);
        Assert.Equal(arguments.Length, call.Arguments.Count);
        for (var i = 0; i < arguments.Length; i++)
        {
            switch (arguments[i])
            {
                case LambdaExpression lambda:
                    var quote = Assert.IsAssignableFrom<UnaryExpression>(call.Arguments[i]);
                    Assert.Equal(ExpressionType.Quote, quote.NodeType);
                    Assert.Same(lambda, quote.Operand);
                    break;
                case ConstantExpression constant:
                    Assert.Same(constant.Value, Assert.IsType<ConstantExpression>(call.Arguments[i]).Value);
                    break;
                default:
                    Assert.Same(arguments[i], call.Arguments[i]);
                    break;
            }
        }
    }

    private static SqlExpression ConvertExpression(Expression expression)
    {
        var normalizer = new QueryRootNormalizationPreprocessor();
        normalizer.Initialize();
        return LinqToSqlTestConverter.ConvertWithMappings(normalizer.Preprocess(expression), [EmployeeMapping, DepartmentMapping, CustomerMapping]);
    }

    private static SqlDerivedTableExpression ConvertQuery(IQueryable query)
        => Assert.IsType<SqlDerivedTableExpression>(ConvertExpression(query.Expression));

    /// <summary>Converts the query and splits it the way the ORM does before it runs a query with ToList() in its projection.</summary>
    private static (SqlDerivedTableExpression Root, ChildQueryExtractionResult Split) Split(IQueryable query)
    {
        var root = ConvertQuery(query);
        return (root, new ChildQueryExtractor(Factory).Extract(root));
    }

    private static string[] OrderOf(SqlDerivedTableExpression query)
        => query.OrderByClause?.OrderByColumns
                .Select(x => Assert.IsType<SqlDataSourceColumnExpression>(x.ColumnExpression).ColumnName + " " + x.Direction)
                .ToArray() ?? [];

    private static void AssertTable(SqlExpression expression, string tableName)
        => Assert.Equal(tableName, Assert.IsType<SqlTableExpression>(expression).SqlTable.TableName);

    /// <summary>Binds the terminal call of <paramref name="command"/> to the customer query root, without running it.</summary>
    private static SqlExpression ConvertCommand(LambdaExpression command)
    {
        var call = (MethodCallExpression)command.Body;
        return ConvertExpression(call.Update(null, [Customers().Expression, .. call.Arguments.Skip(1)]));
    }

    /// <summary>Changes the expression (a literal counting up) the given number of times, then leaves it alone.</summary>
    private sealed class CountdownPostprocessor(int changes) : ISqlExpressionPostprocessor
    {
        private int remaining = changes;

        public int Initialized { get; private set; }

        public void Initialize() => this.Initialized++;

        public SqlExpression Postprocess(SqlExpression sqlExpression)
        {
            if (this.remaining <= 0)
                return sqlExpression;
            this.remaining--;
            return new SqlLiteralExpression((int)((SqlLiteralExpression)sqlExpression).LiteralValue! + 1);
        }
    }

    /// <summary>A query provider that records what it is given and runs nothing.</summary>
    private sealed class RecordingProvider : IQueryProvider
    {
        public List<Expression> Created { get; } = [];
        public List<Expression> Executed { get; } = [];
        public object? ExecuteResult { get; init; }
        public List<object> Rows { get; init; } = [];

        public IQueryable<T> Query<T>() => this.CreateQuery<T>(new QueryRootExpression(typeof(T)));

        public IQueryable CreateQuery(Expression expression) => throw new NotSupportedException();

        public IQueryable<TElement> CreateQuery<TElement>(Expression expression)
        {
            this.Created.Add(expression);
            return new RecordingQuery<TElement>(this, expression);
        }

        public object Execute(Expression expression) => throw new NotSupportedException();

        public TResult Execute<TResult>(Expression expression)
        {
            this.Executed.Add(expression);
            return (TResult)this.ExecuteResult!;
        }
    }

    private sealed class RecordingQuery<T>(RecordingProvider provider, Expression expression) : IQueryable<T>
    {
        public Type ElementType => typeof(T);
        public Expression Expression => expression;
        public IQueryProvider Provider => provider;
        public IEnumerator<T> GetEnumerator() => provider.Rows.Cast<T>().GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => this.GetEnumerator();
    }

    private sealed class PlainExpressionVisitor : ExpressionVisitor
    {
    }

    public sealed class Row
    {
        public int Id { get; set; }
        public int DepartmentId { get; set; }
    }

    public sealed class Pair
    {
        public Employee E { get; set; } = null!;
        public Department D { get; set; } = null!;
    }

    public sealed class Employee
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public int DepartmentId { get; set; }
    }

    public sealed class Department
    {
        public int Id { get; set; }
        public string Title { get; set; } = "";
    }

    public sealed class Customer
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public Address Address { get; set; } = null!;
    }

    public sealed class Address
    {
        public string City { get; set; } = "";
        public string Street { get; set; } = "";
    }

    public sealed class Holder
    {
        public Inner Inner { get; set; } = null!;
    }

    public sealed class Inner
    {
        public string Name { get; set; } = "";
    }

    public sealed class WithField
    {
        public long Field;
        public int Property { get; set; }
    }

    public sealed class WithStaticProperty
    {
        public static int Count { get; set; }
        public int Id { get; set; }
    }

    public static class StaticA
    {
        public static int Number = 1;
        public static Inner Current { get; } = new() { Name = "a" };
        public static Inner Make() => new() { Name = "made" };
    }

    public static class StaticB
    {
        public static Inner Current { get; } = new() { Name = "b" };
    }
}
