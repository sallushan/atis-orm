using System.Linq.Expressions;
using Atis.Expressions;
using Atis.SqlExpressionEngine.Abstractions;
using Atis.SqlExpressionEngine.ExpressionConverters;
using Atis.SqlExpressionEngine.ExpressionExtensions;
using Atis.SqlExpressionEngine.Services;
using Atis.SqlExpressionEngine.SqlExpressions;
using Atis.SqlExpressionEngine.Visitors;

namespace Atis.SqlExpressionEngine.Tests;

/// <summary>
///     The navigation nodes the preprocessors leave in the tree, and what the converters make of them:
///     <see cref="NavigationJoinCallExpression"/> (<see cref="NavigationJoinCallExpressionConverter"/>),
///     <see cref="NavigationMemberExpression"/> (<see cref="NavigationMemberExpressionConverter"/>) and
///     <see cref="SubQueryNavigationExpression"/> (<see cref="SubQueryNavigationExpressionConverter"/>),
///     plus the join node they create: <see cref="SqlAliasedJoinSourceExpression"/>.
///     The tests build those nodes by hand (no preprocessor), the way the preprocessor would.
/// </summary>
public class LinqToSqlNavigationConversionTests
{
    private static readonly EntityMetadata EmployeeMapping = Entity<Employee>("employees",
        new TableColumn("employee_id", nameof(Employee.Id)),
        new TableColumn("department_id", nameof(Employee.DepartmentId)),
        new TableColumn("employee_name", nameof(Employee.Name)));

    private static readonly EntityMetadata DepartmentMapping = Entity<Department>("departments",
        new TableColumn("dept_id", nameof(Department.Id)),
        new TableColumn("dept_title", nameof(Department.Title)),
        new TableColumn("dept_region_id", nameof(Department.RegionId)));

    private static readonly EntityMetadata RegionMapping = Entity<Region>("regions",
        new TableColumn("region_id", nameof(Region.Id)),
        new TableColumn("region_name", nameof(Region.Name)));

    private static readonly EntityMetadata BadgeMapping = Entity<Badge>("badges",
        new TableColumn("badge_id", nameof(Badge.Id)),
        new TableColumn("badge_employee_id", nameof(Badge.EmployeeId)),
        new TableColumn("badge_code", nameof(Badge.Code)));

    private static readonly EntityMetadata[] Mappings = [EmployeeMapping, DepartmentMapping, RegionMapping, BadgeMapping];

    // employee -> department (the joined side is the first parameter of the condition)
    private static readonly NavigationInfo DepartmentNav = new(
        NavigationType.ToParent,
        (Expression<Func<Department, Employee, bool>>)((d, e) => d.Id == e.DepartmentId),
        (Expression<Func<Employee, IQueryable<Department>>>)(e => Departments()),
        "Department");

    // department -> region
    private static readonly NavigationInfo RegionNav = new(
        NavigationType.ToParent,
        (Expression<Func<Region, Department, bool>>)((r, d) => r.Id == d.RegionId),
        (Expression<Func<Department, IQueryable<Region>>>)(d => Regions()),
        "Region");

    // employee -> badge (the parent is the first parameter of the condition)
    private static readonly NavigationInfo BadgeNav = new(
        NavigationType.ToSingleChild,
        (Expression<Func<Employee, Badge, bool>>)((e, b) => e.Id == b.EmployeeId),
        (Expression<Func<Employee, IQueryable<Badge>>>)(e => Badges()),
        "Badge");

    private static readonly Expression<Func<Employee, IQueryable<Department>>> FilteredDepartments =
        e => Departments().Where(d => d.Id > 5);

    private readonly VariableIdentityProvider identityProvider = new();

    private static IQueryable<Employee> Employees() => throw new NotSupportedException();
    private static IQueryable<Department> Departments() => throw new NotSupportedException();
    private static IQueryable<Region> Regions() => throw new NotSupportedException();
    private static IQueryable<Badge> Badges() => throw new NotSupportedException();

    /// <summary>Stands for the navigation member node: <c>Nav&lt;Department&gt;(e, "Department")</c>.</summary>
    private static T Nav<T>(object parent, string name) => throw new NotSupportedException();

    // ---- NavigationJoinCall: what is produced ----

    [Fact]
    public void Convert_NavigationJoin_AddsOneNavigationJoinNamedAfterTheNavigation()
    {
        var result = ConvertQuery(SelectIdAndTitle(JoinDepartment(SqlJoinType.Left)));

        var join = Assert.Single(result.Joins);
        Assert.Equal(SqlJoinType.Left, join.JoinType);
        Assert.True(join.IsNavigationJoin);
        Assert.Equal("Department", join.JoinName);
        AssertTable(join.QuerySource, "departments");
        AssertTable(result.FromSource.QuerySource, "employees");
    }

    [Fact]
    public void Convert_NavigationJoinWithoutAnythingAfterIt_ReturnsTheSourceQueryWithTheJoinAndItsOwnColumns()
    {
        var result = ConvertQuery(JoinDepartment(SqlJoinType.Left));

        Assert.Equal(["Id", "DepartmentId", "Name"], Aliases(result));
        var join = Assert.Single(result.Joins);
        Assert.Equal("Department", join.JoinName);
        AssertTable(result.FromSource.QuerySource, "employees");
    }

    [Fact]
    public void Convert_NavigationJoin_IsNotWrappedInAnOuterQuery()
    {
        var result = ConvertQuery(SelectIdAndTitle(JoinDepartment(SqlJoinType.Left)));

        Assert.IsType<SqlTableExpression>(result.FromSource.QuerySource);
    }

    [Theory]
    [InlineData(SqlJoinType.Inner)]
    [InlineData(SqlJoinType.Left)]
    [InlineData(SqlJoinType.Right)]
    public void Convert_NavigationJoin_KeepsTheJoinTypeAndReducesTheJoinedSourceToATable(SqlJoinType joinType)
    {
        var result = ConvertQuery(SelectIdAndTitle(JoinDepartment(joinType)));

        var join = Assert.Single(result.Joins);
        Assert.Equal(joinType, join.JoinType);
        AssertTable(join.QuerySource, "departments");
        Assert.NotNull(join.JoinCondition);
    }

    [Theory]
    [InlineData(SqlJoinType.OuterApply)]
    [InlineData(SqlJoinType.CrossApply)]
    public void Convert_NavigationJoinAsApplyOverAFilteredSource_KeepsTheJoinedSourceAsADerivedTable(SqlJoinType joinType)
    {
        var call = new NavigationJoinCallExpression(
            Root<Employee>(), Lambda<Employee, Employee>(e => e), "Department",
            FilteredDepartments, joinCondition: null!, joinType, NavigationType.ToParent);

        var result = ConvertQuery(SelectIdAndTitle(call));

        var join = Assert.Single(result.Joins);
        Assert.Equal(joinType, join.JoinType);
        Assert.IsType<SqlDerivedTableExpression>(join.QuerySource);
    }

    [Theory]
    [InlineData(SqlJoinType.OuterApply)]
    [InlineData(SqlJoinType.CrossApply)]
    public void Convert_NavigationJoinAsApplyOverAPlainTable_StillReducesTheJoinedSourceToATable(SqlJoinType joinType)
    {
        // the converter reduces the joined source before the join is added, so the apply rule of AddNavigationJoin is not reached
        var result = ConvertQuery(SelectIdAndTitle(JoinDepartment(joinType)));

        var join = Assert.Single(result.Joins);
        Assert.Equal(joinType, join.JoinType);
        AssertTable(join.QuerySource, "departments");
    }

    [Fact]
    public void Convert_NavigationJoinWithoutAJoinCondition_AddsTheJoinWithNoCondition()
    {
        var call = new NavigationJoinCallExpression(
            Root<Employee>(), Lambda<Employee, Employee>(e => e), "Department",
            DepartmentNav.JoinedSource, joinCondition: null!, SqlJoinType.OuterApply, NavigationType.ToParent);

        var result = ConvertQuery(SelectIdAndTitle(call));

        var join = Assert.Single(result.Joins);
        Assert.Null(join.JoinCondition);
        Assert.Equal("Department", join.JoinName);
        Assert.True(join.IsNavigationJoin);
    }

    [Fact]
    public void Convert_NavigationJoinWhoseJoinedSourceIsFiltered_KeepsTheFilterInsideAJoinedDerivedTable()
    {
        var call = new NavigationJoinCallExpression(
            Root<Employee>(), Lambda<Employee, Employee>(e => e), "Department",
            FilteredDepartments, DepartmentNav.JoinCondition!, SqlJoinType.Left, NavigationType.ToParent);

        var result = ConvertQuery(SelectIdAndTitle(call));

        var join = Assert.Single(result.Joins);
        var joined = Assert.IsType<SqlDerivedTableExpression>(join.QuerySource);
        Assert.Single(joined.WhereClause.FilterConditions);
        AssertTable(joined.FromSource.QuerySource, "departments");
    }

    // ---- NavigationJoinCall: operand binding of the join condition ----

    [Fact]
    public void Convert_ToParentJoinCondition_BindsTheFirstParameterToTheJoinedSourceAndTheSecondToTheParent()
    {
        var result = ConvertQuery(SelectIdAndTitle(JoinDepartment(SqlJoinType.Left)));

        var join = Assert.Single(result.Joins);
        var condition = Assert.IsType<SqlBinaryExpression>(join.JoinCondition);
        AssertColumn(condition.Left, join.Alias, "dept_id");
        AssertColumn(condition.Right, result.FromSource.Alias, "department_id");
    }

    [Fact]
    public void Convert_ToParentOptionalJoinCondition_BindsLikeToParent()
    {
        var call = new NavigationJoinCallExpression(
            Root<Employee>(), Lambda<Employee, Employee>(e => e), "Department",
            DepartmentNav.JoinedSource, DepartmentNav.JoinCondition!, SqlJoinType.Left, NavigationType.ToParentOptional);

        var result = ConvertQuery(SelectIdAndTitle(call));

        var join = Assert.Single(result.Joins);
        var condition = Assert.IsType<SqlBinaryExpression>(join.JoinCondition);
        AssertColumn(condition.Left, join.Alias, "dept_id");
        AssertColumn(condition.Right, result.FromSource.Alias, "department_id");
    }

    [Theory]
    [InlineData(NavigationType.ToSingleChild)]
    [InlineData(NavigationType.ToChildren)]
    public void Convert_ChildJoinCondition_BindsTheFirstParameterToTheParentAndTheSecondToTheJoinedSource(NavigationType type)
    {
        var call = new NavigationJoinCallExpression(
            Root<Employee>(), Lambda<Employee, Employee>(e => e), BadgeNav.PropertyName,
            BadgeNav.JoinedSource, BadgeNav.JoinCondition!, SqlJoinType.Left, type);

        var result = ConvertQuery(Select<Employee, Row>(call, e => new Row { Id = e.Id }));

        var join = Assert.Single(result.Joins);
        var condition = Assert.IsType<SqlBinaryExpression>(join.JoinCondition);
        AssertColumn(condition.Left, result.FromSource.Alias, "employee_id");
        AssertColumn(condition.Right, join.Alias, "badge_employee_id");
    }

    [Fact]
    public void Convert_JoinConditionOnASecondLevelNavigation_ReadsTheFirstLevelJoinAsItsParent()
    {
        var result = ConvertQuery(SelectIdTitleRegion(JoinRegion(JoinDepartment(SqlJoinType.Left))));

        Assert.Equal(["Department", "Region"], result.Joins.Select(x => x.JoinName));
        var department = result.Joins[0];
        var region = result.Joins[1];
        Assert.NotEqual(department.Alias, region.Alias);
        var condition = Assert.IsType<SqlBinaryExpression>(region.JoinCondition);
        AssertColumn(condition.Left, region.Alias, "region_id");
        AssertColumn(condition.Right, department.Alias, "dept_region_id");
    }

    [Fact]
    public void Convert_JoinCondition_KeepsTheVariableIdentityOfACapturedVariable()
    {
        var tenant = 7;
        var call = JoinWithCondition(Root<Employee>(),
            (Expression<Func<Department, Employee, bool>>)((d, e) => d.Id == e.DepartmentId && d.RegionId == tenant));
        var tested = Select<Employee, Row>(call, e => new Row { Id = e.Id, Title = Nav<Department>(e, "Department").Title });

        var result = ConvertQuery(tested, identityProvider);

        var parameter = Assert.IsType<SqlParameterExpression>(
            Assert.IsType<SqlBinaryExpression>(
                Assert.IsType<SqlBinaryExpression>(Assert.Single(result.Joins).JoinCondition).Right).Right);
        Assert.Equal(7, parameter.Value);
        Assert.Equal(identityProvider.GetIdentity(FindMember(tested, nameof(tenant)).First()), parameter.Identity);
    }

    [Fact]
    public void Convert_VariableUsedInTheJoinConditionAndInAWhere_SharesOneIdentity()
    {
        var wanted = 3;
        var call = JoinWithCondition(Root<Employee>(),
            (Expression<Func<Department, Employee, bool>>)((d, e) => d.Id == e.DepartmentId && d.RegionId == wanted));
        var tested = Select<Employee, Row>(
            Where<Employee>(call, e => Nav<Department>(e, "Department").Id == wanted),
            e => new Row { Id = e.Id });

        var result = ConvertQuery(tested, identityProvider);

        var inJoin = Assert.IsType<SqlParameterExpression>(
            Assert.IsType<SqlBinaryExpression>(
                Assert.IsType<SqlBinaryExpression>(Assert.Single(result.Joins).JoinCondition).Right).Right);
        var inWhere = Assert.IsType<SqlParameterExpression>(
            Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate).Right);
        Assert.Equal(inJoin.Identity, inWhere.Identity);
    }

    [Fact]
    public void Convert_TwoDifferentVariablesInTheJoinConditionAndAWhere_KeepTwoIdentities()
    {
        var inJoinValue = 1;
        var inWhereValue = 1;
        var call = JoinWithCondition(Root<Employee>(),
            (Expression<Func<Department, Employee, bool>>)((d, e) => d.Id == e.DepartmentId && d.RegionId == inJoinValue));
        var tested = Select<Employee, Row>(
            Where<Employee>(call, e => Nav<Department>(e, "Department").Id == inWhereValue),
            e => new Row { Id = e.Id });

        var result = ConvertQuery(tested, identityProvider);

        var inJoin = Assert.IsType<SqlParameterExpression>(
            Assert.IsType<SqlBinaryExpression>(
                Assert.IsType<SqlBinaryExpression>(Assert.Single(result.Joins).JoinCondition).Right).Right);
        var inWhere = Assert.IsType<SqlParameterExpression>(
            Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate).Right);
        Assert.NotEqual(inJoin.Identity, inWhere.Identity);
    }

    // ---- NavigationJoinCall: the same navigation joined twice, chaining, wrapping ----

    [Fact]
    public void Convert_TheSameNavigationJoinedTwice_AddsItOnlyOnce()
    {
        var twice = JoinDepartment(SqlJoinType.Left, JoinDepartment(SqlJoinType.Left));

        var result = ConvertQuery(SelectIdAndTitle(twice));

        Assert.Equal(["Department"], result.Joins.Select(x => x.JoinName));
    }

    [Fact]
    public void Convert_TwoDifferentNavigations_AddsBothJoinsInTheOrderOfTheCalls()
    {
        var both = JoinBadge(JoinDepartment(SqlJoinType.Left));
        var tested = Select<Employee, Row>(both, e => new Row { Id = e.Id, Title = Nav<Department>(e, "Department").Title, Code = Nav<Badge>(e, "Badge").Code });

        var result = ConvertQuery(tested);

        Assert.Equal(["Department", "Badge"], result.Joins.Select(x => x.JoinName));
        Assert.Equal(["Id", "Title", "Code"], Aliases(result));
        AssertColumn(Column(result, "Title"), result.Joins[0].Alias, "dept_title");
        AssertColumn(Column(result, "Code"), result.Joins[1].Alias, "badge_code");
    }

    [Fact]
    public void Convert_NavigationJoinAfterAWhere_KeepsTheWhereAndDoesNotWrap()
    {
        var filtered = Where<Employee>(Root<Employee>(), e => e.Id > 10);

        var result = ConvertQuery(SelectIdAndTitle(JoinWithCondition(filtered, DepartmentNav.JoinCondition!)));

        AssertTable(result.FromSource.QuerySource, "employees");
        Assert.Single(result.WhereClause.FilterConditions);
        Assert.Equal("Department", Assert.Single(result.Joins).JoinName);
    }

    [Fact]
    public void Convert_NavigationJoinAfterATop_WrapsTheSourceAndJoinsOutsideOfIt()
    {
        var limited = Expression.Call(typeof(Queryable), nameof(Queryable.Take), [typeof(Employee)], Root<Employee>(), Expression.Constant(5));

        var result = ConvertQuery(SelectIdAndTitle(JoinWithCondition(limited, DepartmentNav.JoinCondition!)));

        var inner = Assert.IsType<SqlDerivedTableExpression>(result.FromSource.QuerySource);
        Assert.Equal(5, inner.Top);
        Assert.Null(result.Top);
        AssertTable(inner.FromSource.QuerySource, "employees");
        var join = Assert.Single(result.Joins);
        var condition = Assert.IsType<SqlBinaryExpression>(join.JoinCondition);
        // the condition reads the wrapped source, not the inner table
        AssertColumn(condition.Right, result.FromSource.Alias, "DepartmentId");
    }

    // ---- NavigationMember: column aliases, order and nested shapes ----

    [Fact]
    public void Convert_NavigationMembersInAProjection_AreAliasedByTheProjectedNamesInOrderAndReadFromTheirJoin()
    {
        var result = ConvertQuery(SelectIdTitleRegion(JoinRegion(JoinDepartment(SqlJoinType.Left))));

        Assert.Equal(["Id", "Title", "RegionName"], Aliases(result));
        AssertColumn(Column(result, "Id"), result.FromSource.Alias, "employee_id");
        AssertColumn(Column(result, "Title"), result.Joins[0].Alias, "dept_title");
        AssertColumn(Column(result, "RegionName"), result.Joins[1].Alias, "region_name");
    }

    [Fact]
    public void Convert_ProjectingTheWholeNavigatedEntity_SelectsAllItsColumnsFromTheJoin()
    {
        var tested = Select<Employee, Department>(JoinDepartment(SqlJoinType.Left), e => Nav<Department>(e, "Department"));

        var result = ConvertQuery(tested);

        Assert.Equal(["Id", "Title", "RegionId"], Aliases(result));
        var join = Assert.Single(result.Joins);
        AssertColumn(Column(result, "Id"), join.Alias, "dept_id");
        AssertColumn(Column(result, "RegionId"), join.Alias, "dept_region_id");
    }

    [Fact]
    public void Convert_NavigationMembersInsideNestedAnonymousShapes_FlattenToLeafNames()
    {
        var tested = Select<Employee, object>(
            JoinRegion(JoinDepartment(SqlJoinType.Left)),
            e => new { e.Id, Inner = new { Dept = Nav<Department>(e, "Department").Title, Deep = new { Where = Nav<Department>(e, "Department").RegionId } } });

        var result = ConvertQuery(tested);

        Assert.Equal(["Id", "Dept", "Where"], Aliases(result));
        var department = result.Joins[0];
        AssertColumn(Column(result, "Dept"), department.Alias, "dept_title");
        AssertColumn(Column(result, "Where"), department.Alias, "dept_region_id");
    }

    [Fact]
    public void Convert_NavigationMemberInAWhere_FiltersOnTheJoinedColumn()
    {
        var tested = Select<Employee, Row>(
            Where<Employee>(JoinDepartment(SqlJoinType.Left), e => Nav<Department>(e, "Department").Title == "Sales"),
            e => new Row { Id = e.Id });

        var result = ConvertQuery(tested);

        var join = Assert.Single(result.Joins);
        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        AssertColumn(predicate.Left, join.Alias, "dept_title");
    }

    [Fact]
    public void Convert_NavigationMemberReadTwice_ResolvesToTheSameJoin()
    {
        var tested = Select<Employee, Row>(
            Where<Employee>(JoinDepartment(SqlJoinType.Left), e => Nav<Department>(e, "Department").Id > 1),
            e => new Row { Id = e.Id, Title = Nav<Department>(e, "Department").Title });

        var result = ConvertQuery(tested);

        var join = Assert.Single(result.Joins);
        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        AssertColumn(predicate.Left, join.Alias, "dept_id");
        AssertColumn(Column(result, "Title"), join.Alias, "dept_title");
    }

    // ---- NavigationMember: error cases ----

    [Fact]
    public void Convert_NavigationMemberWithoutAnyNavigationJoin_ThrowsMemberCouldNotBeResolved()
    {
        var tested = Select<Employee, Row>(Root<Employee>(), e => new Row { Title = Nav<Department>(e, "Department").Title });

        var exception = Assert.Throws<InvalidOperationException>(() => Convert(tested));

        Assert.Contains("The member 'Department' could not be resolved.", exception.Message);
    }

    [Fact]
    public void Convert_NavigationMemberNamedDifferentlyFromTheJoin_ThrowsMemberCouldNotBeResolved()
    {
        var tested = Select<Employee, Row>(JoinDepartment(SqlJoinType.Left), e => new Row { Title = Nav<Department>(e, "Team").Title });

        var exception = Assert.Throws<InvalidOperationException>(() => Convert(tested));

        Assert.Contains("The member 'Team' could not be resolved.", exception.Message);
    }

    [Fact]
    public void Convert_NavigationMemberOnSomethingThatIsNotAShape_ThrowsACastError()
    {
        var tested = Select<Employee, Row>(Root<Employee>(), e => new Row { Title = Nav<Department>(e.Id, "Department").Title });

        Assert.Throws<InvalidCastException>(() => Convert(tested));
    }

    // ---- NavigationJoinCall: error cases ----

    [Fact]
    public void Convert_NavigationJoinWhoseParentSelectionIsNotAShape_ThrowsACastError()
    {
        var call = new NavigationJoinCallExpression(
            Root<Employee>(), Lambda<Employee, int>(e => e.Id), "Department",
            DepartmentNav.JoinedSource, DepartmentNav.JoinCondition!, SqlJoinType.Left, NavigationType.ToParent);

        Assert.Throws<InvalidCastException>(() => Convert(SelectIdAndTitle(call)));
    }

    [Fact]
    public void Convert_NavigationJoinWhoseJoinedSourceIsAUnion_ThrowsACastError()
    {
        var union = (Expression<Func<Employee, IQueryable<Department>>>)(e => Departments().Union(Departments()));
        var call = new NavigationJoinCallExpression(
            Root<Employee>(), Lambda<Employee, Employee>(e => e), "Department",
            union, DepartmentNav.JoinCondition!, SqlJoinType.Left, NavigationType.ToParent);

        Assert.Throws<InvalidCastException>(() => Convert(SelectIdAndTitle(call)));
    }

    // ---- SubQueryNavigation ----

    [Fact]
    public void Convert_SubQueryNavigation_ReturnsTheQueryTaggedWithTheNavigationName()
    {
        var query = Where<Badge>(Root<Badge>(), b => b.EmployeeId == 3);

        var result = ConvertQuery(new SubQueryNavigationExpression(query, "Badges"));

        Assert.Equal("Badges", result.Tag);
        AssertTable(result.FromSource.QuerySource, "badges");
        Assert.Single(result.WhereClause.FilterConditions);
        Assert.Equal(["Id", "EmployeeId", "Code"], Aliases(result));
    }

    [Fact]
    public void Convert_SubQueryNavigationOverAProjection_KeepsTheProjectionAndTheTag()
    {
        var query = Select<Badge, BadgeRow>(Root<Badge>(), b => new BadgeRow { Code = b.Code });

        var result = ConvertQuery(new SubQueryNavigationExpression(query, "Codes"));

        Assert.Equal("Codes", result.Tag);
        Assert.Equal(["Code"], Aliases(result));
    }

    [Fact]
    public void Convert_SubQueryNavigationOverANonQuery_ThrowsTheEngineQueryChildError()
    {
        var node = new SubQueryNavigationExpression(Expression.Constant(1), "Badges");

        var exception = Assert.Throws<InvalidOperationException>(() => Convert(node));

        Assert.Contains("suggesting that childNode '1' will be a 'SqlSelectExpression'", exception.Message);
    }

    // ---- Nodes: constructor guards, properties ----

    [Fact]
    public void NavigationJoinCallExpression_RejectsANullQuerySource()
        => Assert.Equal("querySource", Assert.Throws<ArgumentNullException>(() => new NavigationJoinCallExpression(
            null!, Lambda<Employee, Employee>(e => e), "Department", DepartmentNav.JoinedSource, null!, SqlJoinType.Left, NavigationType.ToParent)).ParamName);

    [Fact]
    public void NavigationJoinCallExpression_RejectsANullParentSelection()
        => Assert.Equal("parentSelection", Assert.Throws<ArgumentNullException>(() => new NavigationJoinCallExpression(
            Root<Employee>(), null!, "Department", DepartmentNav.JoinedSource, null!, SqlJoinType.Left, NavigationType.ToParent)).ParamName);

    [Fact]
    public void NavigationJoinCallExpression_RejectsANullNavigationProperty()
        => Assert.Equal("navigationProperty", Assert.Throws<ArgumentNullException>(() => new NavigationJoinCallExpression(
            Root<Employee>(), Lambda<Employee, Employee>(e => e), null!, DepartmentNav.JoinedSource, null!, SqlJoinType.Left, NavigationType.ToParent)).ParamName);

    [Fact]
    public void NavigationJoinCallExpression_RejectsANullJoinedDataSource()
        => Assert.Equal("joinedDataSource", Assert.Throws<ArgumentNullException>(() => new NavigationJoinCallExpression(
            Root<Employee>(), Lambda<Employee, Employee>(e => e), "Department", null!, null!, SqlJoinType.Left, NavigationType.ToParent)).ParamName);

    [Fact]
    public void NavigationInfo_RejectsANullJoinedSourceAndANullPropertyName_ButAllowsANullJoinCondition()
    {
        Assert.Equal("joinedSource", Assert.Throws<ArgumentNullException>(() =>
            new NavigationInfo(NavigationType.ToParent, null!, null!, "Department")).ParamName);
        Assert.Equal("propertyName", Assert.Throws<ArgumentNullException>(() =>
            new NavigationInfo(NavigationType.ToParent, null!, DepartmentNav.JoinedSource, null!)).ParamName);
        Assert.Null(new NavigationInfo(NavigationType.ToParent, null!, DepartmentNav.JoinedSource, "Department").JoinCondition);
    }

    [Fact]
    public void NavigationJoinCallExpression_IsAnExtensionNodeOfTheSourceTypeAndKeepsItsParts()
    {
        var call = JoinDepartment(SqlJoinType.Inner);

        Assert.Equal(ExpressionType.Extension, call.NodeType);
        Assert.Equal(call.QuerySource.Type, call.Type);
        Assert.Equal("Department", call.NavigationProperty);
        Assert.Equal(SqlJoinType.Inner, call.SqlJoinType);
        Assert.Equal(NavigationType.ToParent, call.NavigationType);
        Assert.Equal("NavJoin(" + call.QuerySource + ", \"Department\")", call.ToString());
    }

    [Fact]
    public void NavigationJoinCallExpression_UpdateWithTheSameParts_ReturnsTheSameInstance()
    {
        var call = JoinDepartment(SqlJoinType.Left);

        Assert.Same(call, call.Update(call.QuerySource, call.ParentSelection, call.JoinedDataSource, call.JoinCondition));
    }

    [Fact]
    public void NavigationJoinCallExpression_UpdateWithANewPart_ReturnsANewNodeThatKeepsTheRest()
    {
        var call = JoinDepartment(SqlJoinType.OuterApply);
        var newSource = Root<Employee>();

        var updated = call.Update(newSource, call.ParentSelection, call.JoinedDataSource, call.JoinCondition);
        var withoutCondition = call.Update(call.QuerySource, call.ParentSelection, call.JoinedDataSource, null!);

        Assert.NotSame(call, updated);
        Assert.Same(newSource, updated.QuerySource);
        Assert.Equal(call.NavigationProperty, updated.NavigationProperty);
        Assert.Equal(call.SqlJoinType, updated.SqlJoinType);
        Assert.Equal(call.NavigationType, updated.NavigationType);
        Assert.Same(call.JoinCondition, updated.JoinCondition);
        Assert.Null(withoutCondition.JoinCondition);
        Assert.Same(call.JoinedDataSource, withoutCondition.JoinedDataSource);
    }

    [Fact]
    public void NavigationMemberExpression_IsAnExtensionNodeOfTheGivenTypeAndPrintsAnArrow()
    {
        var parameter = Expression.Parameter(typeof(Employee), "e");

        var node = new NavigationMemberExpression(parameter, "Department", typeof(Department));

        Assert.Equal(ExpressionType.Extension, node.NodeType);
        Assert.Equal(typeof(Department), node.Type);
        Assert.Equal("e->Department", node.ToString());
    }

    [Fact]
    public void NavigationMemberExpression_Update_ReturnsTheSameInstanceOrANewNodeKeepingTheNameAndType()
    {
        var parameter = Expression.Parameter(typeof(Employee), "e");
        var other = Expression.Parameter(typeof(Employee), "x");
        var node = new NavigationMemberExpression(parameter, "Department", typeof(Department));

        var updated = node.Update(other);

        Assert.Same(node, node.Update(parameter));
        Assert.NotSame(node, updated);
        Assert.Same(other, updated.Expression);
        Assert.Equal("Department", updated.NavigationProperty);
        Assert.Equal(typeof(Department), updated.Type);
    }

    [Fact]
    public void SubQueryNavigationExpression_UpdateAndToString()
    {
        var query = Root<Badge>();
        var node = new SubQueryNavigationExpression(query, "Badges");

        var updated = node.Update(Root<Badge>(), "Badges");
        var renamed = node.Update(query, "Other");

        Assert.Same(node, node.Update(query, "Badges"));
        Assert.NotSame(node, updated);
        Assert.Equal("Other", renamed.NavigationProperty);
        Assert.Same(query, renamed.Query);
        Assert.Equal("SubQuery(" + query + ")", node.ToString());
    }

    // ---- Nodes: visitor behaviour ----

    [Fact]
    public void ExpressionVisitor_ThatChangesNothing_ReturnsTheSameNavigationNodes()
    {
        var call = JoinDepartment(SqlJoinType.Left);
        var member = new NavigationMemberExpression(Expression.Parameter(typeof(Employee), "e"), "Department", typeof(Department));
        var subQuery = new SubQueryNavigationExpression(Root<Badge>(), "Badges");
        var visitor = new PlainExpressionVisitor();

        Assert.Same(call, visitor.Visit(call));
        Assert.Same(member, visitor.Visit(member));
        Assert.Same(subQuery, visitor.Visit(subQuery));
    }

    [Fact]
    public void ExpressionVisitor_VisitsTheSourceAndAllThreeLambdasOfANavigationJoin()
    {
        var call = JoinDepartment(SqlJoinType.Left);
        var visitor = new LambdaCounter();

        visitor.Visit(call);

        Assert.Equal(3, visitor.Lambdas);
        // the query root of the source, and the Departments() call inside the joined-source lambda
        Assert.Equal(2, visitor.Roots);
    }

    [Fact]
    public void ExpressionVisitor_VisitingANavigationJoinWithoutACondition_SkipsTheMissingLambda()
    {
        var call = JoinDepartment(SqlJoinType.Left).Update(Root<Employee>(), Lambda<Employee, Employee>(e => e), DepartmentNav.JoinedSource, null!);
        var visitor = new LambdaCounter();

        var visited = visitor.Visit(call);

        Assert.Equal(2, visitor.Lambdas);
        Assert.Same(call, visited);
    }

    [Fact]
    public void ExpressionVisitor_ThatReplacesTheSource_RebuildsTheNavigationJoinWithTheNewSource()
    {
        var call = JoinDepartment(SqlJoinType.Left);
        var replacement = Where<Employee>(Root<Employee>(), e => e.Id > 1);

        var visited = Assert.IsType<NavigationJoinCallExpression>(new SourceReplacer(call.QuerySource, replacement).Visit(call));

        Assert.NotSame(call, visited);
        Assert.Same(replacement, visited.QuerySource);
        Assert.Equal("Department", visited.NavigationProperty);
        Assert.Equal(SqlJoinType.Left, visited.SqlJoinType);
    }

    [Fact]
    public void ExpressionVisitor_ThatReplacesTheParent_RebuildsTheNavigationMember()
    {
        var parameter = Expression.Parameter(typeof(Employee), "e");
        var other = Expression.Parameter(typeof(Employee), "x");
        var member = new NavigationMemberExpression(parameter, "Department", typeof(Department));

        var visited = Assert.IsType<NavigationMemberExpression>(new ParameterReplacer(parameter, other).Visit(member));

        Assert.Same(other, visited.Expression);
    }

    [Fact]
    public void ExpressionVisitor_ThatReplacesTheQuery_RebuildsTheSubQueryNavigationWithTheSameName()
    {
        var root = Root<Badge>();
        var node = new SubQueryNavigationExpression(root, "Badges");
        var replacement = Where<Badge>(Root<Badge>(), b => b.Id > 1);

        var visited = Assert.IsType<SubQueryNavigationExpression>(new SourceReplacer(root, replacement).Visit(node));

        Assert.Same(replacement, visited.Query);
        Assert.Equal("Badges", visited.NavigationProperty);
    }

    // ---- Join SQL node ----

    [Fact]
    public void SqlAliasedJoinSourceExpression_UpdateWithTheSameParts_ReturnsTheSameInstance()
    {
        var join = Assert.Single(ConvertQuery(SelectIdAndTitle(JoinDepartment(SqlJoinType.Left))).Joins);

        Assert.Same(join, join.Update(join.QuerySource, join.JoinCondition));
    }

    [Fact]
    public void SqlAliasedJoinSourceExpression_UpdateWithANewCondition_KeepsAliasNameTypeAndNavigationFlag()
    {
        var join = Assert.Single(ConvertQuery(SelectIdAndTitle(JoinDepartment(SqlJoinType.Left))).Joins);
        var condition = new SqlLiteralExpression(true);

        var updated = join.Update(join.QuerySource, condition);

        Assert.NotSame(join, updated);
        Assert.Same(condition, updated.JoinCondition);
        Assert.Equal(join.Alias, updated.Alias);
        Assert.Equal(join.JoinName, updated.JoinName);
        Assert.Equal(join.JoinType, updated.JoinType);
        Assert.True(updated.IsNavigationJoin);
    }

    [Fact]
    public void SqlExpressionHashGenerator_DistinguishesANavigationJoinFromAnOtherwiseSameJoin()
    {
        var join = Assert.Single(ConvertQuery(SelectIdAndTitle(JoinDepartment(SqlJoinType.Left))).Joins);
        var same = new SqlAliasedJoinSourceExpression(join.JoinType, join.QuerySource, join.Alias, join.JoinCondition, join.JoinName, true);
        var plain = new SqlAliasedJoinSourceExpression(join.JoinType, join.QuerySource, join.Alias, join.JoinCondition, join.JoinName, false);

        Assert.Equal(SqlExpressionHashGenerator.GenerateHash(join), SqlExpressionHashGenerator.GenerateHash(same));
        Assert.NotEqual(SqlExpressionHashGenerator.GenerateHash(join), SqlExpressionHashGenerator.GenerateHash(plain));
    }

    [Fact]
    public void SqlExpressionVisitor_ThatChangesNothing_ReturnsTheSameJoinNode()
    {
        var join = Assert.Single(ConvertQuery(SelectIdAndTitle(JoinDepartment(SqlJoinType.Left))).Joins);

        Assert.Same(join, new PlainSqlVisitor().Visit(join));
    }

    [Fact]
    public void SqlExpressionVisitor_ThatReplacesTheJoinCondition_RebuildsTheJoinKeepingTheNavigationFlag()
    {
        var join = Assert.Single(ConvertQuery(SelectIdAndTitle(JoinDepartment(SqlJoinType.Left))).Joins);
        var replacement = new SqlLiteralExpression(true);

        var visited = Assert.IsType<SqlAliasedJoinSourceExpression>(new ConditionReplacer(join.JoinCondition!, replacement).Visit(join));

        Assert.Same(replacement, visited.JoinCondition);
        Assert.True(visited.IsNavigationJoin);
        Assert.Equal("Department", visited.JoinName);
    }

    // ---- helpers ----

    private static EntityMetadata Entity<T>(string table, params TableColumn[] columns)
        => new(typeof(T), new SqlTable(table), columns,
            new Dictionary<string, NavigationInfo>(), new Dictionary<string, LambdaExpression>());

    private static Expression Root<T>() => new QueryRootExpression(typeof(T));

    private static LambdaExpression Lambda<TIn, TOut>(Expression<Func<TIn, TOut>> lambda) => lambda;

    private static NavigationJoinCallExpression JoinDepartment(SqlJoinType joinType, Expression? source = null)
        => new(source ?? Root<Employee>(), Lambda<Employee, Employee>(e => e), DepartmentNav.PropertyName,
            DepartmentNav.JoinedSource, DepartmentNav.JoinCondition!, joinType, DepartmentNav.NavigationType);

    private static NavigationJoinCallExpression JoinBadge(Expression source)
        => new(source, Lambda<Employee, Employee>(e => e), BadgeNav.PropertyName,
            BadgeNav.JoinedSource, BadgeNav.JoinCondition!, SqlJoinType.Left, BadgeNav.NavigationType);

    // the second level: the parent is the department the first call joined
    private static NavigationJoinCallExpression JoinRegion(Expression source)
        => new(source, Lambda<Employee, Department>(e => Nav<Department>(e, "Department")), RegionNav.PropertyName,
            RegionNav.JoinedSource, RegionNav.JoinCondition!, SqlJoinType.Left, RegionNav.NavigationType);

    private static NavigationJoinCallExpression JoinWithCondition(Expression source, LambdaExpression condition)
        => new(source, Lambda<Employee, Employee>(e => e), DepartmentNav.PropertyName,
            DepartmentNav.JoinedSource, condition, SqlJoinType.Left, DepartmentNav.NavigationType);

    private static Expression Select<TIn, TOut>(Expression source, Expression<Func<TIn, TOut>> selector)
        => Expression.Call(typeof(Queryable), nameof(Queryable.Select), [typeof(TIn), typeof(TOut)], source, Expression.Quote(selector));

    private static Expression Where<T>(Expression source, Expression<Func<T, bool>> predicate)
        => Expression.Call(typeof(Queryable), nameof(Queryable.Where), [typeof(T)], source, Expression.Quote(predicate));

    private static Expression SelectIdAndTitle(Expression source)
        => Select<Employee, Row>(source, e => new Row { Id = e.Id, Title = Nav<Department>(e, "Department").Title });

    private static Expression SelectIdTitleRegion(Expression source)
        => Select<Employee, Row>(source, e => new Row
        {
            Id = e.Id,
            Title = Nav<Department>(e, "Department").Title,
            RegionName = Nav<Region>(Nav<Department>(e, "Department"), "Region").Name
        });

    private static IEnumerable<string> Aliases(SqlDerivedTableExpression table)
        => table.SelectColumnCollection.SelectColumns.Select(x => x.Alias);

    private static SqlExpression Column(SqlDerivedTableExpression table, string alias)
        => table.SelectColumnCollection.SelectColumns.Single(x => x.Alias == alias).ColumnExpression;

    private static IEnumerable<Expression> FindMember(Expression root, string name)
    {
        var finder = new MemberFinder(name);
        finder.Visit(root);
        return finder.Found.Count > 0 ? finder.Found : throw new InvalidOperationException($"Member '{name}' not found.");
    }

    private static SqlDerivedTableExpression ConvertQuery(Expression expression, IVariableIdentityProvider? provider = null)
        => Assert.IsType<SqlDerivedTableExpression>(Convert(expression, provider));

    private static SqlExpression Convert(Expression expression, IVariableIdentityProvider? provider = null)
        => LinqToSqlTestConverter.ConvertWithMappings(new Rewriter().Visit(expression), Mappings, provider);

    private static void AssertColumn(SqlExpression expression, Guid sourceAlias, string columnName)
    {
        var column = Assert.IsType<SqlDataSourceColumnExpression>(expression);
        Assert.Equal(sourceAlias, column.DataSourceAlias);
        Assert.Equal(columnName, column.ColumnName);
    }

    private static void AssertTable(SqlExpression expression, string tableName)
        => Assert.Equal(tableName, Assert.IsType<SqlTableExpression>(expression).SqlTable.TableName);

    /// <summary>
    ///     Replaces the stand-in calls with what the preprocessors would have left: <c>Departments()</c> and friends
    ///     with a query root, <c>Nav&lt;T&gt;(x, "name")</c> with a <see cref="NavigationMemberExpression"/>.
    /// </summary>
    private sealed class Rewriter : ExpressionVisitor
    {
        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.DeclaringType != typeof(LinqToSqlNavigationConversionTests))
                return base.VisitMethodCall(node);
            if (node.Method.Name == nameof(Nav))
                return new NavigationMemberExpression(
                    Visit(node.Arguments[0]), (string)((ConstantExpression)node.Arguments[1]).Value!, node.Method.ReturnType);
            return node.Method.Name switch
            {
                nameof(Employees) => new QueryRootExpression(typeof(Employee)),
                nameof(Departments) => new QueryRootExpression(typeof(Department)),
                nameof(Regions) => new QueryRootExpression(typeof(Region)),
                nameof(Badges) => new QueryRootExpression(typeof(Badge)),
                _ => base.VisitMethodCall(node)
            };
        }
    }

    private sealed class MemberFinder(string name) : ExpressionVisitor
    {
        public List<Expression> Found { get; } = [];

        protected override Expression VisitMember(MemberExpression node)
        {
            if (node.Member.Name == name && node.Expression is ConstantExpression)
                Found.Add(node);
            return base.VisitMember(node);
        }
    }

    private sealed class PlainExpressionVisitor : ExpressionVisitor
    {
    }

    private sealed class LambdaCounter : ExpressionVisitor
    {
        public int Lambdas { get; private set; }
        public int Roots { get; private set; }

        protected override Expression VisitExtension(Expression node)
        {
            if (node is QueryRootExpression)
                Roots++;
            return base.VisitExtension(node);
        }

        protected override Expression VisitLambda<T>(Expression<T> node)
        {
            Lambdas++;
            return base.VisitLambda(node);
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.DeclaringType == typeof(LinqToSqlNavigationConversionTests) && node.Method.Name != nameof(Nav))
                Roots++;
            return base.VisitMethodCall(node);
        }
    }

    private sealed class SourceReplacer(Expression from, Expression to) : ExpressionVisitor
    {
        public override Expression? Visit(Expression? node) => node == from ? to : base.Visit(node);
    }

    private sealed class ParameterReplacer(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;
    }

    private sealed class PlainSqlVisitor : SqlExpressionVisitor
    {
    }

    private sealed class ConditionReplacer(SqlExpression from, SqlExpression to) : SqlExpressionVisitor
    {
        public override SqlExpression Visit(SqlExpression node) => node == from ? to : base.Visit(node);
    }

    private sealed class Row
    {
        public int Id { get; set; }
        public string? Title { get; set; }
        public string? RegionName { get; set; }
        public string? Code { get; set; }
    }

    private sealed class BadgeRow
    {
        public string? Code { get; set; }
    }

    private sealed record Employee(int Id, int DepartmentId, string Name);

    private sealed record Department(int Id, string Title, int RegionId);

    private sealed record Region(int Id, string Name);

    private sealed record Badge(int Id, int EmployeeId, string Code);
}
