using System.Linq.Expressions;
using Atis.SqlExpressionEngine.ExpressionExtensions;
using Atis.SqlExpressionEngine.SqlExpressions;

namespace Atis.SqlExpressionEngine.Tests;

public class LinqToSqlQueryConversionTests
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

    private static IQueryable<Employee> Employees()
        => new EnumerableQuery<Employee>(new QueryRootExpression(typeof(Employee)));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Convert_WhereChain_RecordsPredicatesAndTheirConnective(bool useOr)
    {
        var minimum = 10;
        var filtered = Employees().Where(employee => employee.Id > minimum);
        var query = useOr
            ? filtered.WhereOr(employee => employee.Department == "Sales")
            : filtered.Where(employee => employee.Department == "Sales");

        var result = Convert(query);

        Assert.Null(result.HavingClause);
        var where = Assert.IsType<SqlFilterClauseExpression>(result.WhereClause);
        Assert.Equal(SqlExpressionType.WhereClause, where.NodeType);
        Assert.Collection(where.FilterConditions,
            condition =>
            {
                Assert.False(condition.UseOrOperator);
                var predicate = Assert.IsType<SqlBinaryExpression>(condition.Predicate);
                Assert.Equal(SqlExpressionType.GreaterThan, predicate.NodeType);
                AssertColumn(predicate.Left, result.FromSource.Alias, "employee_id");
                Assert.Equal(10, Assert.IsType<SqlParameterExpression>(predicate.Right).Value);
            },
            condition =>
            {
                Assert.Equal(useOr, condition.UseOrOperator);
                var predicate = Assert.IsType<SqlBinaryExpression>(condition.Predicate);
                Assert.Equal(SqlExpressionType.Equal, predicate.NodeType);
                AssertColumn(predicate.Left, result.FromSource.Alias, "department_code");
                Assert.Equal("Sales", Assert.IsType<SqlLiteralExpression>(predicate.Right).LiteralValue);
            });
    }

    [Fact]
    public void Convert_HavingThenHavingOr_RecordsOrConnectedHavingConditions()
    {
        var query = Employees()
            .GroupBy(employee => employee.Department)
            .Having(group => group.Count() < 2)
            .HavingOr(group => group.Count() > 10);

        var result = Convert(query);

        Assert.Null(result.WhereClause);
        AssertColumn(Assert.Single(result.GroupByClause), result.FromSource.Alias, "department_code");
        var having = Assert.IsType<SqlFilterClauseExpression>(result.HavingClause);
        Assert.Equal(SqlExpressionType.HavingClause, having.NodeType);
        Assert.Collection(having.FilterConditions,
            condition => AssertCountCondition(condition, useOr: false, SqlExpressionType.LessThan, 2),
            condition => AssertCountCondition(condition, useOr: true, SqlExpressionType.GreaterThan, 10));
    }

    [Fact]
    public void Convert_SelectScalarAfterWhere_ProjectsOnlyTheSelectedColumnAndKeepsTheFilter()
    {
        var query = Employees().Where(employee => employee.Id > 10).Select(employee => employee.Department);

        var result = Convert(query);

        var projection = Assert.Single(result.SelectColumnCollection.SelectColumns);
        Assert.True(result.SelectColumnCollection.IsScalar);
        AssertColumn(projection.ColumnExpression, result.FromSource.Alias, "department_code");
        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        Assert.Equal(SqlExpressionType.GreaterThan, predicate.NodeType);
        AssertColumn(predicate.Left, result.FromSource.Alias, "employee_id");
    }

    [Fact]
    public void Convert_SelectMembers_UsesProjectionNamesAndMappedSourceColumns()
    {
        var query = Employees().Select(employee => new { Team = employee.Department, EmployeeNumber = employee.Id });

        var result = Convert(query);

        Assert.False(result.SelectColumnCollection.IsScalar);
        Assert.Collection(result.SelectColumnCollection.SelectColumns,
            column =>
            {
                Assert.Equal("Team", column.Alias);
                AssertColumn(column.ColumnExpression, result.FromSource.Alias, "department_code");
            },
            column =>
            {
                Assert.Equal("EmployeeNumber", column.Alias);
                AssertColumn(column.ColumnExpression, result.FromSource.Alias, "employee_id");
            });
    }

    [Fact]
    public void Convert_GroupByCompositeKey_ProjectsBothKeyMembersFromTheGroupedSource()
    {
        var query = Employees()
            .GroupBy(employee => new { Team = employee.Department, employee.Name })
            .Select(group => group.Key);

        var result = Convert(query);
        var alias = result.FromSource.Alias;

        Assert.Collection(result.GroupByClause,
            key => AssertColumn(key, alias, "department_code"),
            key => AssertColumn(key, alias, "employee_name"));
        Assert.Collection(result.SelectColumnCollection.SelectColumns,
            column =>
            {
                Assert.Equal("Team", column.Alias);
                AssertColumn(column.ColumnExpression, alias, "department_code");
            },
            column =>
            {
                Assert.Equal(nameof(Employee.Name), column.Alias);
                AssertColumn(column.ColumnExpression, alias, "employee_name");
            });
    }

    [Fact]
    public void Convert_GroupedNumericAggregates_PreservesAggregateKindsAndSelectorOperands()
    {
        var query = Employees().GroupBy(employee => employee.Department).Select(group => new
        {
            Team = group.Key,
            Total = group.Sum(employee => employee.Id),
            Lowest = group.Min(employee => employee.Id),
            Highest = group.Max(employee => employee.Id),
            Mean = group.Average(employee => employee.Id),
            Size = group.LongCount()
        });

        var result = Convert(query);
        var alias = result.FromSource.Alias;

        AssertColumn(Assert.Single(result.GroupByClause), alias, "department_code");
        AssertColumn(Projected(result, "Team"), alias, "department_code");
        AssertColumn(Assert.Single(Aggregate(result, "Total", SqlAggregateFunction.Sum).Arguments), alias, "employee_id");
        AssertColumn(Assert.Single(Aggregate(result, "Lowest", SqlAggregateFunction.Min).Arguments), alias, "employee_id");
        AssertColumn(Assert.Single(Aggregate(result, "Highest", SqlAggregateFunction.Max).Arguments), alias, "employee_id");
        var cast = Assert.IsType<SqlCastExpression>(Assert.Single(Aggregate(result, "Mean", SqlAggregateFunction.Avg).Arguments));
        Assert.Equal(typeof(double), cast.SqlDataType.ClrType);
        AssertColumn(cast.Expression, alias, "employee_id");
        Assert.Empty(Aggregate(result, "Size", SqlAggregateFunction.CountBig).Arguments);
    }

    [Theory]
    [InlineData(false, SqlAggregateFunction.Count)]
    [InlineData(true, SqlAggregateFunction.CountBig)]
    public void Convert_GroupedCountWithPredicate_UsesNullForNonMatchingRows(
        bool useLongCount, SqlAggregateFunction function)
    {
        var grouped = Employees().GroupBy(employee => employee.Department);
        var result = useLongCount
            ? Convert(grouped.Select(group => group.LongCount(employee => employee.Id > 10)))
            : Convert(grouped.Select(group => group.Count(employee => employee.Id > 10)));

        var aggregate = Assert.IsType<SqlAggregateFunctionExpression>(
            Assert.Single(result.SelectColumnCollection.SelectColumns).ColumnExpression);
        Assert.Equal(function, aggregate.Function);
        var conditional = Assert.IsType<SqlConditionalExpression>(Assert.Single(aggregate.Arguments));
        var predicate = Assert.IsType<SqlBinaryExpression>(conditional.Test);
        Assert.Equal(SqlExpressionType.GreaterThan, predicate.NodeType);
        AssertColumn(predicate.Left, result.FromSource.Alias, "employee_id");
        Assert.Equal(10, Assert.IsType<SqlLiteralExpression>(predicate.Right).LiteralValue);
        Assert.Equal(1, Assert.IsType<SqlLiteralExpression>(conditional.IfTrue).LiteralValue);
        Assert.Null(conditional.IfFalse);
    }

    [Fact]
    public void Convert_GroupedOrderedStringJoin_StoresSeparatorAndOrderingOnAggregate()
    {
        var query = Employees().GroupBy(employee => employee.Department).Select(group =>
            string.Join("|", group.OrderByDescending(employee => employee.Id)
                .ThenBy(employee => employee.Name).Select(employee => employee.Name)));

        var result = Convert(query);
        var alias = result.FromSource.Alias;
        var aggregate = Assert.IsType<SqlStringFunctionExpression>(
            Assert.Single(result.SelectColumnCollection.SelectColumns).ColumnExpression);

        Assert.Null(result.OrderByClause);
        Assert.Equal(SqlStringFunction.JoinAggregate, aggregate.StringFunction);
        AssertColumn(aggregate.StringExpression, alias, "employee_name");
        Assert.Collection(aggregate.Arguments,
            separator => Assert.Equal("|", Assert.IsType<SqlLiteralExpression>(separator).LiteralValue),
            ordering => Assert.Collection(Assert.IsType<SqlOrderByClauseExpression>(ordering).OrderByColumns,
                first =>
                {
                    Assert.Equal(SortDirection.Descending, first.Direction);
                    AssertColumn(first.ColumnExpression, alias, "employee_id");
                },
                second =>
                {
                    Assert.Equal(SortDirection.Ascending, second.Direction);
                    AssertColumn(second.ColumnExpression, alias, "employee_name");
                }));
    }

    [Fact]
    public void Convert_GroupedStringConcat_UsesTheSelectedColumn()
    {
        var query = Employees().GroupBy(employee => employee.Department)
            .Select(group => string.Concat(group.Select(employee => employee.Name)));

        var result = Convert(query);
        var aggregate = Assert.IsType<SqlStringFunctionExpression>(
            Assert.Single(result.SelectColumnCollection.SelectColumns).ColumnExpression);

        Assert.Equal(SqlStringFunction.ConcatAggregate, aggregate.StringFunction);
        AssertColumn(aggregate.StringExpression, result.FromSource.Alias, "employee_name");
    }

    private static SqlDerivedTableExpression Convert(IQueryable query)
        => Assert.IsType<SqlDerivedTableExpression>(LinqToSqlTestConverter.Convert(query.Expression, EmployeeMapping));

    private static SqlExpression Projected(SqlDerivedTableExpression query, string alias)
        => Assert.Single(query.SelectColumnCollection.SelectColumns, column => column.Alias == alias).ColumnExpression;

    private static SqlAggregateFunctionExpression Aggregate(
        SqlDerivedTableExpression query, string alias, SqlAggregateFunction function)
    {
        var aggregate = Assert.IsType<SqlAggregateFunctionExpression>(Projected(query, alias));
        Assert.Equal(function, aggregate.Function);
        return aggregate;
    }

    private static void AssertColumn(SqlExpression expression, Guid sourceAlias, string columnName)
    {
        var column = Assert.IsType<SqlDataSourceColumnExpression>(expression);
        Assert.Equal(sourceAlias, column.DataSourceAlias);
        Assert.Equal(columnName, column.ColumnName);
    }

    private static void AssertCountCondition(
        FilterCondition condition, bool useOr, SqlExpressionType comparison, int bound)
    {
        Assert.Equal(useOr, condition.UseOrOperator);
        var predicate = Assert.IsType<SqlBinaryExpression>(condition.Predicate);
        Assert.Equal(comparison, predicate.NodeType);
        Assert.Equal(SqlAggregateFunction.Count, Assert.IsType<SqlAggregateFunctionExpression>(predicate.Left).Function);
        Assert.Equal(bound, Assert.IsType<SqlLiteralExpression>(predicate.Right).LiteralValue);
    }

    private sealed record Employee(int Id, string Department, string Name);
}
