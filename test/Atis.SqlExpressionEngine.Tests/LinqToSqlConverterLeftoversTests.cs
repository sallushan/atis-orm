using System.Linq.Expressions;
using Atis.Expressions;
using Atis.SqlExpressionEngine.Abstractions;
using Atis.SqlExpressionEngine.ExpressionConverters;
using Atis.SqlExpressionEngine.ExpressionExtensions;
using Atis.SqlExpressionEngine.Preprocessors;
using Atis.SqlExpressionEngine.Services;
using Atis.SqlExpressionEngine.SqlExpressions;
using Atis.SqlExpressionEngine.Visitors;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Atis.SqlExpressionEngine.Tests;

/// <summary>
///     The converter paths under <c>ExpressionConverters/</c> that no other test file reached (found with a line
///     coverage run, not by name: most converters run only through <see cref="LinqToSqlTestConverter"/>). The groups:
///     the explicit joins of <see cref="QueryExtensions"/> (<see cref="JoinQueryMethodExpressionConverter"/>),
///     <see cref="SelectFieldsQueryMethodExpressionConverter"/>, <see cref="PagingQueryMethodExpressionConverter"/> and
///     the value-reading Skip / Take converters, <see cref="OptionalPredicateExpressionConverter"/>,
///     <see cref="SchemaExpressionConverter"/>, the update / delete target opener, the update and insert output errors,
///     a member read from a sub query, binary and <c>CompareTo</c> operators, <see cref="ToStringConverterFactory"/>,
///     the converter base (trace log, post processor, user factories, chained-argument error) and how the produced
///     nodes behave under <see cref="SqlExpressionVisitor"/>. Queries written inside a lambda use
///     <c>provider.DataSet&lt;T&gt;()</c>, which the engine's own <see cref="QueryRootNormalizationPreprocessor"/> turns
///     into a query root before conversion. No ORM layer is involved.
/// </summary>
public class LinqToSqlConverterLeftoversTests
{
    private static readonly EntityMetadata EmployeeMapping = new(
        typeof(Employee),
        new SqlTable("employees"),
        [
            new TableColumn("employee_id", nameof(Employee.Id), true),
            new TableColumn("employee_name", nameof(Employee.Name)),
            new TableColumn("nick_name", nameof(Employee.Nickname)),
            new TableColumn("department_id", nameof(Employee.DepartmentId)),
            new TableColumn("hired_on", nameof(Employee.HiredOn))
        ],
        new Dictionary<string, NavigationInfo>(),
        new Dictionary<string, LambdaExpression>());

    private static readonly EntityMetadata DepartmentMapping = new(
        typeof(Department),
        new SqlTable("departments"),
        [
            new TableColumn("department_id", nameof(Department.Id), true),
            new TableColumn("department_title", nameof(Department.Title))
        ],
        new Dictionary<string, NavigationInfo>(),
        new Dictionary<string, LambdaExpression>());

    private readonly VariableIdentityProvider identityProvider = new();

    private static IQueryable<Employee> Employees()
        => new EnumerableQuery<Employee>(new QueryRootExpression(typeof(Employee)));

    private static IQueryable<Department> Departments()
        => new EnumerableQuery<Department>(new QueryRootExpression(typeof(Department)));

    private static IQueryProvider Provider => Employees().Provider;

    // ---- Explicit joins: LeftJoin / InnerJoin / RightJoin / FullOuterJoin with a second query ----

    [Fact]
    public void Convert_LeftJoinWithAQuery_AddsALeftJoinOnTheTableWithTheConditionBoundToBothSources()
    {
        var query = Employees()
            .LeftJoin(Departments(), (e, d) => new { e, d }, row => row.e.DepartmentId == row.d.Id)
            .Select(row => new { row.e.Name, row.d.Title });

        var result = Convert(query);

        var join = Assert.Single(result.Joins);
        Assert.Equal(SqlJoinType.Left, join.JoinType);
        AssertTable(join.QuerySource, "departments");
        Assert.False(join.IsNavigationJoin);
        var condition = Assert.IsType<SqlBinaryExpression>(join.JoinCondition);
        Assert.Equal(SqlExpressionType.Equal, condition.NodeType);
        AssertColumn(condition.Left, result.FromSource.Alias, "department_id");
        AssertColumn(condition.Right, join.Alias, "department_id");
        Assert.Equal(["Name", "Title"], Aliases(result));
        AssertColumn(Projected(result, "Name"), result.FromSource.Alias, "employee_name");
        AssertColumn(Projected(result, "Title"), join.Alias, "department_title");
    }

    [Theory]
    [InlineData(nameof(QueryExtensions.InnerJoin), SqlJoinType.Inner)]
    [InlineData(nameof(QueryExtensions.LeftJoin), SqlJoinType.Left)]
    [InlineData(nameof(QueryExtensions.RightJoin), SqlJoinType.Right)]
    [InlineData(nameof(QueryExtensions.FullOuterJoin), SqlJoinType.FullOuter)]
    public void Convert_JoinMethodWithAQuery_UsesTheJoinTypeOfTheMethod(string method, SqlJoinType expected)
    {
        Expression<Func<Employee, Department, Pair>> shape = (e, d) => new Pair { E = e, D = d };
        Expression<Func<Pair, bool>> on = row => row.E.DepartmentId == row.D.Id;
        var call = Expression.Call(
            typeof(QueryExtensions), method, [typeof(Employee), typeof(Department), typeof(Pair)],
            Employees().Expression, Departments().Expression, Expression.Quote(shape), Expression.Quote(on));

        var result = Assert.IsType<SqlDerivedTableExpression>(ConvertExpression(call));

        Assert.Equal(expected, Assert.Single(result.Joins).JoinType);
    }

    [Fact]
    public void FullOuterJoin_OnlyTheOverloadWithASecondQueryExists()
    {
        // FullOuterJoin<T>(source, (a, b) => ...) was removed: it named no second query and never converted
        var overloads = typeof(QueryExtensions).GetMethods().Where(m => m.Name == nameof(QueryExtensions.FullOuterJoin)).ToList();

        var overload = Assert.Single(overloads);
        Assert.Equal(4, overload.GetParameters().Length);
    }

    [Fact]
    public void Convert_LeftJoinWithAFilteredQuery_KeepsTheJoinedQueryAsADerivedTable()
    {
        var query = Employees()
            .LeftJoin(Departments().Where(d => d.Title != "closed"), (e, d) => new { e, d }, row => row.e.DepartmentId == row.d.Id)
            .Select(row => row.d.Title);

        var result = Convert(query);

        var join = Assert.Single(result.Joins);
        var inner = Assert.IsType<SqlDerivedTableExpression>(join.QuerySource);
        AssertTable(inner.FromSource.QuerySource, "departments");
        var filter = Assert.IsType<SqlBinaryExpression>(Assert.Single(inner.WhereClause.FilterConditions).Predicate);
        Assert.Equal(SqlExpressionType.NullSafeNotEqual, filter.NodeType);
    }

    [Fact]
    public void Convert_JoinAfterAProjection_WrapsTheProjectedSourceFirst()
    {
        var query = Employees()
            .Select(e => new { e.Id, e.DepartmentId })
            .InnerJoin(Departments(), (e, d) => new { e, d }, row => row.e.DepartmentId == row.d.Id)
            .Select(row => new { row.e.Id, row.d.Title });

        var result = Convert(query);

        var wrapped = Assert.IsType<SqlDerivedTableExpression>(result.FromSource.QuerySource);
        Assert.Equal(["Id", "DepartmentId"], Aliases(wrapped));
        var condition = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.Joins).JoinCondition);
        AssertColumn(condition.Left, result.FromSource.Alias, "DepartmentId");
    }

    [Fact]
    public void Convert_VariableInAJoinCondition_KeepsItsVariableIdentity()
    {
        var minimum = 3;
        var query = Employees()
            .InnerJoin(Departments(), (e, d) => new { e, d }, row => row.e.DepartmentId == row.d.Id && row.d.Id > minimum)
            .Select(row => row.e.Id);

        var result = Convert(query, identityProvider);

        var condition = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.Joins).JoinCondition);
        Assert.Equal(SqlExpressionType.AndAlso, condition.NodeType);
        var parameter = Assert.IsType<SqlParameterExpression>(Assert.IsType<SqlBinaryExpression>(condition.Right).Right);
        Assert.Equal(3, parameter.Value);
        Assert.Equal(identityProvider.GetIdentity(FindMember(query.Expression, nameof(minimum)).First()), parameter.Identity);
    }

    [Fact]
    public void Convert_JoinWhoseShapeIsNotANewExpression_IsRejectedWithTheArgumentNamed()
    {
        var query = Employees().LeftJoin(Departments(), (e, d) => e, row => row.Id == 1);

        var exception = Assert.Throws<InvalidCastException>(() => Convert(query));

        Assert.Contains("3rd Argument (Arg-2) of LeftJoin method must be a NewExpression", exception.Message);
    }

    // ---- Explicit joins: CrossApply / OuterApply ----

    [Fact]
    public void Convert_CrossApplyOverACorrelatedQuery_AddsAnApplyWithNoConditionAndKeepsTheDerivedTable()
    {
        var provider = Provider;
        var query = Employees()
            .CrossApply(e => provider.DataSet<Department>().Where(d => d.Id == e.DepartmentId), (e, d) => new { e, d })
            .Select(row => new { row.e.Name, row.d.Title });

        var result = Convert(query);

        var join = Assert.Single(result.Joins);
        Assert.Equal(SqlJoinType.CrossApply, join.JoinType);
        Assert.Null(join.JoinCondition);
        var applied = Assert.IsType<SqlDerivedTableExpression>(join.QuerySource);
        var correlation = Assert.IsType<SqlBinaryExpression>(Assert.Single(applied.WhereClause.FilterConditions).Predicate);
        AssertColumn(correlation.Left, applied.FromSource.Alias, "department_id");
        AssertColumn(correlation.Right, result.FromSource.Alias, "department_id");
        // the applied derived table names its columns by member, so the outer query reads 'Title'
        AssertColumn(Projected(result, "Title"), join.Alias, "Title");
    }

    [Fact]
    public void Convert_OuterApplyOverAPlainTable_BecomesAnOuterApplyOnTheTableItself()
    {
        var provider = Provider;
        var query = Employees()
            .OuterApply(e => provider.DataSet<Department>(), (e, d) => new { e, d })
            .Select(row => row.d.Title);

        var result = Convert(query);

        var join = Assert.Single(result.Joins);
        Assert.Equal(SqlJoinType.OuterApply, join.JoinType);
        Assert.Null(join.JoinCondition);
        AssertTable(join.QuerySource, "departments");
    }

    // ---- Explicit joins: the overloads without a second query ----

    [Theory]
    [InlineData(nameof(QueryExtensions.LeftJoin), SqlJoinType.Left)]
    [InlineData(nameof(QueryExtensions.InnerJoin), SqlJoinType.Inner)]
    [InlineData(nameof(QueryExtensions.RightJoin), SqlJoinType.Right)]
    public void Convert_JoinPickingASourceOfAFromWithTwoSources_TurnsThatSourceIntoAJoinWithTheCondition(string method, SqlJoinType expected)
    {
        // A From with several sources works once Table<T>() is a query root (the engine's
        // QueryRootNormalizationPreprocessor does that). The three-argument join then picks one of those sources.
        var from = Provider.From(() => new FromPair { E = QueryExtensions.Table<Employee>(), D = QueryExtensions.Table<Department>() });
        Expression<Func<FromPair, Department>> pick = row => row.D;
        Expression<Func<FromPair, bool>> on = row => row.E.DepartmentId == row.D.Id;
        var call = Expression.Call(typeof(QueryExtensions), method, [typeof(FromPair), typeof(Department)],
            from.Expression, Expression.Quote(pick), Expression.Quote(on));
        Expression<Func<FromPair, string>> select = row => row.D.Title;
        var selected = Expression.Call(typeof(Queryable), nameof(Queryable.Select), [typeof(FromPair), typeof(string)],
            call, Expression.Quote(select));

        var result = Assert.IsType<SqlDerivedTableExpression>(ConvertExpression(selected));

        AssertTable(result.FromSource.QuerySource, "employees");
        var join = Assert.Single(result.Joins);
        Assert.Equal(expected, join.JoinType);
        AssertTable(join.QuerySource, "departments");
        var condition = Assert.IsType<SqlBinaryExpression>(join.JoinCondition);
        AssertColumn(condition.Left, result.FromSource.Alias, "department_id");
        AssertColumn(condition.Right, join.Alias, "department_id");
        AssertColumn(Assert.Single(result.SelectColumnCollection.SelectColumns).ColumnExpression, join.Alias, "department_title");
    }

    [Fact]
    public void Convert_JoinPickingAProjectedMember_IsRejectedBecauseItIsNotADataSource()
    {
        var from = Provider.From(() => new FromPair { E = QueryExtensions.Table<Employee>(), D = QueryExtensions.Table<Department>() });
        Expression<Func<FromPair, string>> pick = row => row.D.Title;
        Expression<Func<FromPair, bool>> on = row => row.E.DepartmentId == row.D.Id;
        var call = Expression.Call(typeof(QueryExtensions), nameof(QueryExtensions.LeftJoin), [typeof(FromPair), typeof(string)],
            from.Expression, Expression.Quote(pick), Expression.Quote(on));

        var exception = Assert.Throws<InvalidCastException>(() => ConvertExpression(call));

        Assert.Contains("The data source selection in the join method must be a data source", exception.Message);
    }

    // ---- Explicit joins: factory ----

    [Theory]
    [InlineData(nameof(QueryExtensions.LeftJoin), true)]
    [InlineData(nameof(QueryExtensions.CrossApply), true)]
    [InlineData(nameof(Queryable.Join), false)]
    [InlineData(nameof(Queryable.Where), false)]
    public void JoinFactory_ClaimsOnlyTheJoinMethodsOfQueryExtensions(string method, bool claimed)
    {
        var provider = Provider;
        var call = method switch
        {
            nameof(QueryExtensions.LeftJoin) => Employees().LeftJoin(Departments(), (e, d) => new { e, d }, r => r.e.Id == r.d.Id).Expression,
            nameof(QueryExtensions.CrossApply) => Employees().CrossApply(e => provider.DataSet<Department>(), (e, d) => new { e, d }).Expression,
            nameof(Queryable.Join) => Employees().Join(Departments(), e => e.DepartmentId, d => d.Id, (e, d) => e).Expression,
            _ => Employees().Where(e => e.Id > 1).Expression
        };

        var created = new JoinQueryMethodExpressionConverterFactory().TryCreate(new Dependencies(), call, [], out var converter);

        Assert.Equal(claimed, created);
        Assert.Equal(claimed, converter is JoinQueryMethodExpressionConverter);
    }

    [Fact]
    public void JoinFactory_AMethodNamedLeftJoinOnAnotherClass_IsNotClaimed()
    {
        var call = Expression.Call(typeof(OtherQueryExtensions), nameof(OtherQueryExtensions.LeftJoin), [typeof(Employee)],
            Employees().Expression);

        Assert.False(new JoinQueryMethodExpressionConverterFactory().TryCreate(new Dependencies(), call, [], out var converter));
        Assert.Null(converter);
    }

    // ---- Standard Join with DefaultIfEmpty on the inner side ----

    [Fact]
    public void Convert_StandardJoinOnADefaultIfEmptyQuery_BecomesALeftJoin()
    {
        var query = Employees().Join(
            Departments().DefaultIfEmpty(), e => e.DepartmentId, d => d.Id, (e, d) => new { e.Name, d.Title });

        var result = Convert(query);

        var join = Assert.Single(result.Joins);
        Assert.Equal(SqlJoinType.Left, join.JoinType);
        AssertColumn(Projected(result, "Title"), join.Alias, "department_title");
    }

    // ---- SelectFields ----

    [Fact]
    public void Convert_SelectFields_ProjectsOneColumnPerFieldNamedByTheMember()
    {
        var query = Employees().SelectFields(e => new object[] { e.Name, e.Id });

        var result = Convert(query);

        Assert.Equal(["Name", "Id"], Aliases(result));
        AssertColumn(Projected(result, "Name"), result.FromSource.Alias, "employee_name");
    }

    [Fact]
    public void Convert_SelectFieldsOnAComputedValue_IsRejectedBecauseAFieldMustBeAMember()
    {
        var query = Employees().SelectFields(e => new object[] { e.Id + 1 });

        var exception = Assert.Throws<InvalidOperationException>(() => Convert(query));

        Assert.Contains("SelectFields field 0 must select a member", exception.Message);
    }

    [Fact]
    public void Convert_SelectFieldsWithNoField_IsRejected()
    {
        var query = Employees().SelectFields(e => new object[] { });

        var exception = Assert.Throws<InvalidOperationException>(() => Convert(query));

        Assert.Equal("A SelectFields selector must contain at least one field.", exception.Message);
    }

    [Fact]
    public void Convert_SelectFieldsNamingOneMemberTwice_IsRejectedNotSilentlyDropped()
    {
        var query = Employees().SelectFields(e => new object[] { e.Name, e.Name });

        var exception = Assert.Throws<ArgumentException>(() => Convert(query));

        Assert.Contains("Duplicate member names", exception.Message);
    }

    [Fact]
    public void SelectFieldsFactory_ClaimsOnlyQueryExtensionsSelectFields()
    {
        var selectFields = Employees().SelectFields(e => new object[] { e.Id }).Expression;
        var select = Employees().Select(e => e.Id).Expression;
        var factory = new SelectFieldsQueryMethodExpressionConverterFactory();

        Assert.True(factory.TryCreate(new Dependencies(), selectFields, [], out var claimed));
        Assert.IsType<SelectFieldsQueryMethodExpressionConverter>(claimed);
        Assert.False(factory.TryCreate(new Dependencies(), select, [], out _));
    }

    // ---- Paging, Skip and Take: the count is read at conversion time ----

    [Fact]
    public void Convert_PagingWithLiterals_SetsTheOffsetAndRowsAndOrdersByAConstant()
    {
        var query = Employees().Paging(3, 10);

        var result = Convert(query);

        Assert.Equal(20, result.RowOffset);
        Assert.Equal(10, result.RowsPerPage);
        var order = Assert.Single(result.OrderByClause.OrderByColumns);
        Assert.Equal(1, Assert.IsType<SqlLiteralExpression>(order.ColumnExpression).LiteralValue);
    }

    [Fact]
    public void Convert_PagingAfterAnOrderBy_KeepsThatOrder()
    {
        var query = Employees().OrderBy(e => e.Name).Paging(1, 5);

        var result = Convert(query);

        Assert.Equal(0, result.RowOffset);
        Assert.Equal(5, result.RowsPerPage);
        AssertColumn(Assert.Single(result.OrderByClause.OrderByColumns).ColumnExpression, result.FromSource.Alias, "employee_name");
    }

    [Fact]
    public void Convert_PagingWithVariablesOnTheOuterQuery_ReceivesConstantsBecauseTheMethodCapturesTheValues()
    {
        // Paging (like Queryable.Skip / Take) puts its int arguments into the tree as constants when the query is
        // built, so the values are part of the cache key and nothing is read later.
        var page = 2;
        var size = 25;
        var query = Employees().Paging(page, size);
        var call = (MethodCallExpression)query.Expression;

        var result = Convert(query);

        Assert.All(call.Arguments.Skip(1), argument => Assert.IsAssignableFrom<ConstantExpression>(argument));
        Assert.Equal(25, result.RowOffset);
        Assert.Equal(25, result.RowsPerPage);
    }

    [Fact]
    public void Convert_VariableCountInsideALambda_IsReadOnceAndKeptAsAPlainNumber()
    {
        // Written inside a lambda, Skip's count stays a captured variable, which becomes a parameter whose value the
        // converter copies into RowOffset (an int), so it is never rebound. The same holds for Take (Top) and Paging.
        // The ORM's cache key therefore holds the value of such a count (ExpressionCacheKeyWriter), so each value
        // gets its own SQL; the rows are checked on SQL Server in SubQueryPagingCountExecutionTests.
        var skip = 7;
        var provider = Provider;
        var query = Employees().Select(e => provider.DataSet<Department>().OrderBy(d => d.Id).Skip(skip).Count());

        var result = Convert(query);

        var paged = Assert.Single(All<SqlDerivedTableExpression>(result), table => table.RowOffset != null);
        Assert.Equal(7, paged.RowOffset);
    }

    [Fact]
    public void Convert_VariableOnlyCountExpression_IsFoldedIntoOneValue()
    {
        // A count built only from variables ('count * 2') is evaluated as one value before Skip sees it.
        var count = 2;
        var query = Employees().OrderBy(e => e.Id).Skip(count * 2);

        var result = Convert(query);

        Assert.Equal(4, result.RowOffset);
    }

    [Fact]
    public void Convert_PagingWithAColumnAsThePageNumber_IsRejected()
    {
        // Only a count that reads a column (a correlated sub query) reaches the converter as something other than
        // a literal or a parameter.
        var provider = Provider;
        var query = Employees().Select(e => provider.DataSet<Department>().Paging(e.DepartmentId, 10).Count());

        var exception = Assert.Throws<InvalidOperationException>(() => Convert(query));

        Assert.Equal("SqlExpression 'DataSourceColumn' is not valid for Paging Parameter, expected expressions are SqlParameterExpression or SqlLiteralExpression.", exception.Message);
    }

    [Fact]
    public void Convert_SkipWithAColumnAsTheCount_IsRejected()
    {
        var provider = Provider;
        var query = Employees().Select(e => provider.DataSet<Department>().OrderBy(d => d.Id).Skip(e.DepartmentId).Count());

        var exception = Assert.Throws<InvalidOperationException>(() => Convert(query));

        Assert.Contains("is not valid for Skip Parameter", exception.Message);
    }

    [Fact]
    public void Convert_TakeAfterSkipWithAColumnAsTheCount_IsRejectedNamingTake()
    {
        // the message used to name Skip, though the count that cannot be used is the one given to Take
        var provider = Provider;
        var query = Employees().Select(e => provider.DataSet<Department>().OrderBy(d => d.Id).Skip(1).Take(e.DepartmentId).Count());

        var exception = Assert.Throws<InvalidOperationException>(() => Convert(query));

        Assert.Equal("SqlExpression 'DataSourceColumn' is not valid for Take Parameter, expected expressions are SqlParameterExpression or SqlLiteralExpression.", exception.Message);
    }

    [Fact]
    public void Convert_TakeAfterSkip_SetsTheRowsPerPage()
    {
        var query = Employees().OrderBy(e => e.Id).Skip(4).Take(2);

        var result = Convert(query);

        Assert.Equal(4, result.RowOffset);
        Assert.Equal(2, result.RowsPerPage);
        Assert.Null(result.Top);
    }

    [Fact]
    public void PagingFactory_ClaimsOnlyQueryExtensionsPaging()
    {
        var factory = new PagingQueryMethodExpressionConverterFactory();

        Assert.True(factory.TryCreate(new Dependencies(), Employees().Paging(1, 2).Expression, [], out var converter));
        Assert.IsType<PagingQueryMethodExpressionConverter>(converter);
        Assert.False(factory.TryCreate(new Dependencies(), Employees().Skip(1).Expression, [], out _));
    }

    [Fact]
    public void TakeAfterSkipFactory_ClaimsATakeWhoseSourceIsASkip_AndNothingElse()
    {
        var factory = new TakeAfterSkipQueryMethodExpressionConverterFactory();

        Assert.True(factory.TryCreate(new Dependencies(), Employees().Skip(1).Take(2).Expression, [], out var converter));
        Assert.IsType<TakeAfterSkipQueryMethodExpressionConverter>(converter);
        Assert.False(factory.TryCreate(new Dependencies(), Employees().Take(2).Expression, [], out _));
        Assert.False(factory.TryCreate(new Dependencies(), Employees().Skip(1).Expression, [], out _));
    }

    // ---- OptionalPredicateExpression ----

    [Fact]
    public void Convert_OptionalPredicateInAWhere_BecomesASqlOptionalPredicateWithGuardAndPredicate()
    {
        string? name = "Ann";
        var where = OptionalWhere(e => e.Name == name, OptionalGuardKind.NullOnly, out var guardNode);

        var result = Assert.IsType<SqlDerivedTableExpression>(ConvertExpression(where, identityProvider));

        var optional = Assert.IsType<SqlOptionalPredicateExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        Assert.Equal(SqlExpressionType.OptionalPredicate, optional.NodeType);
        Assert.Equal(OptionalGuardKind.NullOnly, optional.GuardKind);
        var guard = Assert.IsType<SqlParameterExpression>(optional.Guard);
        Assert.Equal("Ann", guard.Value);
        Assert.Equal(identityProvider.GetIdentity(guardNode), guard.Identity);
        var predicate = Assert.IsType<SqlBinaryExpression>(optional.Predicate);
        AssertColumn(predicate.Left, result.FromSource.Alias, "employee_name");
        // the guard and the predicate's own copy read the same variable, so they share one identity
        Assert.Equal(guard.Identity, Assert.IsType<SqlParameterExpression>(predicate.Right).Identity);
    }

    [Fact]
    public void Convert_OptionalPredicate_KeepsTheEmptyCollectionGuardKind()
    {
        string? name = null;
        var where = OptionalWhere(e => e.Name == name, OptionalGuardKind.NullOrEmptyCollection, out _);

        var result = Assert.IsType<SqlDerivedTableExpression>(ConvertExpression(where));

        var optional = Assert.IsType<SqlOptionalPredicateExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        Assert.Equal(OptionalGuardKind.NullOrEmptyCollection, optional.GuardKind);
        // a null value still converts: the guard is kept for the renderer to test, not folded away
        Assert.Null(Assert.IsType<SqlParameterExpression>(optional.Guard).Value);
    }

    [Fact]
    public void OptionalPredicateFactory_ClaimsOnlyOptionalPredicateExpressions()
    {
        var factory = new OptionalPredicateExpressionConverterFactory();
        var optional = new OptionalPredicateExpression(Expression.Constant(1), Expression.Constant(true));

        Assert.True(factory.TryCreate(new Dependencies(), optional, [], out var converter));
        Assert.IsType<OptionalPredicateExpressionConverter>(converter);
        Assert.False(factory.TryCreate(new Dependencies(), Expression.Constant(true), [], out var declined));
        Assert.Null(declined);
    }

    [Fact]
    public void OptionalPredicateExpression_Constructor_RejectsANullGuardOrPredicate()
    {
        Assert.Equal("guard", Assert.Throws<ArgumentNullException>(
            () => new OptionalPredicateExpression(null!, Expression.Constant(true))).ParamName);
        Assert.Equal("predicate", Assert.Throws<ArgumentNullException>(
            () => new OptionalPredicateExpression(Expression.Constant(1), null!)).ParamName);
    }

    [Fact]
    public void SqlOptionalPredicateExpression_Constructor_RejectsANullGuardOrPredicate()
    {
        var literal = new SqlLiteralExpression(1);

        Assert.Equal("guard", Assert.Throws<ArgumentNullException>(
            () => new SqlOptionalPredicateExpression(null!, literal)).ParamName);
        Assert.Equal("predicate", Assert.Throws<ArgumentNullException>(
            () => new SqlOptionalPredicateExpression(literal, null!)).ParamName);
    }

    // ---- Schema ----

    [Fact]
    public void Convert_Schema_ReturnsTheConvertedSourceUnchanged()
    {
        var call = Expression.Call(typeof(QueryExtensions), nameof(QueryExtensions.Schema), [typeof(Employee)],
            Employees().Where(e => e.Id > 1).Expression);

        var result = ConvertExpression(call);

        var query = Assert.IsType<SqlDerivedTableExpression>(result);
        AssertTable(query.FromSource.QuerySource, "employees");
        Assert.Single(query.WhereClause.FilterConditions);
    }

    [Fact]
    public void SchemaFactory_ClaimsOnlyQueryExtensionsSchema()
    {
        var factory = new SchemaExpressionConverterFactory();
        var schema = Expression.Call(typeof(QueryExtensions), nameof(QueryExtensions.Schema), [typeof(Employee)], Employees().Expression);
        var other = Expression.Call(typeof(OtherQueryExtensions), nameof(OtherQueryExtensions.Schema), [typeof(Employee)], Employees().Expression);

        Assert.True(factory.TryCreate(new Dependencies(), schema, [], out var converter));
        Assert.IsType<SchemaExpressionConverter>(converter);
        Assert.False(factory.TryCreate(new Dependencies(), other, [], out _));
    }

    // ---- Update / delete target opener ----

    [Fact]
    public void Convert_UpdateOfAJoinedFilteredTable_OpensTheTableAndMovesTheFilterIntoTheJoin()
    {
        Expression<Func<IQueryable<Employee>, IQueryable<Department>, int>> command = (employees, departments) =>
            employees.Join(departments.Where(d => d.Title != "closed"), e => e.DepartmentId, d => d.Id, (e, d) => new { e, d })
                .Update(row => row.d, row => new Department { Title = "open" }, row => row.e.Id > 0);

        var update = Assert.IsType<SqlUpdateExpression>(ConvertExpression(Bind(command)));

        var join = Assert.Single(update.Source.Joins);
        Assert.Equal(join.Alias, update.DataSource);
        AssertTable(join.QuerySource, "departments");
        var condition = Assert.IsType<SqlBinaryExpression>(join.JoinCondition);
        Assert.Equal(SqlExpressionType.AndAlso, condition.NodeType);
        var moved = Assert.IsType<SqlBinaryExpression>(condition.Right);
        Assert.Equal(SqlExpressionType.NullSafeNotEqual, moved.NodeType);
        AssertColumn(moved.Left, join.Alias, "department_title");
        Assert.Equal("department_title", Assert.Single(update.Columns));
    }

    [Fact]
    public void Convert_DeleteOfAJoinedFilteredTable_OpensTheTableToo()
    {
        Expression<Func<IQueryable<Employee>, IQueryable<Department>, int>> command = (employees, departments) =>
            employees.Join(departments.Where(d => d.Id > 10), e => e.DepartmentId, d => d.Id, (e, d) => new { e, d })
                .Delete(row => row.d, row => row.e.Id > 0);

        var delete = Assert.IsType<SqlDeleteExpression>(ConvertExpression(Bind(command)));

        var join = Assert.Single(delete.Source.Joins);
        Assert.Equal(join.Alias, delete.DataSourceAlias);
        AssertTable(join.QuerySource, "departments");
    }

    [Fact]
    public void Convert_UpdateOfAJoinedQueryThatIsMoreThanAFilter_IsLeftAloneAndRefused()
    {
        // the refusal used to be a bare cast message that did not say an update needs a table
        Expression<Func<IQueryable<Employee>, IQueryable<Department>, int>> command = (employees, departments) =>
            employees.Join(departments.Where(d => d.Id > 10).OrderBy(d => d.Title).Take(3), e => e.DepartmentId, d => d.Id, (e, d) => new { e, d })
                .Update(row => row.d, row => new Department { Title = "open" }, row => row.e.Id > 0);

        var exception = Assert.Throws<InvalidOperationException>(() => ConvertExpression(Bind(command)));

        Assert.Equal("Update needs a table to update, but the selected data source is not a table. A joined query can be updated when it only filters the table (Where); move ordering, paging, grouping or a projection out of it.", exception.Message);
    }

    // ---- Update and insert: output and set-clause errors ----

    [Fact]
    public void Convert_UpdateOutputOfAComputedValue_IsRejected()
    {
        Expression<Func<IQueryable<Employee>, IReadOnlyList<IReadOnlyDictionary<string, object>>>> command =
            employees => employees.Update(e => new Employee { Name = "x" }, e => e.Id == 1, e => new object[] { e.Id + 1 });

        var exception = Assert.Throws<InvalidCastException>(() => ConvertExpression(Bind(command)));

        Assert.Contains("Update output field 0 must select a stored column", exception.Message);
    }

    [Fact]
    public void Convert_UpdateOutputWithNoColumn_IsRejected()
    {
        Expression<Func<IQueryable<Employee>, IReadOnlyList<IReadOnlyDictionary<string, object>>>> command =
            employees => employees.Update(e => new Employee { Name = "x" }, e => e.Id == 1, e => new object[] { });

        var exception = Assert.Throws<InvalidOperationException>(() => ConvertExpression(Bind(command)));

        Assert.Equal("An update output selector must contain at least one column.", exception.Message);
    }

    [Fact]
    public void Convert_InsertOutputWithNoColumn_IsRejected()
    {
        Expression<Func<IQueryable<Employee>, IReadOnlyList<IReadOnlyDictionary<string, object>>>> command =
            employees => employees.Insert(() => new Employee { Name = "x" }, e => new object[] { });

        var exception = Assert.Throws<InvalidOperationException>(() => ConvertExpression(Bind(command)));

        Assert.Equal("An insert output selector must contain at least one column.", exception.Message);
    }

    [Fact]
    public void Convert_UpdateWhoseSetClauseIsTheRowItself_IsRejected()
    {
        Expression<Func<IQueryable<Employee>, int>> command = employees => employees.Update(e => e, e => e.Id == 1);

        var exception = Assert.Throws<InvalidOperationException>(() => ConvertExpression(Bind(command)));

        Assert.Equal("Argument 1 of Update must be a member-init expression, for example 'x => new T { Property = value }'.", exception.Message);
    }

    // ---- Member read from a sub query, and members no converter knows ----

    [Fact]
    public void Convert_MemberOfAFirstOrDefaultSubQuery_ProjectsThatMemberAndKeepsTheTop()
    {
        var provider = Provider;
        var query = Employees().Select(e => new
        {
            e.Name,
            Title = provider.DataSet<Department>().Where(d => d.Id == e.DepartmentId).FirstOrDefault()!.Title
        });

        var result = Convert(query);

        var subQuery = Assert.IsType<SqlDerivedTableExpression>(Projected(result, "Title"));
        Assert.Equal(1, subQuery.Top);
        var column = Assert.Single(subQuery.SelectColumnCollection.SelectColumns);
        AssertColumn(column.ColumnExpression, subQuery.FromSource.Alias, "department_title");
    }

    [Fact]
    public void Convert_DateTimeMemberNoConverterKnows_IsRefusedNamingTheMember()
    {
        // A member with no converter of its own (DateTime.TimeOfDay here) reaches MemberExpressionConverter with a
        // column as its parent. It used to end in a bare NotImplementedException with no message.
        var query = Employees().Select(e => e.HiredOn.TimeOfDay);

        var exception = Assert.Throws<NotSupportedException>(() => Convert(query));

        Assert.Equal("The member 'DateTime.TimeOfDay' in 'e.HiredOn.TimeOfDay' cannot be translated to SQL.", exception.Message);
    }

    // ---- Binary operators ----

    [Theory]
    [InlineData(ExpressionType.LessThanOrEqual, SqlExpressionType.LessThanOrEqual)]
    [InlineData(ExpressionType.NotEqual, SqlExpressionType.NotEqual)]
    public void Convert_ComparisonOperator_MapsToTheSameSqlOperator(ExpressionType operation, SqlExpressionType expected)
    {
        var parameter = Expression.Parameter(typeof(Employee), "e");
        var body = Expression.MakeBinary(operation, Expression.Property(parameter, nameof(Employee.Id)), Expression.Constant(4));
        var query = Employees().Where(Expression.Lambda<Func<Employee, bool>>(body, parameter));

        var result = Convert(query);

        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        Assert.Equal(expected, predicate.NodeType);
    }

    [Fact]
    public void Convert_NotEqualWithASideThatCanBeNull_BecomesNullSafeNotEqual()
    {
        // C#'s null != "x" is true; SQL's NULL <> 'x' is NULL
        var result = Convert(Employees().Where(e => e.Nickname != "x"));

        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        Assert.Equal(SqlExpressionType.NullSafeNotEqual, predicate.NodeType);
    }

    [Fact]
    public void Convert_EqualWithSidesThatCanBeNull_StaysEqual()
    {
        // == keeps SQL's =: two NULLs do not match, as in a join on keys
        var result = Convert(Employees().Where(e => e.Nickname == e.Name));

        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        Assert.Equal(SqlExpressionType.Equal, predicate.NodeType);
    }

    [Fact]
    public void Convert_OrElse_BecomesOneOrPredicate()
    {
        var result = Convert(Employees().Where(e => e.Id == 1 || e.Id == 2));

        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        Assert.Equal(SqlExpressionType.OrElse, predicate.NodeType);
    }

    [Fact]
    public void Convert_Coalesce_BecomesASqlCoalesce()
    {
        var result = Convert(Employees().Select(e => e.Nickname ?? e.Name));

        var coalesce = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.SelectColumnCollection.SelectColumns).ColumnExpression);
        Assert.Equal(SqlExpressionType.Coalesce, coalesce.NodeType);
        AssertColumn(coalesce.Left, result.FromSource.Alias, "nick_name");
        AssertColumn(coalesce.Right, result.FromSource.Alias, "employee_name");
    }

    [Fact]
    public void Convert_BitwiseAnd_IsRejectedNamingTheOperator()
    {
        var query = Employees().Select(e => e.Id & 1);

        var exception = Assert.Throws<NotSupportedException>(() => Convert(query));

        Assert.Equal("The binary operator 'And' is not supported.", exception.Message);
    }

    // ---- String CompareTo / Compare against 0 or 1 ----

    [Theory]
    [InlineData(ExpressionType.LessThan, 0, SqlExpressionType.LessThan)]
    [InlineData(ExpressionType.GreaterThan, 0, SqlExpressionType.GreaterThan)]
    [InlineData(ExpressionType.LessThanOrEqual, 0, SqlExpressionType.LessThanOrEqual)]
    [InlineData(ExpressionType.GreaterThanOrEqual, 1, SqlExpressionType.GreaterThan)]
    [InlineData(ExpressionType.NotEqual, 1, SqlExpressionType.LessThanOrEqual)]
    [InlineData(ExpressionType.Equal, 1, SqlExpressionType.GreaterThan)]
    public void Convert_CompareToAgainstAConstant_MapsToTheMatchingComparison(ExpressionType operation, int constant, SqlExpressionType expected)
    {
        var result = Convert(Employees().Where(CompareToPredicate(operation, constant)));

        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        Assert.Equal(expected, predicate.NodeType);
        AssertColumn(predicate.Left, result.FromSource.Alias, "employee_name");
        Assert.Equal("m", Assert.IsType<SqlLiteralExpression>(predicate.Right).LiteralValue);
    }

    [Fact]
    public void Convert_CompareToLessThanOne_IsLessThanOrEqual()
    {
        // string.Compare gives -1, 0 or 1, so 'Compare(a, b) < 1' holds for a == b too. It used to be mapped to '<'.
        var result = Convert(Employees().Where(CompareToPredicate(ExpressionType.LessThan, 1)));

        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        Assert.Equal(SqlExpressionType.LessThanOrEqual, predicate.NodeType);
        AssertColumn(predicate.Left, result.FromSource.Alias, "employee_name");
    }

    [Theory]
    [InlineData(ExpressionType.LessThanOrEqual, 1)]     // always holds; used to be mapped to '<'
    [InlineData(ExpressionType.GreaterThan, 0)]         // never holds; used to be mapped to '>'
    public void Convert_CompareToAgainstOneThatAlwaysOrNeverHolds_IsAConstantPredicate(ExpressionType operation, int right)
    {
        var result = Convert(Employees().Where(CompareToPredicate(operation, 1)));

        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        Assert.Equal(SqlExpressionType.Equal, predicate.NodeType);
        Assert.Equal(1, Assert.IsType<SqlLiteralExpression>(predicate.Left).LiteralValue);
        Assert.Equal(right, Assert.IsType<SqlLiteralExpression>(predicate.Right).LiteralValue);
    }


    [Theory]
    [InlineData(-1, true)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(-2, false)]
    public void CompareToFactory_AcceptsOnlyMinusOneZeroOrOne(int constant, bool accepted)
    {
        var factory = new StringCompareToConverterFactory();

        Assert.Equal(accepted, factory.TryCreate(new Dependencies(), CompareToPredicate(ExpressionType.Equal, constant).Body, [], out var converter));
        if (accepted)
            Assert.IsType<StringCompareToConverter>(converter);
    }

    // string.Compare gives -1, 0 or 1; these used to fail with "No Converter Factory has been defined"
    [Theory]
    [InlineData(ExpressionType.Equal, SqlExpressionType.LessThan)]                 // == -1
    [InlineData(ExpressionType.NotEqual, SqlExpressionType.GreaterThanOrEqual)]    // != -1
    [InlineData(ExpressionType.GreaterThan, SqlExpressionType.GreaterThanOrEqual)] // > -1
    [InlineData(ExpressionType.LessThanOrEqual, SqlExpressionType.LessThan)]       // <= -1
    public void Convert_CompareToAgainstMinusOne_MapsToTheMatchingComparison(ExpressionType operation, SqlExpressionType expected)
    {
        var result = Convert(Employees().Where(CompareToPredicate(operation, -1)));

        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        Assert.Equal(expected, predicate.NodeType);
        AssertColumn(predicate.Left, result.FromSource.Alias, "employee_name");
        Assert.Equal("m", Assert.IsType<SqlLiteralExpression>(predicate.Right).LiteralValue);
    }

    [Theory]
    [InlineData(ExpressionType.GreaterThanOrEqual, 1)]  // always holds
    [InlineData(ExpressionType.LessThan, 0)]            // never holds
    public void Convert_CompareToAgainstMinusOneThatAlwaysOrNeverHolds_IsAConstantPredicate(ExpressionType operation, int right)
    {
        var result = Convert(Employees().Where(CompareToPredicate(operation, -1)));

        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        Assert.Equal(SqlExpressionType.Equal, predicate.NodeType);
        Assert.Equal(1, Assert.IsType<SqlLiteralExpression>(predicate.Left).LiteralValue);
        Assert.Equal(right, Assert.IsType<SqlLiteralExpression>(predicate.Right).LiteralValue);
    }

    // the constant written first is read the other way round: 0 < Compare(a, b) is Compare(a, b) > 0
    [Theory]
    [InlineData(ExpressionType.LessThan, 0, SqlExpressionType.GreaterThan)]
    [InlineData(ExpressionType.GreaterThanOrEqual, 0, SqlExpressionType.LessThanOrEqual)]
    [InlineData(ExpressionType.Equal, -1, SqlExpressionType.LessThan)]
    [InlineData(ExpressionType.LessThan, -1, SqlExpressionType.GreaterThanOrEqual)]
    public void Convert_ConstantWrittenBeforeCompareTo_IsReadTheOtherWayRound(ExpressionType operation, int constant, SqlExpressionType expected)
    {
        var parameter = Expression.Parameter(typeof(Employee), "e");
        var compare = Expression.Call(
            Expression.Property(parameter, nameof(Employee.Name)),
            typeof(string).GetMethod(nameof(string.CompareTo), [typeof(string)])!,
            Expression.Constant("m"));
        var lambda = Expression.Lambda<Func<Employee, bool>>(
            Expression.MakeBinary(operation, Expression.Constant(constant), compare), parameter);

        var result = Convert(Employees().Where(lambda));

        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        Assert.Equal(expected, predicate.NodeType);
        AssertColumn(predicate.Left, result.FromSource.Alias, "employee_name");
        Assert.Equal("m", Assert.IsType<SqlLiteralExpression>(predicate.Right).LiteralValue);
    }

    [Fact]
    public void Convert_StaticCompareWithTheConstantFirst_ComparesTheTwoArguments()
    {
        var result = Convert(Employees().Where(e => 0 > string.Compare(e.Name, "m")));

        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        Assert.Equal(SqlExpressionType.LessThan, predicate.NodeType);
        AssertColumn(predicate.Left, result.FromSource.Alias, "employee_name");
    }

    // ---- ToString factory ----

    [Fact]
    public void ToStringFactory_ClaimsAnInstanceToStringWithNoArgumentsAndAStaticOneWithOne()
    {
        Expression<Func<Employee, string>> instance = e => e.Id.ToString();
        Expression<Func<Employee, string>> staticCall = e => System.Convert.ToString(e.Id);
        Expression<Func<Employee, string>> formatted = e => e.Id.ToString("N2");
        var factory = new ToStringConverterFactory();

        Assert.True(factory.TryCreate(new Dependencies(), instance.Body, [], out var first));
        Assert.IsType<ToStringConverter>(first);
        Assert.True(factory.TryCreate(new Dependencies(), staticCall.Body, [], out _));
        Assert.False(factory.TryCreate(new Dependencies(), formatted.Body, [], out _));
    }

    [Fact]
    public void Convert_ToString_IsACastToAnUnlimitedNonUnicodeString()
    {
        var result = Convert(Employees().Select(e => e.Id.ToString()));

        var cast = Assert.IsType<SqlCastExpression>(Assert.Single(result.SelectColumnCollection.SelectColumns).ColumnExpression);
        AssertColumn(cast.Expression, result.FromSource.Alias, "employee_id");
    }

    // ---- Converter base: dependencies, trace log, post processor, user factories ----

    [Fact]
    public void ConverterDependencies_Constructor_RejectsNullServicesButAcceptsANullLogger()
    {
        var factory = new SqlExpressionFactory();
        var reflection = new ReflectionService();
        var mapper = new LambdaParameterToDataSourceMapper();

        Assert.Equal("sqlFactory", Assert.Throws<ArgumentNullException>(
            () => new LinqToSqlExpressionConverterDependencies(null!, reflection, mapper, null!)).ParamName);
        Assert.Equal("reflectionService", Assert.Throws<ArgumentNullException>(
            () => new LinqToSqlExpressionConverterDependencies(factory, null!, mapper, null!)).ParamName);
        Assert.Equal("lambdaParamMapper", Assert.Throws<ArgumentNullException>(
            () => new LinqToSqlExpressionConverterDependencies(factory, reflection, null!, null!)).ParamName);
        Assert.Null(new LinqToSqlExpressionConverterDependencies(factory, reflection, mapper, null!).Logger);
    }

    [Fact]
    public void Convert_WithTraceEnabled_LogsEnteringExitingAndEachConvertedChild()
    {
        var logger = new RecordingLogger(traceEnabled: true);

        ConvertWith(Employees().Where(e => e.Id > 1).Select(e => e.Name).Expression, logger: logger);

        Assert.Contains(logger.Lines, line => line == "Entering Converter: Where");
        Assert.Contains(logger.Lines, line => line == "Entering Converter: Select");
        Assert.Contains(logger.Lines, line => line.StartsWith("Exiting Converter (") && line.EndsWith("Select"));
        Assert.Contains(logger.Lines, line => line.StartsWith("Child converted ("));
        Assert.Contains(logger.Lines, line => line == "scope:Where");
    }

    [Fact]
    public void Convert_WithTraceDisabled_LogsNothing()
    {
        var logger = new RecordingLogger(traceEnabled: false);

        ConvertWith(Employees().Where(e => e.Id > 1).Expression, logger: logger);

        Assert.Empty(logger.Lines);
    }

    [Fact]
    public void Convert_WithAPostprocessor_ReturnsWhatThePostprocessorGivesForTheConvertedTree()
    {
        var postprocessor = new MarkingPostprocessor();

        var result = ConvertWith(Employees().Expression, postprocessor: postprocessor);

        Assert.Same(postprocessor.Marker, result);
        Assert.IsType<SqlDerivedTableExpression>(postprocessor.Received);
    }

    [Fact]
    public void Convert_UserFactory_IsAskedBeforeTheDefaultOnes()
    {
        var result = Assert.IsType<SqlDerivedTableExpression>(ConvertWith(
            Employees().Select(e => e.Name.ToUpper()).Expression,
            userFactories: [new LiteralForMethodFactory(nameof(string.ToUpper), "overridden")]));

        var column = Assert.Single(result.SelectColumnCollection.SelectColumns);
        Assert.Equal("overridden", Assert.IsType<SqlLiteralExpression>(column.ColumnExpression).LiteralValue);
    }

    [Fact]
    public void Convert_QuerySourceThatIsNotAQuery_IsRejectedNamingBothConverters()
    {
        var source = Expression.Call(typeof(TestSources).GetMethod(nameof(TestSources.Rows))!);
        Expression<Func<Employee, bool>> predicate = e => e.Id > 1;
        var where = Expression.Call(typeof(Queryable), nameof(Queryable.Where), [typeof(Employee)], source, Expression.Quote(predicate));

        var exception = Assert.Throws<InvalidOperationException>(() => ConvertWith(where,
            userFactories: [new LiteralForMethodFactory(nameof(TestSources.Rows), "not a query")]));

        Assert.Contains("has been marked as Query Converter", exception.Message);
        Assert.Contains(nameof(WhereQueryMethodExpressionConverter), exception.Message);
        Assert.Contains(nameof(LiteralConverter), exception.Message);
    }

    // ---- Produced nodes under SqlExpressionVisitor: an unchanged walk returns the same tree ----

    [Fact]
    public void Visit_TreeWithEveryConvertedScalarNode_ReturnsTheSameTree()
    {
        var since = new DateTime(2020, 1, 1);
        var result = Convert(Employees().Select(e => new
        {
            Added = e.HiredOn.AddDays(3),
            Year = e.HiredOn.Year,
            Days = e.HiredOn.Subtract(since).Days,
            Negated = -e.Id,
            Upper = e.Name.ToUpper(),
            Built = new DateTime(e.Id, 1, 1),
            Absolute = Math.Abs(e.Id),
            Flag = !(e.Id > 1) ? 1 : 0
        }));

        Assert.Same(result, new PlainSqlVisitor().Visit(result));
    }

    [Fact]
    public void Visit_JoinedQuery_ReturnsTheSameTree_AndReplacingTheJoinConditionRebuildsOnlyThatJoin()
    {
        var result = Convert(Employees()
            .LeftJoin(Departments(), (e, d) => new { e, d }, row => row.e.DepartmentId == row.d.Id)
            .Select(row => row.d.Title));
        var join = Assert.Single(result.Joins);
        var replacement = new SqlLiteralExpression(true);

        Assert.Same(result, new PlainSqlVisitor().Visit(result));
        var visited = Assert.IsType<SqlDerivedTableExpression>(new ReplaceVisitor(join.JoinCondition, replacement).Visit(result));

        Assert.NotSame(result, visited);
        var newJoin = Assert.Single(visited.Joins);
        Assert.Same(replacement, newJoin.JoinCondition);
        Assert.Equal(join.Alias, newJoin.Alias);
        Assert.Equal(join.JoinType, newJoin.JoinType);
        Assert.Same(result.FromSource, visited.FromSource);
    }

    [Fact]
    public void Visit_ReplacingAnOrderByColumn_RebuildsTheOrderKeepingTheDirection()
    {
        var result = Convert(Employees().OrderByDescending(e => e.Name).Select(e => e.Id));
        var order = Assert.Single(result.OrderByClause.OrderByColumns);
        var replacement = new SqlLiteralExpression(2);

        var visited = Assert.IsType<SqlDerivedTableExpression>(new ReplaceVisitor(order.ColumnExpression, replacement).Visit(result));

        var newOrder = Assert.Single(visited.OrderByClause.OrderByColumns);
        Assert.Same(replacement, newOrder.ColumnExpression);
        Assert.Equal(order.Direction, newOrder.Direction);
    }

    // ---- Produced nodes under SqlExpressionVisitor: replacing a child rebuilds the node, keeping the rest ----

    [Fact]
    public void Visit_DateAdd_ReplacingTheIntervalKeepsThePartAndTheDate()
    {
        var node = Single<SqlDateAddExpression>(Convert(Employees().Select(e => e.HiredOn.AddDays(3))));
        var replacement = new SqlLiteralExpression(9);

        var rebuilt = Assert.IsType<SqlDateAddExpression>(new ReplaceVisitor(node.Interval, replacement).Visit(node));

        Assert.NotSame(node, rebuilt);
        Assert.Same(replacement, rebuilt.Interval);
        Assert.Same(node.DateExpression, rebuilt.DateExpression);
        Assert.Equal(node.DatePart, rebuilt.DatePart);
        Assert.Same(node, node.Update(node.Interval, node.DateExpression));
    }

    [Fact]
    public void Visit_DatePart_ReplacingTheDateKeepsThePart()
    {
        var node = Single<SqlDatePartExpression>(Convert(Employees().Select(e => e.HiredOn.Year)));
        var replacement = new SqlLiteralExpression(DateTime.MinValue);

        var rebuilt = Assert.IsType<SqlDatePartExpression>(new ReplaceVisitor(node.DateExpression, replacement).Visit(node));

        Assert.Same(replacement, rebuilt.DateExpression);
        Assert.Equal(SqlDatePart.Year, rebuilt.DatePart);
        Assert.Same(node, node.Update(node.DateExpression));
    }

    [Fact]
    public void Visit_DateSubtract_ReplacingTheStartKeepsTheEndAndThePart()
    {
        var since = new DateTime(2020, 1, 1);
        var node = Single<SqlDateSubtractExpression>(Convert(Employees().Select(e => e.HiredOn.Subtract(since).Days)));
        var replacement = new SqlLiteralExpression(DateTime.MinValue);

        var rebuilt = Assert.IsType<SqlDateSubtractExpression>(new ReplaceVisitor(node.StartDate, replacement).Visit(node));

        Assert.Same(replacement, rebuilt.StartDate);
        Assert.Same(node.EndDate, rebuilt.EndDate);
        Assert.Equal(node.DatePart, rebuilt.DatePart);
        Assert.Same(node, node.Update(node.StartDate, node.EndDate));
    }

    [Fact]
    public void Visit_Negate_ReplacingTheOperandRebuildsTheNegation()
    {
        var node = Single<SqlNegateExpression>(Convert(Employees().Select(e => -e.Id)));
        var replacement = new SqlLiteralExpression(5);

        var rebuilt = Assert.IsType<SqlNegateExpression>(new ReplaceVisitor(node.Operand, replacement).Visit(node));

        Assert.Same(replacement, rebuilt.Operand);
        Assert.Equal(SqlExpressionType.Negate, rebuilt.NodeType);
        Assert.Same(node, node.Update(node.Operand));
    }

    [Fact]
    public void Visit_Not_ReplacingTheOperandRebuildsTheNot()
    {
        var operand = new SqlLiteralExpression(true);
        var node = new SqlNotExpression(operand);
        var replacement = new SqlLiteralExpression(false);

        var rebuilt = Assert.IsType<SqlNotExpression>(new ReplaceVisitor(operand, replacement).Visit(node));

        Assert.Same(replacement, rebuilt.Operand);
        Assert.Same(node, new PlainSqlVisitor().Visit(node));
        Assert.Same(node, node.Update(operand));
    }

    [Fact]
    public void Visit_StringFunction_ReplacingTheStringKeepsTheFunctionAndArguments()
    {
        var node = Single<SqlStringFunctionExpression>(Convert(Employees().Select(e => e.Name.Substring(1, 2))));
        var replacement = new SqlLiteralExpression("abc");

        var rebuilt = Assert.IsType<SqlStringFunctionExpression>(new ReplaceVisitor(node.StringExpression, replacement).Visit(node));

        Assert.Same(replacement, rebuilt.StringExpression);
        Assert.Equal(node.StringFunction, rebuilt.StringFunction);
        Assert.Equal(node.Arguments, rebuilt.Arguments);
        Assert.Same(node, node.Update(node.StringExpression, node.Arguments.ToArray()));
    }

    [Fact]
    public void Visit_NewDateTime_ReplacingTheYearKeepsTheOtherParts()
    {
        var node = Single<SqlNewDateTimeExpression>(Convert(Employees().Select(e => new DateTime(e.Id, 1, 1))));
        var replacement = new SqlLiteralExpression(1999);

        var rebuilt = Assert.IsType<SqlNewDateTimeExpression>(new ReplaceVisitor(node.Year, replacement).Visit(node));

        Assert.Same(replacement, rebuilt.Year);
        Assert.Same(node.Month, rebuilt.Month);
        Assert.Same(node.Day, rebuilt.Day);
        Assert.Same(node, new PlainSqlVisitor().Visit(node));
    }

    [Fact]
    public void Visit_MathFunction_ReplacingTheArgumentKeepsTheFunction()
    {
        var node = Single<SqlMathFunctionExpression>(Convert(Employees().Select(e => Math.Abs(e.Id))));
        var argument = Assert.Single(node.Arguments);
        var replacement = new SqlLiteralExpression(-3);

        var rebuilt = Assert.IsType<SqlMathFunctionExpression>(new ReplaceVisitor(argument, replacement).Visit(node));

        Assert.Same(replacement, Assert.Single(rebuilt.Arguments));
        Assert.Equal(node.Function, rebuilt.Function);
        Assert.Same(node, new PlainSqlVisitor().Visit(node));
    }

    [Fact]
    public void Visit_Like_ReplacingThePatternKeepsTheKind()
    {
        var column = new SqlLiteralExpression("name");
        var pattern = new SqlLiteralExpression("a%");
        var node = new SqlLikeExpression(column, pattern, SqlExpressionType.LikeStartsWith);
        var replacement = new SqlLiteralExpression("b%");

        var rebuilt = Assert.IsType<SqlLikeExpression>(new ReplaceVisitor(pattern, replacement).Visit(node));

        Assert.Same(replacement, rebuilt.Pattern);
        Assert.Same(column, rebuilt.Expression);
        Assert.Equal(SqlExpressionType.LikeStartsWith, rebuilt.NodeType);
        Assert.Same(node, new PlainSqlVisitor().Visit(node));
    }

    [Fact]
    public void SqlLikeExpression_Constructor_RejectsANodeTypeThatIsNotALike()
    {
        var literal = new SqlLiteralExpression("x");

        var exception = Assert.Throws<InvalidOperationException>(() => new SqlLikeExpression(literal, literal, SqlExpressionType.Equal));

        Assert.Equal("SqlExpressionType 'Equal' is not a valid SqlLikeExpression", exception.Message);
    }

    [Fact]
    public void Visit_LikeAny_ReplacingTheValuesKeepsTheMatchMode()
    {
        var column = new SqlLiteralExpression("name");
        var values = new SqlParameterExpression(new[] { "a", "b" });
        var node = new SqlLikeAnyExpression(column, values, LikeMatchMode.StartsWith);
        var replacement = new SqlParameterExpression(new[] { "c" });

        var rebuilt = Assert.IsType<SqlLikeAnyExpression>(new ReplaceVisitor(values, replacement).Visit(node));

        Assert.Same(replacement, rebuilt.Values);
        Assert.Equal(LikeMatchMode.StartsWith, rebuilt.MatchMode);
        Assert.Same(node, new PlainSqlVisitor().Visit(node));
    }

    [Fact]
    public void Visit_OptionalPredicate_ReplacingTheGuardKeepsThePredicateAndTheKind()
    {
        var guard = new SqlParameterExpression("x");
        var predicate = new SqlLiteralExpression(true);
        var node = new SqlOptionalPredicateExpression(guard, predicate, OptionalGuardKind.NullOrEmptyCollection);
        var replacement = new SqlParameterExpression("y");

        var rebuilt = Assert.IsType<SqlOptionalPredicateExpression>(new ReplaceVisitor(guard, replacement).Visit(node));

        Assert.Same(replacement, rebuilt.Guard);
        Assert.Same(predicate, rebuilt.Predicate);
        Assert.Equal(OptionalGuardKind.NullOrEmptyCollection, rebuilt.GuardKind);
        Assert.Same(node, new PlainSqlVisitor().Visit(node));
    }

    [Fact]
    public void Visit_Collection_ReplacingAnItemKeepsTheOrder()
    {
        var first = new SqlLiteralExpression(1);
        var second = new SqlLiteralExpression(2);
        var node = new SqlCollectionExpression([first, second]);
        var replacement = new SqlLiteralExpression(3);

        var rebuilt = Assert.IsType<SqlCollectionExpression>(new ReplaceVisitor(second, replacement).Visit(node));

        Assert.Equal([first, replacement], rebuilt.SqlExpressions);
        Assert.Same(node, new PlainSqlVisitor().Visit(node));
    }

    [Fact]
    public void Visit_EmptyCollection_ReturnsTheSameNode()
    {
        // The constructor accepts an empty collection, but Update (which every visitor calls) used to throw on one,
        // so walking a tree that held an empty collection failed even when nothing was changed.
        var node = new SqlCollectionExpression([]);

        Assert.Same(node, new PlainSqlVisitor().Visit(node));
    }

    [Fact]
    public void Collection_UpdateWithAnEmptyList_RebuildsTheNode()
    {
        var node = new SqlCollectionExpression([new SqlLiteralExpression(1)]);

        var rebuilt = node.Update([]);

        Assert.NotSame(node, rebuilt);
        Assert.Empty(rebuilt.SqlExpressions);
        Assert.Equal("items", Assert.Throws<ArgumentNullException>(() => node.Update(null!)).ParamName);
    }

    [Fact]
    public void Visit_DefaultIfEmpty_ReplacingTheTableRebuildsTheNode()
    {
        var table = Convert(Employees());
        var node = new SqlDefaultIfEmptyExpression(table);
        var replacement = Convert(Departments());

        var rebuilt = Assert.IsType<SqlDefaultIfEmptyExpression>(new ReplaceVisitor(table, replacement).Visit(node));

        Assert.Same(replacement, rebuilt.DerivedTable);
        Assert.Same(node, new PlainSqlVisitor().Visit(node));
        Assert.Same(node, node.Update(table));
    }

    [Fact]
    public void SqlDefaultIfEmptyExpression_Constructor_RefusesANullTable()
    {
        // like every other node here; it used to accept null and fail later, far from the cause
        Assert.Equal("derivedTable", Assert.Throws<ArgumentNullException>(() => new SqlDefaultIfEmptyExpression(null!)).ParamName);
    }

    [Fact]
    public void Visit_Delete_UnchangedReturnsTheSameNode_AndReplacingTheSourceKeepsTheTarget()
    {
        Expression<Func<IQueryable<Employee>, int>> command = employees => employees.Delete(e => e.Id == 1);
        var delete = Assert.IsType<SqlDeleteExpression>(ConvertExpression(Bind(command)));
        var predicate = Assert.Single(delete.Source.WhereClause.FilterConditions).Predicate;

        Assert.Same(delete, new PlainSqlVisitor().Visit(delete));
        var rebuilt = Assert.IsType<SqlDeleteExpression>(new ReplaceVisitor(predicate, new SqlLiteralExpression(true)).Visit(delete));

        Assert.NotSame(delete, rebuilt);
        Assert.Equal(delete.DataSourceAlias, rebuilt.DataSourceAlias);
    }

    [Fact]
    public void SqlDeleteExpression_Constructor_RejectsATargetOutsideTheQuery()
    {
        var source = Convert(Employees());

        var exception = Assert.Throws<ArgumentException>(() => new SqlDeleteExpression(source, Guid.NewGuid()));

        Assert.Equal("dataSourceAlias", exception.ParamName);
        Assert.Contains("must be part of the query", exception.Message);
    }

    [Fact]
    public void Visit_Update_ReplacingAValueKeepsTheColumnsAndTarget()
    {
        Expression<Func<IQueryable<Employee>, int>> command =
            employees => employees.Update(e => new Employee { Name = "x" }, e => e.Id == 1);
        var update = Assert.IsType<SqlUpdateExpression>(ConvertExpression(Bind(command)));
        var value = Assert.Single(update.Values);
        var replacement = new SqlLiteralExpression("y");

        Assert.Same(update, new PlainSqlVisitor().Visit(update));
        var rebuilt = Assert.IsType<SqlUpdateExpression>(new ReplaceVisitor(value, replacement).Visit(update));

        Assert.Same(replacement, Assert.Single(rebuilt.Values));
        Assert.Equal(update.Columns, rebuilt.Columns);
        Assert.Equal(update.DataSource, rebuilt.DataSource);
    }

    [Fact]
    public void Visit_UpdateWithOutput_ReplacingTheOutputColumnRebuildsTheOutputKeepingItsAlias()
    {
        Expression<Func<IQueryable<Employee>, IReadOnlyList<IReadOnlyDictionary<string, object>>>> command =
            employees => employees.Update(e => new Employee { Name = "x" }, e => e.Id == 1, e => new object[] { e.Name });
        var update = Assert.IsType<SqlUpdateExpression>(ConvertExpression(Bind(command)));
        var output = Assert.Single(update.Outputs);
        var replacement = new SqlOutputColumnExpression(SqlOutputSource.Inserted, "other");

        var rebuilt = Assert.IsType<SqlUpdateExpression>(new ReplaceVisitor(output.ColumnExpression, replacement).Visit(update));

        var newOutput = Assert.Single(rebuilt.Outputs);
        Assert.Same(replacement, newOutput.ColumnExpression);
        Assert.Equal(output.Alias, newOutput.Alias);
    }

    [Fact]
    public void Visit_Insert_UnchangedReturnsTheSameNode_AndReplacingAValueKeepsTheColumns()
    {
        Expression<Func<IQueryable<Employee>, int>> command = employees => employees.Insert(() => new Employee { Name = "x" });
        var insert = Assert.IsType<SqlInsertExpression>(ConvertExpression(Bind(command)));
        var value = Assert.Single(insert.Values);
        var replacement = new SqlLiteralExpression("y");

        Assert.Same(insert, new PlainSqlVisitor().Visit(insert));
        var rebuilt = Assert.IsType<SqlInsertExpression>(new ReplaceVisitor(value, replacement).Visit(insert));

        Assert.Same(replacement, Assert.Single(rebuilt.Values));
        Assert.Equal(insert.Columns, rebuilt.Columns);
        Assert.Same(insert.Table, rebuilt.Table);
    }

    [Fact]
    public void SqlInsertExpression_UpdateWithNullOutputs_IsTheSameAsAnEmptyOutputList()
    {
        var insert = new SqlInsertExpression(new SqlTable("t"), ["c"], [new SqlLiteralExpression(1)], null!);

        Assert.Same(insert, insert.Update(insert.Values.ToArray(), null!));
        Assert.Throws<ArgumentNullException>(() => insert.Update(null!, []));
    }

    [Fact]
    public void Visit_InsertInto_ReplacingTheSelectKeepsTheTableAndColumns()
    {
        var select = Convert(Employees().Select(e => new { e.Name }));
        var node = new SqlInsertIntoExpression(new SqlTable("archive"), [new TableColumn("archived_name", "Name")], select);
        var replacement = Convert(Departments().Select(d => new { Name = d.Title }));

        var rebuilt = Assert.IsType<SqlInsertIntoExpression>(new ReplaceVisitor(select, replacement).Visit(node));

        Assert.Same(replacement, rebuilt.SelectQuery);
        Assert.Same(node.SqlTable, rebuilt.SqlTable);
        Assert.Same(node.TableColumns, rebuilt.TableColumns);
        Assert.Same(node, new PlainSqlVisitor().Visit(node));
    }

    [Fact]
    public void SqlInsertIntoExpression_Constructor_RejectsNoColumns()
    {
        var select = Convert(Employees());

        var exception = Assert.Throws<ArgumentException>(() => new SqlInsertIntoExpression(new SqlTable("t"), [], select));

        Assert.Equal("tableColumns", exception.ParamName);
    }

    [Fact]
    public void ScalarNodes_Constructors_RejectNullOperands()
    {
        var literal = new SqlLiteralExpression(1);

        Assert.Equal("operand", Assert.Throws<ArgumentNullException>(() => new SqlNegateExpression(null!)).ParamName);
        Assert.Equal("operand", Assert.Throws<ArgumentNullException>(() => new SqlNotExpression(null!)).ParamName);
        Assert.Equal("interval", Assert.Throws<ArgumentNullException>(() => new SqlDateAddExpression(SqlDatePart.Day, null!, literal)).ParamName);
        Assert.Equal("dateExpression", Assert.Throws<ArgumentNullException>(() => new SqlDateAddExpression(SqlDatePart.Day, literal, null!)).ParamName);
        Assert.Equal("dateExpression", Assert.Throws<ArgumentNullException>(() => new SqlDatePartExpression(SqlDatePart.Day, null!)).ParamName);
        Assert.Equal("startDate", Assert.Throws<ArgumentNullException>(() => new SqlDateSubtractExpression(SqlDatePart.Day, null!, literal)).ParamName);
        Assert.Equal("endDate", Assert.Throws<ArgumentNullException>(() => new SqlDateSubtractExpression(SqlDatePart.Day, literal, null!)).ParamName);
        Assert.Equal("stringExpression", Assert.Throws<ArgumentNullException>(() => new SqlStringFunctionExpression(SqlStringFunction.ToUpper, null!, [])).ParamName);
        Assert.Equal("values", Assert.Throws<ArgumentNullException>(() => new SqlLikeAnyExpression(literal, null!, LikeMatchMode.Contains)).ParamName);
    }

    // ---- helpers ----

    private SqlDerivedTableExpression Convert(IQueryable query, IVariableIdentityProvider? provider = null)
        => Assert.IsType<SqlDerivedTableExpression>(ConvertExpression(query.Expression, provider));

    private static SqlExpression ConvertExpression(Expression expression, IVariableIdentityProvider? provider = null)
    {
        var normalizer = new QueryRootNormalizationPreprocessor();
        normalizer.Initialize();
        return LinqToSqlTestConverter.ConvertWithMappings(normalizer.Preprocess(expression), [EmployeeMapping, DepartmentMapping], provider);
    }

    /// <summary>The wiring of <see cref="LinqToSqlTestConverter"/>, with the logger, post processor and user factories open.</summary>
    private static SqlExpression ConvertWith(
        Expression expression,
        ILogger? logger = null,
        ISqlExpressionPostprocessorProvider? postprocessor = null,
        IEnumerable<IExpressionConverterFactory<Expression, SqlExpression>>? userFactories = null)
    {
        var reflection = new ReflectionService();
        var evaluator = new ExpressionEvaluator();
        var services = new ServiceMap(new Dictionary<Type, object>
        {
            [typeof(IReflectionService)] = reflection,
            [typeof(IExpressionEvaluator)] = evaluator,
            [typeof(ISqlExpressionFactory)] = new SqlExpressionFactory(),
            [typeof(ISqlDataTypeFactory)] = new SqlDataTypeFactory(),
            [typeof(ILambdaParameterToDataSourceMapper)] = new LambdaParameterToDataSourceMapper(),
            [typeof(ILogger)] = logger ?? NullLogger.Instance,
            [typeof(IModel)] = new Model()
        });
        var factories = new LinqToSqlConverterFactoryProvider(reflection, evaluator, new VariableIdentityProvider(), userFactories ?? []);
        var treeConverter = new LinqToSqlExpressionTreeConverter(services, factories);
        return new LinqToSqlConverter(treeConverter, postprocessor).Convert(expression);
    }

    /// <summary>Replaces each lambda parameter of a write command with a query root of its element type.</summary>
    private static Expression Bind(LambdaExpression command) => new ParameterToRoot(command.Parameters).Visit(command.Body);

    private static MethodCallExpression OptionalWhere(
        Expression<Func<Employee, bool>> predicate, OptionalGuardKind kind, out Expression guardNode)
    {
        guardNode = ((BinaryExpression)predicate.Body).Right;
        var optional = new OptionalPredicateExpression(guardNode, predicate.Body, kind);
        var lambda = Expression.Lambda<Func<Employee, bool>>(optional, predicate.Parameters);
        return Expression.Call(typeof(Queryable), nameof(Queryable.Where), [typeof(Employee)],
            Employees().Expression, Expression.Quote(lambda));
    }

    private static Expression<Func<Employee, bool>> CompareToPredicate(ExpressionType operation, int constant)
    {
        var parameter = Expression.Parameter(typeof(Employee), "e");
        var compare = Expression.Call(
            Expression.Property(parameter, nameof(Employee.Name)),
            typeof(string).GetMethod(nameof(string.CompareTo), [typeof(string)])!,
            Expression.Constant("m"));
        return Expression.Lambda<Func<Employee, bool>>(
            Expression.MakeBinary(operation, compare, Expression.Constant(constant)), parameter);
    }

    private static T Single<T>(SqlExpression root) where T : SqlExpression => Assert.Single(All<T>(root));

    private static List<T> All<T>(SqlExpression root) where T : SqlExpression
    {
        var finder = new NodeFinder<T>();
        finder.Visit(root);
        return finder.Found;
    }

    private static IEnumerable<Expression> FindMember(Expression root, string name)
    {
        var finder = new MemberFinder(name);
        finder.Visit(root);
        return finder.Found.Count > 0 ? finder.Found : throw new InvalidOperationException($"Member '{name}' not found.");
    }

    private static IEnumerable<string> Aliases(SqlDerivedTableExpression query)
        => query.SelectColumnCollection.SelectColumns.Select(column => column.Alias);

    private static SqlExpression Projected(SqlDerivedTableExpression query, string alias)
        => Assert.Single(query.SelectColumnCollection.SelectColumns, column => column.Alias == alias).ColumnExpression;

    private static void AssertTable(SqlExpression expression, string tableName)
        => Assert.Equal(tableName, Assert.IsType<SqlTableExpression>(expression).SqlTable.TableName);

    private static void AssertColumn(SqlExpression expression, Guid sourceAlias, string columnName)
    {
        var column = Assert.IsType<SqlDataSourceColumnExpression>(expression);
        Assert.Equal(sourceAlias, column.DataSourceAlias);
        Assert.Equal(columnName, column.ColumnName);
    }

    /// <summary>The services a factory asks for when it does claim an expression.</summary>
    private sealed class Dependencies : IConverterDependencies
    {
        private readonly Dictionary<Type, object> services = new()
        {
            [typeof(ISqlExpressionFactory)] = new SqlExpressionFactory(),
            [typeof(IReflectionService)] = new ReflectionService(),
            [typeof(ISqlDataTypeFactory)] = new SqlDataTypeFactory(),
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

    private sealed class ServiceMap(IReadOnlyDictionary<Type, object> services) : IExpressionConverterDependencyProvider
    {
        public object GetDependencyRequired(Type type) => services[type];

        public T GetDependencyRequired<T>() => (T)GetDependencyRequired(typeof(T));
    }

    private sealed class Model : IModel
    {
        public bool CanBeEntity(Type type) => type == typeof(Employee) || type == typeof(Department);

        public EntityMetadata GetRequiredEntity(Type type)
            => type == typeof(Employee) ? EmployeeMapping
                : type == typeof(Department) ? DepartmentMapping
                : throw new InvalidOperationException($"No test entity mapping for {type}.");
    }

    private sealed class RecordingLogger(bool traceEnabled) : ILogger
    {
        public List<string> Lines { get; } = [];

        public IDisposable BeginScope<TState>(TState state) where TState : notnull
        {
            this.Lines.Add($"scope:{state}");
            return new Scope();
        }

        public bool IsEnabled(LogLevel logLevel) => traceEnabled;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => this.Lines.Add(formatter(state, exception));

        private sealed class Scope : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }

    private sealed class MarkingPostprocessor : ISqlExpressionPostprocessorProvider
    {
        public SqlExpression Marker { get; } = new SqlLiteralExpression("post-processed");

        public SqlExpression? Received { get; private set; }

        public SqlExpression Postprocess(SqlExpression sqlExpression)
        {
            this.Received = sqlExpression;
            return this.Marker;
        }
    }

    /// <summary>A user factory: claims any method of the given name and converts it to a literal.</summary>
    private sealed class LiteralForMethodFactory(string methodName, object value) : LinqToSqlExpressionConverterFactoryBase<MethodCallExpression>
    {
        public override bool TryCreate(IConverterDependencies converterDependencies, Expression expression,
            ExpressionConverterBase<Expression, SqlExpression>[] converterStack, out ExpressionConverterBase<Expression, SqlExpression> converter)
        {
            if (expression is MethodCallExpression call && call.Method.Name == methodName)
            {
                converter = new LiteralConverter(this.GetConverterDependencies(converterDependencies), call, converterStack, value);
                return true;
            }
            converter = null!;
            return false;
        }
    }

    private sealed class LiteralConverter(
        LinqToSqlExpressionConverterDependencies dependencies, MethodCallExpression call,
        ExpressionConverterBase<Expression, SqlExpression>[] converterStack, object value)
        : LinqToNonSqlQueryConverterBase<MethodCallExpression>(dependencies, call, converterStack)
    {
        public override SqlExpression Convert(SqlExpression[] convertedChildren) => new SqlLiteralExpression(value);
    }

    private sealed class ParameterToRoot(IReadOnlyCollection<ParameterExpression> roots) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node)
            => roots.Contains(node) ? new QueryRootExpression(node.Type.GetGenericArguments()[0]) : node;
    }

    private sealed class NodeFinder<T> : SqlExpressionVisitor where T : SqlExpression
    {
        public List<T> Found { get; } = [];

        public override SqlExpression Visit(SqlExpression node)
        {
            if (node is T match)
                this.Found.Add(match);
            return base.Visit(node);
        }
    }

    private sealed class MemberFinder(string name) : ExpressionVisitor
    {
        public List<Expression> Found { get; } = [];

        protected override Expression VisitMember(MemberExpression node)
        {
            if (node.Member.Name == name && node.Expression is ConstantExpression)
                this.Found.Add(node);
            return base.VisitMember(node);
        }
    }

    private sealed class PlainSqlVisitor : SqlExpressionVisitor
    {
    }

    private sealed class ReplaceVisitor(SqlExpression from, SqlExpression to) : SqlExpressionVisitor
    {
        public override SqlExpression Visit(SqlExpression node) => node == from ? to : base.Visit(node);
    }

    public static class TestSources
    {
        public static IQueryable<Employee> Rows() => throw new NotSupportedException();
    }

    private static class OtherQueryExtensions
    {
        public static IQueryable<T> LeftJoin<T>(IQueryable<T> source) => source;

        public static T Schema<T>(IQueryable<T> source) => throw new NotSupportedException();
    }

    public sealed class FromPair
    {
        public Employee E { get; set; } = null!;
        public Department D { get; set; } = null!;
    }

    private sealed class Pair
    {
        public Employee E { get; set; } = null!;
        public Department D { get; set; } = null!;
    }

    public sealed class Employee
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string? Nickname { get; set; }
        public int DepartmentId { get; set; }
        public DateTime HiredOn { get; set; }
    }

    public sealed class Department
    {
        public int Id { get; set; }
        public string Title { get; set; } = "";
    }
}
