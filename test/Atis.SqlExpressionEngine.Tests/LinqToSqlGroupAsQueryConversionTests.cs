using System.Linq.Expressions;
using Atis.SqlExpressionEngine.ExpressionExtensions;
using Atis.SqlExpressionEngine.Services;
using Atis.SqlExpressionEngine.SqlExpressions;
using Atis.SqlExpressionEngine.Visitors;

namespace Atis.SqlExpressionEngine.Tests;

/// <summary>
///     A group read as a query inside the projection, e.g. <c>g.Where(x =&gt; ...).Count()</c>. The engine copies the
///     grouped query, removes the grouping (<see cref="SqlSelectExpression.RemoveGrouping"/>) and links the copy to the
///     outer row by the group key, so the group becomes a sub query over its own rows. The clauses written on the
///     groups (HAVING, ORDER BY, TOP, OFFSET, page size) choose groups, not rows, and must not reach that sub query;
///     the WHERE written before the GroupBy chose the rows and must stay. Rows are checked on SQL Server by
///     <c>GroupAsQueryExecutionTests</c> in the old test project.
/// </summary>
public class LinqToSqlGroupAsQueryConversionTests
{
    private static readonly EntityMetadata EmployeeMapping = new(
        typeof(Employee),
        new SqlTable("employees"),
        [
            new TableColumn("employee_id", nameof(Employee.Id), true),
            new TableColumn("employee_name", nameof(Employee.Name)),
            new TableColumn("department_id", nameof(Employee.DepartmentId)),
            new TableColumn("manager_id", nameof(Employee.ManagerId))
        ],
        new Dictionary<string, NavigationInfo>(),
        new Dictionary<string, LambdaExpression>());

    private static IQueryable<Employee> Employees()
        => new EnumerableQuery<Employee>(new QueryRootExpression(typeof(Employee)));

    private static IQueryable<IGrouping<int, Employee>> Groups() => Employees().GroupBy(e => e.DepartmentId);

    // ---- The group becomes a sub query over its rows ----

    [Fact]
    public void Convert_FilteredCountOfTheGroup_IsASubQueryOverTheRowsLinkedByTheKey()
    {
        var result = Convert(Groups().Select(g => new { g.Key, Paid = g.Where(x => x.Id > 5).Count() }));

        var rows = GroupRows(result);
        Assert.Equal("employees", Assert.IsType<SqlTableExpression>(rows.FromSource.QuerySource).SqlTable.TableName);
        Assert.Empty(rows.GroupByClause ?? []);
        var conditions = Conditions(rows.WhereClause);
        Assert.Equal(2, conditions.Length);
        AssertKeyLink(conditions[0], result.FromSource.Alias, rows.FromSource.Alias, "department_id");
        var filter = Assert.IsType<SqlBinaryExpression>(conditions[1]);
        Assert.Equal(SqlExpressionType.GreaterThan, filter.NodeType);
        AssertColumn(filter.Left, rows.FromSource.Alias, "employee_id");
    }

    [Fact]
    public void Convert_GroupWithACompositeKey_LinksEveryKeyMember()
    {
        var result = Convert(Employees()
            .GroupBy(e => new { e.DepartmentId, e.Name })
            .Select(g => new { g.Key.Name, Paid = g.Where(x => x.Id > 5).Count() }));

        var rows = GroupRows(result);
        var conditions = Conditions(rows.WhereClause);
        // one condition for the key (its members joined with AND), then the group's own filter
        Assert.Equal(2, conditions.Length);
        var keyLink = Assert.IsType<SqlBinaryExpression>(conditions[0]);
        Assert.Equal(SqlExpressionType.AndAlso, keyLink.NodeType);
        AssertKeyLink(keyLink.Left, result.FromSource.Alias, rows.FromSource.Alias, "department_id");
        // Name is a string, so it can be null: it is linked null-safe
        AssertNullSafeKeyLink(keyLink.Right, result.FromSource.Alias, rows.FromSource.Alias, "employee_name");
    }

    // ---- A null key is a group of its own ----

    [Fact]
    public void Convert_GroupOnANullableKey_LinksTheKeyNullSafe()
    {
        var result = Convert(Employees()
            .GroupBy(e => e.ManagerId)
            .Select(g => new { g.Key, Paid = g.Where(x => x.Id > 5).Count() }));

        var rows = GroupRows(result);
        AssertNullSafeKeyLink(Conditions(rows.WhereClause)[0], result.FromSource.Alias, rows.FromSource.Alias, "manager_id");
    }

    [Fact]
    public void Convert_GroupOnAStringKey_LinksTheKeyNullSafe()
    {
        var result = Convert(Employees()
            .GroupBy(e => e.Name)
            .Select(g => new { g.Key, Paid = g.Where(x => x.Id > 5).Count() }));

        var rows = GroupRows(result);
        AssertNullSafeKeyLink(Conditions(rows.WhereClause)[0], result.FromSource.Alias, rows.FromSource.Alias, "employee_name");
    }

    [Fact]
    public void Convert_GroupOnAKeyThatCannotBeNull_KeepsThePlainEquality()
    {
        // DepartmentId is an int: no null group can exist, so no IS NULL branch
        var result = Convert(Groups().Select(g => new { g.Key, Paid = g.Where(x => x.Id > 5).Count() }));

        var rows = GroupRows(result);
        AssertKeyLink(Conditions(rows.WhereClause)[0], result.FromSource.Alias, rows.FromSource.Alias, "department_id");
    }

    [Fact]
    public void Convert_CompositeKeyWithANullableMember_LinksOnlyThatMemberNullSafe()
    {
        var result = Convert(Employees()
            .GroupBy(e => new { e.DepartmentId, e.ManagerId })
            .Select(g => new { g.Key.ManagerId, Paid = g.Where(x => x.Id > 5).Count() }));

        var rows = GroupRows(result);
        var keyLink = Assert.IsType<SqlBinaryExpression>(Conditions(rows.WhereClause)[0]);
        Assert.Equal(SqlExpressionType.AndAlso, keyLink.NodeType);
        AssertKeyLink(keyLink.Left, result.FromSource.Alias, rows.FromSource.Alias, "department_id");
        AssertNullSafeKeyLink(keyLink.Right, result.FromSource.Alias, rows.FromSource.Alias, "manager_id");
    }

    [Fact]
    public void Convert_GroupWithAnElementSelector_FiltersTheElement()
    {
        var result = Convert(Employees()
            .GroupBy(e => e.DepartmentId, e => e.Name)
            .Select(g => new { g.Key, Paid = g.Where(name => name != "x").Count() }));

        var rows = GroupRows(result);
        var filter = Assert.IsType<SqlBinaryExpression>(Conditions(rows.WhereClause)[1]);
        AssertColumn(filter.Left, rows.FromSource.Alias, "employee_name");
    }

    [Fact]
    public void Convert_WhereBeforeTheGroupBy_IsKeptInTheRowsQuery()
    {
        var result = Convert(Employees()
            .Where(e => e.Name != "x")
            .GroupBy(e => e.DepartmentId)
            .Select(g => new { g.Key, Paid = g.Where(x => x.Id > 5).Count() }));

        var rows = GroupRows(result);
        var conditions = Conditions(rows.WhereClause);
        // the row filter, then the key link, then the group's own filter
        Assert.Equal(3, conditions.Length);
        AssertColumn(Assert.IsType<SqlBinaryExpression>(conditions[0]).Left, rows.FromSource.Alias, "employee_name");
        AssertKeyLink(conditions[1], result.FromSource.Alias, rows.FromSource.Alias, "department_id");
    }

    // ---- Clauses written on the groups stay on the groups ----

    [Fact]
    public void Convert_HavingOnTheGroups_StaysOnTheGroupedQueryOnly()
    {
        var result = Convert(Groups().Where(g => g.Count() > 1).Select(g => new { g.Key, Paid = g.Where(x => x.Id > 5).Count() }));

        Assert.Single(result.HavingClause!.FilterConditions);
        AssertOnlyRows(GroupRows(result));
    }

    [Fact]
    public void Convert_OrderOnTheGroups_StaysOnTheGroupedQueryOnly()
    {
        var result = Convert(Groups().OrderBy(g => g.Key).Select(g => new { g.Key, Paid = g.Where(x => x.Id > 5).Count() }));

        Assert.Single(result.OrderByClause!.OrderByColumns);
        AssertOnlyRows(GroupRows(result));
    }

    [Fact]
    public void Convert_TakeOnTheGroups_StaysOnTheGroupedQueryOnly()
    {
        var result = Convert(Groups().OrderBy(g => g.Key).Take(3).Select(g => new { g.Key, Paid = g.Where(x => x.Id > 5).Count() }));

        // Take before Select wraps: the groups are the derived table the outer query reads
        var groups = Assert.IsType<SqlDerivedTableExpression>(result.FromSource.QuerySource);
        Assert.Equal(3, groups.Top);
        AssertOnlyRows(GroupRows(result));
    }

    [Fact]
    public void Convert_SkipAndTakeOnTheGroups_StayOnTheGroupedQueryOnly()
    {
        var result = Convert(Groups().OrderBy(g => g.Key).Skip(1).Take(2).Select(g => new { g.Key, Paid = g.Where(x => x.Id > 5).Count() }));

        var groups = Assert.IsType<SqlDerivedTableExpression>(result.FromSource.QuerySource);
        Assert.Equal((1, 2), (groups.RowOffset, groups.RowsPerPage));
        AssertOnlyRows(GroupRows(result));
    }

    [Fact]
    public void Convert_PagingOnTheGroups_StaysOnTheGroupedQueryOnly()
    {
        var result = Convert(Groups().OrderBy(g => g.Key).Paging(2, 5).Select(g => new { g.Key, Paid = g.Where(x => x.Id > 5).Count() }));

        var groups = Assert.IsType<SqlDerivedTableExpression>(result.FromSource.QuerySource);
        Assert.Equal((5, 5), (groups.RowOffset, groups.RowsPerPage));
        AssertOnlyRows(GroupRows(result));
    }

    // ---- RemoveGrouping by hand ----

    [Fact]
    public void RemoveGrouping_RemovesEveryClauseWrittenOnTheGroupsAndKeepsTheWhere()
    {
        var table = new SqlTableExpression(new SqlTable("employees"), [new TableColumn("department_id", "DepartmentId")]);
        var query = new SqlSelectExpression(null!, table, new SqlExpressionFactory());
        var column = new SqlDataSourceColumnExpression(query.ToDerivedTable().FromSource.Alias, "department_id");
        query.ApplyWhere(new SqlBinaryExpression(column, new SqlLiteralExpression(1), SqlExpressionType.GreaterThan), useOrOperator: false);
        query.ApplyGroupBy(column);
        query.ApplyHaving(new SqlBinaryExpression(column, new SqlLiteralExpression(2), SqlExpressionType.GreaterThan), useOrOperator: false);
        query.ApplyOrderBy(column, SortDirection.Ascending);
        query.ApplyRowOffset(1);
        query.ApplyRowsPerPage(2);

        query.RemoveGrouping();

        var rows = query.ToDerivedTable();
        AssertOnlyRows(rows);
        Assert.Single(Conditions(rows.WhereClause));
    }

    // ---- helpers ----

    private static SqlDerivedTableExpression Convert(IQueryable query)
        => Assert.IsType<SqlDerivedTableExpression>(LinqToSqlTestConverter.Convert(query.Expression, EmployeeMapping));

    /// <summary>The sub query projected as <c>Paid</c>: the group read as rows, under its <c>Count()</c>.</summary>
    private static SqlDerivedTableExpression GroupRows(SqlDerivedTableExpression result)
    {
        var paid = Assert.Single(result.SelectColumnCollection.SelectColumns, column => column.Alias == "Paid");
        var count = Assert.IsType<SqlDerivedTableExpression>(paid.ColumnExpression);
        // Count() over the rows: the rows are the FROM of the count, or the count itself when nothing was wrapped
        return count.FromSource.QuerySource as SqlDerivedTableExpression ?? count;
    }

    private static void AssertOnlyRows(SqlDerivedTableExpression rows)
    {
        Assert.IsType<SqlTableExpression>(rows.FromSource.QuerySource);
        Assert.Empty(rows.GroupByClause ?? []);
        Assert.Null(rows.HavingClause);
        Assert.Null(rows.OrderByClause);
        Assert.Null(rows.Top);
        Assert.False(rows.IsDistinct);
        Assert.Null(rows.RowOffset);
        Assert.Null(rows.RowsPerPage);
    }

    private static SqlExpression[] Conditions(SqlFilterClauseExpression? where)
        => Assert.IsType<SqlFilterClauseExpression>(where).FilterConditions.Select(condition => condition.Predicate).ToArray();

    private static void AssertKeyLink(SqlExpression condition, Guid outerAlias, Guid rowsAlias, string columnName)
    {
        var link = Assert.IsType<SqlBinaryExpression>(condition);
        Assert.Equal(SqlExpressionType.Equal, link.NodeType);
        AssertColumn(link.Left, outerAlias, columnName);
        AssertColumn(link.Right, rowsAlias, columnName);
    }

    // in C# the rows with a null key are a group of their own: the AST says "equal, two NULLs included" and the
    // translator picks how to write it
    private static void AssertNullSafeKeyLink(SqlExpression condition, Guid outerAlias, Guid rowsAlias, string columnName)
    {
        var link = Assert.IsType<SqlBinaryExpression>(condition);
        Assert.Equal(SqlExpressionType.NullSafeEqual, link.NodeType);
        AssertColumn(link.Left, outerAlias, columnName);
        AssertColumn(link.Right, rowsAlias, columnName);
    }

    private static void AssertColumn(SqlExpression expression, Guid alias, string columnName)
    {
        var column = Assert.IsType<SqlDataSourceColumnExpression>(expression);
        Assert.Equal((alias, columnName), (column.DataSourceAlias, column.ColumnName));
    }

    public sealed class Employee
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public int DepartmentId { get; set; }
        public int? ManagerId { get; set; }
    }
}
