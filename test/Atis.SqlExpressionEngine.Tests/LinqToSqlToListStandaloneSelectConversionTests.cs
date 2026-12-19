using System.Linq.Expressions;
using Atis.SqlExpressionEngine.Abstractions;
using Atis.SqlExpressionEngine.ExpressionExtensions;
using Atis.SqlExpressionEngine.Services;
using Atis.SqlExpressionEngine.SqlExpressions;
using Atis.SqlExpressionEngine.Visitors;

namespace Atis.SqlExpressionEngine.Tests;

/// <summary>
///     <c>ToList()</c> / <c>ToArray()</c> on a sub-query selected in a projection
///     (<see cref="SqlProjectedSubQueryExpression"/>), the standalone <c>provider.Select(() =&gt; ...)</c>
///     (<see cref="SqlStandaloneSelectExpression"/>), <c>provider.From(...)</c> and the query root
///     (<see cref="QueryRootExpression"/>).
/// </summary>
public class LinqToSqlToListStandaloneSelectConversionTests
{
    private static readonly EntityMetadata EmployeeMapping = new(
        typeof(Employee),
        new SqlTable("employees"),
        [
            new TableColumn("employee_id", nameof(Employee.Id)),
            new TableColumn("department_code", nameof(Employee.Department)),
            new TableColumn("employee_name", nameof(Employee.Name))
        ],
        new Dictionary<string, NavigationInfo>(),
        new Dictionary<string, LambdaExpression>());

    private readonly VariableIdentityProvider identityProvider = new();

    private static IQueryable<Employee> Employees()
        => new EnumerableQuery<Employee>(new QueryRootExpression(typeof(Employee)));

    private static IQueryProvider Provider => Employees().Provider;

    // ---- Query root ----

    [Fact]
    public void Convert_QueryRoot_ProducesASelectOverTheMappedTableWithEveryColumn()
    {
        var result = ConvertQuery(new QueryRootExpression(typeof(Employee)));

        AssertTable(result.FromSource.QuerySource, "employees");
        Assert.Empty(result.Joins);
        Assert.Null(result.WhereClause);
        Assert.Collection(result.SelectColumnCollection.SelectColumns,
            column => { Assert.Equal("Id", column.Alias); AssertColumn(column.ColumnExpression, result.FromSource.Alias, "employee_id"); },
            column => { Assert.Equal("Department", column.Alias); AssertColumn(column.ColumnExpression, result.FromSource.Alias, "department_code"); },
            column => { Assert.Equal("Name", column.Alias); AssertColumn(column.ColumnExpression, result.FromSource.Alias, "employee_name"); });
    }

    [Fact]
    public void Convert_FilteredQueryRoot_BecomesTheSameTableAsAPlainOne()
    {
        var plain = ConvertQuery(new QueryRootExpression(typeof(Employee)));
        var filtered = ConvertQuery(new QueryRootExpression(typeof(Employee), isFiltered: true));

        AssertTable(filtered.FromSource.QuerySource, "employees");
        Assert.Equal(
            plain.SelectColumnCollection.SelectColumns.Select(x => x.Alias),
            filtered.SelectColumnCollection.SelectColumns.Select(x => x.Alias));
    }

    [Fact]
    public void Convert_QueryRootWithoutAMapping_IsRejectedNamingTheType()
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => LinqToSqlTestConverter.Convert(new QueryRootExpression(typeof(string))));

        Assert.Contains("No test entity mapping", exception.Message);
        Assert.Contains(nameof(String), exception.Message);
    }

    [Fact]
    public void Convert_TwoQueryRoots_GetTheirOwnDataSourceAliases()
    {
        var first = ConvertQuery(new QueryRootExpression(typeof(Employee)));
        var second = ConvertQuery(new QueryRootExpression(typeof(Employee)));

        Assert.NotEqual(first.FromSource.Alias, second.FromSource.Alias);
    }

    [Fact]
    public void QueryRootExpression_ConstructedWithANullType_IsRejected()
    {
        Assert.Throws<ArgumentNullException>(() => new QueryRootExpression(null!));
    }

    [Fact]
    public void QueryRootExpression_ExposesItselfAsAQueryOfTheEntityAndIsNotReducible()
    {
        var root = new QueryRootExpression(typeof(Employee));

        Assert.Equal(typeof(IQueryable<Employee>), root.Type);
        Assert.Equal(typeof(Employee), root.EntityType);
        Assert.Equal(ExpressionType.Extension, root.NodeType);
        Assert.False(root.CanReduce);
        Assert.False(root.IsFiltered);
    }

    [Fact]
    public void QueryRootExpression_AsFiltered_MarksAFreshRootAndKeepsAFilteredOne()
    {
        var root = new QueryRootExpression(typeof(Employee));

        var filtered = root.AsFiltered();

        Assert.NotSame(root, filtered);
        Assert.True(filtered.IsFiltered);
        Assert.False(root.IsFiltered);
        Assert.Equal(typeof(Employee), filtered.EntityType);
        Assert.Same(filtered, filtered.AsFiltered());
    }

    [Fact]
    public void QueryRootExpression_WalkedByAnExpressionVisitor_IsReturnedUnchanged()
    {
        var root = new QueryRootExpression(typeof(Employee));

        Assert.Same(root, new PlainExpressionVisitor().Visit(root));
    }

    // ---- From ----

    [Fact]
    public void Convert_FromWithASingleQuery_ProducesASelectOverThatQuery()
    {
        var query = Provider.From(() => Employees());

        var result = Convert(query);

        AssertTable(result.FromSource.QuerySource, "employees");
        Assert.Equal(["Id", "Department", "Name"], result.SelectColumnCollection.SelectColumns.Select(x => x.Alias));
    }

    [Fact]
    public void Convert_FromWithAFilteredQuery_KeepsTheFilter()
    {
        var query = Provider.From(() => Employees().Where(employee => employee.Id > 5));

        var result = Convert(query);

        AssertTable(result.FromSource.QuerySource, "employees");
        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        AssertColumn(predicate.Left, result.FromSource.Alias, "employee_id");
        Assert.Equal(5, Assert.IsType<SqlLiteralExpression>(predicate.Right).LiteralValue);
    }

    [Fact]
    public void Convert_FromWithAnAnonymousTypeOfQueries_IsRejectedBecauseAQueryableCannotBeComposedIntoAShape()
    {
        var query = Provider.From(() => new { Left = Employees(), Right = Employees() });

        var exception = Assert.Throws<InvalidOperationException>(() => Convert(query));

        Assert.Contains("Cannot compose query shape for 'SqlQueryableExpression'", exception.Message);
    }

    [Fact]
    public void Convert_FromWithAScalarBody_IsRejectedBecauseItIsNotAQueryShapeOrSource()
    {
        var tested = Expression.Call(
            typeof(QueryExtensions), nameof(QueryExtensions.From), [typeof(int)],
            Expression.Constant(Provider), Expression.Lambda<Func<int>>(Expression.Constant(1)));

        var exception = Assert.Throws<InvalidOperationException>(
            () => LinqToSqlTestConverter.Convert(tested, EmployeeMapping));

        Assert.Contains("is not a SqlQueryShapeExpression or SqlQuerySourceExpression", exception.Message);
    }

    // ---- Standalone select ----

    [Fact]
    public void Convert_StandaloneSelectOfAnAnonymousType_ProducesOneColumnPerMemberReadFromTheStandaloneSource()
    {
        var number = 7;
        var tested = Provider.Select(() => new { Zeta = number, Alpha = "abc", Fixed = 3 });

        var result = Convert(tested);

        var standalone = Assert.IsType<SqlStandaloneSelectExpression>(result.FromSource.QuerySource);
        Assert.Collection(result.SelectColumnCollection.SelectColumns,
            column => { Assert.Equal("Zeta", column.Alias); AssertColumn(column.ColumnExpression, result.FromSource.Alias, "Zeta"); },
            column => { Assert.Equal("Alpha", column.Alias); AssertColumn(column.ColumnExpression, result.FromSource.Alias, "Alpha"); },
            column => { Assert.Equal("Fixed", column.Alias); AssertColumn(column.ColumnExpression, result.FromSource.Alias, "Fixed"); });
        Assert.Equal(["Zeta", "Alpha", "Fixed"], standalone.SelectList.Select(x => x.Alias));
        Assert.Empty(result.Joins);
    }

    [Fact]
    public void Convert_StandaloneSelect_KeepsOperandsAsParametersWithTheirVariableIdentity()
    {
        var number = 7;
        var text = "abc";
        var tested = Provider.Select(() => new { Zeta = number, Alpha = text, Fixed = 3 });

        var result = Convert(tested, identityProvider);

        var standalone = Assert.IsType<SqlStandaloneSelectExpression>(result.FromSource.QuerySource);
        var zeta = Assert.IsType<SqlParameterExpression>(standalone.SelectList[0].ColumnExpression);
        Assert.Equal(7, zeta.Value);
        Assert.Equal(identityProvider.GetIdentity(FindMember(tested.Expression, nameof(number))), zeta.Identity);
        var alpha = Assert.IsType<SqlParameterExpression>(standalone.SelectList[1].ColumnExpression);
        Assert.Equal("abc", alpha.Value);
        Assert.Equal(identityProvider.GetIdentity(FindMember(tested.Expression, nameof(text))), alpha.Identity);
        Assert.NotEqual(zeta.Identity, alpha.Identity);
        Assert.Equal(3, Assert.IsType<SqlLiteralExpression>(standalone.SelectList[2].ColumnExpression).LiteralValue);
    }

    [Fact]
    public void Convert_StandaloneSelectOfAScalar_ProducesASingleScalarColumnNamedCol1()
    {
        var result = Convert(Provider.Select(() => 5));

        var column = Assert.Single(result.SelectColumnCollection.SelectColumns);
        Assert.Equal("Col1", column.Alias);
        Assert.True(result.SelectColumnCollection.IsScalar);
        AssertColumn(column.ColumnExpression, result.FromSource.Alias, "Col1");
        var standalone = Assert.IsType<SqlStandaloneSelectExpression>(result.FromSource.QuerySource);
        var inner = Assert.Single(standalone.SelectList);
        Assert.True(inner.ScalarColumn);
        Assert.Equal(5, Assert.IsType<SqlLiteralExpression>(inner.ColumnExpression).LiteralValue);
    }

    [Fact]
    public void Convert_StandaloneSelectOfANestedAnonymousType_FlattensToLeafNames()
    {
        var number = 2;
        var tested = Provider.Select(() => new { Outer = 1, Inner = new { Deep = number, Flag = true } });

        var result = Convert(tested);

        var standalone = Assert.IsType<SqlStandaloneSelectExpression>(result.FromSource.QuerySource);
        Assert.Equal(["Outer", "Deep", "Flag"], standalone.SelectList.Select(x => x.Alias));
        Assert.Equal(["Outer", "Deep", "Flag"], result.SelectColumnCollection.SelectColumns.Select(x => x.Alias));
        var shape = Assert.IsType<SqlMemberInitExpression>(standalone.QueryShape);
        Assert.IsType<SqlMemberInitExpression>(shape.Bindings[1].SqlExpression);
    }

    [Fact]
    public void Convert_StandaloneSelectOfMemberInit_ProjectsTheInitializedMembers()
    {
        var tested = Provider.Select(() => new Dto { Id = 1, Name = "x" });

        var result = Convert(tested);

        Assert.Equal(["Id", "Name"], result.SelectColumnCollection.SelectColumns.Select(x => x.Alias));
    }

    [Fact]
    public void Convert_StandaloneSelectInsideASubQuery_CanBeFilteredAndProjectedLikeAnyQuery()
    {
        var tested = Provider.Select(() => new { A = 1, B = 2 }).Where(row => row.A == 1).Select(row => row.B);

        var result = Convert(tested);

        Assert.IsType<SqlStandaloneSelectExpression>(result.FromSource.QuerySource);
        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        AssertColumn(predicate.Left, result.FromSource.Alias, "A");
        AssertColumn(Assert.Single(result.SelectColumnCollection.SelectColumns).ColumnExpression, result.FromSource.Alias, "B");
    }

    [Fact]
    public void Convert_StandaloneSelectOfOnlyAQueryMember_FailsWithABareNullBindingsErrorBecauseNoColumnIsLeft()
    {
        var tested = Provider.Select(() => new { Items = Employees() });

        // The query member is not a column, so the shape ends up with no members at all. The error comes from
        // the shape node's constructor and does not say which member or why (a clearer message would help).
        var exception = Assert.Throws<ArgumentNullException>(() => Convert(tested));

        Assert.Equal("bindings", exception.ParamName);
    }

    // ---- SqlStandaloneSelectExpression ----

    [Fact]
    public void SqlStandaloneSelect_NullProjection_IsRejected()
    {
        Assert.Throws<ArgumentNullException>(() => new SqlStandaloneSelectExpression(null!));
    }

    [Fact]
    public void SqlStandaloneSelect_OfAScalar_HasOneScalarColumnNamedCol1()
    {
        var node = new SqlStandaloneSelectExpression(new SqlLiteralExpression(1));

        Assert.Equal(SqlExpressionType.StandaloneSelect, node.NodeType);
        var column = Assert.Single(node.SelectList);
        Assert.Equal("Col1", column.Alias);
        Assert.True(column.ScalarColumn);
    }

    [Fact]
    public void SqlStandaloneSelect_SelectListIncludesNonProjectableBindingsToo()
    {
        var shape = new SqlMemberInitExpression([Assignment("A", 1)]);
        shape.AddMemberAssignment("Hidden", new SqlLiteralExpression(2), projectable: false);

        var node = new SqlStandaloneSelectExpression(shape);

        Assert.Equal(["A", "Hidden"], node.SelectList.Select(x => x.Alias));
    }

    [Fact]
    public void SqlStandaloneSelect_LeafNamesThatRepeatInNestedShapes_GetNumberedAliases()
    {
        var shape = new SqlMemberInitExpression(
        [
            Assignment("Name", 1),
            new SqlMemberAssignment("Inner", new SqlMemberInitExpression([Assignment("Name", 2)]))
        ]);

        var node = new SqlStandaloneSelectExpression(shape);

        Assert.Equal(["Name", "Name_1"], node.SelectList.Select(x => x.Alias));
    }

    [Fact]
    public void SqlStandaloneSelect_CreateQueryShapeForAScalar_PointsAtTheScalarColumnOfTheNewAlias()
    {
        var node = new SqlStandaloneSelectExpression(new SqlLiteralExpression(1));
        var alias = Guid.NewGuid();

        var shape = node.CreateQueryShape(alias);

        Assert.True(shape.IsScalar);
        Assert.Equal(alias, shape.DataSourceAlias);
        AssertColumn(shape.GetScalarExpression(), alias, "Col1");
    }

    [Fact]
    public void SqlStandaloneSelect_CreateQueryShapeForAMemberInit_ReadsEachMemberFromTheNewAliasKeepingNamesAndOrder()
    {
        var node = new SqlStandaloneSelectExpression(new SqlMemberInitExpression([Assignment("B", 1), Assignment("A", 2)]));
        var alias = Guid.NewGuid();

        var shape = node.CreateQueryShape(alias);

        var memberInit = Assert.IsType<SqlMemberInitExpression>(shape.ShapeExpression);
        Assert.Equal(["B", "A"], memberInit.Bindings.Select(x => x.MemberName));
        AssertColumn(memberInit.Bindings[0].SqlExpression, alias, "B");
        AssertColumn(memberInit.Bindings[1].SqlExpression, alias, "A");
    }

    [Fact]
    public void SqlStandaloneSelect_CreateQueryShapeForAShapeThatIsNotAMemberInit_IsRejectedNamingTheType()
    {
        var wrapped = new SqlDataSourceQueryShapeExpression(
            new SqlMemberInitExpression([Assignment("A", 1)]), Guid.NewGuid());
        var node = new SqlStandaloneSelectExpression(wrapped);

        var exception = Assert.Throws<InvalidOperationException>(() => node.CreateQueryShape(Guid.NewGuid()));

        Assert.Contains(nameof(SqlDataSourceQueryShapeExpression), exception.Message);
        Assert.Contains("is not supported", exception.Message);
    }

    [Fact]
    public void SqlStandaloneSelect_ToString_WritesTheColumnsWithTheirAliases()
    {
        var shape = new SqlMemberInitExpression([Assignment("A", 1), Assignment("B", 2)]);

        Assert.Equal("(select 1 as A, 2 as B)", new SqlStandaloneSelectExpression(shape).ToString());
        Assert.Equal("(select 5 as Col1)", new SqlStandaloneSelectExpression(new SqlLiteralExpression(5)).ToString());
    }

    [Fact]
    public void SqlStandaloneSelect_UpdateWithTheSameShape_ReturnsTheSameInstance()
    {
        var node = new SqlStandaloneSelectExpression(new SqlMemberInitExpression([Assignment("A", 1)]));

        Assert.Same(node, node.Update(node.QueryShape));
    }

    [Fact]
    public void SqlStandaloneSelect_UpdateWithADifferentShape_ReturnsANewNodeAndLeavesTheOldOneAlone()
    {
        var node = new SqlStandaloneSelectExpression(new SqlMemberInitExpression([Assignment("A", 1)]));

        var updated = Assert.IsType<SqlStandaloneSelectExpression>(
            node.Update(new SqlMemberInitExpression([Assignment("B", 2)])));

        Assert.NotSame(node, updated);
        Assert.Equal(["B"], updated.SelectList.Select(x => x.Alias));
        Assert.Equal(["A"], node.SelectList.Select(x => x.Alias));
    }

    [Fact]
    public void SqlStandaloneSelect_UpdateWithNull_IsRejected()
    {
        var node = new SqlStandaloneSelectExpression(new SqlLiteralExpression(1));

        Assert.Throws<ArgumentNullException>(() => node.Update(null!));
    }

    [Fact]
    public void Visit_UnchangedStandaloneSelect_ReturnsTheSameInstance()
    {
        var node = new SqlStandaloneSelectExpression(new SqlMemberInitExpression([Assignment("A", 1)]));

        Assert.Same(node, new PlainSqlVisitor().Visit(node));
    }

    [Fact]
    public void Visit_ChangedBindingInAStandaloneSelect_RebuildsTheNodeAndItsSelectList()
    {
        var node = new SqlStandaloneSelectExpression(new SqlMemberInitExpression([Assignment("A", 1), Assignment("B", 2)]));
        var replacement = new SqlParameterExpression(9);

        var result = Assert.IsType<SqlStandaloneSelectExpression>(new LiteralVisitor(replacement).Visit(node));

        Assert.NotSame(node, result);
        Assert.Equal(["A", "B"], result.SelectList.Select(x => x.Alias));
        Assert.All(result.SelectList, column => Assert.Same(replacement, column.ColumnExpression));
        Assert.Equal(1, Assert.IsType<SqlLiteralExpression>(node.SelectList[0].ColumnExpression).LiteralValue);
    }

    [Fact]
    public void Visit_ScalarStandaloneSelect_IsRewrittenThroughItsScalar()
    {
        var node = new SqlStandaloneSelectExpression(new SqlLiteralExpression(1));
        var replacement = new SqlParameterExpression(4);

        var result = Assert.IsType<SqlStandaloneSelectExpression>(new LiteralVisitor(replacement).Visit(node));

        Assert.Same(replacement, Assert.Single(result.SelectList).ColumnExpression);
    }

    // ---- ToList / ToArray ----

    [Fact]
    public void Convert_ToListInAProjection_SelectsTheSubQueryAsAProjectedSubQueryMarkerUnderTheMemberAlias()
    {
        var query = Employees().Select(employee => new
        {
            employee.Id,
            Colleagues = Employees().Where(other => other.Department == employee.Department).ToList()
        });

        var result = Convert(query);

        AssertTable(result.FromSource.QuerySource, "employees");
        Assert.Equal(["Id", "Colleagues"], result.SelectColumnCollection.SelectColumns.Select(x => x.Alias));
        AssertColumn(result.SelectColumnCollection.SelectColumns[0].ColumnExpression, result.FromSource.Alias, "employee_id");
        var marker = Assert.IsType<SqlProjectedSubQueryExpression>(result.SelectColumnCollection.SelectColumns[1].ColumnExpression);
        Assert.Equal(SqlExpressionType.ProjectedSubQuery, marker.NodeType);
        AssertTable(marker.Query.FromSource.QuerySource, "employees");
        Assert.Equal(["Id", "Department", "Name"], marker.Query.SelectColumnCollection.SelectColumns.Select(x => x.Alias));
    }

    [Fact]
    public void Convert_ToArrayInAProjection_ProducesTheSameMarkerAsToList()
    {
        var query = Employees().Select(employee => new
        {
            employee.Id,
            Colleagues = Employees().Where(other => other.Department == employee.Department).ToArray()
        });

        var result = Convert(query);

        Assert.IsType<SqlProjectedSubQueryExpression>(result.SelectColumnCollection.SelectColumns[1].ColumnExpression);
    }

    [Fact]
    public void Convert_ToListInAProjection_KeepsTheOuterRowVariableAsTheOuterDataSource()
    {
        var query = Employees().Select(employee => new
        {
            Colleagues = Employees().Where(other => other.Department == employee.Department).ToList()
        });

        var result = Convert(query);

        var marker = Assert.IsType<SqlProjectedSubQueryExpression>(Assert.Single(result.SelectColumnCollection.SelectColumns).ColumnExpression);
        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(marker.Query.WhereClause.FilterConditions).Predicate);
        // Left side is the inner row, right side is the OUTER row: a correlated condition, not a self-comparison.
        AssertColumn(predicate.Left, marker.Query.FromSource.Alias, "department_code");
        AssertColumn(predicate.Right, result.FromSource.Alias, "department_code");
        Assert.NotEqual(marker.Query.FromSource.Alias, result.FromSource.Alias);
    }

    [Fact]
    public void Convert_ToListInAProjection_KeepsCapturedVariablesAsParametersWithTheirIdentity()
    {
        var minimum = 10;
        var tested = Employees().Select(employee => new
        {
            employee.Id,
            Rows = Employees().Where(other => other.Id > minimum).ToList()
        });

        var result = Convert(tested, identityProvider);

        var marker = Assert.IsType<SqlProjectedSubQueryExpression>(result.SelectColumnCollection.SelectColumns[1].ColumnExpression);
        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(marker.Query.WhereClause.FilterConditions).Predicate);
        var parameter = Assert.IsType<SqlParameterExpression>(predicate.Right);
        Assert.Equal(10, parameter.Value);
        Assert.Equal(identityProvider.GetIdentity(FindMember(tested.Expression, nameof(minimum))), parameter.Identity);
    }

    [Fact]
    public void Convert_ToListInAMemberInit_ProducesTheMarkerToo()
    {
        var query = Employees().Select(employee => new Holder
        {
            Id = employee.Id,
            Rows = Employees().Where(other => other.Id > 1).ToList()
        });

        var result = Convert(query);

        Assert.Equal(["Id", "Rows"], result.SelectColumnCollection.SelectColumns.Select(x => x.Alias));
        Assert.IsType<SqlProjectedSubQueryExpression>(result.SelectColumnCollection.SelectColumns[1].ColumnExpression);
    }

    [Fact]
    public void Convert_TwoToListMembers_KeepDeclarationOrderAndEachGetsItsOwnQuery()
    {
        var query = Employees().Select(employee => new
        {
            Second = Employees().Where(other => other.Id > 2).ToList(),
            employee.Id,
            First = Employees().Where(other => other.Id > 1).ToArray()
        });

        var result = Convert(query);

        Assert.Equal(["Second", "Id", "First"], result.SelectColumnCollection.SelectColumns.Select(x => x.Alias));
        var second = Assert.IsType<SqlProjectedSubQueryExpression>(result.SelectColumnCollection.SelectColumns[0].ColumnExpression);
        var first = Assert.IsType<SqlProjectedSubQueryExpression>(result.SelectColumnCollection.SelectColumns[2].ColumnExpression);
        Assert.NotSame(second.Query, first.Query);
        Assert.Equal(2, Assert.IsType<SqlLiteralExpression>(
            Assert.IsType<SqlBinaryExpression>(Assert.Single(second.Query.WhereClause.FilterConditions).Predicate).Right).LiteralValue);
        Assert.Equal(1, Assert.IsType<SqlLiteralExpression>(
            Assert.IsType<SqlBinaryExpression>(Assert.Single(first.Query.WhereClause.FilterConditions).Predicate).Right).LiteralValue);
    }

    [Fact]
    public void Convert_ToListAtTheTopOfAQuery_DropsTheMarkerAndReturnsThePlainQuery()
    {
        var result = Assert.IsAssignableFrom<SqlDerivedTableExpression>(Convert(Expression.Call(
            typeof(Enumerable), nameof(Enumerable.ToList), [typeof(Employee)],
            Employees().Where(employee => employee.Id > 1).Expression)));

        Assert.IsNotType<SqlProjectedSubQueryExpression>(result);
        var select = result;
        AssertTable(select.FromSource.QuerySource, "employees");
        Assert.Single(select.WhereClause.FilterConditions);
    }

    [Fact]
    public void Convert_ChildQueryWithoutToList_StaysAPlainQueryableNotAMarker()
    {
        var query = Employees().Select(employee => new
        {
            employee.Id,
            Rows = Employees().Where(other => other.Id > 1)
        });

        var result = Convert(query);

        var queryable = Assert.IsType<SqlQueryableExpression>(result.SelectColumnCollection.SelectColumns[1].ColumnExpression);
        Assert.IsNotType<SqlProjectedSubQueryExpression>(queryable);
    }

    [Fact]
    public void Convert_ToListOnAChildCollectionInsideAnotherChildCollection_IsRejectedNamingTheInnerAlias()
    {
        var query = Employees().Select(employee => new
        {
            employee.Id,
            Outer = Employees().Select(other => new
            {
                other.Id,
                Inner = Employees().Where(third => third.Id > 1).ToList()
            }).ToList()
        });

        var exception = Assert.Throws<NotSupportedException>(() => Convert(query));

        Assert.Contains("'Inner'", exception.Message);
        Assert.Contains("inside another child collection", exception.Message);
        Assert.Contains("Only one level of child collections is supported", exception.Message);
    }

    [Fact]
    public void Convert_ToListOnACapturedList_IsRejectedBecauseItIsNotAQuery()
    {
        var ids = new List<int> { 1, 2 };
        var query = Employees().Select(employee => new { employee.Id, Copy = ids.ToList() });

        var exception = Assert.Throws<InvalidCastException>(() => Convert(query));

        Assert.Contains(nameof(SqlDerivedTableExpression), exception.Message);
    }

    [Fact]
    public void Convert_EnumerableMemberThatIsNotAQuery_IsRejectedNamingTheMemberAndTheNodeType()
    {
        var ids = new List<int> { 1, 2 };
        var query = Employees().Select(employee => new { employee.Id, Ids = ids });

        var exception = Assert.Throws<InvalidOperationException>(() => Convert(query));

        Assert.Contains("'Ids'", exception.Message);
        Assert.Contains(nameof(SqlDerivedTableExpression), exception.Message);
    }

    // ---- ToList guard in the select query ----

    [Fact]
    public void Convert_WhereAfterAToListSelect_IsRejectedWithAHintToMoveTheSelectToTheEnd()
    {
        var query = Employees()
            .Select(employee => new { employee.Id, Rows = Employees().Where(other => other.Id > 1).ToList() })
            .Where(row => row.Id > 3);

        var exception = Assert.Throws<NotSupportedException>(() => Convert(query));

        Assert.Contains("'Rows'", exception.Message);
        Assert.Contains("must be selected in the last Select", exception.Message);
        Assert.Contains("Only OrderBy, Skip, Take and Paging may follow it", exception.Message);
    }

    [Fact]
    public void Convert_DistinctAfterAToListSelect_IsRejectedNamingDistinct()
    {
        var query = Employees()
            .Select(employee => new { employee.Id, Rows = Employees().Where(other => other.Id > 1).ToList() })
            .Distinct();

        var exception = Assert.Throws<NotSupportedException>(() => Convert(query));

        Assert.Contains("It is followed by 'Distinct'", exception.Message);
    }

    [Fact]
    public void Convert_OrderByAndTakeAfterAToListSelect_AreAllowedAndKeepTheMarker()
    {
        var query = Employees()
            .Select(employee => new { employee.Id, Rows = Employees().Where(other => other.Id > 1).ToList() })
            .OrderBy(row => row.Id)
            .Take(5);

        var result = Convert(query);

        Assert.Equal(5, result.Top);
        Assert.Single(result.OrderByClause.OrderByColumns);
        Assert.IsType<SqlProjectedSubQueryExpression>(result.SelectColumnCollection.SelectColumns[1].ColumnExpression);
    }

    // ---- SqlProjectedSubQueryExpression ----

    [Fact]
    public void SqlProjectedSubQuery_NullQuery_IsRejected()
    {
        Assert.Throws<ArgumentNullException>(() => new SqlProjectedSubQueryExpression(null!));
    }

    [Fact]
    public void SqlProjectedSubQuery_IsAQueryableThatReportsItsOwnNodeType()
    {
        var node = new SqlProjectedSubQueryExpression(SubQuery());

        Assert.IsAssignableFrom<SqlQueryableExpression>(node);
        Assert.Equal(SqlExpressionType.ProjectedSubQuery, node.NodeType);
        Assert.Equal(SqlExpressionType.Queryable, new SqlQueryableExpression(SubQuery()).NodeType);
    }

    [Fact]
    public void SqlProjectedSubQuery_UpdateWithTheSameQuery_ReturnsTheSameInstance()
    {
        var node = new SqlProjectedSubQueryExpression(SubQuery());

        Assert.Same(node, node.Update(node.Query));
    }

    [Fact]
    public void SqlProjectedSubQuery_UpdateWithADifferentQuery_ReturnsANewMarkerNotAPlainQueryable()
    {
        var node = new SqlProjectedSubQueryExpression(SubQuery());
        var other = SubQuery();

        var updated = node.Update(other);

        Assert.NotSame(node, updated);
        Assert.IsType<SqlProjectedSubQueryExpression>(updated);
        Assert.Same(other, updated.Query);
    }

    [Fact]
    public void SqlQueryable_UpdateWithADifferentQuery_ReturnsAPlainQueryable()
    {
        var node = new SqlQueryableExpression(SubQuery());

        var updated = node.Update(SubQuery());

        Assert.IsType<SqlQueryableExpression>(updated);
    }

    [Fact]
    public void Visit_UnchangedProjectedSubQuery_ReturnsTheSameInstance()
    {
        var node = new SqlProjectedSubQueryExpression(SubQuery());

        Assert.Same(node, new PlainSqlVisitor().Visit(node));
    }

    [Fact]
    public void Visit_ChangedQueryInsideAProjectedSubQuery_RebuildsAsAProjectedSubQuery()
    {
        var node = new SqlProjectedSubQueryExpression(SubQuery());
        var replacement = new SqlParameterExpression(77);

        var result = new LiteralVisitor(replacement).Visit(node);

        var rebuilt = Assert.IsType<SqlProjectedSubQueryExpression>(result);
        Assert.NotSame(node, rebuilt);
        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(rebuilt.Query.WhereClause.FilterConditions).Predicate);
        Assert.Same(replacement, predicate.Right);
        var original = Assert.IsType<SqlBinaryExpression>(Assert.Single(node.Query.WhereClause.FilterConditions).Predicate);
        Assert.Equal(1, Assert.IsType<SqlLiteralExpression>(original.Right).LiteralValue);
    }

    [Fact]
    public void Visit_ProjectedSubQueryInsideAShape_KeepsTheMarkerAfterTheShapeIsRewritten()
    {
        var marker = new SqlProjectedSubQueryExpression(SubQuery());
        var shape = new SqlMemberInitExpression([new SqlMemberAssignment("Rows", marker), Assignment("A", 1)]);
        var replacement = new SqlParameterExpression(5);

        var result = Assert.IsType<SqlMemberInitExpression>(new LiteralVisitor(replacement).Visit(shape));

        Assert.IsType<SqlProjectedSubQueryExpression>(result.Bindings[0].SqlExpression);
        Assert.Same(replacement, result.Bindings[1].SqlExpression);
    }

    // ---- helpers ----

    private static SqlMemberAssignment Assignment(string name, int value)
        => new(name, new SqlLiteralExpression(value));

    private static SqlDerivedTableExpression SubQuery()
        => Convert(Employees().Where(employee => employee.Id == 1));

    private static Expression FindMember(Expression root, string name)
    {
        var finder = new MemberFinder(name);
        finder.Visit(root);
        return finder.Found ?? throw new InvalidOperationException($"Member '{name}' not found.");
    }

    private static SqlDerivedTableExpression Convert(IQueryable query, IVariableIdentityProvider? provider = null)
        => ConvertQuery(query.Expression, provider);

    private static SqlDerivedTableExpression ConvertQuery(Expression expression, IVariableIdentityProvider? provider = null)
        => Assert.IsType<SqlDerivedTableExpression>(Convert(expression, provider));

    private static SqlExpression Convert(Expression expression, IVariableIdentityProvider? provider = null)
        => LinqToSqlTestConverter.Convert(new RootRewriter().Visit(expression), EmployeeMapping, provider);

    private static void AssertColumn(SqlExpression expression, Guid sourceAlias, string columnName)
    {
        var column = Assert.IsType<SqlDataSourceColumnExpression>(expression);
        Assert.Equal(sourceAlias, column.DataSourceAlias);
        Assert.Equal(columnName, column.ColumnName);
    }

    private static void AssertTable(SqlExpression expression, string tableName)
        => Assert.Equal(tableName, Assert.IsType<SqlTableExpression>(expression).SqlTable.TableName);

    /// <summary>
    ///     A lambda body written as <c>Employees()</c> is a method call, not a query root. The converter has no
    ///     preprocessor in this test, so every such call is replaced by the root it stands for.
    /// </summary>
    private sealed class RootRewriter : ExpressionVisitor
    {
        protected override Expression VisitMethodCall(MethodCallExpression node)
            => node.Method.Name == nameof(Employees) && node.Method.DeclaringType == typeof(LinqToSqlToListStandaloneSelectConversionTests)
                ? new QueryRootExpression(typeof(Employee))
                : base.VisitMethodCall(node);
    }

    private sealed class MemberFinder(string name) : ExpressionVisitor
    {
        public Expression? Found { get; private set; }

        protected override Expression VisitMember(MemberExpression node)
        {
            if (node.Member.Name == name && node.Expression is ConstantExpression)
                Found ??= node;
            return base.VisitMember(node);
        }
    }

    private sealed class PlainExpressionVisitor : ExpressionVisitor
    {
    }

    private sealed class PlainSqlVisitor : SqlExpressionVisitor
    {
    }

    private sealed class LiteralVisitor(SqlExpression replacement) : SqlExpressionVisitor
    {
        protected override SqlExpression VisitSqlLiteral(SqlLiteralExpression node) => replacement;
    }

    private sealed record Employee(int Id, string Department, string Name);

    private sealed class Holder
    {
        public int Id { get; set; }
        public List<Employee> Rows { get; set; } = [];
    }

    private sealed class Dto
    {
        public int Id { get; set; }
        public string? Name { get; set; }
    }
}
