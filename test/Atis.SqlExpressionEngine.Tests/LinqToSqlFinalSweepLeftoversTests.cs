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
///     The last lines under <c>SqlExpressions/</c>, <c>ExpressionConverters/</c> and <c>Preprocessors/</c> that no
///     other test file reached (found with a line coverage run). The groups: aggregates and <c>Single</c> inside a sub
///     query, the value-reading Paging / Take-after-Skip counts, a member read from a paged or distinct sub query, a
///     LINQ <c>let</c> that computes a window function, the string <c>+</c> converter built without a data type factory,
///     the converter trace names, the navigation preprocessor's rarer shapes (an aggregate after GroupBy, a navigation
///     called as a method, a navigation with no join condition, a navigation read from a captured entity), the query
///     variable and span rewrites' fallbacks, the recursive-CTE link when the anchor does not read the outer row, and
///     the debug text (<c>ToString</c>) of the nodes. Inputs come from converting a real query where one produces them;
///     the rest are built by hand. What no input can reach is listed in the closing comment, not tested.
/// </summary>
public class LinqToSqlFinalSweepLeftoversTests
{
    private static readonly EntityMetadata EmployeeMapping = new(
        typeof(Employee),
        new SqlTable("employees"),
        [
            new TableColumn("employee_id", nameof(Employee.Id), true),
            new TableColumn("employee_name", nameof(Employee.Name)),
            new TableColumn("nick_name", nameof(Employee.Nickname)),
            new TableColumn("department_id", nameof(Employee.DepartmentId))
        ],
        new Dictionary<string, NavigationInfo>
        {
            [nameof(Employee.Department)] = new(
                NavigationType.ToParent,
                (Expression<Func<Department, Employee, bool>>)((d, e) => d.Id == e.DepartmentId),
                JoinedSource<Employee, Department>(),
                nameof(Employee.Department)),
            [nameof(Employee.NavDepartment)] = new(
                NavigationType.ToParent,
                (Expression<Func<Department, Employee, bool>>)((d, e) => d.Id == e.DepartmentId),
                JoinedSource<Employee, Department>(),
                nameof(Employee.NavDepartment)),
            [nameof(Employee.Latest)] = new(
                NavigationType.ToParentOptional,
                null,
                JoinedSource<Employee, Department>(),
                nameof(Employee.Latest)),
            [nameof(Employee.Teammates)] = new(
                NavigationType.ToChildren,
                (Expression<Func<Employee, Employee, bool>>)((e, t) => e.DepartmentId == t.DepartmentId),
                JoinedSource<Employee, Employee>(),
                nameof(Employee.Teammates))
        },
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

    private static readonly EntityMetadata[] Mappings = [EmployeeMapping, DepartmentMapping];

    private static IQueryable<Employee> Employees()
        => new EnumerableQuery<Employee>(new QueryRootExpression(typeof(Employee)));

    private static IQueryable<Department> Departments()
        => new EnumerableQuery<Department>(new QueryRootExpression(typeof(Department)));

    private static IQueryProvider Provider => Employees().Provider;

    // ---- Aggregates inside a sub query ----

    [Fact]
    public void Convert_SumWithoutASelectorOnAScalarSubQuery_SumsTheSelectedColumn()
    {
        var provider = Provider;
        var result = Convert(Employees().Select(e => provider.DataSet<Department>().Select(d => d.Id).Sum()));

        var aggregate = Single<SqlAggregateFunctionExpression>(result);
        Assert.Equal(SqlAggregateFunction.Sum, aggregate.Function);
        var column = Assert.IsType<SqlDataSourceColumnExpression>(Assert.Single(aggregate.Arguments));
        // the selected column of the wrapped sub query
        Assert.Equal("Col1", column.ColumnName);
    }

    [Fact]
    public void Convert_MaxWithoutASelectorOnAnEntitySubQuery_IsRefusedNamingTheFix()
    {
        var provider = Provider;
        var query = Employees().Where(e => provider.DataSet<Department>().Max() != null);

        var exception = Assert.Throws<InvalidOperationException>(() => Convert(query));

        Assert.Equal("Max() without a selector needs a query that selects a single value, e.g. Select(x => x.Field).Max().", exception.Message);
    }

    [Fact]
    public void Convert_SingleInsideASubQuery_IsRefused()
    {
        var provider = Provider;
        var query = Employees().Select(e => provider.DataSet<Department>().Where(d => d.Id == e.DepartmentId).Single().Title);

        var exception = Assert.Throws<NotSupportedException>(() => Convert(query));

        Assert.Equal("Single is only supported as the outermost call of a query, not inside another query (a sub query cannot check how many rows it returned). Use FirstOrDefault there if any one row will do.", exception.Message);
    }

    // ---- Paging / Take-after-Skip counts read from a variable inside a lambda ----

    [Fact]
    public void Convert_PagingWithVariablesInsideALambda_CopiesThePageIntoTheOffset()
    {
        var page = 3;
        var size = 10;
        var provider = Provider;
        var result = Convert(Employees().Select(e => provider.DataSet<Department>().OrderBy(d => d.Id).Paging(page, size).Count()));

        var paged = Assert.Single(All<SqlDerivedTableExpression>(result), table => table.RowOffset != null);
        Assert.Equal((20, 10), (paged.RowOffset, paged.RowsPerPage));
    }

    [Fact]
    public void Convert_TakeAfterSkipWithAVariableInsideALambda_CopiesTheCountIntoThePageSize()
    {
        var take = 4;
        var provider = Provider;
        var result = Convert(Employees().Select(e => provider.DataSet<Department>().OrderBy(d => d.Id).Skip(2).Take(take).Count()));

        var paged = Assert.Single(All<SqlDerivedTableExpression>(result), table => table.RowOffset != null);
        Assert.Equal((2, 4), (paged.RowOffset, paged.RowsPerPage));
    }

    // ---- A member read from a sub query that is distinct or paged ----

    [Fact]
    public void Convert_MemberOfADistinctFirstRow_KeepsTheDistinctOnTheSubQuery()
    {
        var provider = Provider;
        var result = Convert(Employees().Select(e => provider.DataSet<Department>()
            .Select(d => new Department { Id = d.Id, Title = d.Title }).Distinct().FirstOrDefault()!.Title));

        Assert.Contains(All<SqlDerivedTableExpression>(result), table => table.IsDistinct);
    }

    [Fact]
    public void Convert_MemberOfASkippedFirstRow_KeepsTheOffsetOnTheSubQuery()
    {
        var provider = Provider;
        var result = Convert(Employees().Select(e => provider.DataSet<Department>().OrderBy(d => d.Id).Skip(1).FirstOrDefault()!.Title));

        var sub = Assert.Single(All<SqlDerivedTableExpression>(result), table => table.RowOffset != null);
        Assert.Equal(1, sub.RowOffset);
    }

    [Fact]
    public void Convert_MemberOfAPagedFirstRow_KeepsTheOffsetAndPageSizeOnTheSubQuery()
    {
        var provider = Provider;
        var result = Convert(Employees().Select(e => provider.DataSet<Department>().OrderBy(d => d.Id).Skip(1).Take(2).FirstOrDefault()!.Title));

        var sub = Assert.Single(All<SqlDerivedTableExpression>(result), table => table.RowsPerPage != null);
        Assert.Equal((1, 2), (sub.RowOffset, sub.RowsPerPage));
    }

    // ---- A projected member that holds a query, read back as a query ----

    [Fact]
    public void Convert_CountOfAProjectedQueryMember_CountsTheCorrelatedRows()
    {
        // z.Q comes back as a SqlQueryableExpression, which Count turns into its select query
        var provider = Provider;
        var result = Convert(Employees()
            .Select(e => new { e.Name, Q = provider.DataSet<Department>().Where(d => d.Id == e.DepartmentId) })
            .Select(z => z.Q.Count()));

        var column = Assert.Single(result.SelectColumnCollection.SelectColumns);
        var sub = Assert.IsType<SqlDerivedTableExpression>(column.ColumnExpression);
        AssertTable(sub.FromSource.QuerySource, "departments");
        Assert.Single(All<SqlAggregateFunctionExpression>(sub));
        Assert.NotNull(sub.WhereClause);
    }

    [Fact]
    public void Convert_SelectManyOverAProjectedQueryMember_JoinsItsRows()
    {
        var provider = Provider;
        var result = Convert(Employees()
            .Select(e => new { e.Name, Q = provider.DataSet<Department>().Where(d => d.Id == e.DepartmentId) })
            .SelectMany(z => z.Q));

        var join = Assert.Single(result.Joins);
        AssertTable(join.QuerySource, "departments");
    }

    // ---- LINQ let that computes a window function ----

    [Fact]
    public void Convert_LetWithAWindowFunction_MakesARealSelectThatTheWhereReads()
    {
        // A window function cannot be written in a WHERE, so the let becomes its own SELECT level.
        var query = from e in Employees()
                    let rank = TestFunctions.RowNumber()
                    where rank == 1
                    select e.Name;

        var result = Assert.IsType<SqlDerivedTableExpression>(ConvertWith(query.Expression, userFactories: [new WindowFunctionFactory()]));

        var inner = Assert.IsType<SqlDerivedTableExpression>(result.FromSource.QuerySource);
        Assert.Contains(inner.SelectColumnCollection.SelectColumns, column => column.ColumnExpression is WindowFunction);
        var filter = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        Assert.IsType<SqlDataSourceColumnExpression>(filter.Left);
    }

    [Fact]
    public void Convert_LetWithAPlainFunction_StaysALetWithoutASelectLevel()
    {
        var query = from e in Employees()
                    let rank = TestFunctions.Plain()
                    where rank == 1
                    select e.Name;

        var result = Assert.IsType<SqlDerivedTableExpression>(ConvertWith(query.Expression, userFactories: [new WindowFunctionFactory()]));

        AssertTable(result.FromSource.QuerySource, "employees");
        var filter = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        Assert.IsType<SqlFunctionExpression>(filter.Left);
    }

    // ---- BinaryExpressionConverter built without a data type factory ----

    [Fact]
    public void BinaryConverter_WithoutADataTypeFactory_StillConvertsArithmetic()
    {
        var result = Assert.IsType<SqlDerivedTableExpression>(ConvertWith(
            Employees().Select(e => e.Id + 1).Expression, userFactories: [new BinaryWithoutFactory()]));

        var sum = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.SelectColumnCollection.SelectColumns).ColumnExpression);
        Assert.Equal(SqlExpressionType.Add, sum.NodeType);
    }

    [Fact]
    public void BinaryConverter_WithoutADataTypeFactory_RefusesANumberAddedToAString()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => ConvertWith(
            Employees().Select(e => e.Name + e.Id).Expression, userFactories: [new BinaryWithoutFactory()]));

        Assert.Equal("'System.Int32' is added to a string, which needs a cast to a string, but no ISqlDataTypeFactory was given to BinaryExpressionConverter.", exception.Message);
    }

    [Fact]
    public void BinaryConverter_WithoutADataTypeFactory_JoinsTwoStringsWithoutACast()
    {
        var result = Assert.IsType<SqlDerivedTableExpression>(ConvertWith(
            Employees().Select(e => e.Name + e.Nickname).Expression, userFactories: [new BinaryWithoutFactory()]));

        var concat = Assert.IsType<SqlStringFunctionExpression>(Assert.Single(result.SelectColumnCollection.SelectColumns).ColumnExpression);
        Assert.Equal(SqlStringFunction.Concat, concat.StringFunction);
        Assert.IsType<SqlDataSourceColumnExpression>(Assert.Single(concat.Arguments));
    }

    // ---- Converter trace names ----

    [Fact]
    public void Convert_WithTraceLogging_NamesTheNavigationQueryConverters()
    {
        // only query converters write their name; a to-one navigation is a NavJoin, a to-many one has no short name
        var logger = new RecordingLogger();
        var query = Employees().Select(e => new { e.Department.Title, Mates = e.Teammates.Count() });

        ConvertWith(PreprocessNavigations(query.Expression), logger: logger);

        Assert.Contains("Entering Converter: NavJoin", logger.Lines);
        Assert.Contains($"Entering Converter: {nameof(SubQueryNavigationExpressionConverter)}", logger.Lines);
    }

    // ---- NavigateToOnePreprocessor: the rarer shapes ----

    [Fact]
    public void Preprocess_NavigationCalledAsAMethod_IsJoinedLikeAProperty()
    {
        var tested = Employees().Select(e => e.NavDepartment().Title);

        var preprocessed = PreprocessNavigations(tested.Expression);

        var call = Assert.Single(Find<NavigationJoinCallExpression>(preprocessed));
        Assert.Equal(nameof(Employee.NavDepartment), call.NavigationProperty);
        Assert.Equal(SqlJoinType.Inner, call.SqlJoinType);
    }

    [Fact]
    public void Preprocess_NavigationWithoutAJoinCondition_IsAnOuterApply()
    {
        var tested = Employees().Select(e => e.Latest.Title);

        var preprocessed = PreprocessNavigations(tested.Expression);

        var call = Assert.Single(Find<NavigationJoinCallExpression>(preprocessed));
        Assert.Equal(SqlJoinType.OuterApply, call.SqlJoinType);
        Assert.Null(call.JoinCondition);
    }

    [Fact]
    public void Preprocess_NavigationReadThroughAnAnonymousMember_FindsTheLambdaParameter()
    {
        var tested = Employees().Select(e => new { Row = e }).Select(x => x.Row.Department.Title);

        var preprocessed = PreprocessNavigations(tested.Expression);

        var call = Assert.Single(Find<NavigationJoinCallExpression>(preprocessed));
        Assert.Equal(nameof(Employee.Department), call.NavigationProperty);
    }

    [Fact]
    public void Preprocess_NavigationInsideAnAggregateAfterGroupBy_IsJoinedBeforeTheGrouping()
    {
        var tested = Employees().GroupBy(e => e.DepartmentId).Select(g => new { g.Key, Longest = g.Max(x => x.Department.Title) });

        var preprocessed = PreprocessNavigations(tested.Expression);

        var groupBy = Assert.Single(FindCalls(preprocessed, nameof(Queryable.GroupBy)));
        var call = Assert.IsType<NavigationJoinCallExpression>(groupBy.Arguments[0]);
        Assert.Equal(nameof(Employee.Department), call.NavigationProperty);
    }

    [Fact]
    public void Preprocess_NavigationReadFromACapturedEntity_IsRefused()
    {
        var captured = new Employee { Department = new Department { Title = "x" } };
        var tested = Employees().Where(e => e.Name == captured.Department.Title);

        var exception = Assert.Throws<InvalidOperationException>(() => PreprocessNavigations(tested.Expression));

        Assert.Equal("Expression does not contain a ParameterExpression.", exception.Message);
    }

    // ---- QueryVariableReplacementPreprocessor fallbacks ----

    [Fact]
    public void QueryVariable_StaticQueryMember_IsReplacedByItsQuery()
    {
        StaticQueries.Departments = Departments().Where(d => d.Id > 1);
        Expression<Func<Employee, bool>> tested = e => StaticQueries.Departments.Any(d => d.Id == e.DepartmentId);

        var result = Run(new QueryVariableReplacementPreprocessor(), tested.Body);

        var any = Assert.IsAssignableFrom<MethodCallExpression>(result);
        Assert.Same(StaticQueries.Departments.Expression, any.Arguments[0]);
    }

    [Fact]
    public void QueryVariable_QueryReadFromAMethodResult_IsLeftAlone()
    {
        Expression<Func<Employee, bool>> tested = e => StaticQueries.Holder().Departments.Any(d => d.Id == e.DepartmentId);

        Assert.Same(tested.Body, Run(new QueryVariableReplacementPreprocessor(), tested.Body));
    }

    // ---- SpanContainsRewriterPreprocessor: hand-built spans ----

    [Fact]
    public void SpanContains_SpanMadeByAConversionNode_IsRewrittenToo()
    {
        // the compiler can also write the array-to-span step as a Convert carrying op_Implicit
        var array = Expression.Constant(new[] { 1, 2 });
        var toSpan = typeof(ReadOnlySpan<int>).GetMethod("op_Implicit", [typeof(int[])])!;
        var span = Expression.Convert(array, typeof(ReadOnlySpan<int>), toSpan);
        var value = Expression.Constant(2);
        var tested = Expression.Call(SpanContains(typeof(int)), span, value);

        var result = Assert.IsAssignableFrom<MethodCallExpression>(Run(new SpanContainsRewriterPreprocessor(), tested));

        Assert.Equal(typeof(Enumerable), result.Method.DeclaringType);
        Assert.Same(array, result.Arguments[0]);
        Assert.Same(value, result.Arguments[1]);
    }

    [Fact]
    public void SpanContains_ValueThatDoesNotFitTheArrayElement_IsLeftAlone()
    {
        // a Derived[] passed where a span of Base is expected (array covariance): the array's element type is
        // Derived, so Enumerable.Contains<Derived> cannot take the Base value
        var array = Expression.Constant(new[] { new DerivedValue() });
        var toSpan = typeof(ReadOnlySpan<BaseValue>).GetMethod("op_Implicit", [typeof(BaseValue[])])!;
        var tested = Expression.Call(SpanContains(typeof(BaseValue)), Expression.Call(toSpan, array), Expression.Constant(new BaseValue()));

        Assert.Same(tested, Run(new SpanContainsRewriterPreprocessor(), tested));
    }

    // ---- NavigationNullEqualityPreprocessor ----

    [Fact]
    public void NavigationNull_ConditionalOverAPlainMember_IsLeftAlone()
    {
        Expression<Func<Employee, string?>> tested = e => e.Nickname != null ? e.Nickname : null;

        Assert.Same(tested.Body, Run(new NavigationNullEqualityPreprocessor(new TestModel(), new ReflectionService()), tested.Body));
    }

    // ---- Recursive CTE in a sub query whose anchor does not read the outer row ----

    [Fact]
    public void Convert_UncorrelatedRecursiveSubQueryFilteredAfterTheUnion_IsNotLinkedToTheOuterRow()
    {
        // the better way to write a per-row recursive query: build the CTE uncorrelated, filter after RecursiveUnion
        var provider = Provider;
        var result = Convert(Employees().Where(e => provider.DataSet<Employee>().Where(x => x.Id == 1)
            .Select(x => new Row { Id = x.Id, DepartmentId = x.DepartmentId })
            .RecursiveUnion(previous => previous.Select(r => new Row { Id = r.Id + 1, DepartmentId = r.DepartmentId }))
            .Where(r => r.DepartmentId == e.DepartmentId)
            .Any()));

        var cte = Assert.Single(result.CteDataSources);
        var union = Assert.IsType<SqlUnionQueryExpression>(cte.CteBody);
        Assert.DoesNotContain(union.Unions[0].DerivedTable.SelectColumnCollection.SelectColumns, column => column.Alias.StartsWith("OuterKey"));
    }

    [Fact]
    public void Convert_TwoRecursiveSubQueriesOnlyOneReadingTheOuterRow_LinksOnlyThatOne()
    {
        var provider = Provider;
        var result = Convert(Employees().Where(e =>
            provider.DataSet<Employee>().Where(x => x.DepartmentId == e.DepartmentId)
                .Select(x => new Row { Id = x.Id, DepartmentId = x.DepartmentId })
                .RecursiveUnion(previous => previous.Select(r => new Row { Id = r.Id + 1, DepartmentId = r.DepartmentId }))
                .Any(r => r.Id == 5)
            && provider.DataSet<Employee>().Where(x => x.Id == 1)
                .Select(x => new Row { Id = x.Id, DepartmentId = x.DepartmentId })
                .RecursiveUnion(previous => previous.Select(r => new Row { Id = r.Id + 1, DepartmentId = r.DepartmentId }))
                .Any(r => r.Id == 6)));

        var recursive = result.CteDataSources.Select(x => x.CteBody).OfType<SqlUnionQueryExpression>().ToList();
        Assert.Equal(2, recursive.Count);
        Assert.Single(recursive, union => union.Unions[0].DerivedTable.SelectColumnCollection.SelectColumns.Any(column => column.Alias == "OuterKey1"));
    }

    [Fact]
    public void Convert_RecursiveSubQueryReadingTheOuterRowInAJoin_IsReadThroughASubQueryLinkedToTheOuterRow()
    {
        var provider = Provider;
        var query = Employees().Where(e => provider.DataSet<Department>()
            .InnerJoin(provider.DataSet<Employee>().Where(x => x.DepartmentId == e.DepartmentId)
                    .Select(x => new Row { Id = x.Id, DepartmentId = x.DepartmentId })
                    .RecursiveUnion(previous => previous.Select(r => new Row { Id = r.Id + 1, DepartmentId = r.DepartmentId })),
                (d, r) => new { d, r }, j => j.d.Id == j.r.DepartmentId)
            .Any(j => j.r.Id == 5));

        // the join wraps the recursive query in a sub query, so the CTE is never joined directly and the read is linked
        var result = Convert(query);

        var cteAlias = Assert.Single(result.CteDataSources, cte => cte.CteBody is SqlUnionQueryExpression).CteAlias;
        // the CTE is read twice: by its own recursive member, and by the joined sub query, which gets the link
        var reads = All<SqlDerivedTableExpression>(result).Where(table => table.FromSource.QuerySource is SqlCteReferenceExpression reference && reference.CteAlias == cteAlias).ToList();
        Assert.Equal(2, reads.Count);
        var link = Assert.IsType<SqlBinaryExpression>(Assert.Single(reads, read => read.WhereClause != null).WhereClause.FilterConditions.Single().Predicate);
        Assert.Equal("OuterKey1", Assert.IsType<SqlDataSourceColumnExpression>(link.Left).ColumnName);
    }

    // ---- NodeType of nodes no query reaches through NodeType ----

    [Fact]
    public void NodeTypes_OfTheRemainingNodes_AreTheirOwn()
    {
        var literal = new SqlLiteralExpression(1);
        var table = DerivedTable();

        Assert.Equal(SqlExpressionType.Collection, new SqlCollectionExpression([literal]).NodeType);
        Assert.Equal(SqlExpressionType.Conditional, new SqlConditionalExpression(literal, literal, literal).NodeType);
        Assert.Equal(SqlExpressionType.DefaultIfEmpty, new SqlDefaultIfEmptyExpression(table).NodeType);
    }

    // ---- Debug text (ToString) ----

    [Theory]
    [InlineData(SqlExpressionType.Add, "(1 + 2)")]
    [InlineData(SqlExpressionType.Subtract, "(1 - 2)")]
    [InlineData(SqlExpressionType.Multiply, "(1 * 2)")]
    [InlineData(SqlExpressionType.Divide, "(1 / 2)")]
    [InlineData(SqlExpressionType.Modulus, "(1 % 2)")]
    [InlineData(SqlExpressionType.Equal, "(1 = 2)")]
    [InlineData(SqlExpressionType.NotEqual, "(1 <> 2)")]
    [InlineData(SqlExpressionType.GreaterThan, "(1 > 2)")]
    [InlineData(SqlExpressionType.GreaterThanOrEqual, "(1 >= 2)")]
    [InlineData(SqlExpressionType.LessThan, "(1 < 2)")]
    [InlineData(SqlExpressionType.LessThanOrEqual, "(1 <= 2)")]
    [InlineData(SqlExpressionType.AndAlso, "(1 and 2)")]
    [InlineData(SqlExpressionType.OrElse, "(1 or 2)")]
    [InlineData(SqlExpressionType.Coalesce, "(1 ?? 2)")]
    public void ToString_Binary_WritesTheOperator(SqlExpressionType operation, string expected)
    {
        var node = new SqlBinaryExpression(new SqlLiteralExpression(1), new SqlLiteralExpression(2), operation);

        Assert.Equal(expected, node.ToString());
    }

    [Theory]
    [InlineData(SqlJoinType.Inner, "inner join")]
    [InlineData(SqlJoinType.Left, "left join")]
    [InlineData(SqlJoinType.Right, "right join")]
    [InlineData(SqlJoinType.Cross, "cross join")]
    [InlineData(SqlJoinType.OuterApply, "outer apply")]
    [InlineData(SqlJoinType.CrossApply, "cross apply")]
    [InlineData(SqlJoinType.FullOuter, "full outer join")]
    public void ToString_Join_WritesTheJoinType(SqlJoinType joinType, string expected)
    {
        var source = new SqlTableExpression(new SqlTable("departments"), [new TableColumn("department_id", "Id")]);
        var condition = new SqlLiteralExpression(true);
        var join = new SqlAliasedJoinSourceExpression(joinType, source, Guid.NewGuid(), condition, "d", false);
        var dataSource = new JoinDataSource(joinType, source, Guid.NewGuid(), condition, "d", false);

        Assert.StartsWith(expected + " ", join.ToString());
        Assert.EndsWith(" on " + condition, join.ToString());
        Assert.StartsWith(expected + " ", dataSource.ToString());
        Assert.EndsWith(" on " + condition, dataSource.ToString());
    }

    [Fact]
    public void ToString_JoinWithoutACondition_HasNoOnPart()
    {
        var source = new SqlTableExpression(new SqlTable("departments"), [new TableColumn("department_id", "Id")]);

        var join = new SqlAliasedJoinSourceExpression(SqlJoinType.Cross, source, Guid.NewGuid(), null!, "d", false);

        Assert.DoesNotContain(" on ", join.ToString());
    }

    [Theory]
    [MemberData(nameof(ParameterTexts))]
    public void ToString_Parameter_FormatsTheValueByType(object? value, string expected)
    {
        Assert.Equal(expected, new SqlParameterExpression(value!).ToString());
    }

    public static TheoryData<object?, string> ParameterTexts => new()
    {
        { null, "null" },
        { new DateTime(2024, 2, 3, 4, 5, 6), "'2024-02-03 04:05:06'" },
        { true, "1" },
        { false, "0" },
        { "O'Neil", "'O''Neil'" },
        { 42, "42" },
        { new[] { 1, 2 }, "1,2" },
        { new object[] { "a", null! }, "'a',null" }
    };

    [Fact]
    public void ToString_SkipWithoutTake_WritesTheOffset()
    {
        var query = Employees().OrderBy(e => e.Id).Skip(5);

        var text = Convert(query).ToString();

        Assert.Contains("offset 5 rows", text);
        Assert.DoesNotContain("fetch next", text);
    }

    [Fact]
    public void ToString_SkipThenTake_WritesOffsetAndFetch()
    {
        var query = Employees().OrderBy(e => e.Id).Skip(5).Take(10);

        var text = Convert(query).ToString();

        Assert.Contains("offset 5 rows fetch next 10 rows only", text);
    }

    [Fact]
    public void ToString_ConvertedQuery_WritesEveryClause()
    {
        var provider = Provider;
        var query = Employees()
            .Where(e => e.Id > 1 && !(e.Name == "x"))
            .InnerJoin(Departments(), (e, d) => new { e, d }, row => row.e.DepartmentId == row.d.Id)
            .OrderBy(row => row.e.Name)
            .Select(row => new
            {
                row.e.Name,
                Upper = row.e.Name.ToUpper(),
                Minus = -row.e.Id,
                Count = provider.DataSet<Department>().Count(d => d.Id == row.e.DepartmentId)
            })
            .Skip(5).Take(10);

        var text = Convert(query).ToString();

        Assert.Contains("inner join", text);
        Assert.Contains("order by", text);
        Assert.Contains("offset 5 rows fetch next 10 rows only", text);
        Assert.Contains("ToUpper(", text);
        Assert.Contains("NOT ", text);
        Assert.Contains("-", text);
    }

    [Fact]
    public void ToString_GroupedQuery_WritesTheGroupBy()
    {
        var text = Convert(Employees().GroupBy(e => e.DepartmentId).Select(g => new { g.Key, Count = g.Count() })).ToString();

        Assert.Contains("group by ", text);
    }

    [Fact]
    public void ToString_DataSources_WriteTheSourceAndItsAlias()
    {
        var table = EmployeeTable();
        var cteBody = DerivedTable();

        Assert.StartsWith(table + " as ", new AliasedDataSource(table, Guid.NewGuid()).ToString());
        Assert.StartsWith(cteBody + " as ", new CteDataSource(cteBody, Guid.NewGuid()).ToString());
    }

    [Fact]
    public void ToString_SmallNodes_WriteTheirParts()
    {
        var a = new SqlLiteralExpression("a");
        var b = new SqlLiteralExpression("b");
        var table = DerivedTable();
        var column = new SelectColumn(a, "Name", scalarColumn: false);
        var other = new SelectColumn(b, "Other", scalarColumn: false);

        Assert.Equal("Name", new SqlAliasExpression("Name").ToString());
        Assert.Equal($"collection: [{a}, {b}]", new SqlCollectionExpression([a, b]).ToString());
        Assert.StartsWith("ds-shape: ", new SqlDataSourceQueryShapeExpression(a, Guid.NewGuid()).ToString());
        Assert.Equal($"dateAdd(Day, {a}, {b})", new SqlDateAddExpression(SqlDatePart.Day, a, b).ToString());
        Assert.Equal($"datePart(Year, {a})", new SqlDatePartExpression(SqlDatePart.Year, a).ToString());
        Assert.Equal($"dateSubtract(Month, {a}, {b})", new SqlDateSubtractExpression(SqlDatePart.Month, a, b).ToString());
        Assert.Equal($"defaultIfEmpty({table})", new SqlDefaultIfEmptyExpression(table).ToString());
        Assert.Equal($"DelimitedValues(',', {a})", new SqlDelimitedValuesExpression(a, ",").ToString());
        Assert.Equal($"WhereClause {a}or {b}", new SqlFilterClauseExpression([new FilterCondition(a, false), new FilterCondition(b, true)], SqlExpressionType.WhereClause).ToString());
        Assert.Equal("raw sql", new SqlFragmentExpression("raw sql").ToString());
        Assert.Equal($"INSERT INTO: {table}", new SqlInsertIntoExpression(new SqlTable("employees"), [new TableColumn("employee_id", "Id")], table).ToString());
        Assert.Equal($"{a} LikeAny(StartsWith) {b}", new SqlLikeAnyExpression(a, b, LikeMatchMode.StartsWith).ToString());
        Assert.Equal($"{a} Like {b}", new SqlLikeExpression(a, b, SqlExpressionType.Like).ToString());
        Assert.Equal($"optional({a}) {b}", new SqlOptionalPredicateExpression(a, b).ToString());
        Assert.Equal($"order by {a} desc", new SqlOrderByClauseExpression([new OrderByColumn(a, SortDirection.Descending)]).ToString());
        Assert.Equal("Inserted.employee_id", new SqlOutputColumnExpression(SqlOutputSource.Inserted, "employee_id").ToString());
        Assert.Equal($"Queryable: {table}", new SqlQueryableExpression(table).ToString());
        Assert.Equal($"{column}, {other}", new SqlSelectListExpression([column, other]).ToString());
        Assert.Equal($"Concat({a}, {b})", new SqlStringFunctionExpression(SqlStringFunction.Concat, a, [b]).ToString());
    }

    [Fact]
    public void ToString_Insert_WritesColumnsValuesAndTheOptionalOutput()
    {
        var value = new SqlLiteralExpression(1);
        var output = new SelectColumn(new SqlOutputColumnExpression(SqlOutputSource.Inserted, "employee_id"), "Id", scalarColumn: false);

        Assert.Equal($"insert into employees (employee_id) values ({value})",
            new SqlInsertExpression(new SqlTable("employees"), ["employee_id"], [value], null!).ToString());
        Assert.Equal($"insert into employees (employee_id) output {output} values ({value})",
            new SqlInsertExpression(new SqlTable("employees"), ["employee_id"], [value], [output]).ToString());
    }

    [Fact]
    public void ToString_UpdateAndDelete_WriteTheirSource()
    {
        var source = DerivedTable();
        var alias = source.FromSource.Alias;
        var value = new SqlLiteralExpression("x");
        var output = new SelectColumn(new SqlOutputColumnExpression(SqlOutputSource.Inserted, "employee_id"), "Id", scalarColumn: false);

        var updateText = new SqlUpdateExpression(source, alias, ["employee_name"], [value], [output]).ToString();
        var deleteText = new SqlDeleteExpression(source, alias).ToString();

        Assert.StartsWith("update ", updateText);
        Assert.Contains($"set employee_name = {value}\r\noutput {output}\r\n{source}", updateText);
        Assert.Equal($"delete {alias}\r\n{source}", deleteText);
    }

    // ---- SqlStringFunctionExpression.Update ----

    [Fact]
    public void StringFunction_UpdateWithADifferentArgument_ReturnsANewNode()
    {
        var text = new SqlLiteralExpression("a");
        var node = new SqlStringFunctionExpression(SqlStringFunction.Concat, text, [new SqlLiteralExpression("b")]);
        var other = new SqlLiteralExpression("c");

        var updated = node.Update(text, [other]);

        Assert.NotSame(node, updated);
        Assert.Same(other, Assert.Single(updated.Arguments));
    }

    // ---- helpers ----

    private static SqlDerivedTableExpression Convert(IQueryable query)
        => Assert.IsType<SqlDerivedTableExpression>(ConvertExpression(query.Expression));

    private static SqlExpression ConvertExpression(Expression expression)
    {
        var normalizer = new QueryRootNormalizationPreprocessor();
        normalizer.Initialize();
        return LinqToSqlTestConverter.ConvertWithMappings(normalizer.Preprocess(expression), Mappings);
    }

    /// <summary>The wiring of <see cref="LinqToSqlTestConverter"/>, with the logger and user factories open.</summary>
    private static SqlExpression ConvertWith(
        Expression expression,
        ILogger? logger = null,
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
            [typeof(IModel)] = new TestModel()
        });
        var factories = new LinqToSqlConverterFactoryProvider(reflection, evaluator, new VariableIdentityProvider(), userFactories ?? []);
        var treeConverter = new LinqToSqlExpressionTreeConverter(services, factories);
        return new LinqToSqlConverter(treeConverter, postProcessorProvider: null).Convert(expression);
    }

    private static Expression PreprocessNavigations(Expression expression)
    {
        var normalizer = new QueryRootNormalizationPreprocessor();
        normalizer.Initialize();
        return LinqToSqlTestConverter.PreprocessNavigations(normalizer.Preprocess(expression), Mappings);
    }

    private static Expression Run(IExpressionPreprocessor preprocessor, Expression expression)
    {
        preprocessor.Initialize();
        return preprocessor.Preprocess(expression);
    }

    private static System.Reflection.MethodInfo SpanContains(Type elementType)
        => typeof(MemoryExtensions).GetMethods()
            .Single(m => m.Name == nameof(MemoryExtensions.Contains) && m.GetParameters().Length == 2
                && m.GetParameters()[0].ParameterType.Name.StartsWith("ReadOnlySpan")
                && m.GetGenericArguments().Length == 1)
            .MakeGenericMethod(elementType);

    private static LambdaExpression JoinedSource<TParent, TJoined>()
        => Expression.Lambda(new QueryRootExpression(typeof(TJoined)), Expression.Parameter(typeof(TParent), "p"));

    private static SqlTableExpression EmployeeTable()
        => new(new SqlTable("employees"), [new TableColumn("employee_id", "Id")]);

    private static SqlDerivedTableExpression DerivedTable()
    {
        var select = new SqlSelectExpression(null!, EmployeeTable(), new SqlExpressionFactory());
        return new SqlExpressionFactory().ConvertSelectQueryToDeriveTable(select);
    }

    private static void AssertTable(SqlExpression expression, string tableName)
        => Assert.Equal(tableName, Assert.IsType<SqlTableExpression>(expression).SqlTable.TableName);

    private static T Single<T>(SqlExpression root) where T : SqlExpression => Assert.Single(All<T>(root));

    private static List<T> All<T>(SqlExpression root) where T : SqlExpression
    {
        var finder = new NodeFinder<T>();
        finder.Visit(root);
        return finder.Found;
    }

    private static List<T> Find<T>(Expression root) where T : Expression
    {
        var finder = new ExpressionFinder<T>(_ => true);
        finder.Visit(root);
        return finder.Found;
    }

    private static List<MethodCallExpression> FindCalls(Expression root, string name)
    {
        var finder = new ExpressionFinder<MethodCallExpression>(call => call.Method.Name == name);
        finder.Visit(root);
        return finder.Found;
    }

    private sealed class NodeFinder<T> : SqlExpressionVisitor where T : SqlExpression
    {
        public List<T> Found { get; } = [];

        public override SqlExpression? Visit(SqlExpression? node)
        {
            if (node is T found)
                this.Found.Add(found);
            return base.Visit(node);
        }
    }

    private sealed class ExpressionFinder<T>(Func<T, bool> match) : ExpressionVisitor where T : Expression
    {
        public List<T> Found { get; } = [];

        public override Expression? Visit(Expression? node)
        {
            if (node is T found && match(found))
                this.Found.Add(found);
            return base.Visit(node);
        }
    }

    private sealed class PlainSqlVisitor : SqlExpressionVisitor;

    private sealed class ServiceMap(IReadOnlyDictionary<Type, object> services) : IExpressionConverterDependencyProvider
    {
        public object GetDependencyRequired(Type type) => services[type];

        public T GetDependencyRequired<T>() => (T)GetDependencyRequired(typeof(T));
    }

    private sealed class TestModel : IModel
    {
        public bool CanBeEntity(Type type) => type == typeof(Employee) || type == typeof(Department);

        public EntityMetadata GetRequiredEntity(Type type)
            => type == typeof(Employee) ? EmployeeMapping
                : type == typeof(Department) ? DepartmentMapping
                : throw new InvalidOperationException($"No test entity mapping for {type}.");
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            this.Lines.Add($"scope:{state}");
            return null;
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => this.Lines.Add(formatter(state, exception));
    }

    /// <summary>Converts <see cref="TestFunctions.RowNumber"/> to a window function and <see cref="TestFunctions.Plain"/> to a plain one.</summary>
    private sealed class WindowFunctionFactory : LinqToSqlExpressionConverterFactoryBase<MethodCallExpression>
    {
        public override bool TryCreate(IConverterDependencies converterDependencies, Expression expression,
            ExpressionConverterBase<Expression, SqlExpression>[] converterStack, out ExpressionConverterBase<Expression, SqlExpression> converter)
        {
            if (expression is MethodCallExpression call && call.Method.DeclaringType == typeof(TestFunctions))
            {
                converter = new FunctionConverter(this.GetConverterDependencies(converterDependencies), call, converterStack);
                return true;
            }
            converter = null!;
            return false;
        }
    }

    private sealed class FunctionConverter(
        LinqToSqlExpressionConverterDependencies dependencies, MethodCallExpression call,
        ExpressionConverterBase<Expression, SqlExpression>[] converterStack)
        : LinqToNonSqlQueryConverterBase<MethodCallExpression>(dependencies, call, converterStack)
    {
        public override SqlExpression Convert(SqlExpression[] convertedChildren)
            => this.Expression.Method.Name == nameof(TestFunctions.RowNumber)
                ? new WindowFunction()
                : new SqlFunctionExpression("PLAIN");
    }

    private sealed class WindowFunction : SqlFunctionExpression
    {
        public WindowFunction() : base("ROW_NUMBER") { }

        public override bool IsWindowFunction => true;

        public override SqlFunctionExpression Update(IEnumerable<SqlExpression> arguments) => this;
    }

    /// <summary>Claims every binary expression with the converter's older constructor, which has no data type factory.</summary>
    private sealed class BinaryWithoutFactory : LinqToSqlExpressionConverterFactoryBase<BinaryExpression>
    {
        public override bool TryCreate(IConverterDependencies converterDependencies, Expression expression,
            ExpressionConverterBase<Expression, SqlExpression>[] converterStack, out ExpressionConverterBase<Expression, SqlExpression> converter)
        {
            if (expression is BinaryExpression binary)
            {
                converter = new BinaryExpressionConverter(this.GetConverterDependencies(converterDependencies), binary, converterStack);
                return true;
            }
            converter = null!;
            return false;
        }
    }

    public static class TestFunctions
    {
        public static int RowNumber() => throw new NotSupportedException();

        public static int Plain() => throw new NotSupportedException();
    }

    public static class StaticQueries
    {
        public static IQueryable<Department> Departments { get; set; } = null!;

        public static StaticHolder Holder() => new() { Departments = Departments };
    }

    public sealed class StaticHolder
    {
        public IQueryable<Department> Departments { get; set; } = null!;
    }

    public class BaseValue : IEquatable<BaseValue>
    {
        public bool Equals(BaseValue? other) => ReferenceEquals(this, other);
    }

    public sealed class DerivedValue : BaseValue;

    public sealed class Row
    {
        public int Id { get; set; }
        public int DepartmentId { get; set; }
    }

    public sealed class Employee
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string? Nickname { get; set; }
        public int DepartmentId { get; set; }
        public Department Department { get; set; } = null!;
        public Department Latest { get; set; } = null!;
        public Func<Department> NavDepartment { get; set; } = null!;
        public IQueryable<Employee> Teammates { get; set; } = null!;
    }

    public sealed class Department
    {
        public int Id { get; set; }
        public string Title { get; set; } = "";
    }
}
