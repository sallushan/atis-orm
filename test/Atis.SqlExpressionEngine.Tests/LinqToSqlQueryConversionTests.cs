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
            new TableColumn("department_code", nameof(Employee.Department))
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

    private static SqlDerivedTableExpression Convert(IQueryable query)
        => Assert.IsType<SqlDerivedTableExpression>(LinqToSqlTestConverter.Convert(query.Expression, EmployeeMapping));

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

    private sealed record Employee(int Id, string Department);
}
