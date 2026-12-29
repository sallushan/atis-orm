using System.Linq.Expressions;
using Atis.SqlExpressionEngine.ExpressionExtensions;
using Atis.SqlExpressionEngine.Preprocessors;
using Atis.SqlExpressionEngine.Services;
using Atis.SqlExpressionEngine.SqlExpressions;

namespace Atis.SqlExpressionEngine.Tests;

/// <summary>
///     A query method whose lambda reads the groups, e.g. <c>groups.Count(g =&gt; g.Count() &gt; 1)</c> or
///     <c>groups.Max(g =&gt; g.Count())</c>. The converters of these methods read their lambda parameter as a row, so
///     <see cref="GroupLambdaRewriterPreprocessor"/> moves the lambda into a <c>Where</c> / <c>Select</c> first
///     (<c>groups.Where(g =&gt; ...).Count()</c>), which already reads <c>g</c> as a group. A condition on the groups
///     must reach HAVING, also when the groups were ordered first. Rows are checked on SQL Server by
///     <c>GroupLambdaQueryMethodExecutionTests</c> in the old test project.
/// </summary>
public class LinqToSqlGroupLambdaRewriterTests
{
    private static readonly EntityMetadata EmployeeMapping = new(
        typeof(Employee),
        new SqlTable("employees"),
        [
            new TableColumn("employee_id", nameof(Employee.Id), true),
            new TableColumn("employee_name", nameof(Employee.Name)),
            new TableColumn("department_id", nameof(Employee.DepartmentId)),
            new TableColumn("salary", nameof(Employee.Salary))
        ],
        new Dictionary<string, NavigationInfo>(),
        new Dictionary<string, LambdaExpression>());

    private static IQueryable<Employee> Employees()
        => new EnumerableQuery<Employee>(new QueryRootExpression(typeof(Employee)));

    private static IQueryable<IGrouping<int, Employee>> Groups() => Employees().GroupBy(e => e.DepartmentId);

    // ---- the rewrite ----

    [Theory]
    [InlineData(nameof(Queryable.Count))]
    [InlineData(nameof(Queryable.LongCount))]
    [InlineData(nameof(Queryable.Any))]
    [InlineData(nameof(Queryable.First))]
    [InlineData(nameof(Queryable.FirstOrDefault))]
    [InlineData(nameof(Queryable.Single))]
    [InlineData(nameof(Queryable.SingleOrDefault))]
    [InlineData(nameof(Queryable.Last))]
    [InlineData(nameof(Queryable.LastOrDefault))]
    public void Rewrite_PredicateOverGroups_MovesIntoAWhere(string method)
    {
        Expression<Func<IGrouping<int, Employee>, bool>> predicate = g => g.Count() > 1;
        var call = CallWithLambda(typeof(Queryable), method, Groups().Expression, Expression.Quote(predicate), typeof(IGrouping<int, Employee>));

        var result = Assert.IsAssignableFrom<MethodCallExpression>(Run(call));

        Assert.Equal(method, result.Method.Name);
        Assert.Equal(call.Method.ReturnType, result.Method.ReturnType);
        var where = Assert.IsAssignableFrom<MethodCallExpression>(Assert.Single(result.Arguments));
        Assert.Equal((typeof(Queryable), nameof(Queryable.Where)), (where.Method.DeclaringType, where.Method.Name));
        // the caller's own source and lambda nodes are reused
        Assert.Same(call.Arguments[0], where.Arguments[0]);
        Assert.Same(call.Arguments[1], where.Arguments[1]);
    }

    [Fact]
    public void Rewrite_MaxOverGroups_MovesTheSelectorIntoASelect()
    {
        var tested = OnGroups(gs => gs.Max(g => g.Count()));

        var result = Assert.IsAssignableFrom<MethodCallExpression>(Run(tested));

        Assert.Equal(nameof(Queryable.Max), result.Method.Name);
        var select = Assert.IsAssignableFrom<MethodCallExpression>(Assert.Single(result.Arguments));
        Assert.Equal(nameof(Queryable.Select), select.Method.Name);
        Assert.Equal([typeof(IGrouping<int, Employee>), typeof(int)], select.Method.GetGenericArguments());
    }

    [Fact]
    public void Rewrite_SumOfDecimals_PicksTheDecimalOverload()
    {
        var tested = OnGroups(gs => gs.Sum(g => g.Sum(x => x.Salary)));

        var result = Assert.IsAssignableFrom<MethodCallExpression>(Run(tested));

        Assert.Equal(nameof(Queryable.Sum), result.Method.Name);
        Assert.Equal(typeof(IQueryable<decimal>), result.Method.GetParameters()[0].ParameterType);
        Assert.Equal(typeof(decimal), result.Type);
    }

    [Fact]
    public void Rewrite_AverageOfInts_KeepsTheDoubleResult()
    {
        var tested = OnGroups(gs => gs.Average(g => g.Count()));

        var result = Assert.IsAssignableFrom<MethodCallExpression>(Run(tested));

        Assert.Equal(typeof(IQueryable<int>), result.Method.GetParameters()[0].ParameterType);
        Assert.Equal(typeof(double), result.Type);
    }

    [Fact]
    public void Rewrite_NullableSelector_PicksTheNullableOverload()
    {
        var tested = OnGroups(gs => gs.Max(g => (int?)g.Count()));

        var result = Assert.IsAssignableFrom<MethodCallExpression>(Run(tested));

        Assert.Equal(typeof(int?), result.Type);
    }

    [Fact]
    public void Rewrite_EnumerableOverGroups_UsesEnumerableWhere()
    {
        IEnumerable<IGrouping<int, Employee>> groups = Array.Empty<IGrouping<int, Employee>>();
        var tested = Expr(() => groups.Count(g => g.Count() > 1));

        var result = Assert.IsAssignableFrom<MethodCallExpression>(Run(tested));

        Assert.Equal((typeof(Enumerable), nameof(Enumerable.Count)), (result.Method.DeclaringType, result.Method.Name));
        var where = Assert.IsAssignableFrom<MethodCallExpression>(Assert.Single(result.Arguments));
        Assert.Equal((typeof(Enumerable), nameof(Enumerable.Where)), (where.Method.DeclaringType, where.Method.Name));
    }

    [Fact]
    public void Rewrite_InsideAProjection_IsRewrittenInsideTheLambda()
    {
        var departments = Employees();
        var tested = Employees().Select(e => new
        {
            e.Id,
            BigGroups = departments.GroupBy(d => d.DepartmentId).Count(g => g.Count() > 1)
        });

        var result = Run(tested.Expression);

        var counts = Find<MethodCallExpression>(result).Where(call => call.Method.Name == nameof(Queryable.Count) && call.Method.DeclaringType == typeof(Queryable)).ToArray();
        Assert.Single(counts);
        Assert.Single(counts[0].Arguments);
    }

    // ---- what it leaves alone ----

    [Fact]
    public void Rewrite_PredicateOverRows_IsLeftAlone()
    {
        var tested = Expr(() => Employees().Count(e => e.Id > 1));

        Assert.Same(tested, Run(tested));
    }

    [Fact]
    public void Rewrite_PredicateOverTheRowsOfOneGroup_IsLeftAlone()
    {
        // g.Count(x => ...) counts the rows of one group: the lambda reads rows, not groups
        var tested = Groups().Select(g => g.Count(x => x.Id > 1));

        Assert.Same(tested.Expression, Run(tested.Expression));
    }

    [Fact]
    public void Rewrite_MethodWithoutALambda_IsLeftAlone()
    {
        var tested = OnGroups(gs => gs.Count());

        Assert.Same(tested, Run(tested));
    }

    [Fact]
    public void Rewrite_WhereOverGroups_IsLeftAlone()
    {
        var tested = Groups().Where(g => g.Count() > 1);

        Assert.Same(tested.Expression, Run(tested.Expression));
    }

    [Fact]
    public void Rewrite_OtherMethodWithAGroupLambda_IsLeftAlone()
    {
        // All is turned into !Any(..) by AllToAnyRewriterPreprocessor, not here
        var tested = OnGroups(gs => gs.All(g => g.Count() > 1));

        Assert.Same(tested, Run(tested));
    }

    [Fact]
    public void Rewrite_RunTwice_FindsNothingLeftToRewrite()
    {
        var once = Run(OnGroups(gs => gs.Count(g => g.Count() > 1)));

        Assert.Same(once, Run(once));
    }

    // ---- converted: the condition on the groups reaches HAVING ----

    [Fact]
    public void Convert_CountOfGroupsWithACondition_PutsTheConditionInHaving()
    {
        var text = Convert(OnGroups(gs => gs.Count(g => g.Count() > 1)), preprocess: true);

        Assert.Contains("having (Count(", text);
        Assert.DoesNotContain("where", text);
        Assert.Contains("group by", text);
    }

    [Fact]
    public void Convert_MaxOfGroupCounts_TakesTheMaxOverTheCountPerGroup()
    {
        var text = Convert(OnGroups(gs => gs.Max(g => g.Count())), preprocess: true);

        // Max over a derived table that holds one Count per group
        Assert.Contains("Max(", text);
        Assert.Contains("Count(", text);
        Assert.True(text.IndexOf("Max(", StringComparison.Ordinal) < text.IndexOf("Count(", StringComparison.Ordinal), text);
    }

    [Fact]
    public void Convert_WhereOnOrderedGroups_PutsTheConditionInHaving()
    {
        // the source of the Where is OrderBy, not GroupBy: the group lambda parameter still says "groups"
        var text = Convert(Groups().OrderBy(g => g.Key).Where(g => g.Count() > 1).Select(g => g.Key).Expression, preprocess: false);

        Assert.True(text.Contains("having (Count(") && !text.Contains("where"), text);
    }

    [Fact]
    public void Convert_CountOnOrderedGroupsWithACondition_PutsTheConditionInHaving()
    {
        // First(g => ..) on groups is rewritten the same way, but it returns a whole group, which is refused
        var text = Convert(OnGroups(gs => gs.OrderBy(g => g.Key).Count(g => g.Count() > 1)), preprocess: true);

        Assert.Contains("having (Count(", text);
        Assert.DoesNotContain("where", text);
    }

    // ---- helpers ----

    private static Expression Expr<T>(Expression<Func<T>> body) => body.Body;

    // the body of the lambda with gs replaced by the GroupBy query, so the groups are a real query root
    private static Expression OnGroups<T>(Expression<Func<IQueryable<IGrouping<int, Employee>>, T>> body)
        => new Replace(body.Parameters[0], Groups().Expression).Visit(body.Body)!;

    private sealed class Replace(ParameterExpression from, Expression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;
    }

    private static MethodCallExpression CallWithLambda(Type declaringType, string name, Expression source, Expression lambda, Type elementType)
    {
        var method = declaringType.GetMethods()
            .Single(m => m.Name == name && m.GetParameters().Length == 2 && m.GetGenericArguments().Length == 1 && typeof(LambdaExpression).IsAssignableFrom(m.GetParameters()[1].ParameterType))
            .MakeGenericMethod(elementType);
        return Expression.Call(method, source, lambda);
    }

    private static Expression Run(Expression expression)
    {
        var preprocessor = new GroupLambdaRewriterPreprocessor();
        preprocessor.Initialize();
        return preprocessor.Preprocess(expression);
    }

    private static string Convert(Expression expression, bool preprocess)
    {
        if (preprocess)
            expression = Run(expression);
        return LinqToSqlTestConverter.Convert(expression, EmployeeMapping).ToString();
    }

    private static IReadOnlyList<T> Find<T>(Expression expression) where T : Expression
    {
        var finder = new Finder<T>();
        finder.Visit(expression);
        return finder.Found;
    }

    private sealed class Finder<T> : ExpressionVisitor where T : Expression
    {
        public List<T> Found { get; } = [];

        public override Expression? Visit(Expression? node)
        {
            if (node is T match)
                this.Found.Add(match);
            return base.Visit(node);
        }
    }

    public sealed class Employee
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public int DepartmentId { get; set; }
        public decimal Salary { get; set; }
    }
}
