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
///     <c>Union</c> / <c>UnionAll</c> (<see cref="UnionQueryMethodExpressionConverter"/>) and
///     <c>RecursiveUnion</c> (<see cref="RecursiveUnionQueryMethodExpressionConverter"/>), and the nodes they
///     create: <see cref="SqlUnionQueryExpression"/>, <see cref="SqlCteReferenceExpression"/> and
///     <see cref="SqlAliasedCteSourceExpression"/>.
/// </summary>
public class LinqToSqlRecursiveUnionConversionTests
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

    // One row per id, so a test can tell the branches apart by the literal in the WHERE clause.
    // The id is a constant in the expression (not a captured variable), so it converts to a literal.
    private static IQueryable<Row> Branch(int id)
    {
        var employee = Expression.Parameter(typeof(Employee), "employee");
        var filter = Expression.Lambda<Func<Employee, bool>>(
            Expression.Equal(Expression.Property(employee, nameof(Employee.Id)), Expression.Constant(id)), employee);
        return Employees().Where(filter).Select(e => new Row { Id = e.Id, Team = e.Department });
    }

    // ---- Union / UnionAll: what is produced ----

    [Fact]
    public void Convert_UnionAll_ProducesAUnionOfTwoBranchesAllMarkedUnionAll()
    {
        var result = ConvertUnion(Branch(1).UnionAll(Branch(2)));

        Assert.Equal(SqlExpressionType.Union, result.NodeType);
        Assert.Equal([SqlUnionType.UnionAll, SqlUnionType.UnionAll], result.Unions.Select(x => x.UnionType));
        Assert.Equal([1, 2], result.Unions.Select(x => BranchId(x.DerivedTable)));
    }

    [Fact]
    public void Convert_Union_ProducesAUnionOfTwoBranchesAllMarkedUnion()
    {
        var result = ConvertUnion(Branch(1).Union(Branch(2)));

        Assert.Equal([SqlUnionType.Union, SqlUnionType.Union], result.Unions.Select(x => x.UnionType));
        Assert.Equal([1, 2], result.Unions.Select(x => BranchId(x.DerivedTable)));
    }

    [Fact]
    public void Convert_EnumerableUnion_IsConvertedLikeQueryableUnion()
    {
        var call = Expression.Call(
            typeof(Enumerable), nameof(Enumerable.Union), [typeof(Row)],
            Branch(1).Expression, Branch(2).Expression);

        var result = Assert.IsType<SqlUnionQueryExpression>(Convert(call));

        Assert.Equal([SqlUnionType.Union, SqlUnionType.Union], result.Unions.Select(x => x.UnionType));
    }

    [Fact]
    public void Convert_EachBranch_IsItsOwnSelectOverItsOwnDataSource()
    {
        var result = ConvertUnion(Branch(1).UnionAll(Branch(2)));

        var first = result.Unions[0].DerivedTable;
        var second = result.Unions[1].DerivedTable;
        AssertTable(first.FromSource.QuerySource, "employees");
        AssertTable(second.FromSource.QuerySource, "employees");
        Assert.NotEqual(first.FromSource.Alias, second.FromSource.Alias);
        // each branch reads its columns from its own alias, never from the other branch's
        AssertColumn(first.SelectColumnCollection.SelectColumns[0].ColumnExpression, first.FromSource.Alias, "employee_id");
        AssertColumn(second.SelectColumnCollection.SelectColumns[0].ColumnExpression, second.FromSource.Alias, "employee_id");
    }

    [Fact]
    public void Convert_UnionOfWholeEntities_KeepsEveryColumnOfEachBranch()
    {
        var result = ConvertUnion(Employees().Union(Employees()));

        Assert.All(result.Unions, item => Assert.Equal(["Id", "Department", "Name"], Aliases(item.DerivedTable)));
        Assert.All(result.Unions, item => AssertTable(item.DerivedTable.FromSource.QuerySource, "employees"));
    }

    // ---- Union / UnionAll: chains ----

    [Fact]
    public void Convert_UnionThenUnionAll_FlattensIntoOneListAndRetypesTheFirstItemWithTheOuterCall()
    {
        var result = ConvertUnion(Branch(1).Union(Branch(2)).UnionAll(Branch(3)));

        Assert.Equal([1, 2, 3], result.Unions.Select(x => BranchId(x.DerivedTable)));
        // The first item's own type is never used by SQL, but the converter overwrites it with the outer call's.
        Assert.Equal([SqlUnionType.UnionAll, SqlUnionType.Union, SqlUnionType.UnionAll], result.Unions.Select(x => x.UnionType));
    }

    [Fact]
    public void Convert_UnionAllWhoseSecondArgumentIsAUnion_RetypesOnlyTheFirstItemOfThatArgument()
    {
        var result = ConvertUnion(Branch(1).UnionAll(Branch(2).Union(Branch(3))));

        Assert.Equal([1, 2, 3], result.Unions.Select(x => BranchId(x.DerivedTable)));
        Assert.Equal([SqlUnionType.UnionAll, SqlUnionType.UnionAll, SqlUnionType.Union], result.Unions.Select(x => x.UnionType));
    }

    [Fact]
    public void Convert_UnionOfTwoUnions_KeepsAllFourBranchesInOrder()
    {
        var result = ConvertUnion(Branch(1).Union(Branch(2)).UnionAll(Branch(3).Union(Branch(4))));

        Assert.Equal([1, 2, 3, 4], result.Unions.Select(x => BranchId(x.DerivedTable)));
        Assert.Equal(
            [SqlUnionType.UnionAll, SqlUnionType.Union, SqlUnionType.UnionAll, SqlUnionType.Union],
            result.Unions.Select(x => x.UnionType));
    }

    [Fact]
    public void Convert_ChainingUnions_DoesNotChangeTheInnerUnionNode()
    {
        var inner = Branch(1).Union(Branch(2));
        var innerNode = ConvertUnion(inner);
        var outerNode = ConvertUnion(inner.UnionAll(Branch(3)));

        // the first item of the outer union was retyped, on a new item, not on the inner node's own item
        Assert.Equal(SqlUnionType.Union, innerNode.Unions[0].UnionType);
        Assert.Equal(SqlUnionType.UnionAll, outerNode.Unions[0].UnionType);
    }

    // ---- Union / UnionAll: column aliases, order and nested shapes ----

    [Fact]
    public void Convert_Union_TakesTheColumnAliasesAndOrderFromTheFirstBranch()
    {
        var result = ConvertUnion(Branch(1).UnionAll(Branch(2)));

        Assert.Equal(["Id", "Team"], Aliases(result.Unions[0].DerivedTable));
        Assert.Equal(["Id", "Team"], Aliases(result.Unions[1].DerivedTable));
    }

    [Fact]
    public void CreateQueryShape_OfAUnion_IsTheFirstBranchShapeReadFromTheNewAlias()
    {
        var result = ConvertUnion(Branch(1).UnionAll(Branch(2)));
        var alias = Guid.NewGuid();

        var shape = result.CreateQueryShape(alias);

        Assert.Equal(alias, shape.DataSourceAlias);
        var memberInit = Assert.IsType<SqlMemberInitExpression>(shape.ShapeExpression);
        Assert.Equal(["Id", "Team"], memberInit.Bindings.Select(x => x.MemberName));
        AssertColumn(memberInit.Bindings[0].SqlExpression, alias, "Id");
        AssertColumn(memberInit.Bindings[1].SqlExpression, alias, "Team");
    }

    [Fact]
    public void Convert_UnionOfNestedAnonymousShapes_FlattensToLeafNamesInEveryBranch()
    {
        var first = Employees().Where(e => e.Id == 1).Select(e => new { e.Id, Inner = new { e.Name, Deep = new { e.Department } } });
        var second = Employees().Where(e => e.Id == 2).Select(e => new { e.Id, Inner = new { e.Name, Deep = new { e.Department } } });

        var result = ConvertUnion(first.UnionAll(second));

        Assert.All(result.Unions, item => Assert.Equal(["Id", "Name", "Department"], Aliases(item.DerivedTable)));
        var shape = Assert.IsType<SqlMemberInitExpression>(result.CreateQueryShape(Guid.NewGuid()).ShapeExpression);
        Assert.Equal(["Id", "Inner"], shape.Bindings.Select(x => x.MemberName));
        Assert.IsType<SqlMemberInitExpression>(shape.Bindings[1].SqlExpression);
    }

    [Fact]
    public void Convert_UnionOfMemberInitBranches_KeepsTheInitializedMembers()
    {
        var first = Employees().Select(e => new Row { Id = e.Id, Team = e.Department });
        var second = Employees().Select(e => new Row { Id = e.Id, Team = e.Name });

        var result = ConvertUnion(first.UnionAll(second));

        Assert.All(result.Unions, item => Assert.Equal(["Id", "Team"], Aliases(item.DerivedTable)));
        AssertColumn(result.Unions[1].DerivedTable.SelectColumnCollection.SelectColumns[1].ColumnExpression,
            result.Unions[1].DerivedTable.FromSource.Alias, "employee_name");
    }

    [Fact]
    public void Convert_UnionOfScalarBranches_KeepsTheScalarColumnInEachBranch()
    {
        var first = Employees().Where(e => e.Id == 1).Select(e => e.Id);
        var second = Employees().Where(e => e.Id == 2).Select(e => e.Id);

        var result = ConvertUnion(first.UnionAll(second));

        Assert.All(result.Unions, item =>
        {
            var column = Assert.Single(item.DerivedTable.SelectColumnCollection.SelectColumns);
            Assert.Equal("Col1", column.Alias);
            Assert.True(item.DerivedTable.SelectColumnCollection.IsScalar);
        });
        var shape = result.CreateQueryShape(Guid.NewGuid());
        Assert.True(shape.IsScalar);
    }

    [Fact]
    public void Convert_UnionOfBranchesWithDifferentColumns_IsNotValidatedAndKeepsEachBranchAsWritten()
    {
        var wide = Employees().Select(e => new Row { Id = e.Id, Team = e.Department });
        var narrow = Employees().Select(e => new Row { Id = e.Id });
        var reordered = Employees().Select(e => new Row { Team = e.Name, Id = e.Id });

        var counts = ConvertUnion(wide.UnionAll(narrow));
        var order = ConvertUnion(wide.UnionAll(reordered));

        // Nothing checks the shapes against each other: the database would reject the first and silently
        // mix up the columns of the second. The engine just keeps each branch as written.
        Assert.Equal(["Id", "Team"], Aliases(counts.Unions[0].DerivedTable));
        Assert.Equal(["Id"], Aliases(counts.Unions[1].DerivedTable));
        Assert.Equal(["Id", "Team"], Aliases(order.Unions[0].DerivedTable));
        Assert.Equal(["Team", "Id"], Aliases(order.Unions[1].DerivedTable));
    }

    // ---- Union / UnionAll: operand binding ----

    [Fact]
    public void Convert_UnionBranchesUsingTheSameVariable_KeepOneSharedParameterIdentity()
    {
        var wanted = 7;
        var tested = Employees().Where(e => e.Id == wanted).Select(e => new Row { Id = e.Id })
            .UnionAll(Employees().Where(e => e.Id == wanted).Select(e => new Row { Id = e.Id }));

        var result = ConvertUnion(tested, identityProvider);

        var first = ParameterOf(result.Unions[0].DerivedTable);
        var second = ParameterOf(result.Unions[1].DerivedTable);
        Assert.Equal(7, first.Value);
        Assert.Equal(7, second.Value);
        Assert.Equal(identityProvider.GetIdentity(FindMember(tested.Expression, nameof(wanted)).First()), first.Identity);
        Assert.Equal(first.Identity, second.Identity);
    }

    [Fact]
    public void Convert_UnionBranchesUsingDifferentVariables_KeepSeparateParameterIdentities()
    {
        var low = 1;
        var high = 9;
        var tested = Employees().Where(e => e.Id == low).Select(e => new Row { Id = e.Id })
            .UnionAll(Employees().Where(e => e.Id == high).Select(e => new Row { Id = e.Id }));

        var result = ConvertUnion(tested, identityProvider);

        var first = ParameterOf(result.Unions[0].DerivedTable);
        var second = ParameterOf(result.Unions[1].DerivedTable);
        Assert.Equal(1, first.Value);
        Assert.Equal(9, second.Value);
        Assert.NotEqual(first.Identity, second.Identity);
        Assert.Equal(identityProvider.GetIdentity(FindMember(tested.Expression, nameof(low)).First()), first.Identity);
        Assert.Equal(identityProvider.GetIdentity(FindMember(tested.Expression, nameof(high)).First()), second.Identity);
    }

    [Fact]
    public void Convert_FilterAfterAUnion_ReadsFromTheUnionAliasAndKeepsItsVariableIdentity()
    {
        var minimum = 3;
        var tested = Branch(1).UnionAll(Branch(2)).Where(row => row.Id > minimum);

        var result = ConvertQuery(tested.Expression, identityProvider);

        var union = Assert.IsType<SqlUnionQueryExpression>(result.FromSource.QuerySource);
        Assert.Equal(2, union.Unions.Count);
        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        AssertColumn(predicate.Left, result.FromSource.Alias, "Id");
        var parameter = Assert.IsType<SqlParameterExpression>(predicate.Right);
        Assert.Equal(identityProvider.GetIdentity(FindMember(tested.Expression, nameof(minimum)).First()), parameter.Identity);
        // the outer alias is new: it is neither of the branch aliases
        Assert.DoesNotContain(result.FromSource.Alias, union.Unions.Select(x => x.DerivedTable.FromSource.Alias));
        Assert.Equal(["Id", "Team"], Aliases(result));
    }

    [Fact]
    public void Convert_SelectAfterAUnion_ProjectsTheColumnFromTheUnionAlias()
    {
        var result = ConvertQuery(Branch(1).UnionAll(Branch(2)).Select(row => row.Id).Expression);

        Assert.IsType<SqlUnionQueryExpression>(result.FromSource.QuerySource);
        var column = Assert.Single(result.SelectColumnCollection.SelectColumns);
        Assert.Equal("Col1", column.Alias);
        AssertColumn(column.ColumnExpression, result.FromSource.Alias, "Id");
    }

    // ---- Union / UnionAll: error cases ----

    [Fact]
    public void Convert_UnionWithAComparer_IsRejectedBecauseItNeedsExactlyTwoArguments()
    {
        var call = Queryable.Union(Employees(), Employees(), EqualityComparer<Employee>.Default).Expression;

        var exception = Assert.Throws<ArgumentException>(() => Convert(call));

        Assert.Contains("Union method must have exactly two arguments", exception.Message);
    }

    [Fact]
    public void Convert_UnionWithACapturedListAsSecondArgument_IsRejectedNamingTheArgumentAndTheNodeType()
    {
        var list = new List<Employee>();

        var exception = Assert.Throws<InvalidOperationException>(() => Convert(Employees().Union(list).Expression));

        Assert.Contains("second argument of union", exception.Message);
        Assert.Contains(nameof(SqlDerivedTableExpression), exception.Message);
        Assert.Contains(nameof(SqlUnionQueryExpression), exception.Message);
        Assert.Contains(nameof(SqlLiteralExpression), exception.Message);
        Assert.DoesNotContain("not being closed", exception.Message);
    }

    [Fact]
    public void Convert_UnionWithACapturedListAsFirstArgument_IsRejectedNamingTheFirstArgument()
    {
        var list = new List<Employee>();
        var call = Expression.Call(
            typeof(Enumerable), nameof(Enumerable.Union), [typeof(Employee)],
            Expression.Constant(list), Employees().Expression);

        var exception = Assert.Throws<InvalidOperationException>(() => Convert(call));

        Assert.Contains("first argument of union", exception.Message);
        Assert.Contains(nameof(SqlLiteralExpression), exception.Message);
    }

    // ---- RecursiveUnion: what is produced ----

    [Fact]
    public void Convert_RecursiveUnion_ProducesOneCteWhoseBodyIsTheAnchorUnionAllTheRecursiveMember()
    {
        var result = ConvertQuery(Branch(1).RecursiveUnion(previous => previous.Select(row => new Row { Id = row.Id + 1, Team = row.Team })).Expression);

        Assert.True(result.IsCte);
        var cte = Assert.Single(result.CteDataSources);
        Assert.Equal(SqlExpressionType.CteDataSource, cte.NodeType);
        var body = Assert.IsType<SqlUnionQueryExpression>(cte.CteBody);
        Assert.Equal([SqlUnionType.UnionAll, SqlUnionType.UnionAll], body.Unions.Select(x => x.UnionType));
        var anchor = body.Unions[0].DerivedTable;
        AssertTable(anchor.FromSource.QuerySource, "employees");
        Assert.Equal(1, BranchId(anchor));
    }

    [Fact]
    public void Convert_RecursiveUnion_ReadsTheRecursiveMemberAndTheOuterQueryFromTheSameCteAlias()
    {
        var result = ConvertQuery(Branch(1).RecursiveUnion(previous => previous.Select(row => new Row { Id = row.Id + 1, Team = row.Team })).Expression);

        var cte = Assert.Single(result.CteDataSources);
        var body = Assert.IsType<SqlUnionQueryExpression>(cte.CteBody);
        var recursive = body.Unions[1].DerivedTable;
        var recursiveReference = Assert.IsType<SqlCteReferenceExpression>(recursive.FromSource.QuerySource);
        var outerReference = Assert.IsType<SqlCteReferenceExpression>(result.FromSource.QuerySource);
        Assert.Equal(cte.CteAlias, recursiveReference.CteAlias);
        Assert.Equal(cte.CteAlias, outerReference.CteAlias);
        // three different data source aliases: the anchor table, the recursive step and the outer select
        var aliases = new[] { body.Unions[0].DerivedTable.FromSource.Alias, recursive.FromSource.Alias, result.FromSource.Alias };
        Assert.Equal(3, aliases.Distinct().Count());
        // the CTE's own alias is not a data source alias
        Assert.DoesNotContain(cte.CteAlias, aliases);
    }

    [Fact]
    public void Convert_RecursiveUnion_KeepsColumnAliasesAndOrderInEveryPart()
    {
        var result = ConvertQuery(Branch(1).RecursiveUnion(previous => previous.Select(row => new Row { Id = row.Id + 1, Team = row.Team })).Expression);

        var body = Assert.IsType<SqlUnionQueryExpression>(Assert.Single(result.CteDataSources).CteBody);
        Assert.Equal(["Id", "Team"], Aliases(body.Unions[0].DerivedTable));
        Assert.Equal(["Id", "Team"], Aliases(body.Unions[1].DerivedTable));
        Assert.Equal(["Id", "Team"], Aliases(result));
        Assert.Collection(result.SelectColumnCollection.SelectColumns,
            column => AssertColumn(column.ColumnExpression, result.FromSource.Alias, "Id"),
            column => AssertColumn(column.ColumnExpression, result.FromSource.Alias, "Team"));
    }

    [Fact]
    public void Convert_RecursiveUnion_ReadsTheRecursiveMemberColumnsFromTheCteReferenceByTheirOutputNames()
    {
        var result = ConvertQuery(Branch(1).RecursiveUnion(previous => previous.Select(row => new Row { Id = row.Id + 1, Team = row.Team })).Expression);

        var recursive = Assert.IsType<SqlUnionQueryExpression>(Assert.Single(result.CteDataSources).CteBody).Unions[1].DerivedTable;
        var id = recursive.SelectColumnCollection.SelectColumns[0];
        var sum = Assert.IsType<SqlBinaryExpression>(id.ColumnExpression);
        Assert.Equal(SqlExpressionType.Add, sum.NodeType);
        // the CTE exposes the columns by the anchor's output names (Id), not by the table's names (employee_id)
        AssertColumn(sum.Left, recursive.FromSource.Alias, "Id");
        Assert.Equal(1, Assert.IsType<SqlLiteralExpression>(sum.Right).LiteralValue);
        AssertColumn(recursive.SelectColumnCollection.SelectColumns[1].ColumnExpression, recursive.FromSource.Alias, "Team");
    }

    [Fact]
    public void Convert_RecursiveUnionOnWholeEntities_ProjectsEveryEntityColumnFromTheCte()
    {
        var tested = Employees().Where(e => e.Id == 1)
            .RecursiveUnion(previous => previous.Join(Employees(), p => p.Id, e => e.Id + 1, (p, e) => e));

        var result = ConvertQuery(tested.Expression);

        Assert.Equal(["Id", "Department", "Name"], Aliases(result));
        var body = Assert.IsType<SqlUnionQueryExpression>(Assert.Single(result.CteDataSources).CteBody);
        Assert.Equal(["Id", "Department", "Name"], Aliases(body.Unions[0].DerivedTable));
        Assert.Equal(["Id", "Department", "Name"], Aliases(body.Unions[1].DerivedTable));
    }

    // ---- RecursiveUnion: the recursive member ----

    [Fact]
    public void Convert_RecursiveMemberWithAWhere_KeepsTheFilterOnTheRecursiveStep()
    {
        var tested = Employees().Select(e => new Row { Id = e.Id })
            .RecursiveUnion(previous => previous.Where(row => row.Id < 3).Select(row => new Row { Id = row.Id + 1 }));

        var result = ConvertQuery(tested.Expression);

        var recursive = Assert.IsType<SqlUnionQueryExpression>(Assert.Single(result.CteDataSources).CteBody).Unions[1].DerivedTable;
        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(recursive.WhereClause.FilterConditions).Predicate);
        AssertColumn(predicate.Left, recursive.FromSource.Alias, "Id");
        Assert.Equal(3, Assert.IsType<SqlLiteralExpression>(predicate.Right).LiteralValue);
        // the anchor has no filter, and the outer select has none either
        Assert.Null(Assert.IsType<SqlUnionQueryExpression>(result.CteDataSources[0].CteBody).Unions[0].DerivedTable.WhereClause);
        Assert.Null(result.WhereClause);
    }

    [Fact]
    public void Convert_RecursiveMemberJoiningAnotherTable_KeepsTheJoinConditionOnTheRecursiveStepAlias()
    {
        var tested = Employees().Where(e => e.Id == 1)
            .RecursiveUnion(previous => previous.Join(Employees(), p => p.Id, e => e.Id + 1, (p, e) => e));

        var result = ConvertQuery(tested.Expression);

        var recursive = Assert.IsType<SqlUnionQueryExpression>(Assert.Single(result.CteDataSources).CteBody).Unions[1].DerivedTable;
        Assert.IsType<SqlCteReferenceExpression>(recursive.FromSource.QuerySource);
        var join = Assert.Single(recursive.Joins);
        AssertTable(join.QuerySource, "employees");
        var condition = Assert.IsType<SqlBinaryExpression>(join.JoinCondition);
        Assert.Equal(SqlExpressionType.Equal, condition.NodeType);
        AssertColumn(condition.Left, recursive.FromSource.Alias, "Id");
        // the joined row is selected: its columns come from the join alias, not from the CTE
        AssertColumn(recursive.SelectColumnCollection.SelectColumns[0].ColumnExpression, join.Alias, "employee_id");
    }

    [Fact]
    public void Convert_RecursiveUnionOverAUnion_UsesTheWholeUnionAsTheAnchorSource()
    {
        var tested = Branch(1).UnionAll(Branch(2))
            .RecursiveUnion(previous => previous.Select(row => new Row { Id = row.Id + 1, Team = row.Team }));

        var result = ConvertQuery(tested.Expression);

        var body = Assert.IsType<SqlUnionQueryExpression>(Assert.Single(result.CteDataSources).CteBody);
        var anchor = body.Unions[0].DerivedTable;
        var inner = Assert.IsType<SqlUnionQueryExpression>(anchor.FromSource.QuerySource);
        Assert.Equal([1, 2], inner.Unions.Select(x => BranchId(x.DerivedTable)));
        Assert.IsType<SqlCteReferenceExpression>(body.Unions[1].DerivedTable.FromSource.QuerySource);
    }

    [Fact]
    public void Convert_RecursiveMemberThatNeverReadsThePreviousRows_IsNotRejectedAndLeavesTheCteNonRecursive()
    {
        var tested = Employees().Select(e => new Row { Id = e.Id, Team = e.Department })
            .RecursiveUnion(previous => Employees().Select(e => new Row { Id = e.Id, Team = e.Department }));

        var result = ConvertQuery(tested.Expression);

        // The replacement of the anchor by a CTE reference finds nothing, and nothing complains. The "recursive"
        // part is then just a second plain SELECT over the table.
        var body = Assert.IsType<SqlUnionQueryExpression>(Assert.Single(result.CteDataSources).CteBody);
        AssertTable(body.Unions[1].DerivedTable.FromSource.QuerySource, "employees");
        Assert.IsType<SqlCteReferenceExpression>(result.FromSource.QuerySource);
    }

    // ---- RecursiveUnion: chaining ----

    [Fact]
    public void Convert_FilterOrderAndTakeAfterARecursiveUnion_ApplyToTheOuterQueryOnly()
    {
        var tested = Branch(1)
            .RecursiveUnion(previous => previous.Select(row => new Row { Id = row.Id + 1, Team = row.Team }))
            .Where(row => row.Id < 10)
            .OrderBy(row => row.Id)
            .Take(3);

        var result = ConvertQuery(tested.Expression);

        Assert.Single(result.CteDataSources);
        Assert.Equal(3, result.Top);
        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        AssertColumn(predicate.Left, result.FromSource.Alias, "Id");
        Assert.Equal(10, Assert.IsType<SqlLiteralExpression>(predicate.Right).LiteralValue);
        AssertColumn(Assert.Single(result.OrderByClause.OrderByColumns).ColumnExpression, result.FromSource.Alias, "Id");
        var body = Assert.IsType<SqlUnionQueryExpression>(result.CteDataSources[0].CteBody);
        Assert.All(body.Unions, item => Assert.Null(item.DerivedTable.Top));
    }

    [Fact]
    public void Convert_UnionAllAfterARecursiveUnion_KeepsTheCteOnTheFirstBranchOnly()
    {
        var tested = Branch(1)
            .RecursiveUnion(previous => previous.Select(row => new Row { Id = row.Id + 1, Team = row.Team }))
            .UnionAll(Branch(2));

        var result = ConvertUnion(tested);

        Assert.True(result.Unions[0].DerivedTable.IsCte);
        Assert.False(result.Unions[1].DerivedTable.IsCte);
        Assert.Equal(2, BranchId(result.Unions[1].DerivedTable));
    }

    [Fact]
    public void Convert_TwoSeparateRecursiveUnions_GetTheirOwnCteAliases()
    {
        var first = ConvertQuery(Branch(1).RecursiveUnion(p => p.Select(r => new Row { Id = r.Id + 1, Team = r.Team })).Expression);
        var second = ConvertQuery(Branch(1).RecursiveUnion(p => p.Select(r => new Row { Id = r.Id + 1, Team = r.Team })).Expression);

        Assert.NotEqual(first.CteDataSources[0].CteAlias, second.CteDataSources[0].CteAlias);
    }

    // ---- RecursiveUnion: operand binding ----

    [Fact]
    public void Convert_RecursiveUnion_KeepsCapturedVariablesInTheAnchorAndTheStepWithTheirIdentity()
    {
        var start = 5;
        var step = 2;
        var tested = Employees().Where(e => e.Id == start).Select(e => new Row { Id = e.Id, Team = e.Department })
            .RecursiveUnion(previous => previous.Select(row => new Row { Id = row.Id + step, Team = row.Team }));

        var result = ConvertQuery(tested.Expression, identityProvider);

        var body = Assert.IsType<SqlUnionQueryExpression>(Assert.Single(result.CteDataSources).CteBody);
        var anchorParameter = ParameterOf(body.Unions[0].DerivedTable);
        Assert.Equal(5, anchorParameter.Value);
        Assert.Equal(identityProvider.GetIdentity(FindMember(tested.Expression, nameof(start)).First()), anchorParameter.Identity);
        var sum = Assert.IsType<SqlBinaryExpression>(body.Unions[1].DerivedTable.SelectColumnCollection.SelectColumns[0].ColumnExpression);
        var stepParameter = Assert.IsType<SqlParameterExpression>(sum.Right);
        Assert.Equal(2, stepParameter.Value);
        Assert.Equal(identityProvider.GetIdentity(FindMember(tested.Expression, nameof(step)).First()), stepParameter.Identity);
        Assert.NotEqual(anchorParameter.Identity, stepParameter.Identity);
    }

    [Fact]
    public void Convert_RecursiveUnionWithTheSameVariableInAnchorAndStep_SharesOneIdentity()
    {
        var limit = 4;
        var tested = Employees().Where(e => e.Id == limit).Select(e => new Row { Id = e.Id })
            .RecursiveUnion(previous => previous.Where(row => row.Id < limit).Select(row => new Row { Id = row.Id + 1 }));

        var result = ConvertQuery(tested.Expression, identityProvider);

        var body = Assert.IsType<SqlUnionQueryExpression>(Assert.Single(result.CteDataSources).CteBody);
        var anchorParameter = ParameterOf(body.Unions[0].DerivedTable);
        var stepPredicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(body.Unions[1].DerivedTable.WhereClause.FilterConditions).Predicate);
        var stepParameter = Assert.IsType<SqlParameterExpression>(stepPredicate.Right);
        Assert.Equal(anchorParameter.Identity, stepParameter.Identity);
    }

    [Fact]
    public void Convert_FilterAfterARecursiveUnion_KeepsItsVariableIdentity()
    {
        var ceiling = 8;
        var tested = Branch(1)
            .RecursiveUnion(previous => previous.Select(row => new Row { Id = row.Id + 1, Team = row.Team }))
            .Where(row => row.Id < ceiling);

        var result = ConvertQuery(tested.Expression, identityProvider);

        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        var parameter = Assert.IsType<SqlParameterExpression>(predicate.Right);
        Assert.Equal(8, parameter.Value);
        Assert.Equal(identityProvider.GetIdentity(FindMember(tested.Expression, nameof(ceiling)).First()), parameter.Identity);
    }

    // ---- RecursiveUnion: error cases ----

    [Fact]
    public void Convert_RecursiveMemberThatIsAUnion_IsRejectedWithABareCastError()
    {
        var tested = Branch(1).RecursiveUnion(previous => previous.UnionAll(previous));

        var exception = Assert.Throws<InvalidCastException>(() => Convert(tested.Expression));

        Assert.Contains(nameof(SqlUnionQueryExpression), exception.Message);
        Assert.Contains(nameof(SqlDerivedTableExpression), exception.Message);
    }

    [Fact]
    public void Convert_RecursiveUnionOnARecursiveUnion_IsRejectedBecauseTheUnwrappableSourceCannotTakeAnotherCte()
    {
        var tested = Employees().Select(e => new Row { Id = e.Id })
            .RecursiveUnion(previous => previous.Select(row => new Row { Id = row.Id + 1 }))
            .RecursiveUnion(previous => previous.Select(row => new Row { Id = row.Id + 2 }));

        var exception = Assert.Throws<InvalidOperationException>(() => Convert(tested.Expression));

        Assert.Contains("UnwrappableDerivedTable", exception.Message);
        Assert.Contains("CTE Data Sources", exception.Message);
    }


    // ---- QueryExtensions guards ----

    [Fact]
    public void UnionAll_WithANullSource_IsRejected()
    {
        Assert.Throws<ArgumentNullException>(() => QueryExtensions.UnionAll(null!, Employees()));
    }

    [Fact]
    public void UnionAll_WithANullOtherSource_IsRejected()
    {
        Assert.Throws<ArgumentNullException>(() => Employees().UnionAll(null!));
    }

    [Fact]
    public void RecursiveUnion_WithANullSource_IsRejected()
    {
        Assert.Throws<ArgumentNullException>(() => QueryExtensions.RecursiveUnion<Employee>(null!, previous => previous));
    }

    [Fact]
    public void RecursiveUnion_WithANullRecursiveMember_IsRejected()
    {
        Assert.Throws<ArgumentNullException>(() => Employees().RecursiveUnion(null!));
    }

    // ---- Converter factories ----

    [Fact]
    public void UnionFactory_AnExpressionThatIsNotAMethodCall_IsNotHandled()
    {
        var handled = new UnionQueryMethodExpressionConverterFactory().TryCreate(null!, Expression.Constant(1), [], out var converter);

        Assert.False(handled);
        Assert.Null(converter);
    }

    [Fact]
    public void UnionFactory_AMethodNamedUnionOnAnotherClass_IsNotHandled()
    {
        var call = Expression.Call(typeof(LookAlike), nameof(LookAlike.Union), [typeof(Employee)], Employees().Expression, Employees().Expression);

        Assert.False(new UnionQueryMethodExpressionConverterFactory().TryCreate(null!, call, [], out _));
    }

    [Fact]
    public void UnionFactory_AMethodNamedUnionAllOnAnotherClass_IsNotHandled()
    {
        var call = Expression.Call(typeof(LookAlike), nameof(LookAlike.UnionAll), [typeof(Employee)], Employees().Expression, Employees().Expression);

        Assert.False(new UnionQueryMethodExpressionConverterFactory().TryCreate(null!, call, [], out _));
    }

    [Fact]
    public void UnionFactory_AnotherQueryableMethod_IsNotHandled()
    {
        var call = Employees().Where(e => e.Id > 1).Expression;

        Assert.False(new UnionQueryMethodExpressionConverterFactory().TryCreate(null!, call, [], out _));
    }

    [Fact]
    public void RecursiveUnionFactory_AnExpressionThatIsNotAMethodCall_IsNotHandled()
    {
        var handled = new RecursiveUnionQueryMethodExpressionConverterFactory().TryCreate(null!, Expression.Constant(1), [], out var converter);

        Assert.False(handled);
        Assert.Null(converter);
    }

    [Fact]
    public void RecursiveUnionFactory_AMethodNamedRecursiveUnionOnAnotherClass_IsNotHandled()
    {
        var call = Expression.Call(
            typeof(LookAlike), nameof(LookAlike.RecursiveUnion), [typeof(Employee)],
            Employees().Expression, Expression.Quote(Expression.Lambda<Func<IQueryable<Employee>, IQueryable<Employee>>>(
                Expression.Parameter(typeof(IQueryable<Employee>), "p"), Expression.Parameter(typeof(IQueryable<Employee>), "p"))));

        Assert.False(new RecursiveUnionQueryMethodExpressionConverterFactory().TryCreate(null!, call, [], out _));
    }

    [Fact]
    public void RecursiveUnionFactory_AUnionCall_IsNotHandled()
    {
        var call = Branch(1).UnionAll(Branch(2)).Expression;

        Assert.False(new RecursiveUnionQueryMethodExpressionConverterFactory().TryCreate(null!, call, [], out _));
    }

    // ---- SqlUnionQueryExpression ----

    [Fact]
    public void SqlUnionQuery_NullItems_IsRejected()
    {
        var exception = Assert.Throws<ArgumentException>(() => new SqlUnionQueryExpression(null!));

        Assert.Equal("unions", exception.ParamName);
    }

    [Fact]
    public void SqlUnionQuery_EmptyItems_IsRejected()
    {
        Assert.Throws<ArgumentException>(() => new SqlUnionQueryExpression([]));
    }

    [Fact]
    public void SqlUnionQuery_OneItem_IsRejectedBecauseAUnionNeedsTwo()
    {
        var exception = Assert.Throws<ArgumentException>(
            () => new SqlUnionQueryExpression([new UnionItem(SubQuery(1), SqlUnionType.Union)]));

        Assert.Contains("Minimum 2 items are required", exception.Message);
    }

    [Fact]
    public void UnionItem_NullDerivedTable_IsRejected()
    {
        Assert.Throws<ArgumentNullException>(() => new UnionItem(null!, SqlUnionType.Union));
    }

    [Fact]
    public void UnionItem_ExposesItsDerivedTableAndType()
    {
        var table = SubQuery(1);

        var item = new UnionItem(table, SqlUnionType.UnionAll);

        Assert.Same(table, item.DerivedTable);
        Assert.Equal(SqlUnionType.UnionAll, item.UnionType);
    }

    [Fact]
    public void SqlUnionQuery_UpdateWithTheSameItems_ReturnsTheSameInstance()
    {
        var node = NewUnion();

        Assert.Same(node, node.Update(node.Unions));
        Assert.Same(node, node.Update(node.Unions.ToArray()));
    }

    [Fact]
    public void SqlUnionQuery_UpdateWithADifferentItem_ReturnsANewNodeAndLeavesTheOldOneAlone()
    {
        var node = NewUnion();
        var replacement = new UnionItem(SubQuery(9), SqlUnionType.UnionAll);

        var updated = node.Update([node.Unions[0], replacement]);

        Assert.NotSame(node, updated);
        Assert.Same(replacement, updated.Unions[1]);
        Assert.Equal(2, BranchId(node.Unions[1].DerivedTable));
    }

    [Fact]
    public void SqlUnionQuery_UpdateWithFewerThanTwoItems_IsRejected()
    {
        var node = NewUnion();

        Assert.Throws<ArgumentException>(() => node.Update([node.Unions[0]]));
    }

    [Fact]
    public void SqlUnionQuery_ToString_WritesEachBranchSeparatedByTheUnionKeyword()
    {
        var union = new SqlUnionQueryExpression([new UnionItem(SubQuery(1), SqlUnionType.Union), new UnionItem(SubQuery(2), SqlUnionType.Union)]);
        var unionAll = new SqlUnionQueryExpression([new UnionItem(SubQuery(1), SqlUnionType.UnionAll), new UnionItem(SubQuery(2), SqlUnionType.UnionAll)]);

        Assert.Contains("\tunion\r\n", union.ToString());
        Assert.DoesNotContain("union all", union.ToString());
        Assert.Contains("\tunion all\r\n", unionAll.ToString());
        Assert.StartsWith("(\r\n", union.ToString());
        Assert.EndsWith("\r\n)", union.ToString());
    }

    [Fact]
    public void SqlUnionQuery_ToString_TakesTheKeywordOfEachItemExceptTheFirst()
    {
        var node = new SqlUnionQueryExpression(
        [
            new UnionItem(SubQuery(1), SqlUnionType.UnionAll),
            new UnionItem(SubQuery(2), SqlUnionType.Union),
            new UnionItem(SubQuery(3), SqlUnionType.UnionAll)
        ]);

        var text = node.ToString();

        Assert.Equal(1, Count(text, "\tunion\r\n"));
        Assert.Equal(1, Count(text, "\tunion all\r\n"));
        Assert.True(text.IndexOf("\tunion\r\n", StringComparison.Ordinal) < text.IndexOf("\tunion all\r\n", StringComparison.Ordinal));
    }

    [Fact]
    public void Visit_UnchangedUnion_ReturnsTheSameInstance()
    {
        var node = NewUnion();

        Assert.Same(node, new PlainSqlVisitor().Visit(node));
    }

    [Fact]
    public void Visit_ChangedBranchInAUnion_RebuildsTheUnionKeepingTheTypesAndTheUntouchedBranch()
    {
        var node = new SqlUnionQueryExpression([new UnionItem(SubQuery(1), SqlUnionType.UnionAll), new UnionItem(SubQuery(2), SqlUnionType.Union)]);
        var replacement = new SqlParameterExpression(99);

        var result = Assert.IsType<SqlUnionQueryExpression>(new LiteralVisitor(2, replacement).Visit(node));

        Assert.NotSame(node, result);
        Assert.Same(node.Unions[0], result.Unions[0]);
        Assert.Equal([SqlUnionType.UnionAll, SqlUnionType.Union], result.Unions.Select(x => x.UnionType));
        Assert.Same(replacement, ParameterLikeRight(result.Unions[1].DerivedTable));
        Assert.Equal(2, BranchId(node.Unions[1].DerivedTable));
    }

    // ---- SqlCteReferenceExpression ----

    [Fact]
    public void SqlCteReference_ExposesItsAliasAndNodeType()
    {
        var alias = Guid.NewGuid();

        var node = new SqlCteReferenceExpression(alias);

        Assert.Equal(alias, node.CteAlias);
        Assert.Equal(SqlExpressionType.CteReference, node.NodeType);
    }

    [Fact]
    public void SqlCteReference_CreateQueryShape_IsNotImplemented()
    {
        Assert.Throws<NotImplementedException>(() => new SqlCteReferenceExpression(Guid.NewGuid()).CreateQueryShape(Guid.NewGuid()));
    }

    [Fact]
    public void SqlCteReference_ToString_IsTheSameForTheSameAliasAndDifferentOtherwise()
    {
        var alias = Guid.NewGuid();

        Assert.Equal(new SqlCteReferenceExpression(alias).ToString(), new SqlCteReferenceExpression(alias).ToString());
        Assert.NotEqual(new SqlCteReferenceExpression(alias).ToString(), new SqlCteReferenceExpression(Guid.NewGuid()).ToString());
    }

    [Fact]
    public void Visit_CteReference_IsReturnedUnchanged()
    {
        var node = new SqlCteReferenceExpression(Guid.NewGuid());

        Assert.Same(node, new PlainSqlVisitor().Visit(node));
        Assert.Same(node, new LiteralVisitor(1, new SqlParameterExpression(5)).Visit(node));
    }

    // ---- SqlAliasedCteSourceExpression ----

    [Fact]
    public void SqlAliasedCteSource_NullBody_IsRejected()
    {
        Assert.Throws<ArgumentNullException>(() => new SqlAliasedCteSourceExpression(null!, Guid.NewGuid()));
    }

    [Fact]
    public void SqlAliasedCteSource_ExposesItsBodyAliasAndNodeType()
    {
        var body = NewUnion();
        var alias = Guid.NewGuid();

        var node = new SqlAliasedCteSourceExpression(body, alias);

        Assert.Same(body, node.CteBody);
        Assert.Equal(alias, node.CteAlias);
        Assert.Equal(SqlExpressionType.CteDataSource, node.NodeType);
    }

    [Fact]
    public void SqlAliasedCteSource_UpdateWithTheSameBody_ReturnsTheSameInstance()
    {
        var node = new SqlAliasedCteSourceExpression(NewUnion(), Guid.NewGuid());

        Assert.Same(node, node.Update(node.CteBody));
    }

    [Fact]
    public void SqlAliasedCteSource_UpdateWithAnotherBody_KeepsTheAliasAndLeavesTheOldNodeAlone()
    {
        var node = new SqlAliasedCteSourceExpression(NewUnion(), Guid.NewGuid());
        var other = NewUnion();

        var updated = node.Update(other);

        Assert.NotSame(node, updated);
        Assert.Same(other, updated.CteBody);
        Assert.Equal(node.CteAlias, updated.CteAlias);
        Assert.NotSame(other, node.CteBody);
    }

    [Fact]
    public void SqlAliasedCteSource_UpdateWithNull_IsRejected()
    {
        var node = new SqlAliasedCteSourceExpression(NewUnion(), Guid.NewGuid());

        Assert.Throws<ArgumentNullException>(() => node.Update(null!));
    }

    [Fact]
    public void SqlAliasedCteSource_ToString_WritesTheBodyThenTheAliasTheReferenceUses()
    {
        var alias = Guid.NewGuid();
        var body = NewUnion();

        var text = new SqlAliasedCteSourceExpression(body, alias).ToString();

        Assert.StartsWith(body.ToString(), text);
        Assert.EndsWith(" as " + new SqlCteReferenceExpression(alias), text);
    }

    [Fact]
    public void Visit_UnchangedCteSource_ReturnsTheSameInstance()
    {
        var node = new SqlAliasedCteSourceExpression(NewUnion(), Guid.NewGuid());

        Assert.Same(node, new PlainSqlVisitor().Visit(node));
    }

    [Fact]
    public void Visit_ChangedBodyInACteSource_RebuildsItWithTheSameAlias()
    {
        var node = new SqlAliasedCteSourceExpression(NewUnion(), Guid.NewGuid());
        var replacement = new SqlParameterExpression(55);

        var result = Assert.IsType<SqlAliasedCteSourceExpression>(new LiteralVisitor(1, replacement).Visit(node));

        Assert.NotSame(node, result);
        Assert.Equal(node.CteAlias, result.CteAlias);
        var body = Assert.IsType<SqlUnionQueryExpression>(result.CteBody);
        Assert.Same(replacement, ParameterLikeRight(body.Unions[0].DerivedTable));
        Assert.Equal(1, BranchId(Assert.IsType<SqlUnionQueryExpression>(node.CteBody).Unions[0].DerivedTable));
    }

    [Fact]
    public void Visit_WholeRecursiveQuery_RewritesTheCteBodyAndKeepsTheReferencesPointingAtTheSameAlias()
    {
        var tested = ConvertQuery(Branch(1).RecursiveUnion(previous => previous.Select(row => new Row { Id = row.Id + 1, Team = row.Team })).Expression);
        var replacement = new SqlParameterExpression(77);

        var result = Assert.IsType<SqlDerivedTableExpression>(new LiteralVisitor(1, replacement).Visit(tested));

        Assert.NotSame(tested, result);
        var cte = Assert.Single(result.CteDataSources);
        Assert.Equal(tested.CteDataSources[0].CteAlias, cte.CteAlias);
        var body = Assert.IsType<SqlUnionQueryExpression>(cte.CteBody);
        Assert.Same(replacement, ParameterLikeRight(body.Unions[0].DerivedTable));
        // the recursive step has a literal 1 too (Id + 1), it is replaced as well
        var step = Assert.IsType<SqlBinaryExpression>(body.Unions[1].DerivedTable.SelectColumnCollection.SelectColumns[0].ColumnExpression);
        Assert.Same(replacement, step.Right);
        Assert.Equal(cte.CteAlias, Assert.IsType<SqlCteReferenceExpression>(body.Unions[1].DerivedTable.FromSource.QuerySource).CteAlias);
        Assert.Equal(cte.CteAlias, Assert.IsType<SqlCteReferenceExpression>(result.FromSource.QuerySource).CteAlias);
    }

    [Fact]
    public void Visit_UnchangedRecursiveQuery_ReturnsTheSameInstance()
    {
        var tested = ConvertQuery(Branch(1).RecursiveUnion(previous => previous.Select(row => new Row { Id = row.Id + 1, Team = row.Team })).Expression);

        Assert.Same(tested, new PlainSqlVisitor().Visit(tested));
    }

    // ---- helpers ----

    private static SqlUnionQueryExpression NewUnion()
        => new([new UnionItem(SubQuery(1), SqlUnionType.UnionAll), new UnionItem(SubQuery(2), SqlUnionType.UnionAll)]);

    private static SqlDerivedTableExpression SubQuery(int id)
        => ConvertQuery(Branch(id).Expression);

    private static IEnumerable<string> Aliases(SqlDerivedTableExpression table)
        => table.SelectColumnCollection.SelectColumns.Select(x => x.Alias);

    private static int Count(string text, string part)
    {
        var count = 0;
        for (var index = text.IndexOf(part, StringComparison.Ordinal); index >= 0; index = text.IndexOf(part, index + part.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    /// <summary>The number the branch filters on: <c>WHERE Id = n</c>.</summary>
    private static int BranchId(SqlDerivedTableExpression branch)
    {
        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(branch.WhereClause.FilterConditions).Predicate);
        return Assert.IsType<int>(Assert.IsType<SqlLiteralExpression>(predicate.Right).LiteralValue);
    }

    private static SqlParameterExpression ParameterOf(SqlDerivedTableExpression branch)
    {
        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(branch.WhereClause.FilterConditions).Predicate);
        return Assert.IsType<SqlParameterExpression>(predicate.Right);
    }

    private static SqlExpression ParameterLikeRight(SqlDerivedTableExpression branch)
        => Assert.IsType<SqlBinaryExpression>(Assert.Single(branch.WhereClause.FilterConditions).Predicate).Right;

    private static IEnumerable<Expression> FindMember(Expression root, string name)
    {
        var finder = new MemberFinder(name);
        finder.Visit(root);
        return finder.Found.Count > 0 ? finder.Found : throw new InvalidOperationException($"Member '{name}' not found.");
    }

    private static SqlUnionQueryExpression ConvertUnion(IQueryable query, IVariableIdentityProvider? provider = null)
        => Assert.IsType<SqlUnionQueryExpression>(Convert(query.Expression, provider));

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
            => node.Method.Name == nameof(Employees) && node.Method.DeclaringType == typeof(LinqToSqlRecursiveUnionConversionTests)
                ? new QueryRootExpression(typeof(Employee))
                : base.VisitMethodCall(node);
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

    private sealed class PlainSqlVisitor : SqlExpressionVisitor
    {
    }

    private sealed class LiteralVisitor(object value, SqlExpression replacement) : SqlExpressionVisitor
    {
        protected override SqlExpression VisitSqlLiteral(SqlLiteralExpression node)
            => Equals(node.LiteralValue, value) ? replacement : node;
    }

    /// <summary>Same names as the real extension methods, but on another class: the factories must ignore them.</summary>
    private static class LookAlike
    {
        public static IQueryable<T> Union<T>(IQueryable<T> source, IQueryable<T> other) => source;

        public static IQueryable<T> UnionAll<T>(IQueryable<T> source, IQueryable<T> other) => source;

        public static IQueryable<T> RecursiveUnion<T>(IQueryable<T> source, Expression<Func<IQueryable<T>, IQueryable<T>>> member) => source;
    }

    private sealed class Row
    {
        public int Id { get; set; }
        public string? Team { get; set; }
    }

    private sealed record Employee(int Id, string Department, string Name);
}
