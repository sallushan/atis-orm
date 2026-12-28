using System.Linq.Expressions;
using Atis.Expressions;
using Atis.SqlExpressionEngine.Abstractions;
using Atis.SqlExpressionEngine.ExpressionExtensions;
using Atis.SqlExpressionEngine.Preprocessors;
using Atis.SqlExpressionEngine.Services;
using Atis.SqlExpressionEngine.SqlExpressions;
using Atis.SqlExpressionEngine.Visitors;

namespace Atis.SqlExpressionEngine.Tests;

/// <summary>
///     The paths under <c>SqlExpressions/</c> and <c>Visitors/</c> that no other test file reached (found with a line
///     coverage run). The groups: the public operations of <see cref="SqlSelectExpression"/> (argument guards, what
///     each one refuses, wrapping, the OUTER APPLY of a projected sub-query, re-pointing an expression built before a
///     wrap, copy and <see cref="SqlSelectExpression.FromDerivedTable"/>), <see cref="JoinPredicateExtractor"/> through
///     <c>SelectMany</c>, <see cref="SqlExpressionHashGenerator"/> (which nodes must and must not hash the same),
///     <see cref="SubQueryProjectionReplacementVisitor"/>, the query shape nodes, and the constructor guards and
///     <c>Update</c> of the nodes the converter leftovers file did not cover. Nodes come from converting a real query
///     where one produces them; the rest are built by hand. Queries written inside a lambda use
///     <c>provider.DataSet&lt;T&gt;()</c>, turned into a query root by <see cref="QueryRootNormalizationPreprocessor"/>.
/// </summary>
public class LinqToSqlSqlExpressionLeftoversTests
{
    private static readonly SqlTable EmployeesTable = new("employees");
    private static readonly SqlTable DepartmentsTable = new("departments");

    private static readonly TableColumn[] EmployeeColumns =
    [
        new("employee_id", nameof(Employee.Id), true),
        new("employee_name", nameof(Employee.Name)),
        new("department_id", nameof(Employee.DepartmentId)),
        new("hired_on", nameof(Employee.HiredOn))
    ];

    private static readonly TableColumn[] DepartmentColumns =
    [
        new("department_id", nameof(Department.Id), true),
        new("department_title", nameof(Department.Title))
    ];

    private static readonly EntityMetadata EmployeeMapping = new(
        typeof(Employee), EmployeesTable, EmployeeColumns,
        new Dictionary<string, NavigationInfo>(), new Dictionary<string, LambdaExpression>());

    private static readonly EntityMetadata DepartmentMapping = new(
        typeof(Department), DepartmentsTable, DepartmentColumns,
        new Dictionary<string, NavigationInfo>(), new Dictionary<string, LambdaExpression>());

    private static readonly SqlExpressionFactory Factory = new();

    private static IQueryable<Employee> Employees()
        => new EnumerableQuery<Employee>(new QueryRootExpression(typeof(Employee)));

    private static IQueryable<Department> Departments()
        => new EnumerableQuery<Department>(new QueryRootExpression(typeof(Department)));

    private static IQueryProvider Provider => Employees().Provider;

    // ---- SqlSelectExpression: constructor and argument guards ----

    [Fact]
    public void Select_Constructor_RejectsANullSourceAndANullFactory()
    {
        Assert.Equal("selectedSource", Assert.Throws<ArgumentNullException>(() => new SqlSelectExpression(null!, null!, Factory)).ParamName);
        Assert.Equal("sqlFactory", Assert.Throws<ArgumentNullException>(() => new SqlSelectExpression(null!, EmployeeTable(), null!)).ParamName);
    }

    [Fact]
    public void Select_ConstructorWithCteDataSources_KeepsThemOnTheQuery()
    {
        var cteBody = NewSelect().ToDerivedTable();
        var cteAlias = Guid.NewGuid();

        var select = new SqlSelectExpression([new CteDataSource(cteBody, cteAlias)], EmployeeTable(), Factory);

        var cte = Assert.Single(select.ToDerivedTable().CteDataSources);
        Assert.Equal(cteAlias, cte.CteAlias);
        Assert.Same(cteBody, cte.CteBody);
    }

    [Fact]
    public void Select_ConstructorWithACteQuery_MovesItsCtesToTheNewQuery()
    {
        var recursive = ConvertQuery(Employees().Where(e => e.Id == 1)
            .Select(e => new Row { Id = e.Id, DepartmentId = e.DepartmentId })
            .RecursiveUnion(previous => previous.Select(row => new Row { Id = row.Id + 1, DepartmentId = row.DepartmentId })));
        var cteAlias = Assert.Single(recursive.CteDataSources).CteAlias;

        var select = new SqlSelectExpression(null!, recursive, Factory);

        var result = select.ToDerivedTable();
        Assert.Equal(cteAlias, Assert.Single(result.CteDataSources).CteAlias);
        Assert.Equal(cteAlias, Assert.IsType<SqlCteReferenceExpression>(result.FromSource.QuerySource).CteAlias);
    }

    [Fact]
    public void Select_OperationsGivenNull_ThrowWithTheArgumentName()
    {
        var select = NewSelect();
        var column = Column(select, nameof(Employee.Id));

        Assert.Equal("predicate", Assert.Throws<ArgumentNullException>(() => select.ApplyWhere(null!, false)).ParamName);
        Assert.Equal("predicate", Assert.Throws<ArgumentNullException>(() => select.ApplyHaving(null!, false)).ParamName);
        Assert.Equal("sqlExpression", Assert.Throws<ArgumentNullException>(() => select.ApplyGroupBy(null!)).ParamName);
        Assert.Equal("projection", Assert.Throws<ArgumentNullException>(() => select.ApplyProjection(null!)).ParamName);
        Assert.Equal("orderByExpression", Assert.Throws<ArgumentNullException>(() => select.ApplyOrderBy(null!, SortDirection.Ascending)).ParamName);
        Assert.Equal("predicateShapeLeft", Assert.Throws<ArgumentNullException>(() => select.ApplyWhereMultipleFields(null!, column)).ParamName);
        Assert.Equal("predicateShapeRight", Assert.Throws<ArgumentNullException>(() => select.ApplyWhereMultipleFields(column, null!)).ParamName);
        Assert.Equal("newQueryShape", Assert.Throws<ArgumentNullException>(() => select.UpdateModelBinding(null!)).ParamName);
        Assert.Equal("querySource", Assert.Throws<ArgumentNullException>(() => select.AddJoin(null!, SqlJoinType.Inner)).ParamName);
    }

    [Fact]
    public void Select_UnderAVisitor_IsNotWalked()
    {
        var select = NewSelect();

        Assert.Same(select, new ReplaceVisitor(Column(select, nameof(Employee.Id)), new SqlLiteralExpression(1)).Visit(select));
    }

    [Fact]
    public void Select_TryGetUncomposedTable_RefusesAQueryOverADerivedTable()
    {
        var select = new SqlSelectExpression(null!, DerivedTable(Guid.NewGuid(), top: 1), Factory);

        Assert.False(select.TryGetUncomposedTable(out var table, out var alias));
        Assert.Null(table);
        Assert.Equal(Guid.Empty, alias);
    }

    // ---- SqlSelectExpression: grouping, the where on several fields, the shape for data source mapping ----

    [Fact]
    public void Select_RemoveGrouping_ClearsTheGroupKey_ButIsRefusedOnceAProjectionIsApplied()
    {
        var select = NewSelect();
        select.ApplyGroupBy(Column(select, nameof(Employee.DepartmentId)));

        select.RemoveGrouping();

        Assert.Null(select.GroupByClause);
        select.ApplyProjection(Column(select, nameof(Employee.Id)));
        var exception = Assert.Throws<InvalidOperationException>(select.RemoveGrouping);
        Assert.Equal("Projection has been applied, cannot remove grouping.", exception.Message);
    }

    [Fact]
    public void Select_ApplyWhereMultipleFields_AddsOneEqualityPerFieldJoinedWithAnd()
    {
        var select = NewSelect();
        var id = Column(select, nameof(Employee.Id));
        var department = Column(select, nameof(Employee.DepartmentId));
        var left = new SqlMemberInitExpression([new SqlMemberAssignment("A", id), new SqlMemberAssignment("B", department)]);
        var right = new SqlMemberInitExpression([new SqlMemberAssignment("A", new SqlLiteralExpression(1)), new SqlMemberAssignment("B", new SqlLiteralExpression(2))]);

        select.ApplyWhereMultipleFields(left, right);

        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(select.ToDerivedTable().WhereClause.FilterConditions).Predicate);
        Assert.Equal(SqlExpressionType.AndAlso, predicate.NodeType);
        var first = Assert.IsType<SqlBinaryExpression>(predicate.Left);
        var second = Assert.IsType<SqlBinaryExpression>(predicate.Right);
        Assert.Equal((SqlExpressionType.Equal, "employee_id"), (first.NodeType, Assert.IsType<SqlDataSourceColumnExpression>(first.Left).ColumnName));
        Assert.Equal((SqlExpressionType.Equal, "department_id"), (second.NodeType, Assert.IsType<SqlDataSourceColumnExpression>(second.Left).ColumnName));
    }

    [Fact]
    public void Select_GetQueryShapeForDataSourceMapping_IsRefusedAfterAProjection()
    {
        var select = NewSelect();
        select.ApplyProjection(Column(select, nameof(Employee.Id)));

        var exception = Assert.Throws<InvalidOperationException>(() => select.GetQueryShapeForDataSourceMapping());

        Assert.Equal("Projection has been applied, query should be wrapped before calling this method.", exception.Message);
    }

    [Fact]
    public void Select_GetQueryShapeForDataSourceMapping_WrapsAPlainShapeInTheShapeOfTheOnlySource()
    {
        var select = NewSelect();
        var shape = new SqlMemberInitExpression([new SqlMemberAssignment("Key", Column(select, nameof(Employee.Id)))]);
        select.UpdateModelBinding(shape);

        var result = Assert.IsType<SqlDataSourceQueryShapeExpression>(select.GetQueryShapeForDataSourceMapping());

        Assert.Same(shape, result.ShapeExpression);
        Assert.Equal(select.FromDataSourceAlias, result.DataSourceAlias);
    }

    // ---- SqlSelectExpression: navigation joins, sub-query members, join updates ----

    [Fact]
    public void Select_AddNavigationJoin_RejectsMissingArgumentsAndAnEmptyName()
    {
        var select = NewSelect();
        var parent = select.GetQueryShapeForDataSourceMapping();

        Assert.Equal("navigationParent", Assert.Throws<ArgumentNullException>(() => select.AddNavigationJoin(null!, DepartmentTable(), SqlJoinType.Left, "Department")).ParamName);
        Assert.Equal("joinedSource", Assert.Throws<ArgumentNullException>(() => select.AddNavigationJoin(parent, null!, SqlJoinType.Left, "Department")).ParamName);
        var empty = Assert.Throws<ArgumentException>(() => select.AddNavigationJoin(parent, DepartmentTable(), SqlJoinType.Left, " "));
        Assert.Equal("navigationName", empty.ParamName);
        Assert.StartsWith("Navigation Name cannot be empty.", empty.Message);
    }

    [Fact]
    public void Select_AddNavigationJoin_RefusesASecondJoinWithTheSameName()
    {
        var select = NewSelect();
        var parent = select.GetQueryShapeForDataSourceMapping();
        select.AddNavigationJoin(parent, DepartmentTable(), SqlJoinType.Left, "Department");

        var exception = Assert.Throws<InvalidOperationException>(() => select.AddNavigationJoin(parent, DepartmentTable(), SqlJoinType.Left, "Department"));

        Assert.Equal("Navigation join already exists for the given navigation name 'Department'.", exception.Message);
    }

    [Fact]
    public void Select_TryJoinSubQueryMember_RejectsMissingArguments_AndRefusesOnceAProjectionIsApplied()
    {
        var select = NewSelect();
        var parent = select.GetQueryShapeForDataSourceMapping();
        var subQuery = NewSelect().ToDerivedTable();

        Assert.Equal("shapeOwner", Assert.Throws<ArgumentNullException>(() => select.TryJoinSubQueryMember(null!, "Sub", subQuery, out _)).ParamName);
        Assert.Equal("subQuery", Assert.Throws<ArgumentNullException>(() => select.TryJoinSubQueryMember(parent, "Sub", null!, out _)).ParamName);

        select.ApplyProjection(Column(select, nameof(Employee.Id)));
        Assert.False(select.TryJoinSubQueryMember(parent, "Sub", subQuery, out var joined));
        Assert.Null(joined);
    }

    [Fact]
    public void Select_TryJoinSubQueryMember_ReplacesTheMemberWithAnOuterApplyOfTheSubQuery()
    {
        var select = NewSelect();
        var parent = select.GetQueryShapeForDataSourceMapping();
        var subQuery = DerivedTable(Guid.NewGuid(), top: 1);
        parent.AddMemberAssignment("Latest", subQuery, projectable: true);

        Assert.True(select.TryJoinSubQueryMember(parent, "Latest", subQuery, out var joined));

        var join = Assert.Single(select.ToDerivedTable().Joins);
        Assert.Equal((SqlJoinType.OuterApply, "Latest", true), (join.JoinType, join.JoinName, join.IsNavigationJoin));
        Assert.Same(subQuery, join.QuerySource);
        Assert.True(parent.TryResolveMember("Latest", out var member));
        Assert.Same(joined, member);
    }

    [Fact]
    public void Select_UpdateJoinCondition_RefusesTheFromSourceAndAnUnknownAlias()
    {
        var select = NewSelect();
        var condition = new SqlLiteralExpression(true);

        var notAJoin = Assert.Throws<InvalidOperationException>(() => select.UpdateJoinCondition(select.FromDataSourceAlias, condition));
        var unknown = Guid.NewGuid();
        var notFound = Assert.Throws<ArgumentException>(() => select.UpdateJoinCondition(unknown, condition));
        var notFoundForJoin = Assert.Throws<ArgumentException>(() => select.UpdateJoin(unknown, SqlJoinType.Inner, condition, "x", false));

        Assert.Equal($"Join data source with alias {select.FromDataSourceAlias} is not a join data source.", notAJoin.Message);
        Assert.StartsWith($"Data Source with alias {unknown} not found.", notFound.Message);
        Assert.Equal("dataSourceAlias", notFoundForJoin.ParamName);
    }

    // ---- SqlSelectExpression: joining a sub-query through SelectMany (JoinableQueryBuilder / JoinPredicateExtractor) ----

    [Fact]
    public void Convert_SelectManyWithACorrelatedTakenSubQuery_UsesCrossApply()
    {
        var result = Convert(Employees().SelectMany(e => Provider.DataSet<Department>().Where(d => d.Id == e.DepartmentId).Take(1)));

        var join = Assert.Single(result.Joins);
        Assert.Equal(SqlJoinType.CrossApply, join.JoinType);
        Assert.Equal(1, Assert.IsType<SqlDerivedTableExpression>(join.QuerySource).Top);
        Assert.Null(join.JoinCondition);
    }

    [Fact]
    public void Convert_SelectManyWithACorrelatedTakenSubQueryAndDefaultIfEmpty_UsesOuterApply()
    {
        var result = Convert(Employees().SelectMany(e => Provider.DataSet<Department>().Where(d => d.Id == e.DepartmentId).Take(1).DefaultIfEmpty()));

        Assert.Equal(SqlJoinType.OuterApply, Assert.Single(result.Joins).JoinType);
    }

    [Fact]
    public void Convert_SelectManyWithAnIndependentTakenSubQuery_UsesACrossJoinOnTheDerivedTable()
    {
        var result = Convert(Employees().SelectMany(e => Provider.DataSet<Department>().Take(2)));

        var join = Assert.Single(result.Joins);
        Assert.Equal(SqlJoinType.Cross, join.JoinType);
        Assert.Equal(2, Assert.IsType<SqlDerivedTableExpression>(join.QuerySource).Top);
    }

    [Fact]
    public void Convert_SelectManyWithACorrelatedPredicateAndAnotherFilter_JoinsOnTheCorrelationAndKeepsTheFilterInside()
    {
        var result = Convert(Employees().SelectMany(e => Provider.DataSet<Department>().Where(d => d.Id == e.DepartmentId && d.Title != "closed")));

        var join = Assert.Single(result.Joins);
        Assert.Equal(SqlJoinType.Inner, join.JoinType);
        AssertCorrelation(join, result.FromSource.Alias);
        var inner = Assert.IsType<SqlDerivedTableExpression>(join.QuerySource);
        var filter = Assert.IsType<SqlBinaryExpression>(Assert.Single(inner.WhereClause.FilterConditions).Predicate);
        Assert.Equal(SqlExpressionType.NullSafeNotEqual, filter.NodeType);
    }

    [Fact]
    public void Convert_SelectManyWithTheFilterBeforeTheCorrelation_JoinsOnTheCorrelationAndKeepsTheFilterInside()
    {
        var result = Convert(Employees().SelectMany(e => Provider.DataSet<Department>().Where(d => d.Title != "closed" && d.Id == e.DepartmentId)));

        var join = Assert.Single(result.Joins);
        AssertCorrelation(join, result.FromSource.Alias);
        var inner = Assert.IsType<SqlDerivedTableExpression>(join.QuerySource);
        Assert.Equal(SqlExpressionType.NullSafeNotEqual, Assert.Single(inner.WhereClause.FilterConditions).Predicate.NodeType);
    }

    [Fact]
    public void Convert_SelectManyWithTheCorrelationInItsOwnWhere_DropsThatWhereFromTheJoinedQuery()
    {
        var result = Convert(Employees().SelectMany(e => Provider.DataSet<Department>().Where(d => d.Id == e.DepartmentId).Where(d => d.Title != "closed")));

        var join = Assert.Single(result.Joins);
        AssertCorrelation(join, result.FromSource.Alias);
        var inner = Assert.IsType<SqlDerivedTableExpression>(join.QuerySource);
        Assert.Equal(SqlExpressionType.NullSafeNotEqual, Assert.Single(inner.WhereClause.FilterConditions).Predicate.NodeType);
    }

    [Fact]
    public void Convert_SelectManyWithACorrelationInsideAnOr_CannotJoinAndUsesCrossApply()
    {
        var result = Convert(Employees().SelectMany(e => Provider.DataSet<Department>().Where(d => d.Id == e.DepartmentId || d.Title == "all")));

        var join = Assert.Single(result.Joins);
        Assert.Equal(SqlJoinType.CrossApply, join.JoinType);
        Assert.Null(join.JoinCondition);
    }

    [Fact]
    public void Convert_SelectManyWithACorrelationInAWhereOr_CannotJoinAndUsesCrossApply()
    {
        var result = Convert(Employees().SelectMany(e => Provider.DataSet<Department>().Where(d => d.Title == "all").WhereOr(d => d.Id == e.DepartmentId)));

        Assert.Equal(SqlJoinType.CrossApply, Assert.Single(result.Joins).JoinType);
    }

    [Fact]
    public void Convert_SelectManyReadingAnOuterColumnInTheProjection_CannotJoinAndUsesCrossApply()
    {
        var result = Convert(Employees().SelectMany(e => Provider.DataSet<Department>().Where(d => d.Id == e.DepartmentId).Select(d => new { d.Title, e.Name })));

        Assert.Equal(SqlJoinType.CrossApply, Assert.Single(result.Joins).JoinType);
    }

    [Fact]
    public void Convert_SelectManyWithAnOuterExpressionInTheCorrelation_StillJoins()
    {
        var result = Convert(Employees().SelectMany(e => Provider.DataSet<Department>().Where(d => e.DepartmentId + 1 == d.Id)));

        var join = Assert.Single(result.Joins);
        Assert.Equal(SqlJoinType.Inner, join.JoinType);
        Assert.Equal(SqlExpressionType.Equal, Assert.IsType<SqlBinaryExpression>(join.JoinCondition).NodeType);
    }

    [Fact]
    public void Convert_SelectManyWhoseProjectionLacksTheCorrelatedColumn_AddsItAsAHelperColumn()
    {
        var result = Convert(Employees().SelectMany(e => Provider.DataSet<Department>().Where(d => d.Id == e.DepartmentId).Select(d => new { d.Title })));

        var join = Assert.Single(result.Joins);
        var inner = Assert.IsType<SqlDerivedTableExpression>(join.QuerySource);
        var helper = Assert.Single(inner.SelectColumnCollection.SelectColumns, x => x.HelperColumn);
        Assert.Equal("SubQueryCol1", helper.Alias);
        Assert.Equal("department_id", Assert.IsType<SqlDataSourceColumnExpression>(helper.ColumnExpression).ColumnName);
        var condition = Assert.IsType<SqlBinaryExpression>(join.JoinCondition);
        Assert.Contains(new[] { condition.Left, condition.Right }, x => x is SqlDataSourceColumnExpression c && c.DataSourceAlias == join.Alias && c.ColumnName == "SubQueryCol1");
    }

    [Fact]
    public void JoinPredicateExtractor_DerivedTableWithoutAnyCorrelation_ReturnsNothingToJoinOn()
    {
        var derivedTable = ConvertQuery(Departments().Where(d => d.Title != "closed"));

        var joinable = JoinPredicateExtractor.TryExtractJoinPredicates(derivedTable, [Guid.NewGuid()], out var normalized, out var predicates, out var otherSides);

        Assert.True(joinable);
        Assert.Empty(predicates);
        Assert.Single(otherSides);
        Assert.Same(derivedTable.FromSource, normalized.FromSource);
    }

    // ---- SqlSelectExpression: wrapping ----

    [Fact]
    public void Convert_OrderByThenAStepThatWraps_IsRefusedWithAMessageThatNamesTheStep()
    {
        var exception = Assert.Throws<NotSupportedException>(() => Convert(Employees().OrderBy(e => e.Name).Select(e => e.Id).Where(id => id > 1)));

        Assert.StartsWith("The query has an OrderBy and then 'Where', which makes the query a derived table", exception.Message);
        Assert.Contains("Move OrderBy to the end of the query", exception.Message);
    }

    [Fact]
    public void Convert_OrderByOnAProjectedColumn_OrdersByTheColumnAlias()
    {
        var result = Convert(Employees().Select(e => new { e.Name }).OrderBy(x => x.Name));

        var alias = Assert.IsType<SqlAliasExpression>(Assert.Single(result.OrderByClause.OrderByColumns).ColumnExpression);
        Assert.Equal("Name", alias.ColumnAlias);
        Assert.Equal(SqlExpressionType.Alias, alias.NodeType);
        Assert.Same(alias, new PlainSqlVisitor().Visit(alias));
    }

    [Fact]
    public void Convert_ProjectionWithANonScalarSubQuery_TurnsItIntoAnOuterApply()
    {
        var result = Convert(Employees().Select(e => new
        {
            e.Id,
            Department = Provider.DataSet<Department>().Where(d => d.Id == e.DepartmentId).Select(d => new { d.Id, d.Title }).FirstOrDefault()
        }));

        var join = Assert.Single(result.Joins);
        Assert.Equal(SqlJoinType.OuterApply, join.JoinType);
        Assert.Contains(result.SelectColumnCollection.SelectColumns, x => x.ColumnExpression is SqlDataSourceColumnExpression c && c.DataSourceAlias == join.Alias);
    }

    [Fact]
    public void Convert_ProjectionWithANonScalarSubQueryInANestedMember_ReplacesItAtThatPath()
    {
        var result = Convert(Employees().Select(e => new
        {
            e.Id,
            Inner = new
            {
                e.Name,
                Department = Provider.DataSet<Department>().Where(d => d.Id == e.DepartmentId).Select(d => new { d.Id, d.Title }).FirstOrDefault()
            }
        }));

        var join = Assert.Single(result.Joins);
        Assert.Equal(SqlJoinType.OuterApply, join.JoinType);
        Assert.Equal(2, result.SelectColumnCollection.SelectColumns.Count(x => x.ColumnExpression is SqlDataSourceColumnExpression c && c.DataSourceAlias == join.Alias));
    }

    [Fact]
    public void Convert_FilteredQueryWithANonScalarSubQueryInTheProjection_WrapsAndKeepsTheApplyOnTheOuterQuery()
    {
        var result = Convert(Employees().Where(e => e.Id > 3).Take(5).Select(e => new
        {
            e.Name,
            Department = Provider.DataSet<Department>().Where(d => d.Id == e.DepartmentId).Select(d => new { d.Id, d.Title }).FirstOrDefault()
        }));

        var join = Assert.Single(result.Joins);
        Assert.Equal(SqlJoinType.OuterApply, join.JoinType);
        var wrapped = Assert.IsType<SqlDerivedTableExpression>(result.FromSource.QuerySource);
        Assert.Equal(5, wrapped.Top);
        var nameColumn = Assert.IsType<SqlDataSourceColumnExpression>(Projected(result, "Name"));
        Assert.Equal(result.FromSource.Alias, nameColumn.DataSourceAlias);
    }

    [Fact]
    public void Convert_WhereThenANonScalarSubQueryInTheProjection_WrapsWhileAddingTheApplyAndRepointsTheRestOfTheProjection()
    {
        // The Where does not wrap the Select itself, but a join after a Where does: the wrap happens while the
        // OUTER APPLY is added, and the projection being built is re-pointed to the new outer query.
        var result = Convert(Employees().Where(e => e.Id > 3).Select(e => new
        {
            e.Name,
            Department = Provider.DataSet<Department>().Where(d => d.Id == e.DepartmentId).Select(d => new { d.Id, d.Title }).FirstOrDefault()
        }));

        Assert.Equal(SqlJoinType.OuterApply, Assert.Single(result.Joins).JoinType);
        var wrapped = Assert.IsType<SqlDerivedTableExpression>(result.FromSource.QuerySource);
        Assert.Single(wrapped.WhereClause.FilterConditions);
        Assert.Null(result.WhereClause);
        Assert.Equal(result.FromSource.Alias, Assert.IsType<SqlDataSourceColumnExpression>(Projected(result, "Name")).DataSourceAlias);
    }

    [Fact]
    public void Convert_SubQueryMemberInAProjectionThenWhere_KeepsTheSubQueryAndProjectsTheColumnItReads()
    {
        var result = Convert(Employees()
            .Select(e => new { e.Id, Departments = Provider.DataSet<Department>().Where(d => d.Id == e.DepartmentId) })
            .Where(x => x.Id > 1));

        var wrapped = Assert.IsType<SqlDerivedTableExpression>(result.FromSource.QuerySource);
        var helper = Assert.Single(wrapped.SelectColumnCollection.SelectColumns, x => x.HelperColumn);
        Assert.Equal(("SubQueryCol1", "department_id"), (helper.Alias, Assert.IsType<SqlDataSourceColumnExpression>(helper.ColumnExpression).ColumnName));
        Assert.DoesNotContain(wrapped.SelectColumnCollection.SelectColumns, x => x.ColumnExpression is SqlQueryableExpression);
        var subQuery = Assert.IsType<SqlQueryableExpression>(Projected(result, "Departments")).Query;
        var correlation = Assert.IsType<SqlBinaryExpression>(Assert.Single(subQuery.WhereClause.FilterConditions).Predicate);
        var outerSide = Assert.IsType<SqlDataSourceColumnExpression>(correlation.Right);
        Assert.Equal((result.FromSource.Alias, "SubQueryCol1"), (outerSide.DataSourceAlias, outerSide.ColumnName));
    }

    // ---- SqlSelectExpression: CTEs met by an operation ----

    [Fact]
    public void Convert_WrapOfARecursiveQuery_KeepsTheCteOnTheOuterQuery()
    {
        var result = Convert(RecursiveRows(Employees().Where(x => x.Id == 1)).Select(r => r.Id).Where(id => id > 1));

        Assert.Single(result.CteDataSources);
        var wrapped = Assert.IsType<SqlDerivedTableExpression>(result.FromSource.QuerySource);
        Assert.Empty(wrapped.CteDataSources);
        Assert.Equal(result.CteDataSources[0].CteAlias, Assert.IsType<SqlCteReferenceExpression>(wrapped.FromSource.QuerySource).CteAlias);
        Assert.Single(result.WhereClause.FilterConditions);
    }

    [Fact]
    public void Convert_WhereWithARecursiveSubQuery_MovesItsCteToTheOuterQuery()
    {
        var result = Convert(Employees().Where(e => Provider.DataSet<Employee>().Where(x => x.Id == 1)
            .Select(x => new Row { Id = x.Id, DepartmentId = x.DepartmentId })
            .RecursiveUnion(previous => previous.Select(r => new Row { Id = r.Id + 1, DepartmentId = r.DepartmentId }))
            .Any(r => r.Id == e.Id)));

        Assert.Single(result.CteDataSources);
        AssertTable(result.FromSource.QuerySource, "employees");
        var exists = Assert.IsType<SqlExistsExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        Assert.Empty(exists.SubQuery.CteDataSources);
    }

    [Fact]
    public void Convert_WhereWithARecursiveSubQueryReadingTheOuterRow_MovesTheOuterQueryIntoACteThatTheAnchorJoins()
    {
        var result = Convert(Employees().Where(e => Provider.DataSet<Employee>().Where(x => x.DepartmentId == e.DepartmentId)
            .Select(x => new Row { Id = x.Id, DepartmentId = x.DepartmentId })
            .RecursiveUnion(previous => previous.Select(r => new Row { Id = r.Id + 1, DepartmentId = r.DepartmentId }))
            .Any(r => r.Id == 5)));

        Assert.Equal(2, result.CteDataSources.Count);
        var outerCte = result.CteDataSources[0];
        Assert.Equal(outerCte.CteAlias, Assert.IsType<SqlCteReferenceExpression>(result.FromSource.QuerySource).CteAlias);
        var anchor = Assert.IsType<SqlUnionQueryExpression>(result.CteDataSources[1].CteBody).Unions[0].DerivedTable;
        var join = Assert.Single(anchor.Joins);
        Assert.Equal((SqlJoinType.Cross, result.FromSource.Alias), (join.JoinType, join.Alias));
        Assert.Equal(outerCte.CteAlias, Assert.IsType<SqlCteReferenceExpression>(join.QuerySource).CteAlias);
    }

    [Fact]
    public void Convert_ARecursiveMemberThatReadsTheOuterRow_IsRefused()
    {
        var query = Employees().Where(e => Provider.DataSet<Employee>().Where(x => x.DepartmentId == e.DepartmentId)
            .Select(x => new Row { Id = x.Id, DepartmentId = x.DepartmentId })
            .RecursiveUnion(previous => previous.Where(r => r.Id < e.Id).Select(r => new Row { Id = r.Id + 1, DepartmentId = r.DepartmentId }))
            .Any(r => r.Id == 5));

        var exception = Assert.Throws<NotSupportedException>(() => Convert(query));

        Assert.Equal("A recursive member that reads the outer row is not supported. Only the anchor (the query before RecursiveUnion) may read the outer row.", exception.Message);
    }

    [Fact]
    public void Convert_ARecursiveMemberThatReadsTheOuterRowWithAnAnchorThatDoesNot_IsRefused()
    {
        // The anchor does not read the outer row, so nothing linked the CTE to it: the CTE held the chains of
        // every outer row together and each row got the same answer. Refused like the shape above.
        var query = Employees().Where(e => Provider.DataSet<Employee>().Where(x => x.Id == 1)
            .Select(x => new Row { Id = x.Id, DepartmentId = x.DepartmentId })
            .RecursiveUnion(previous => previous.Where(r => r.Id < e.Id).Select(r => new Row { Id = r.Id + 1, DepartmentId = r.DepartmentId }))
            .Any(r => r.Id == 5));

        var exception = Assert.Throws<NotSupportedException>(() => Convert(query));

        Assert.Equal("A recursive member that reads the outer row is not supported. Only the anchor (the query before RecursiveUnion) may read the outer row.", exception.Message);
    }

    [Fact]
    public void Convert_WhereWithARecursiveSubQueryReadingTheOuterRow_CarriesTheOuterValueThroughTheCte()
    {
        var result = Convert(Employees().Where(e => Provider.DataSet<Employee>().Where(x => x.DepartmentId == e.DepartmentId)
            .Select(x => new Row { Id = x.Id, DepartmentId = x.DepartmentId })
            .RecursiveUnion(previous => previous.Select(r => new Row { Id = r.Id + 1, DepartmentId = r.DepartmentId }))
            .Any(r => r.Id == 5)));

        var unions = Assert.IsType<SqlUnionQueryExpression>(result.CteDataSources[1].CteBody).Unions;
        var anchorKey = Assert.Single(unions[0].DerivedTable.SelectColumnCollection.SelectColumns, x => x.Alias == "OuterKey1");
        Assert.True(anchorKey.HelperColumn);
        var outerValue = Assert.IsType<SqlDataSourceColumnExpression>(anchorKey.ColumnExpression);
        Assert.Equal((result.FromSource.Alias, "DepartmentId"), (outerValue.DataSourceAlias, outerValue.ColumnName));
        var member = unions[1].DerivedTable;
        var passedOn = Assert.IsType<SqlDataSourceColumnExpression>(Assert.Single(member.SelectColumnCollection.SelectColumns, x => x.Alias == "OuterKey1").ColumnExpression);
        Assert.Equal((member.FromSource.Alias, "OuterKey1"), (passedOn.DataSourceAlias, passedOn.ColumnName));
    }

    [Fact]
    public void Convert_WhereWithARecursiveSubQueryReadingTheOuterRow_KeepsTheExistsLinkedToTheOuterRow()
    {
        // For each employee e the LINQ asks whether the chain started from e's department contains Id 5. The anchor cross
        // joins the outer CTE, so the CTE holds the chains of every employee. It used to be read with only 'Id = 5', so
        // every row got the same answer. The outer value is now carried as a hidden OuterKey column and matched here.
        var result = Convert(Employees().Where(e => Provider.DataSet<Employee>().Where(x => x.DepartmentId == e.DepartmentId)
            .Select(x => new Row { Id = x.Id, DepartmentId = x.DepartmentId })
            .RecursiveUnion(previous => previous.Select(r => new Row { Id = r.Id + 1, DepartmentId = r.DepartmentId }))
            .Any(r => r.Id == 5)));

        var exists = Assert.IsType<SqlExistsExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        var columns = DataSourceColumnUsageExtractor.ExtractDataSourceColumnUsages(exists.SubQuery, [result.FromSource.Alias]);
        Assert.NotEmpty(columns);
    }

    // ---- SqlSelectExpression: an expression built before a wrap ----

    [Fact]
    public void Select_ExpressionBuiltBeforeAWrap_IsRepointedToTheWrappedQuery()
    {
        var select = NewSelect();
        var id = Column(select, nameof(Employee.Id));
        select.ApplyTop(1);
        select.ApplyWhere(new SqlLiteralExpression(true), false);

        select.ApplyWhere(new SqlBinaryExpression(id, new SqlLiteralExpression(1), SqlExpressionType.GreaterThan), false);

        var result = select.ToDerivedTable();
        var predicate = Assert.IsType<SqlBinaryExpression>(result.WhereClause.FilterConditions.Last().Predicate);
        var column = Assert.IsType<SqlDataSourceColumnExpression>(predicate.Left);
        Assert.Equal(result.FromSource.Alias, column.DataSourceAlias);
    }

    [Fact]
    public void Select_ExpressionBuiltBeforeAWrapOnAColumnTheWrapDidNotKeep_IsRefused()
    {
        var select = NewSelect();
        var name = Column(select, nameof(Employee.Name));
        select.ApplyProjection(new SqlMemberInitExpression([new SqlMemberAssignment("Id", Column(select, nameof(Employee.Id)))]));
        select.ApplyWhere(new SqlLiteralExpression(true), false);

        var exception = Assert.Throws<InvalidOperationException>(() => select.ApplyWhere(new SqlBinaryExpression(name, new SqlLiteralExpression("x"), SqlExpressionType.Equal), false));

        Assert.StartsWith("ApplyWhere: the predicate expression points at data source alias(es)", exception.Message);
        Assert.Contains("retired when it was wrapped", exception.Message);
    }

    [Fact]
    public void Select_SubQueryGivenAfterAWrap_DefinesItsOwnAliasesAndIsAccepted()
    {
        var select = NewSelect();
        select.ApplyTop(1);
        select.ApplyWhere(new SqlLiteralExpression(true), false);
        var subQuery = NewSelect().ToDerivedTable();

        select.ApplyWhere(new SqlExistsExpression(subQuery), false);

        Assert.Same(subQuery, Assert.IsType<SqlExistsExpression>(select.ToDerivedTable().WhereClause.FilterConditions.Last().Predicate).SubQuery);
    }

    // ---- SqlSelectExpression: copy and FromDerivedTable ----

    [Fact]
    public void Select_CreateCopy_CopiesJoinsHavingAndOrderWithNewAliases()
    {
        var select = NewSelect();
        var department = Column(select, nameof(Employee.DepartmentId));
        var joined = select.AddJoin(DepartmentTable(), SqlJoinType.Left);
        Assert.True(joined.TryResolveMember(nameof(Department.Id), out var departmentId));
        select.UpdateJoinCondition(joined.DataSourceAlias, new SqlBinaryExpression(department, departmentId, SqlExpressionType.Equal));
        select.ApplyGroupBy(department);
        select.ApplyHaving(new SqlBinaryExpression(department, new SqlLiteralExpression(1), SqlExpressionType.GreaterThan), false);
        select.ApplyOrderBy(department, SortDirection.Descending);
        select.ApplyProjection(department);
        var original = select.ToDerivedTable();

        var copy = select.CreateCopy().ToDerivedTable();

        Assert.NotEqual(original.FromSource.Alias, copy.FromSource.Alias);
        var copiedJoin = Assert.Single(copy.Joins);
        Assert.Equal(SqlJoinType.Left, copiedJoin.JoinType);
        Assert.NotEqual(Assert.Single(original.Joins).Alias, copiedJoin.Alias);
        var condition = Assert.IsType<SqlBinaryExpression>(copiedJoin.JoinCondition);
        Assert.Equal(copy.FromSource.Alias, Assert.IsType<SqlDataSourceColumnExpression>(condition.Left).DataSourceAlias);
        Assert.Equal(copiedJoin.Alias, Assert.IsType<SqlDataSourceColumnExpression>(condition.Right).DataSourceAlias);
        var having = Assert.IsType<SqlBinaryExpression>(Assert.Single(copy.HavingClause.FilterConditions).Predicate);
        Assert.Equal(copy.FromSource.Alias, Assert.IsType<SqlDataSourceColumnExpression>(having.Left).DataSourceAlias);
        var order = Assert.Single(copy.OrderByClause.OrderByColumns);
        Assert.Equal(SortDirection.Descending, order.Direction);
        Assert.Equal(copy.FromSource.Alias, Assert.IsType<SqlDataSourceColumnExpression>(order.ColumnExpression).DataSourceAlias);
    }

    [Fact]
    public void Select_FromDerivedTable_RejectsNullArguments()
    {
        Assert.Equal("derivedTable", Assert.Throws<ArgumentNullException>(() => SqlSelectExpression.FromDerivedTable(null!, Factory)).ParamName);
        Assert.Equal("sqlFactory", Assert.Throws<ArgumentNullException>(() => SqlSelectExpression.FromDerivedTable(NewSelect().ToDerivedTable(), null!)).ParamName);
    }

    [Fact]
    public void Select_FromDerivedTableWithNavigationJoins_OpensItUpAndGivesTheJoinsNewAliases()
    {
        var select = NewSelect();
        var department = Column(select, nameof(Employee.DepartmentId));
        var joined = select.AddNavigationJoin(select.GetQueryShapeForDataSourceMapping(), DepartmentTable(), SqlJoinType.Left, "Department");
        Assert.True(joined.TryResolveMember(nameof(Department.Id), out var departmentId));
        select.UpdateJoinCondition(joined.DataSourceAlias, new SqlBinaryExpression(department, departmentId, SqlExpressionType.Equal));
        var derivedTable = select.ToDerivedTable();

        var reopened = SqlSelectExpression.FromDerivedTable(derivedTable, Factory).ToDerivedTable();

        Assert.IsType<SqlTableExpression>(reopened.FromSource.QuerySource);
        var join = Assert.Single(reopened.Joins);
        Assert.True(join.IsNavigationJoin);
        Assert.Equal("Department", join.JoinName);
        Assert.NotEqual(Assert.Single(derivedTable.Joins).Alias, join.Alias);
        var condition = Assert.IsType<SqlBinaryExpression>(join.JoinCondition);
        Assert.Equal(reopened.FromSource.Alias, Assert.IsType<SqlDataSourceColumnExpression>(condition.Left).DataSourceAlias);
        Assert.Equal(join.Alias, Assert.IsType<SqlDataSourceColumnExpression>(condition.Right).DataSourceAlias);
    }

    [Fact]
    public void Select_FromDerivedTableWithACte_KeepsTheCte()
    {
        var cteAlias = Guid.NewGuid();
        var select = new SqlSelectExpression([new CteDataSource(NewSelect().ToDerivedTable(), cteAlias)], EmployeeTable(), Factory);

        var reopened = SqlSelectExpression.FromDerivedTable(select.ToDerivedTable(), Factory).ToDerivedTable();

        Assert.Equal(cteAlias, Assert.Single(reopened.CteDataSources).CteAlias);
    }

    // ---- SqlExpressionHashGenerator: what must and must not share a hash ----

    [Fact]
    public void Hash_GenerateHash_RejectsNull()
        => Assert.Equal("sqlExpression", Assert.Throws<ArgumentNullException>(() => SqlExpressionHashGenerator.GenerateHash(null!)).ParamName);

    [Fact]
    public void Hash_ConvertedScalarNodes_DifferOnlyWhenThePartOrTypeOrFunctionDiffers()
    {
        var since = new DateTime(2020, 1, 1);
        var result = Convert(Employees().Select(e => new
        {
            AddDay = e.HiredOn.AddDays(1),
            AddDayAgain = e.HiredOn.AddDays(1),
            AddMonth = e.HiredOn.AddMonths(1),
            Year = e.HiredOn.Year,
            YearAgain = e.HiredOn.Year,
            Month = e.HiredOn.Month,
            Days = e.HiredOn.Subtract(since).Days,
            DaysAgain = e.HiredOn.Subtract(since).Days,
            Hours = e.HiredOn.Subtract(since).Hours,
            Upper = e.Name.ToUpper(),
            UpperAgain = e.Name.ToUpper(),
            Lower = e.Name.ToLower()
        }));

        AssertSameHash(result, "AddDay", "AddDayAgain");
        AssertOtherHash(result, "AddDay", "AddMonth");
        AssertSameHash(result, "Year", "YearAgain");
        AssertOtherHash(result, "Year", "Month");
        AssertSameHash(result, "Days", "DaysAgain");
        AssertOtherHash(result, "Days", "Hours");
        AssertSameHash(result, "Upper", "UpperAgain");
        AssertOtherHash(result, "Upper", "Lower");
    }

    [Fact]
    public void Hash_Casts_DifferByTheTargetType()
    {
        var value = new SqlLiteralExpression(1);
        SqlExpression Cast(string dbType) => new SqlCastExpression(value, new SqlDataType(typeof(long), dbType, null, false, false, null, null, false));

        Assert.Equal(Hash(Cast("bigint")), Hash(Cast("bigint")));
        Assert.NotEqual(Hash(Cast("bigint")), Hash(Cast("float")));
    }

    [Fact]
    public void Hash_MathFunctions_DifferByFunctionAndRoundingMode()
    {
        var value = new SqlLiteralExpression(1.5m);
        SqlExpression Round(MidpointRounding? mode) => Factory.CreateMathFunction(SqlMathFunction.Round, [typeof(decimal)], [value], mode);

        Assert.Equal(Hash(Round(MidpointRounding.AwayFromZero)), Hash(Round(MidpointRounding.AwayFromZero)));
        Assert.NotEqual(Hash(Round(MidpointRounding.AwayFromZero)), Hash(Round(MidpointRounding.ToEven)));
        Assert.NotEqual(Hash(Round(null)), Hash(Factory.CreateMathFunction(SqlMathFunction.Floor, [typeof(decimal)], [value])));
    }

    [Fact]
    public void Hash_Parameters_DifferByIdentityTypeAndValue()
    {
        Assert.Equal(Hash(new SqlParameterExpression(3, "a")), Hash(new SqlParameterExpression(3, "a")));
        Assert.NotEqual(Hash(new SqlParameterExpression(3, "a")), Hash(new SqlParameterExpression(3, "b")));
        Assert.NotEqual(Hash(new SqlParameterExpression(3)), Hash(new SqlParameterExpression(9)));
        Assert.NotEqual(Hash(new SqlParameterExpression(3)), Hash(new SqlParameterExpression(3L)));
        Assert.NotEqual(Hash(new SqlParameterExpression(0)), Hash(new SqlParameterExpression(null)));
    }

    [Fact]
    public void Hash_DerivedTables_DifferByEveryQueryFlag()
    {
        var alias = Guid.NewGuid();
        var plain = Hash(DerivedTable(alias));

        Assert.Equal(plain, Hash(DerivedTable(alias)));
        Assert.NotEqual(plain, Hash(DerivedTable(alias, top: 1)));
        Assert.NotEqual(plain, Hash(DerivedTable(alias, distinct: true)));
        Assert.NotEqual(plain, Hash(DerivedTable(alias, rowOffset: 10)));
        Assert.NotEqual(plain, Hash(DerivedTable(alias, rowsPerPage: 10)));
        Assert.NotEqual(plain, Hash(DerivedTable(alias, autoProjection: true)));
        Assert.NotEqual(plain, Hash(DerivedTable(alias, tag: "Department")));
        Assert.NotEqual(plain, Hash(DerivedTable(Guid.NewGuid())));
    }

    [Fact]
    public void Hash_SelectLists_DifferByAliasScalarAndHelperFlags()
    {
        var column = new SqlDataSourceColumnExpression(Guid.NewGuid(), "employee_id");
        int List(string alias, bool scalar, bool helper) => Hash(new SqlSelectListExpression([new SelectColumn(column, alias, scalar, helper)]));

        Assert.Equal(List("Id", true, false), List("Id", true, false));
        Assert.NotEqual(List("Id", true, false), List("Key", true, false));
        Assert.NotEqual(List("Id", true, false), List("Id", false, false));
        Assert.NotEqual(List("Id", true, false), List("Id", true, true));
    }

    [Fact]
    public void Hash_CteSourcesAndShapes_DifferByAlias()
    {
        var alias = Guid.NewGuid();
        var body = DerivedTable(alias);
        var cte = Guid.NewGuid();
        var shape = new SqlMemberInitExpression([new SqlMemberAssignment("Id", new SqlLiteralExpression(1))]);

        Assert.Equal(Hash(new SqlAliasedCteSourceExpression(body, cte)), Hash(new SqlAliasedCteSourceExpression(body, cte)));
        Assert.NotEqual(Hash(new SqlAliasedCteSourceExpression(body, cte)), Hash(new SqlAliasedCteSourceExpression(body, Guid.NewGuid())));
        Assert.Equal(Hash(new SqlDataSourceQueryShapeExpression(shape, alias)), Hash(new SqlDataSourceQueryShapeExpression(shape, alias)));
        Assert.NotEqual(Hash(new SqlDataSourceQueryShapeExpression(shape, alias)), Hash(new SqlDataSourceQueryShapeExpression(shape, Guid.NewGuid())));
    }

    [Fact]
    public void Hash_AliasesStandaloneSelectsAndFragments_DifferByTheirText()
    {
        Assert.Equal(Hash(new SqlAliasExpression("Name")), Hash(new SqlAliasExpression("Name")));
        Assert.NotEqual(Hash(new SqlAliasExpression("Name")), Hash(new SqlAliasExpression("Title")));
        Assert.Equal(Hash(new SqlFragmentExpression("now()")), Hash(new SqlFragmentExpression("now()")));
        Assert.NotEqual(Hash(new SqlFragmentExpression("now()")), Hash(new SqlFragmentExpression("today()")));
        var projection = new SqlMemberInitExpression([new SqlMemberAssignment("One", new SqlLiteralExpression(1))]);
        var other = new SqlMemberInitExpression([new SqlMemberAssignment("One", new SqlLiteralExpression(2))]);
        Assert.Equal(Hash(new SqlStandaloneSelectExpression(projection)), Hash(new SqlStandaloneSelectExpression(projection)));
        Assert.NotEqual(Hash(new SqlStandaloneSelectExpression(projection)), Hash(new SqlStandaloneSelectExpression(other)));
    }

    [Fact]
    public void Hash_WriteCommands_DifferByTargetColumnsAndOutputs()
    {
        var alias = Guid.NewGuid();
        var source = ManipulationTable(alias);
        var value = new SqlLiteralExpression("x");
        var output = new SelectColumn(new SqlOutputColumnExpression(SqlOutputSource.Inserted, "employee_id"), "Id", scalarColumn: false);
        var otherOutput = new SelectColumn(new SqlOutputColumnExpression(SqlOutputSource.Inserted, "employee_id"), "Key", scalarColumn: false);

        Assert.Equal(Hash(new SqlUpdateExpression(source, alias, ["employee_name"], [value], null!)), Hash(new SqlUpdateExpression(source, alias, ["employee_name"], [value], null!)));
        Assert.NotEqual(Hash(new SqlUpdateExpression(source, alias, ["employee_name"], [value], null!)), Hash(new SqlUpdateExpression(source, alias, ["nick_name"], [value], null!)));
        Assert.Equal(Hash(new SqlDeleteExpression(source, alias)), Hash(new SqlDeleteExpression(source, alias)));
        Assert.NotEqual(Hash(new SqlInsertExpression(EmployeesTable, ["employee_name"], [value], null!)), Hash(new SqlInsertExpression(DepartmentsTable, ["employee_name"], [value], null!)));
        Assert.NotEqual(Hash(new SqlInsertExpression(EmployeesTable, ["employee_name"], [value], null!)), Hash(new SqlInsertExpression(EmployeesTable, ["nick_name"], [value], null!)));
        Assert.NotEqual(Hash(new SqlInsertExpression(EmployeesTable, ["employee_name"], [value], [output])), Hash(new SqlInsertExpression(EmployeesTable, ["employee_name"], [value], [otherOutput])));
    }

    [Fact]
    public void Hash_DeleteOfAnotherSourceOfTheSameQuery_DiffersByTheDeletedAlias()
    {
        var result = ConvertQuery(Employees().InnerJoin(Departments(), (e, d) => new { e, d }, row => row.e.DepartmentId == row.d.Id).Select(row => row.e.Id));
        var source = new SqlDerivedTableExpression(null, result.FromSource, result.Joins, null, null, null, null, null, false, null, null, null, false, null, result.QueryShape, SqlExpressionType.DataManipulationDerivedTable);

        Assert.NotEqual(Hash(new SqlDeleteExpression(source, result.FromSource.Alias)), Hash(new SqlDeleteExpression(source, result.Joins[0].Alias)));
    }

    [Fact]
    public void Hash_JoinWithoutACondition_DiffersFromOneWithACondition()
    {
        var alias = Guid.NewGuid();
        var table = EmployeeTable();

        Assert.NotEqual(
            Hash(new SqlAliasedJoinSourceExpression(SqlJoinType.Cross, table, alias, null, null, false)),
            Hash(new SqlAliasedJoinSourceExpression(SqlJoinType.Cross, table, alias, new SqlLiteralExpression(true), null, false)));
    }

    [Fact]
    public void Hash_LiteralsOfDifferentTypesOrValues_AreNotTheSame()
    {
        // Was a bug: a literal hashed by its value's hash code only, so null, 0 and false (and 1 and true) matched.
        Assert.NotEqual(Hash(new SqlLiteralExpression(1)), Hash(new SqlLiteralExpression(true)));
        Assert.NotEqual(Hash(new SqlLiteralExpression(null!)), Hash(new SqlLiteralExpression(0)));
        Assert.NotEqual(Hash(new SqlLiteralExpression(0)), Hash(new SqlLiteralExpression(false)));
        Assert.NotEqual(Hash(new SqlLiteralExpression(1)), Hash(new SqlLiteralExpression(1L)));
        Assert.Equal(Hash(new SqlLiteralExpression("a")), Hash(new SqlLiteralExpression("a")));
    }

    [Fact]
    public void Convert_WhereAfterAProjectionWithALiteral_KeepsTheLiteralsOfThePredicate()
    {
        // Was a bug: the wrap re-points the predicate by hash (SubQueryProjectionReplacementVisitor) and the literal null
        // hashed like the projected literal 0, so 'x.Name == null' became 't.Name = t.Zero'.
        var result = Convert(Employees().Select(e => new { e.Name, Zero = 0 }).Where(x => x.Name == null));

        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        Assert.Null(Assert.IsType<SqlLiteralExpression>(predicate.Right).LiteralValue);
    }

    [Fact]
    public void Convert_WhereAfterAProjectionWithAVariable_KeepsAnotherVariableOfTheSameType()
    {
        // Was a bug: a parameter hashed by its type only, so 'x.Id > minimum' became 't.Id > t.Bonus' (wrong rows).
        var bonus = 100;
        var minimum = 5;

        var result = Convert(Employees().Select(e => new { e.Id, Bonus = bonus }).Where(x => x.Id > minimum));

        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        Assert.Equal(5, Assert.IsType<SqlParameterExpression>(predicate.Right).Value);
    }

    [Fact]
    public void Convert_WhereAfterAProjectionWithAVariable_KeepsAnotherVariableWithTheSameValue()
    {
        // With variable identities, two variables that hold the same value are still two parameters.
        var bonus = 5;
        var minimum = 5;

        var result = ConvertQuery(Employees().Select(e => new { e.Id, Bonus = bonus }).Where(x => x.Id > minimum), new VariableIdentityProvider());

        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        var parameter = Assert.IsType<SqlParameterExpression>(predicate.Right);
        Assert.NotNull(parameter.Identity);
        Assert.Equal(5, parameter.Value);
    }

    [Fact]
    public void Convert_WhereAfterAProjection_ReadsAProjectedLiteralThroughTheWrappedColumn()
    {
        // A member read from the projection is still re-pointed to the wrapped column.
        var result = Convert(Employees().Select(e => new { e.Id, Flag = true }).Where(x => x.Flag));

        var predicate = Assert.Single(result.WhereClause.FilterConditions).Predicate;
        var column = Assert.IsType<SqlDataSourceColumnExpression>(predicate);
        Assert.Equal((result.FromSource.Alias, "Flag"), (column.DataSourceAlias, column.ColumnName));
    }

    // ---- SubQueryProjectionReplacementVisitor ----

    [Fact]
    public void Replacement_FindAndReplace_RejectsNullArguments()
    {
        var ds = new AliasedDataSource(EmployeeTable(), Guid.NewGuid());
        var expression = new SqlLiteralExpression(1);

        Assert.Equal("toFindIn", Assert.Throws<ArgumentNullException>(() => SubQueryProjectionReplacementVisitor.FindAndReplace([], ds, null!)).ParamName);
        Assert.Equal("subQueryProjections", Assert.Throws<ArgumentNullException>(() => SubQueryProjectionReplacementVisitor.FindAndReplace(null!, ds, expression)).ParamName);
        Assert.Equal("ds", Assert.Throws<ArgumentNullException>(() => SubQueryProjectionReplacementVisitor.FindAndReplace([], null!, expression)).ParamName);
    }

    [Fact]
    public void Replacement_SameColumnProjectedTwice_PicksTheAliasOfTheMemberBeingRewritten()
    {
        var inner = new SqlDataSourceColumnExpression(Guid.NewGuid(), "employee_name");
        var outer = new AliasedDataSource(EmployeeTable(), Guid.NewGuid());
        SelectColumn[] projections = [new(inner, "Result1", scalarColumn: false), new(inner, "Name", scalarColumn: false)];
        var untouched = new SqlLiteralExpression(5);
        var shape = new SqlMemberInitExpression([new SqlMemberAssignment("Name", inner), new SqlMemberAssignment("Five", untouched)]);

        var rewritten = Assert.IsType<SqlMemberInitExpression>(SubQueryProjectionReplacementVisitor.FindAndReplace(projections, outer, shape));

        var name = Assert.IsType<SqlDataSourceColumnExpression>(rewritten.Bindings[0].SqlExpression);
        Assert.Equal((outer.Alias, "Name"), (name.DataSourceAlias, name.ColumnName));
        Assert.Same(shape.Bindings[1], rewritten.Bindings[1]);
    }

    [Fact]
    public void Replacement_CteBodyReadingTheWrappedCteSource_GetsACrossJoinToThatCteOnce()
    {
        var innerAlias = Guid.NewGuid();
        var inner = new SqlDataSourceColumnExpression(innerAlias, "employee_id");
        var cteAlias = Guid.NewGuid();
        var outer = new AliasedDataSource(new SqlCteReferenceExpression(cteAlias), Guid.NewGuid());
        SelectColumn[] projections = [new(inner, "Id", scalarColumn: false)];
        var bodyAlias = Guid.NewGuid();
        var body = new SqlDerivedTableExpression(null, new SqlAliasedFromSourceExpression(DepartmentTable(), bodyAlias), null,
            Where(new SqlBinaryExpression(new SqlDataSourceColumnExpression(bodyAlias, "department_id"), inner, SqlExpressionType.Equal)),
            null, null, null, SelectList(new SqlDataSourceColumnExpression(bodyAlias, "department_id")), false, null, null, null, false, null, Shape(new SqlDataSourceColumnExpression(bodyAlias, "department_id")), SqlExpressionType.DerivedTable);

        var rewritten = Assert.IsType<SqlAliasedCteSourceExpression>(SubQueryProjectionReplacementVisitor.FindAndReplace(projections, outer, new SqlAliasedCteSourceExpression(body, Guid.NewGuid())));

        var newBody = Assert.IsType<SqlDerivedTableExpression>(rewritten.CteBody);
        var join = Assert.Single(newBody.Joins);
        Assert.Equal((SqlJoinType.Cross, outer.Alias), (join.JoinType, join.Alias));
        Assert.Equal(cteAlias, Assert.IsType<SqlCteReferenceExpression>(join.QuerySource).CteAlias);
        var again = Assert.IsType<SqlAliasedCteSourceExpression>(SubQueryProjectionReplacementVisitor.FindAndReplace(projections, outer, new SqlAliasedCteSourceExpression(newBody.Update(null, newBody.FromSource, newBody.Joins, Where(new SqlBinaryExpression(new SqlDataSourceColumnExpression(bodyAlias, "department_id"), inner, SqlExpressionType.Equal)), null, null, null, newBody.SelectColumnCollection), Guid.NewGuid())));
        Assert.Single(Assert.IsType<SqlDerivedTableExpression>(again.CteBody).Joins);
    }

    [Fact]
    public void WrapResult_NotWrapped_ReturnsItsInputAndRejectsNull()
    {
        var expression = new SqlLiteralExpression(1);

        Assert.Same(expression, WrapResult.NotWrapped.Rewrite(expression));
        Assert.Equal("expression", Assert.Throws<ArgumentNullException>(() => WrapResult.NotWrapped.Rewrite(null!)).ParamName);
        Assert.Equal("expressions", Assert.Throws<ArgumentNullException>(() => WrapResult.NotWrapped.RewriteAll(null!)).ParamName);
    }

    // ---- Query shape nodes ----

    [Fact]
    public void DataSourceShape_Constructor_RejectsANestedShapeAndNull()
    {
        var inner = new SqlDataSourceQueryShapeExpression(new SqlLiteralExpression(1), Guid.NewGuid());

        var nested = Assert.Throws<ArgumentException>(() => new SqlDataSourceQueryShapeExpression(inner, Guid.NewGuid()));
        Assert.Equal("shapeExpression", nested.ParamName);
        Assert.StartsWith("Cannot create SqlDataSourceQueryShapeExpression from another SqlDataSourceQueryShapeExpression", nested.Message);
        Assert.Equal("shapeExpression", Assert.Throws<ArgumentNullException>(() => new SqlDataSourceQueryShapeExpression(null!, Guid.NewGuid())).ParamName);
    }

    [Fact]
    public void DataSourceShape_OfAScalar_ResolvesEveryMemberToTheScalar_AndRefusesMemberChanges()
    {
        var scalar = new SqlLiteralExpression(1);
        var shape = new SqlDataSourceQueryShapeExpression(scalar, Guid.NewGuid());

        Assert.Equal(SqlExpressionType.DataSourceQueryShape, shape.NodeType);
        Assert.True(shape.TryResolveMember("Anything", out var resolved));
        Assert.Same(scalar, resolved);
        Assert.Equal("memberName", Assert.Throws<ArgumentNullException>(() => shape.TryResolveMember(null!, out _)).ParamName);
        Assert.Equal("Cannot add member assignment to non-member init expression.", Assert.Throws<InvalidOperationException>(() => shape.AddMemberAssignment("X", scalar, true)).Message);
        Assert.Equal("Cannot remove member from non-member init expression.", Assert.Throws<InvalidOperationException>(() => shape.RemoveMember("X")).Message);
    }

    [Fact]
    public void DataSourceShape_OfAMemberInit_RemovesAMember_AndUpdateKeepsTheNodeWhenUnchanged()
    {
        var members = new SqlMemberInitExpression([new SqlMemberAssignment("A", new SqlLiteralExpression(1)), new SqlMemberAssignment("B", new SqlLiteralExpression(2))]);
        var shape = new SqlDataSourceQueryShapeExpression(members, Guid.NewGuid());

        shape.RemoveMember("A");

        Assert.False(shape.TryResolveMember("A", out _));
        Assert.True(shape.TryResolveMember("B", out _));
        Assert.Same(shape, shape.Update(members));
        var updated = shape.Update(new SqlLiteralExpression(3));
        Assert.NotSame(shape, updated);
        Assert.Equal(shape.DataSourceAlias, updated.DataSourceAlias);
    }

    [Fact]
    public void FieldResolver_ResolvesScalarMembersToTheirColumn_AndRefusesEverythingElse()
    {
        var select = NewSelect();
        var resolver = Assert.IsType<SqlQueryShapeFieldResolverExpression>(select.GetQueryShapeForFieldMapping());
        var scalarShape = new SqlDataSourceQueryShapeExpression(new SqlLiteralExpression(7), Guid.NewGuid());
        var withScalar = new SqlQueryShapeFieldResolverExpression(new SqlMemberInitExpression([new SqlMemberAssignment("Seven", scalarShape)]), select);

        Assert.Equal(SqlExpressionType.QueryShapeMember, resolver.NodeType);
        Assert.False(resolver.TryResolveMember("Missing", out var missing));
        Assert.Null(missing);
        Assert.True(withScalar.TryResolveMember("Seven", out var seven));
        Assert.Equal(7, Assert.IsType<SqlLiteralExpression>(seven).LiteralValue);
        Assert.Equal(7, Assert.IsType<SqlLiteralExpression>(new SqlQueryShapeFieldResolverExpression(scalarShape, select).GetScalarExpression()).LiteralValue);
        Assert.Throws<NotImplementedException>(() => resolver.AddMemberAssignment("X", new SqlLiteralExpression(1), true));
        Assert.Throws<NotImplementedException>(() => resolver.RemoveMember("X"));
        Assert.Equal("Does not support visit", Assert.Throws<NotSupportedException>(() => new PlainSqlVisitor().Visit(resolver)).Message);
        var nested = Assert.Throws<ArgumentException>(() => new SqlQueryShapeFieldResolverExpression(resolver, select));
        Assert.Equal("queryShape", nested.ParamName);
    }

    // ---- Data sources and joins ----

    [Fact]
    public void AliasedJoinSource_Constructor_RejectsANullSource_AndUpdateKeepsTheNodeWhenUnchanged()
    {
        Assert.Equal("querySource", Assert.Throws<ArgumentNullException>(() => new SqlAliasedJoinSourceExpression(SqlJoinType.Inner, null!, Guid.NewGuid(), null, null, false)).ParamName);
        var join = new SqlAliasedJoinSourceExpression(SqlJoinType.Inner, EmployeeTable(), Guid.NewGuid(), new SqlLiteralExpression(true), "Boss", true);

        Assert.Same(join, join.Update(join.QuerySource, join.JoinCondition));
        var updated = join.Update(join.QuerySource, null);
        Assert.Equal((join.JoinType, join.Alias, join.JoinName, join.IsNavigationJoin), (updated.JoinType, updated.Alias, updated.JoinName, updated.IsNavigationJoin));
        Assert.Null(updated.JoinCondition);
    }

    [Fact]
    public void AliasedDataSource_Constructor_RejectsANullSource()
        => Assert.Equal("dataSource", Assert.Throws<ArgumentNullException>(() => new AliasedDataSource(null!, Guid.NewGuid())).ParamName);

    // ---- SqlParameterExpression ----

    [Theory]
    [InlineData(null, true)]
    [InlineData(typeof(int?), true)]
    [InlineData(typeof(string), true)]
    [InlineData(typeof(int), false)]
    [InlineData(typeof(DateTime), false)]
    public void Parameter_CanBeNull_FollowsTheValueType(Type? valueType, bool expected)
        => Assert.Equal(expected, new SqlParameterExpression(1, valueType: valueType).CanBeNull);

    // ---- SqlFragmentExpression ----

    [Fact]
    public void Fragment_KeepsItsText_IsNotRebuiltByAVisitor_AndRejectsNull()
    {
        var fragment = new SqlFragmentExpression("getdate()");

        Assert.Equal(SqlExpressionType.Fragment, fragment.NodeType);
        Assert.Equal("getdate()", fragment.Fragment);
        Assert.Same(fragment, new PlainSqlVisitor().Visit(fragment));
        Assert.Equal("fragment", Assert.Throws<ArgumentNullException>(() => new SqlFragmentExpression(null!)).ParamName);
    }

    // ---- Write commands: constructor guards ----

    [Fact]
    public void Update_Constructor_RefusesNoColumnsMismatchedValuesAndAForeignSource()
    {
        var alias = Guid.NewGuid();
        var source = ManipulationTable(alias);
        var value = new SqlLiteralExpression(1);

        var none = Assert.Throws<ArgumentException>(() => new SqlUpdateExpression(source, alias, [], [], null!));
        var mismatch = Assert.Throws<ArgumentException>(() => new SqlUpdateExpression(source, alias, ["a", "b"], [value], null!));
        var foreign = Assert.Throws<ArgumentException>(() => new SqlUpdateExpression(source, Guid.NewGuid(), ["a"], [value], null!));

        Assert.StartsWith("At least one column must be specified.", none.Message);
        Assert.StartsWith("The number of columns must match the number of values.", mismatch.Message);
        Assert.StartsWith("The updating data source must be part of the query.", foreign.Message);
        Assert.Equal("updatingDataSource", foreign.ParamName);
        var update = new SqlUpdateExpression(source, alias, ["a"], [value], null!);
        Assert.Equal(SqlExpressionType.Update, update.NodeType);
        Assert.Equal("values", Assert.Throws<ArgumentNullException>(() => update.Update(source, null!, [])).ParamName);
        Assert.Equal("outputs", Assert.Throws<ArgumentNullException>(() => update.Update(source, [value], null!)).ParamName);
    }

    [Fact]
    public void Insert_Constructor_RefusesNoColumnsAndMismatchedValues()
    {
        var value = new SqlLiteralExpression(1);

        Assert.StartsWith("At least one column must be specified.", Assert.Throws<ArgumentException>(() => new SqlInsertExpression(EmployeesTable, [], [], null!)).Message);
        Assert.StartsWith("The number of columns must match the number of values.", Assert.Throws<ArgumentException>(() => new SqlInsertExpression(EmployeesTable, ["a"], [value, value], null!)).Message);
        Assert.Equal(SqlExpressionType.Insert, new SqlInsertExpression(EmployeesTable, ["a"], [value], null!).NodeType);
    }

    [Fact]
    public void Insert_ReplacingAnOutputColumn_RebuildsTheOutputKeepingItsAliasAndFlags()
    {
        var output = new SelectColumn(new SqlOutputColumnExpression(SqlOutputSource.Inserted, "employee_id"), "Id", scalarColumn: true, helperColumn: false);
        var insert = new SqlInsertExpression(EmployeesTable, ["employee_name"], [new SqlLiteralExpression("x")], [output]);
        var replacement = new SqlLiteralExpression(0);

        var rebuilt = Assert.IsType<SqlInsertExpression>(new ReplaceVisitor(output.ColumnExpression, replacement).Visit(insert));

        var newOutput = Assert.Single(rebuilt.Outputs);
        Assert.Same(replacement, newOutput.ColumnExpression);
        Assert.Equal(("Id", true, false), (newOutput.Alias, newOutput.ScalarColumn, newOutput.HelperColumn));
        Assert.Same(insert, new PlainSqlVisitor().Visit(insert));
    }

    [Fact]
    public void Delete_Constructor_RefusesASourceThatIsNotATable()
    {
        var result = ConvertQuery(Employees().InnerJoin(Departments().Where(d => d.Title != "x"), (e, d) => new { e, d }, row => row.e.DepartmentId == row.d.Id).Select(row => row.e.Id));
        var source = new SqlDerivedTableExpression(null, result.FromSource, result.Joins, null, null, null, null, null, false, null, null, null, false, null, result.QueryShape, SqlExpressionType.DataManipulationDerivedTable);

        var exception = Assert.Throws<ArgumentException>(() => new SqlDeleteExpression(source, result.Joins[0].Alias));

        Assert.StartsWith("The deleting data source must be a table.", exception.Message);
        Assert.Equal(SqlExpressionType.Delete, new SqlDeleteExpression(source, result.FromSource.Alias).NodeType);
    }

    [Fact]
    public void OutputColumn_IsNotRebuiltByAVisitor()
    {
        var output = new SqlOutputColumnExpression(SqlOutputSource.Deleted, "employee_id");

        Assert.Equal(SqlExpressionType.OutputColumn, output.NodeType);
        Assert.Same(output, new PlainSqlVisitor().Visit(output));
    }

    // ---- Clause and list nodes: constructor guards ----

    [Fact]
    public void SelectList_Constructor_RefusesEmptyNestedAndDuplicateColumns()
    {
        var column = new SqlLiteralExpression(1);
        var list = new SqlSelectListExpression([new SelectColumn(column, "A", scalarColumn: false)]);

        Assert.Equal("selectColumns", Assert.Throws<ArgumentNullException>(() => new SqlSelectListExpression([])).ParamName);
        Assert.StartsWith("Select Columns cannot contain select list expressions.", Assert.Throws<ArgumentException>(() => new SqlSelectListExpression([new SelectColumn(list, "B", false)])).Message);
        Assert.StartsWith("Duplicate column names in select columns", Assert.Throws<ArgumentException>(() => new SqlSelectListExpression([new SelectColumn(column, "A", false), new SelectColumn(column, "A", false)])).Message);
        Assert.Equal(SqlExpressionType.SelectColumnCollection, list.NodeType);
    }

    [Fact]
    public void FilterAndOrderByClauses_Constructor_RefuseAnEmptyList()
    {
        Assert.StartsWith("Filter conditions cannot be null or empty.", Assert.Throws<ArgumentNullException>(() => new SqlFilterClauseExpression([], SqlExpressionType.WhereClause)).Message);
        Assert.StartsWith("Order by columns cannot be null or empty.", Assert.Throws<ArgumentNullException>(() => new SqlOrderByClauseExpression([])).Message);
        Assert.Equal(SqlExpressionType.OrderByClause, new SqlOrderByClauseExpression([new OrderByColumn(new SqlLiteralExpression(1), SortDirection.Ascending)]).NodeType);
    }

    [Fact]
    public void DerivedTable_Constructor_RefusesNoFromSourceNoSelectListAndNoShape()
    {
        var from = new SqlAliasedFromSourceExpression(EmployeeTable(), Guid.NewGuid());

        Assert.Equal("fromSource", Assert.Throws<ArgumentNullException>(() => new SqlDerivedTableExpression(null, null!, null, null, null, null, null, SelectList(new SqlLiteralExpression(1)), false, null, null, null, false, null, Shape(new SqlLiteralExpression(1)), SqlExpressionType.DerivedTable)).ParamName);
        Assert.Equal("selectColumnCollection", Assert.Throws<ArgumentNullException>(() => new SqlDerivedTableExpression(null, from, null, null, null, null, null, null, false, null, null, null, false, null, Shape(new SqlLiteralExpression(1)), SqlExpressionType.DerivedTable)).ParamName);
        Assert.Equal("queryShape", Assert.Throws<ArgumentNullException>(() => new SqlDerivedTableExpression(null, from, null, null, null, null, null, SelectList(new SqlLiteralExpression(1)), false, null, null, null, false, null, null!, SqlExpressionType.DerivedTable)).ParamName);
        Assert.Equal(SqlExpressionType.FromDataSource, from.NodeType);
    }

    [Fact]
    public void DerivedTable_CreateQueryShape_RefusesAManipulationTable()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => ManipulationTable(Guid.NewGuid()).CreateQueryShape(Guid.NewGuid()));

        Assert.Equal("Current Derived Table is 'DataManipulationDerivedTable' and does not have a Select Column Collection.", exception.Message);
    }

    // ---- Scalar nodes: constructor guards and Update ----

    [Fact]
    public void NewDateTime_Constructor_RefusesAPartialTimeAndAMillisecondWithoutTime()
    {
        var one = new SqlLiteralExpression(1);

        Assert.Equal("Hour, minute and second must be given together or not at all.", Assert.Throws<ArgumentException>(() => new SqlNewDateTimeExpression(one, one, one, hour: one)).Message);
        Assert.Equal("Millisecond requires hour, minute and second.", Assert.Throws<ArgumentException>(() => new SqlNewDateTimeExpression(one, one, one, millisecond: one)).Message);
    }

    [Fact]
    public void FunctionNodes_UpdateWithASequence_KeepsTheNodeWhenEqualAndRebuildsTheSameKindOtherwise()
    {
        var argument = new SqlLiteralExpression(2);
        var other = new SqlLiteralExpression(3);
        var function = new SqlFunctionExpression("ABS", argument);
        var aggregate = Factory.CreateAggregateFunctionCall(SqlAggregateFunction.Sum, [argument]);
        var math = Factory.CreateMathFunction(SqlMathFunction.Round, [typeof(decimal)], [argument], MidpointRounding.ToEven);

        Assert.False(function.IsWindowFunction);
        Assert.Same(function, function.Update(new[] { argument }.Select(x => x)));
        Assert.Same(aggregate, aggregate.Update(new[] { argument }.Select(x => x)));
        Assert.Same(math, math.Update(new[] { argument }.Select(x => x)));
        var newAggregate = Assert.IsType<SqlAggregateFunctionExpression>(aggregate.Update([other]));
        Assert.Equal(SqlAggregateFunction.Sum, newAggregate.Function);
        var newMath = Assert.IsType<SqlMathFunctionExpression>(math.Update([other]));
        Assert.Equal((SqlMathFunction.Round, MidpointRounding.ToEven), (newMath.Function, newMath.RoundingMode));
    }

    [Fact]
    public void StringFunction_UpdateWithAnotherArgumentCount_RebuildsTheNode()
    {
        var text = new SqlLiteralExpression("abc");
        var node = new SqlStringFunctionExpression(SqlStringFunction.Concat, text, [new SqlLiteralExpression("d")]);

        var rebuilt = node.Update(text, []);

        Assert.NotSame(node, rebuilt);
        Assert.Empty(Assert.IsType<SqlStringFunctionExpression>(rebuilt).Arguments);
    }

    [Fact]
    public void StringFunction_WithNoArgumentList_IsUnchangedByAVisitorThatChangesNothing()
    {
        // string.Concat(g.Select(...)) without an ordering builds the node with no argument list. The visitor hands
        // Update an empty list, which used to count as a change, so every visit built a new node.
        var node = new SqlStringFunctionExpression(SqlStringFunction.ConcatAggregate, new SqlLiteralExpression("a"), null!);

        Assert.Empty(node.Arguments);
        Assert.Same(node, new PlainSqlVisitor().Visit(node));
    }

    [Fact]
    public void Exists_UpdateWithAnotherSubQuery_RebuildsTheNode()
    {
        var node = new SqlExistsExpression(NewSelect().ToDerivedTable());
        var other = NewSelect().ToDerivedTable();

        Assert.Equal(SqlExpressionType.Exists, node.NodeType);
        Assert.Same(other, node.Update(other).SubQuery);
    }

    [Fact]
    public void DataSourceColumn_RefusesAnEmptyName_AndEqualsAnotherInstanceWithTheSameAliasAndName()
    {
        var alias = Guid.NewGuid();

        Assert.Equal("columnName", Assert.Throws<ArgumentNullException>(() => new SqlDataSourceColumnExpression(alias, " ")).ParamName);
        Assert.Equal(new SqlDataSourceColumnExpression(alias, "a"), new SqlDataSourceColumnExpression(alias, "a"));
        Assert.NotEqual(new SqlDataSourceColumnExpression(alias, "a"), new SqlDataSourceColumnExpression(alias, "b"));
    }

    [Fact]
    public void DelimitedValues_ReplacingTheValuesKeepsTheDelimiter()
    {
        var values = new SqlParameterExpression("a,b");
        var node = new SqlDelimitedValuesExpression(values, ",");
        var replacement = new SqlParameterExpression("c;d");

        var rebuilt = Assert.IsType<SqlDelimitedValuesExpression>(new ReplaceVisitor(values, replacement).Visit(node));

        Assert.Same(replacement, rebuilt.Values);
        Assert.Equal(",", rebuilt.Delimiter);
        Assert.Same(node, new PlainSqlVisitor().Visit(node));
    }

    // ---- Tables ----

    [Fact]
    public void Table_DottedColumnNames_BecomeOneNestedMemberPerValueObject()
    {
        var table = new SqlTableExpression(EmployeesTable, [
            new TableColumn("employee_id", "Id"),
            new TableColumn("address_city", "Address.City"),
            new TableColumn("address_zip", "Address.Zip"),
            new TableColumn("home_city", "Home.City")]);
        var alias = Guid.NewGuid();

        var shape = Assert.IsType<SqlMemberInitExpression>(table.CreateQueryShape(alias).ShapeExpression);

        Assert.Equal(["Id", "Address", "Home"], shape.Bindings.Select(x => x.MemberName));
        var address = Assert.IsType<SqlMemberInitExpression>(shape.Bindings[1].SqlExpression);
        Assert.Equal(["City", "Zip"], address.Bindings.Select(x => x.MemberName));
        Assert.Equal("address_zip", Assert.IsType<SqlDataSourceColumnExpression>(address.Bindings[1].SqlExpression).ColumnName);
    }

    [Fact]
    public void Table_GetByPropertyName_RefusesAnUnknownProperty()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => EmployeeTable().GetByPropertyName("Salary"));

        Assert.StartsWith("Property 'Salary' not found in table", exception.Message);
        Assert.Equal("employee_name", EmployeeTable().GetByPropertyName(nameof(Employee.Name)));
    }

    [Fact]
    public void SqlTable_KeepsDatabaseAndServer()
    {
        var table = new SqlTable("employees", "hr", "company", "server1");

        Assert.Equal(("hr", "company", "server1"), (table.Schema, table.Database, table.Server));
    }

    // ---- Visitors: custom nodes, type checks, helpers ----

    [Fact]
    public void CustomNode_IsVisitedThroughVisitCustom_AndReturnedAsIs()
    {
        var node = new CustomNode();

        Assert.Equal(SqlExpressionType.Custom, node.NodeType);
        Assert.Same(node, new PlainSqlVisitor().Visit(node));
    }

    [Fact]
    public void Visitor_ReplacingAChildWithTheWrongKind_ThrowsAndNamesBothTypes()
    {
        var derivedTable = NewSelect().ToDerivedTable();

        var exception = Assert.Throws<InvalidOperationException>(() => new ReplaceVisitor(derivedTable.FromSource, new SqlLiteralExpression(1)).Visit(derivedTable));

        Assert.Equal("Expected SqlAliasedFromSourceExpression, but got SqlLiteralExpression", exception.Message);
    }

    [Fact]
    public void ColumnUsageExtractor_RefusesMissingInputAndFindsOnlyTheGivenSources()
    {
        var wanted = Guid.NewGuid();
        var expression = new SqlBinaryExpression(new SqlDataSourceColumnExpression(wanted, "a"), new SqlDataSourceColumnExpression(Guid.NewGuid(), "b"), SqlExpressionType.Equal);

        Assert.Equal("sqlExpression", Assert.Throws<ArgumentNullException>(() => DataSourceColumnUsageExtractor.FindDataSources([wanted]).In(null!)).ParamName);
        Assert.Equal("SqlExpression is not set, please call In method to set it.", Assert.Throws<InvalidOperationException>(() => DataSourceColumnUsageExtractor.FindDataSources([wanted]).ExtractDataSourceColumnExpressions()).Message);
        Assert.Equal("sqlExpression", Assert.Throws<ArgumentNullException>(() => DataSourceColumnUsageExtractor.ExtractDataSourceColumnUsages(null!, [wanted])).ParamName);
        Assert.Equal("dataSourcesToSearch", Assert.Throws<ArgumentNullException>(() => DataSourceColumnUsageExtractor.ExtractDataSourceColumnUsages(expression, null!)).ParamName);
        var found = Assert.Single(DataSourceColumnUsageExtractor.ExtractDataSourceColumnUsages(expression, [wanted]));
        Assert.Equal("a", found.ColumnName);
    }

    [Fact]
    public void ReplacementVisitor_ReplaceWithoutIn_IsRefused_AndANullChildStaysNull()
    {
        var toFind = new SqlLiteralExpression(1);
        var join = new SqlAliasedJoinSourceExpression(SqlJoinType.Cross, EmployeeTable(), Guid.NewGuid(), null, null, false);

        Assert.Equal("The searchIn expression must be set before replacing.", Assert.Throws<InvalidOperationException>(() => SqlExpressionReplacementVisitor.Find(toFind).ReplaceWith(toFind)).Message);
        Assert.Same(join, SqlExpressionReplacementVisitor.Find(toFind).In(join).ReplaceWith(new SqlLiteralExpression(2)));
    }

    // ---- helpers ----

    private static SqlTableExpression EmployeeTable() => new(EmployeesTable, EmployeeColumns);

    private static SqlTableExpression DepartmentTable() => new(DepartmentsTable, DepartmentColumns);

    private static SqlSelectExpression NewSelect() => new(null!, EmployeeTable(), Factory);

    private static SqlExpression Column(SqlSelectExpression select, string member)
    {
        Assert.True(select.GetQueryShapeForDataSourceMapping().TryResolveMember(member, out var column));
        return column;
    }

    private static SqlSelectListExpression SelectList(SqlExpression column)
        => new([new SelectColumn(column, "Col1", scalarColumn: true)]);

    private static SqlMemberInitExpression Shape(SqlExpression column)
        => new([new SqlMemberAssignment("Col1", column)]);

    private static SqlFilterClauseExpression Where(SqlExpression predicate)
        => new([new FilterCondition(predicate, useOrOperator: false)], SqlExpressionType.WhereClause);

    private static SqlDerivedTableExpression DerivedTable(
        Guid alias, int? top = null, bool distinct = false, int? rowOffset = null, int? rowsPerPage = null, bool autoProjection = false, string? tag = null)
        => new(null, new SqlAliasedFromSourceExpression(EmployeeTable(), alias), null, null, null, null, null,
            SelectList(new SqlDataSourceColumnExpression(alias, "employee_id")),
            distinct, top, rowOffset, rowsPerPage, autoProjection, tag!, Shape(new SqlDataSourceColumnExpression(alias, "employee_id")), SqlExpressionType.DerivedTable);

    private static SqlDerivedTableExpression ManipulationTable(Guid alias)
        => new(null, new SqlAliasedFromSourceExpression(EmployeeTable(), alias), null, null, null, null, null, null,
            false, null, null, null, false, null!, Shape(new SqlDataSourceColumnExpression(alias, "employee_id")), SqlExpressionType.DataManipulationDerivedTable);

    private static IQueryable<Row> RecursiveRows(IQueryable<Employee> anchor)
        => anchor.Select(x => new Row { Id = x.Id, DepartmentId = x.DepartmentId })
            .RecursiveUnion(previous => previous.Select(r => new Row { Id = r.Id + 1, DepartmentId = r.DepartmentId }));

    private static void AssertTable(SqlExpression expression, string tableName)
        => Assert.Equal(tableName, Assert.IsType<SqlTableExpression>(expression).SqlTable.TableName);

    private static int Hash(SqlExpression expression) => SqlExpressionHashGenerator.GenerateHash(expression);

    private static void AssertSameHash(SqlDerivedTableExpression query, string first, string second)
        => Assert.Equal(Hash(Projected(query, first)), Hash(Projected(query, second)));

    private static void AssertOtherHash(SqlDerivedTableExpression query, string first, string second)
        => Assert.NotEqual(Hash(Projected(query, first)), Hash(Projected(query, second)));

    private static void AssertCorrelation(SqlAliasedJoinSourceExpression join, Guid outerAlias)
    {
        var condition = Assert.IsType<SqlBinaryExpression>(join.JoinCondition);
        Assert.Equal(SqlExpressionType.Equal, condition.NodeType);
        var sides = new[] { condition.Left, condition.Right }.Cast<SqlDataSourceColumnExpression>().ToArray();
        Assert.Contains(sides, x => x.DataSourceAlias == outerAlias && x.ColumnName == "department_id");
        Assert.Contains(sides, x => x.DataSourceAlias == join.Alias);
    }

    private static SqlExpression Projected(SqlDerivedTableExpression query, string alias)
        => Assert.Single(query.SelectColumnCollection.SelectColumns, column => column.Alias == alias).ColumnExpression;

    private static SqlDerivedTableExpression Convert(IQueryable query) => ConvertQuery(query);

    private static SqlDerivedTableExpression ConvertQuery(IQueryable query, IVariableIdentityProvider? identityProvider = null)
    {
        var normalizer = new QueryRootNormalizationPreprocessor();
        normalizer.Initialize();
        var result = LinqToSqlTestConverter.ConvertWithMappings(normalizer.Preprocess(query.Expression), [EmployeeMapping, DepartmentMapping], identityProvider);
        return Assert.IsType<SqlDerivedTableExpression>(result);
    }

    private sealed class PlainSqlVisitor : SqlExpressionVisitor
    {
    }

    private sealed class ReplaceVisitor(SqlExpression from, SqlExpression to) : SqlExpressionVisitor
    {
        public override SqlExpression Visit(SqlExpression node) => node == from ? to : base.Visit(node);
    }

    private sealed class CustomNode : SqlExpression
    {
    }

    public sealed class Row
    {
        public int Id { get; set; }
        public int DepartmentId { get; set; }
    }

    public sealed class Employee
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public int DepartmentId { get; set; }
        public DateTime HiredOn { get; set; }
    }

    public sealed class Department
    {
        public int Id { get; set; }
        public string Title { get; set; } = "";
    }
}
