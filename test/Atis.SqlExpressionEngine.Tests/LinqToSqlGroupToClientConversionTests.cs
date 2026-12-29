using System.Linq.Expressions;
using Atis.SqlExpressionEngine.ExpressionExtensions;
using Atis.SqlExpressionEngine.Services;
using Atis.SqlExpressionEngine.SqlExpressions;

namespace Atis.SqlExpressionEngine.Tests;

/// <summary>
///     A query that returns a whole group to the client stops with one clear <see cref="NotSupportedException"/>,
///     before conversion. SQL returns flat rows and <c>GROUP BY</c> keeps one row per key, so the rows of a group are
///     not in the result. Before, every spelling failed somewhere else with an internal error: <c>groups.ToList()</c>
///     and <c>groups.First()</c> wrote SQL with the key only and failed while the rows were read,
///     <c>Rows = g</c> and <c>Rows = g.ToList()</c> failed inside the converters. A group used inside the query is
///     not a group returned, so those queries convert as before.
/// </summary>
public class LinqToSqlGroupToClientConversionTests
{
    private static readonly EntityMetadata EmployeeMapping = new(
        typeof(Employee),
        new SqlTable("employees"),
        [
            new TableColumn("employee_id", nameof(Employee.Id), true),
            new TableColumn("employee_name", nameof(Employee.Name)),
            new TableColumn("department_id", nameof(Employee.DepartmentId))
        ],
        new Dictionary<string, NavigationInfo>(),
        new Dictionary<string, LambdaExpression>());

    private static IQueryable<Employee> Employees()
        => new EnumerableQuery<Employee>(new QueryRootExpression(typeof(Employee)));

    private static IQueryable<IGrouping<string, Employee>> Groups() => Employees().GroupBy(e => e.Name);

    private static Expression Call(string method, Expression source, params Expression[] arguments)
        => Expression.Call(typeof(Queryable), method, [typeof(IGrouping<string, Employee>)], [source, .. arguments]);

    private static Expression First(IQueryable query)
        => Expression.Call(typeof(Queryable), nameof(Queryable.First), [query.ElementType], query.Expression);

    // ---- The query returns groups ----

    public static TheoryData<string, Expression> QueriesOfGroups() => new()
    {
        { "groups.ToList()", Groups().Expression },
        { "groups.First()", Call(nameof(Queryable.First), Groups().Expression) },
        { "groups.FirstOrDefault(g => g.Key == \"Ann\")", Call(nameof(Queryable.FirstOrDefault), Groups().Expression,
            Expression.Quote((Expression<Func<IGrouping<string, Employee>, bool>>)(g => g.Key == "Ann"))) },
        { "groups.Single()", Call(nameof(Queryable.Single), Groups().Expression) },
        { "groups.Select(g => g)", Groups().Select(g => g).Expression },
        { "groups.Where(g => g.Count() > 1)", Groups().Where(g => g.Count() > 1).Expression },
        { "groups.OrderBy(g => g.Key).Take(2)", Groups().OrderBy(g => g.Key).Take(2).Expression },
    };

    [Theory]
    [MemberData(nameof(QueriesOfGroups))]
    public void Convert_QueryOfGroups_IsRefusedWithAClearMessage(string _, Expression query)
    {
        var error = Assert.Throws<NotSupportedException>(() => Convert(query));

        Assert.StartsWith("The query returns whole groups (IGrouping<String, Employee>) to the client, which is not supported.", error.Message);
        Assert.Contains("query.ToList().GroupBy(..)", error.Message);
    }

    [Fact]
    public void Convert_GroupsWithAnElementSelector_NamesTheElementType()
    {
        var error = Assert.Throws<NotSupportedException>(() => Convert(Employees().GroupBy(e => e.Name, e => e.Id).Expression));

        Assert.StartsWith("The query returns whole groups (IGrouping<String, Int32>) to the client", error.Message);
    }

    // ---- The last Select returns a group in a member ----

    public static TheoryData<string, Expression, string> ProjectionsOfAGroup() => new()
    {
        { "Rows = g", Groups().Select(g => new { g.Key, Rows = g }).Expression, "in member 'Rows' (g)" },
        { "Rows = g.ToList()", Groups().Select(g => new { g.Key, Rows = g.ToList() }).Expression, "in member 'Rows' (g.ToList())" },
        { "Rows = g.ToArray()", Groups().Select(g => new { g.Key, Rows = g.ToArray() }).Expression, "in member 'Rows' (g.ToArray())" },
        { "Rows = g.AsEnumerable()", Groups().Select(g => new { g.Key, Rows = g.AsEnumerable() }).Expression, "in member 'Rows' (g.AsEnumerable())" },
        { "new { g, Count }", Groups().Select(g => new { g, Count = g.Count() }).Expression, "in member 'g' (g)" },
        { "nested object", Groups().Select(g => new { g.Key, Inner = new { Rows = g.ToList() } }).Expression, "in member 'Rows' (g.ToList())" },
        { "member init", Groups().Select(g => new GroupDto { Key = g.Key, Rows = g.ToList() }).Expression, "in member 'Rows' (g.ToList())" },
        { "g.ToList() as the result", Groups().Select(g => g.ToList()).Expression, "as its result (g.ToList())" },
        { "after OrderBy and First", First(Groups().OrderBy(g => g.Key).Select(g => new { g.Key, Rows = g })), "in member 'Rows' (g)" },
    };

    [Theory]
    [MemberData(nameof(ProjectionsOfAGroup))]
    public void Convert_ProjectionOfAGroup_IsRefusedWithAClearMessage(string _, Expression query, string where)
    {
        var error = Assert.Throws<NotSupportedException>(() => Convert(query));

        Assert.StartsWith($"The projection returns a whole group to the client {where}, which is not supported.", error.Message);
        Assert.Contains("Select the key and aggregates instead", error.Message);
    }

    // ---- Select(g => g) in the middle of the query changes nothing, as in C# ----

    [Fact]
    public void Convert_IdentitySelectOverGroups_IsTheSameQueryWithoutIt()
    {
        // was: ArgumentNullException "projection" (the group, i.e. the grouped query itself, was applied as a projection)
        AssertSameSql(Groups().Select(g => g).Select(g => g.Key), Groups().Select(g => g.Key));
        AssertSameSql(
            Groups().Select(g => g).Where(g => g.Count() > 1).Select(g => new { g.Key, Count = g.Count() }),
            Groups().Where(g => g.Count() > 1).Select(g => new { g.Key, Count = g.Count() }));
        AssertSameSql(
            Groups().OrderBy(g => g.Key).Select(g => g).Select(g => g).Select(g => g.Key),
            Groups().OrderBy(g => g.Key).Select(g => g.Key));
    }

    [Fact]
    public void Convert_IdentitySelectOverRows_IsLeftAsItWas()
    {
        // only the group case is short-circuited; a row identity Select keeps its own handling
        var withIdentity = Convert(Employees().Select(e => e).Select(e => e.Name).Expression).ToString();

        Assert.Contains("select", withIdentity);
        Assert.NotEqual(Convert(Employees().Select(e => e.Name).Expression).ToString(), withIdentity);
    }

    private static void AssertSameSql(IQueryable actual, IQueryable expected)
        => Assert.Equal(Renumbered(Convert(expected.Expression).ToString()), Renumbered(Convert(actual.Expression).ToString()));

    // alias numbers count up across conversions, so they are renumbered in the order they appear
    private static string Renumbered(string sql)
    {
        var aliases = new Dictionary<string, string>();
        return System.Text.RegularExpressions.Regex.Replace(sql, @"\bt_\d+\b",
            m => aliases.TryGetValue(m.Value, out var name) ? name : aliases[m.Value] = $"t_{aliases.Count + 1}");
    }

    // ---- A group used inside the query is not returned, so these convert as before ----

    [Fact]
    public void Convert_KeyAndAggregates_StillConverts()
        => Assert.IsType<SqlDerivedTableExpression>(Convert(Groups().Select(g => new { g.Key, Count = g.Count(), Top = g.Max(x => x.Id) }).Expression));

    [Fact]
    public void Convert_CountAndAnyOfGroups_StillConvert()
    {
        Assert.IsType<SqlDerivedTableExpression>(Convert(Call(nameof(Queryable.Count), Groups().Expression)));
        Assert.IsType<SqlExistsExpression>(Convert(Call(nameof(Queryable.Any), Groups().Expression)));
    }

    [Fact]
    public void Convert_SelectManyOverGroups_StillConverts()
        => Assert.IsType<SqlDerivedTableExpression>(Convert(Groups().SelectMany(g => g).Expression));

    [Fact]
    public void Convert_RowsOfTheGroupReadAsAQuery_AreLeftToTheChildQueryCheck()
    {
        // g.Where(..).ToList() is a query over the group, not the group itself; ChildQueryExtractor refuses it later
        Assert.IsType<SqlDerivedTableExpression>(Convert(Groups().Select(g => new { g.Key, Rows = g.Where(x => x.Id > 1).ToList() }).Expression));
        Assert.IsType<SqlDerivedTableExpression>(Convert(Groups().Select(g => new { g.Key, Names = g.Select(x => x.Name).ToList() }).Expression));
    }

    [Fact]
    public void Convert_AGroupInsideASubQuery_IsNotChecked()
    {
        // the groups of the sub query are read by Any, so nothing is returned as a group; the sub query is put in
        // place of gs, as the ORM's preprocessors do with a query captured in a variable
        Expression<Func<IQueryable<IGrouping<string, Employee>>, Employee, bool>> template =
            (gs, x) => gs.Where(g => g.Key == x.Name && g.Count() > 1).Any();
        var predicate = Expression.Lambda<Func<Employee, bool>>(
            new ParameterReplacer(template.Parameters[0], Groups().Expression).Visit(template.Body), template.Parameters[1]);

        Assert.IsType<SqlDerivedTableExpression>(Convert(Employees().Where(predicate).Expression));
    }

    private sealed class ParameterReplacer(ParameterExpression parameter, Expression replacement) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node)
            => node == parameter ? replacement : base.VisitParameter(node);
    }

    private static SqlExpression Convert(Expression query) => LinqToSqlTestConverter.Convert(query, EmployeeMapping);

    public sealed class Employee
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public int DepartmentId { get; set; }
    }

    public sealed class GroupDto
    {
        public string Key { get; set; } = "";
        public List<Employee> Rows { get; set; } = [];
    }
}
