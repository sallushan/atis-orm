using System.Linq.Expressions;
using Atis.Expressions;
using Atis.SqlExpressionEngine.Abstractions;
using Atis.SqlExpressionEngine.ExpressionExtensions;
using Atis.SqlExpressionEngine.Services;
using Atis.SqlExpressionEngine.SqlExpressions;
using Atis.SqlExpressionEngine.Visitors;

namespace Atis.SqlExpressionEngine.Tests;

/// <summary>
///     The navigation converters fed by the real preprocessors. The queries are written the way a user writes them
///     (<c>e.Department.Title</c>), the engine's own <c>NavigateToOnePreprocessor</c> and
///     <c>NavigateToManyPreprocessor</c> turn them into the navigation nodes, and the converter turns those into SQL.
///     No ORM layer is involved. <see cref="LinqToSqlNavigationConversionTests"/> builds the same nodes by hand;
///     the "contract" tests here pin that those hand-built nodes are what the preprocessor really produces.
/// </summary>
public class LinqToSqlNavigationPreprocessedConversionTests
{
    private static readonly EntityMetadata EmployeeMapping = Entity<Employee>("employees",
        [
            new TableColumn("employee_id", nameof(Employee.Id)),
            new TableColumn("department_id", nameof(Employee.DepartmentId)),
            new TableColumn("employee_name", nameof(Employee.Name))
        ],
        new Dictionary<string, NavigationInfo>
        {
            [nameof(Employee.Department)] = new(
                NavigationType.ToParent,
                (Expression<Func<Department, Employee, bool>>)((d, e) => d.Id == e.DepartmentId),
                JoinedSource<Employee, Department>(),
                nameof(Employee.Department)),
            [nameof(Employee.Badge)] = new(
                NavigationType.ToSingleChild,
                (Expression<Func<Employee, Badge, bool>>)((e, b) => e.Id == b.EmployeeId),
                JoinedSource<Employee, Badge>(),
                nameof(Employee.Badge)),
            [nameof(Employee.Manager)] = new(
                NavigationType.ToParentOptional,
                (Expression<Func<Employee, Employee, bool>>)((m, e) => m.Id == e.DepartmentId),
                JoinedSource<Employee, Employee>(),
                nameof(Employee.Manager)),
            [nameof(Employee.Teammates)] = new(
                NavigationType.ToChildren,
                (Expression<Func<Employee, Employee, bool>>)((e, t) => e.Id == t.DepartmentId),
                JoinedSource<Employee, Employee>(),
                nameof(Employee.Teammates))
        });

    private static readonly EntityMetadata DepartmentMapping = Entity<Department>("departments",
        [
            new TableColumn("dept_id", nameof(Department.Id)),
            new TableColumn("dept_title", nameof(Department.Title)),
            new TableColumn("dept_region_id", nameof(Department.RegionId))
        ],
        new Dictionary<string, NavigationInfo>
        {
            [nameof(Department.Region)] = new(
                NavigationType.ToParent,
                (Expression<Func<Region, Department, bool>>)((r, d) => r.Id == d.RegionId),
                JoinedSource<Department, Region>(),
                nameof(Department.Region))
        });

    private static readonly EntityMetadata RegionMapping = Entity<Region>("regions",
        [
            new TableColumn("region_id", nameof(Region.Id)),
            new TableColumn("region_name", nameof(Region.Name))
        ]);

    private static readonly EntityMetadata BadgeMapping = Entity<Badge>("badges",
        [
            new TableColumn("badge_id", nameof(Badge.Id)),
            new TableColumn("badge_employee_id", nameof(Badge.EmployeeId)),
            new TableColumn("badge_code", nameof(Badge.Code))
        ]);

    private static readonly EntityMetadata[] Mappings = [EmployeeMapping, DepartmentMapping, RegionMapping, BadgeMapping];

    private readonly VariableIdentityProvider identityProvider = new();

    private static IQueryable<Employee> Employees()
        => new EnumerableQuery<Employee>(new QueryRootExpression(typeof(Employee)));

    // ---- contract: what the preprocessor leaves for the converter ----

    [Fact]
    public void Preprocess_NavigationInASelect_WrapsTheSelectSourceInOneNavigationJoinCall()
    {
        var tested = Employees().Select(e => new Row { Id = e.Id, Title = e.Department.Title });

        var preprocessed = Preprocess(tested.Expression);

        var select = Assert.IsAssignableFrom<MethodCallExpression>(preprocessed);
        var call = Assert.IsType<NavigationJoinCallExpression>(select.Arguments[0]);
        Assert.IsType<QueryRootExpression>(call.QuerySource);
        Assert.Equal("Department", call.NavigationProperty);
        Assert.Equal(SqlJoinType.Inner, call.SqlJoinType);
        Assert.Equal(NavigationType.ToParent, call.NavigationType);
        Assert.Same(EmployeeMapping.Navigations["Department"].JoinedSource, call.JoinedDataSource);
        Assert.Same(EmployeeMapping.Navigations["Department"].JoinCondition, call.JoinCondition);
        // the parent is the select's own row, passed through an identity lambda
        var parent = Assert.IsAssignableFrom<LambdaExpression>(call.ParentSelection);
        Assert.Same(parent.Parameters[0], parent.Body);
    }

    [Fact]
    public void Preprocess_NavigationInASelect_ReplacesThePropertyReadWithANavigationMember()
    {
        var tested = Employees().Select(e => new Row { Id = e.Id, Title = e.Department.Title });

        var preprocessed = Preprocess(tested.Expression);

        var members = new NavigationMemberFinder();
        members.Visit(preprocessed);
        var member = Assert.Single(members.Found);
        Assert.Equal("Department", member.NavigationProperty);
        Assert.Equal(typeof(Department), member.Type);
        Assert.IsAssignableFrom<ParameterExpression>(member.Expression);
    }

    [Fact]
    public void Preprocess_SecondLevelNavigation_StacksTwoCallsAndUsesTheFirstAsTheParentOfTheSecond()
    {
        var tested = Employees().Select(e => new Row { Id = e.Id, RegionName = e.Department.Region.Name });

        var preprocessed = Preprocess(tested.Expression);

        var outer = Assert.IsType<NavigationJoinCallExpression>(Assert.IsAssignableFrom<MethodCallExpression>(preprocessed).Arguments[0]);
        var inner = Assert.IsType<NavigationJoinCallExpression>(outer.QuerySource);
        Assert.Equal(["Department", "Region"], new[] { inner.NavigationProperty, outer.NavigationProperty });
        // the second call reads its parent through the first navigation
        var parentBody = Assert.IsType<NavigationMemberExpression>(outer.ParentSelection.Body);
        Assert.Equal("Department", parentBody.NavigationProperty);
        Assert.Same(outer.ParentSelection.Parameters[0], parentBody.Expression);
    }

    [Fact]
    public void Preprocess_TheSameNavigationReadInTwoQueryMethods_AddsACallForEachAndLeavesTheDedupeToTheConverter()
    {
        var tested = Employees().Where(e => e.Department.Id > 1).Select(e => new Row { Title = e.Department.Title });

        var preprocessed = Preprocess(tested.Expression);

        // one call under the Where and one under the Select (which sits on the Where): both are the same navigation
        var finder = new CallFinder();
        finder.Visit(preprocessed);
        Assert.Equal(2, finder.Found.Count);
        Assert.All(finder.Found, call => Assert.Equal("Department", call.NavigationProperty));
    }

    [Fact]
    public void Preprocess_TheSameNavigationReadTwiceInOneQueryMethod_AddsOneCall()
    {
        var tested = Employees().Select(e => new Row { Id = e.Department.Id, Title = e.Department.Title });

        var preprocessed = Preprocess(tested.Expression);

        var finder = new CallFinder();
        finder.Visit(preprocessed);
        Assert.Single(finder.Found);
    }

    [Fact]
    public void Preprocess_TwoNavigationsOfTheSameRow_StackTwoCallsInTheOrderTheyAreRead()
    {
        var tested = Employees().Select(e => new Row { Title = e.Department.Title, Code = e.Badge.Code });

        var preprocessed = Preprocess(tested.Expression);

        var outer = Assert.IsType<NavigationJoinCallExpression>(Assert.IsAssignableFrom<MethodCallExpression>(preprocessed).Arguments[0]);
        var inner = Assert.IsType<NavigationJoinCallExpression>(outer.QuerySource);
        Assert.Equal(["Department", "Badge"], new[] { inner.NavigationProperty, outer.NavigationProperty });
    }

    [Fact]
    public void Preprocess_InnerNavigationAfterALeftOne_BecomesLeft()
    {
        // Badge is a to-single-child (left), Department is a to-parent (inner): inner after left is turned into left
        var tested = Employees().Select(e => new Row { Code = e.Badge.Code, Title = e.Department.Title });

        var preprocessed = Preprocess(tested.Expression);

        var outer = Assert.IsType<NavigationJoinCallExpression>(Assert.IsAssignableFrom<MethodCallExpression>(preprocessed).Arguments[0]);
        var inner = Assert.IsType<NavigationJoinCallExpression>(outer.QuerySource);
        Assert.Equal(SqlJoinType.Left, inner.SqlJoinType);
        Assert.Equal(SqlJoinType.Left, outer.SqlJoinType);
    }

    [Theory]
    [InlineData(nameof(Employee.Department), SqlJoinType.Inner)]
    [InlineData(nameof(Employee.Manager), SqlJoinType.Left)]
    [InlineData(nameof(Employee.Badge), SqlJoinType.Left)]
    public void Preprocess_JoinType_FollowsTheNavigationType(string property, SqlJoinType expected)
    {
        var parameter = Expression.Parameter(typeof(Employee), "e");
        var read = Expression.Property(parameter, property);
        var select = Select(Employees().Expression, Expression.Lambda<Func<Employee, object>>(Expression.Convert(read, typeof(object)), parameter));

        var preprocessed = Preprocess(select);

        var call = Assert.IsType<NavigationJoinCallExpression>(Assert.IsAssignableFrom<MethodCallExpression>(preprocessed).Arguments[0]);
        Assert.Equal(expected, call.SqlJoinType);
    }

    [Fact]
    public void Preprocess_PropertyThatIsNotANavigation_LeavesTheTreeAlone()
    {
        var tested = Employees().Select(e => new Row { Id = e.Id });

        Assert.Same(tested.Expression, Preprocess(tested.Expression));
    }

    [Fact]
    public void Preprocess_ToChildrenNavigation_BecomesASubQueryNavigationAndNotAJoinCall()
    {
        var tested = Employees().Select(e => new Row { Id = e.Id, Count = e.Teammates.Count() });

        var preprocessed = Preprocess(tested.Expression);

        var calls = new CallFinder();
        calls.Visit(preprocessed);
        Assert.Empty(calls.Found);
        var subQueries = new SubQueryFinder();
        subQueries.Visit(preprocessed);
        Assert.Equal("Teammates", Assert.Single(subQueries.Found).NavigationProperty);
    }

    [Fact]
    public void Convert_ToChildrenNavigationCounted_ReadsTheChildQueryInsideTheSelect()
    {
        var result = ConvertQuery(Employees().Select(e => new Row { Id = e.Id, Count = e.Teammates.Count() }));

        Assert.Equal(["Id", "Count"], Aliases(result));
        Assert.Empty(result.Joins);
        AssertTable(result.FromSource.QuerySource, "employees");
    }

    [Fact]
    public void Preprocess_RunTwice_ChangesNothingTheSecondTime()
    {
        var once = Preprocess(Employees().Select(e => new Row { Id = e.Id, RegionName = e.Department.Region.Name }).Expression);

        var twice = LinqToSqlTestConverter.PreprocessNavigations(once, Mappings);

        Assert.Same(once, twice);
    }

    // ---- preprocessed, then converted ----

    [Fact]
    public void Convert_NavigationInASelect_AddsTheJoinAndReadsTheColumnFromIt()
    {
        var result = ConvertQuery(Employees().Select(e => new Row { Id = e.Id, Title = e.Department.Title }));

        var join = Assert.Single(result.Joins);
        Assert.Equal(SqlJoinType.Inner, join.JoinType);
        Assert.True(join.IsNavigationJoin);
        Assert.Equal("Department", join.JoinName);
        AssertTable(join.QuerySource, "departments");
        AssertTable(result.FromSource.QuerySource, "employees");
        Assert.Equal(["Id", "Title"], Aliases(result));
        AssertColumn(Column(result, "Id"), result.FromSource.Alias, "employee_id");
        AssertColumn(Column(result, "Title"), join.Alias, "dept_title");
    }

    [Fact]
    public void Convert_ToParentNavigation_BindsTheJoinedSourceFirstAndTheParentSecond()
    {
        var result = ConvertQuery(Employees().Select(e => new Row { Title = e.Department.Title }));

        var join = Assert.Single(result.Joins);
        var condition = Assert.IsType<SqlBinaryExpression>(join.JoinCondition);
        AssertColumn(condition.Left, join.Alias, "dept_id");
        AssertColumn(condition.Right, result.FromSource.Alias, "department_id");
    }

    [Fact]
    public void Convert_ToSingleChildNavigation_BindsTheParentFirstAndTheJoinedSourceSecond()
    {
        var result = ConvertQuery(Employees().Select(e => new Row { Code = e.Badge.Code }));

        var join = Assert.Single(result.Joins);
        Assert.Equal(SqlJoinType.Left, join.JoinType);
        var condition = Assert.IsType<SqlBinaryExpression>(join.JoinCondition);
        AssertColumn(condition.Left, result.FromSource.Alias, "employee_id");
        AssertColumn(condition.Right, join.Alias, "badge_employee_id");
    }

    [Fact]
    public void Convert_ToParentOptionalSelfNavigation_JoinsTheSameTableUnderADifferentAlias()
    {
        var result = ConvertQuery(Employees().Select(e => new Row { Id = e.Id, Title = e.Manager.Name }));

        var join = Assert.Single(result.Joins);
        Assert.Equal(SqlJoinType.Left, join.JoinType);
        Assert.Equal("Manager", join.JoinName);
        AssertTable(join.QuerySource, "employees");
        Assert.NotEqual(result.FromSource.Alias, join.Alias);
        AssertColumn(Column(result, "Id"), result.FromSource.Alias, "employee_id");
        AssertColumn(Column(result, "Title"), join.Alias, "employee_name");
    }

    [Fact]
    public void Convert_SecondLevelNavigation_JoinsInOrderAndTheSecondConditionReadsTheFirstJoin()
    {
        var result = ConvertQuery(Employees().Select(e => new Row { Id = e.Id, Title = e.Department.Title, RegionName = e.Department.Region.Name }));

        Assert.Equal(["Department", "Region"], result.Joins.Select(x => x.JoinName));
        var department = result.Joins[0];
        var region = result.Joins[1];
        var condition = Assert.IsType<SqlBinaryExpression>(region.JoinCondition);
        AssertColumn(condition.Left, region.Alias, "region_id");
        AssertColumn(condition.Right, department.Alias, "dept_region_id");
        Assert.Equal(["Id", "Title", "RegionName"], Aliases(result));
        AssertColumn(Column(result, "RegionName"), region.Alias, "region_name");
    }

    [Fact]
    public void Convert_NavigationInAWhereAndInASelect_UsesOneJoin()
    {
        var result = ConvertQuery(Employees().Where(e => e.Department.Id > 1).Select(e => new Row { Title = e.Department.Title }));

        var join = Assert.Single(result.Joins);
        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        AssertColumn(predicate.Left, join.Alias, "dept_id");
        AssertColumn(Column(result, "Title"), join.Alias, "dept_title");
    }

    [Fact]
    public void Convert_WholeNavigatedEntityInASelect_SelectsAllItsColumnsFromTheJoin()
    {
        var result = ConvertQuery(Employees().Select(e => e.Department));

        Assert.Equal(["Id", "Title", "RegionId"], Aliases(result));
        var join = Assert.Single(result.Joins);
        AssertColumn(Column(result, "Title"), join.Alias, "dept_title");
    }

    [Fact]
    public void Convert_NavigationsInsideNestedAnonymousShapes_FlattenToLeafNames()
    {
        var result = ConvertQuery(Employees().Select(e => new { e.Id, Inner = new { Dept = e.Department.Title, Deep = new { Reg = e.Department.Region.Name } } }));

        Assert.Equal(["Id", "Dept", "Reg"], Aliases(result));
        Assert.Equal(["Department", "Region"], result.Joins.Select(x => x.JoinName));
        AssertColumn(Column(result, "Dept"), result.Joins[0].Alias, "dept_title");
        AssertColumn(Column(result, "Reg"), result.Joins[1].Alias, "region_name");
    }

    [Fact]
    public void Convert_NavigationAfterATake_JoinsOutsideTheLimitedSource()
    {
        var result = ConvertQuery(Employees().Take(5).Select(e => new Row { Id = e.Id, Title = e.Department.Title }));

        var inner = Assert.IsType<SqlDerivedTableExpression>(result.FromSource.QuerySource);
        Assert.Equal(5, inner.Top);
        var join = Assert.Single(result.Joins);
        AssertColumn(Assert.IsType<SqlBinaryExpression>(join.JoinCondition).Right, result.FromSource.Alias, "DepartmentId");
    }

    [Fact]
    public void Convert_NavigationInAWhereAfterATake_StillJoinsOutsideTheLimitedSource()
    {
        var result = ConvertQuery(Employees().Take(5).Where(e => e.Department.Id > 1).Select(e => new Row { Id = e.Id }));

        var inner = Assert.IsType<SqlDerivedTableExpression>(result.FromSource.QuerySource);
        Assert.Equal(5, inner.Top);
        Assert.Equal("Department", Assert.Single(result.Joins).JoinName);
        Assert.Single(result.WhereClause.FilterConditions);
    }

    [Fact]
    public void Convert_CapturedVariableInAWhereOverANavigation_KeepsItsIdentityAndValue()
    {
        var wanted = 3;
        var tested = Employees().Where(e => e.Department.Id == wanted).Select(e => new Row { Id = e.Id });

        var result = ConvertQuery(tested, identityProvider);

        var join = Assert.Single(result.Joins);
        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        AssertColumn(predicate.Left, join.Alias, "dept_id");
        var parameter = Assert.IsType<SqlParameterExpression>(predicate.Right);
        Assert.Equal(3, parameter.Value);
        Assert.Equal(identityProvider.GetIdentity(FindMember(tested.Expression, nameof(wanted)).First()), parameter.Identity);
    }

    [Fact]
    public void Convert_TwoVariablesOverNavigations_KeepTwoIdentities()
    {
        var low = 1;
        var high = 1;
        var tested = Employees().Where(e => e.Department.Id > low && e.Department.RegionId < high).Select(e => new Row { Id = e.Id });

        var result = ConvertQuery(tested, identityProvider);

        var parameters = new ParameterCollector();
        parameters.Visit(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        Assert.Equal(2, parameters.Found.Count);
        Assert.NotEqual(parameters.Found[0].Identity, parameters.Found[1].Identity);
        Assert.Single(result.Joins);
    }

    [Fact]
    public void Convert_PreprocessedAndHandBuilt_ProduceTheSameShape()
    {
        var preprocessed = ConvertQuery(Employees().Select(e => new Row { Id = e.Id, Title = e.Department.Title }));

        var handBuiltSource = new NavigationJoinCallExpression(
            new QueryRootExpression(typeof(Employee)),
            (Expression<Func<Employee, Employee>>)(e => e),
            "Department",
            EmployeeMapping.Navigations["Department"].JoinedSource,
            EmployeeMapping.Navigations["Department"].JoinCondition,
            SqlJoinType.Inner,
            NavigationType.ToParent);
        var parameter = Expression.Parameter(typeof(Employee), "e");
        var handBuilt = ConvertQuery(Select(handBuiltSource, Expression.Lambda<Func<Employee, Row>>(
            Expression.MemberInit(Expression.New(typeof(Row)),
                Expression.Bind(typeof(Row).GetProperty(nameof(Row.Id))!, Expression.Property(parameter, nameof(Employee.Id))),
                Expression.Bind(typeof(Row).GetProperty(nameof(Row.Title))!,
                    Expression.Property(new NavigationMemberExpression(parameter, "Department", typeof(Department)), nameof(Department.Title)))),
            parameter)));

        Assert.Equal(Describe(handBuilt), Describe(preprocessed));
    }

    // ---- helpers ----

    private static EntityMetadata Entity<T>(string table, TableColumn[] columns, Dictionary<string, NavigationInfo>? navigations = null)
        => new(typeof(T), new SqlTable(table), columns,
            navigations ?? new Dictionary<string, NavigationInfo>(), new Dictionary<string, LambdaExpression>());

    /// <summary>The joined source of a navigation: <c>parent =&gt; (query root of the joined type)</c>.</summary>
    private static LambdaExpression JoinedSource<TParent, TJoined>()
        => Expression.Lambda(new QueryRootExpression(typeof(TJoined)), Expression.Parameter(typeof(TParent), "p"));

    private static Expression Preprocess(Expression expression)
        => LinqToSqlTestConverter.PreprocessNavigations(expression, Mappings);

    private static Expression Select<TIn, TOut>(Expression source, Expression<Func<TIn, TOut>> selector)
        => Expression.Call(typeof(Queryable), nameof(Queryable.Select), [typeof(TIn), typeof(TOut)], source, Expression.Quote(selector));

    private static Expression Select(Expression source, LambdaExpression selector)
        => Expression.Call(typeof(Queryable), nameof(Queryable.Select),
            [selector.Parameters[0].Type, selector.ReturnType], source, Expression.Quote(selector));

    private static SqlDerivedTableExpression ConvertQuery(IQueryable query, IVariableIdentityProvider? provider = null)
        => ConvertQuery(query.Expression, provider);

    private static SqlDerivedTableExpression ConvertQuery(Expression expression, IVariableIdentityProvider? provider = null)
        => Assert.IsType<SqlDerivedTableExpression>(
            LinqToSqlTestConverter.ConvertWithMappings(
                expression is NavigationJoinCallExpression || ContainsCall(expression) ? expression : Preprocess(expression),
                Mappings, provider));

    // a tree that already holds navigation join calls was built by hand, so it must not be preprocessed again
    private static bool ContainsCall(Expression expression)
    {
        var finder = new CallFinder();
        finder.Visit(expression);
        return finder.Found.Count > 0;
    }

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

    private static void AssertColumn(SqlExpression expression, Guid sourceAlias, string columnName)
    {
        var column = Assert.IsType<SqlDataSourceColumnExpression>(expression);
        Assert.Equal(sourceAlias, column.DataSourceAlias);
        Assert.Equal(columnName, column.ColumnName);
    }

    private static void AssertTable(SqlExpression expression, string tableName)
        => Assert.Equal(tableName, Assert.IsType<SqlTableExpression>(expression).SqlTable.TableName);

    /// <summary>A text form of a query that does not depend on the generated aliases.</summary>
    private static string Describe(SqlDerivedTableExpression query)
    {
        var roles = new Dictionary<Guid, string> { [query.FromSource.Alias] = "from" };
        foreach (var join in query.Joins)
            roles[join.Alias] = "join:" + join.JoinName;

        string Text(SqlExpression? expression) => expression switch
        {
            null => "none",
            SqlDataSourceColumnExpression column => $"{roles.GetValueOrDefault(column.DataSourceAlias, "?")}.{column.ColumnName}",
            SqlBinaryExpression binary => $"({Text(binary.Left)} {binary.NodeType} {Text(binary.Right)})",
            SqlLiteralExpression literal => $"lit:{literal.LiteralValue}",
            _ => expression.GetType().Name
        };

        var lines = new List<string> { "from " + ((SqlTableExpression)query.FromSource.QuerySource).SqlTable.TableName };
        lines.AddRange(query.Joins.Select(join =>
            $"{join.JoinType} {(join.QuerySource as SqlTableExpression)?.SqlTable.TableName} nav={join.IsNavigationJoin} on {Text(join.JoinCondition)}"));
        lines.AddRange(query.SelectColumnCollection.SelectColumns.Select(x => $"{x.Alias} = {Text(x.ColumnExpression)}"));
        return string.Join("\n", lines);
    }

    private sealed class NavigationMemberFinder : ExpressionVisitor
    {
        public List<NavigationMemberExpression> Found { get; } = [];

        protected override Expression VisitExtension(Expression node)
        {
            if (node is NavigationMemberExpression member)
                Found.Add(member);
            return base.VisitExtension(node);
        }
    }

    private sealed class CallFinder : ExpressionVisitor
    {
        public List<NavigationJoinCallExpression> Found { get; } = [];

        protected override Expression VisitExtension(Expression node)
        {
            if (node is NavigationJoinCallExpression call)
                Found.Add(call);
            return base.VisitExtension(node);
        }
    }

    private sealed class SubQueryFinder : ExpressionVisitor
    {
        public List<SubQueryNavigationExpression> Found { get; } = [];

        protected override Expression VisitExtension(Expression node)
        {
            if (node is SubQueryNavigationExpression subQuery)
                Found.Add(subQuery);
            return base.VisitExtension(node);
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

    private sealed class ParameterCollector : SqlExpressionVisitor
    {
        public List<SqlParameterExpression> Found { get; } = [];

        protected override SqlExpression VisitSqlParameter(SqlParameterExpression node)
        {
            Found.Add(node);
            return base.VisitSqlParameter(node);
        }
    }

    private sealed class Row
    {
        public int Id { get; set; }
        public string? Title { get; set; }
        public string? RegionName { get; set; }
        public string? Code { get; set; }
        public int Count { get; set; }
    }

    private sealed class Employee
    {
        public int Id { get; set; }
        public int DepartmentId { get; set; }
        public string Name { get; set; } = "";
        public Department Department { get; set; } = null!;
        public Badge Badge { get; set; } = null!;
        public Employee Manager { get; set; } = null!;
        public IQueryable<Employee> Teammates { get; set; } = null!;
    }

    private sealed class Department
    {
        public int Id { get; set; }
        public string Title { get; set; } = "";
        public int RegionId { get; set; }
        public Region Region { get; set; } = null!;
    }

    private sealed class Region
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
    }

    private sealed class Badge
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }
        public string Code { get; set; } = "";
    }
}
