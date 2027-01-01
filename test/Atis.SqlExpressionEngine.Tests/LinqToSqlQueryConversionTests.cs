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
            .HavingOr(group => group.Count() > 10)
            .Select(group => group.Key);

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
    public void Convert_JoinWithEqualityKey_AddsInnerJoinAndProjectsBothSources()
    {
        var query = Employees().Join(
            Employees(),
            employee => employee.Department,
            colleague => colleague.Department,
            (employee, colleague) => new { EmployeeNumber = employee.Id, ColleagueName = colleague.Name });

        var result = Convert(query);
        var join = Assert.Single(result.Joins);

        AssertTable(result.FromSource.QuerySource, "employees");
        AssertTable(join.QuerySource, "employees");
        Assert.Equal(SqlJoinType.Inner, join.JoinType);
        Assert.False(join.IsNavigationJoin);
        Assert.Null(join.JoinName);

        var predicate = Assert.IsType<SqlBinaryExpression>(join.JoinCondition);
        Assert.Equal(SqlExpressionType.Equal, predicate.NodeType);
        AssertColumn(predicate.Left, result.FromSource.Alias, "department_code");
        AssertColumn(predicate.Right, join.Alias, "department_code");

        Assert.Collection(result.SelectColumnCollection.SelectColumns,
            column =>
            {
                Assert.Equal("EmployeeNumber", column.Alias);
                AssertColumn(column.ColumnExpression, result.FromSource.Alias, "employee_id");
            },
            column =>
            {
                Assert.Equal("ColleagueName", column.Alias);
                AssertColumn(column.ColumnExpression, join.Alias, "employee_name");
            });
    }

    [Fact]
    public void Convert_JoinWithCompositeKey_CombinesKeyEqualitiesInSelectorOrder()
    {
        var query = Employees().Join(
            Employees(),
            employee => new { employee.Department, employee.Id },
            colleague => new { colleague.Department, colleague.Id },
            (employee, colleague) => new { EmployeeName = employee.Name, ColleagueNumber = colleague.Id });

        var result = Convert(query);
        var join = Assert.Single(result.Joins);

        Assert.Equal(SqlJoinType.Inner, join.JoinType);
        var predicate = Assert.IsType<SqlBinaryExpression>(join.JoinCondition);
        Assert.Equal(SqlExpressionType.AndAlso, predicate.NodeType);
        AssertJoinEquality(predicate.Left,
            result.FromSource.Alias, "department_code",
            join.Alias, "department_code");
        AssertJoinEquality(predicate.Right,
            result.FromSource.Alias, "employee_id",
            join.Alias, "employee_id");

        Assert.Collection(result.SelectColumnCollection.SelectColumns,
            column =>
            {
                Assert.Equal("EmployeeName", column.Alias);
                AssertColumn(column.ColumnExpression, result.FromSource.Alias, "employee_name");
            },
            column =>
            {
                Assert.Equal("ColleagueNumber", column.Alias);
                AssertColumn(column.ColumnExpression, join.Alias, "employee_id");
            });
    }

    [Fact]
    public void Convert_GroupJoinWithScalarKey_ProjectsCorrelatedCountSubquery()
    {
        var query = Employees().GroupJoin(
            Employees(),
            employee => employee.Department,
            colleague => colleague.Department,
            (employee, colleagues) => new
            {
                EmployeeNumber = employee.Id,
                ColleagueCount = colleagues.Count()
            });

        var result = Convert(query);

        AssertTable(result.FromSource.QuerySource, "employees");
        Assert.Empty(result.Joins);
        Assert.False(result.SelectColumnCollection.IsScalar);
        Assert.Collection(result.SelectColumnCollection.SelectColumns,
            column =>
            {
                Assert.Equal("EmployeeNumber", column.Alias);
                AssertColumn(column.ColumnExpression, result.FromSource.Alias, "employee_id");
            },
            column =>
            {
                Assert.Equal("ColleagueCount", column.Alias);
                var subquery = Assert.IsType<SqlDerivedTableExpression>(column.ColumnExpression);

                AssertTable(subquery.FromSource.QuerySource, "employees");
                Assert.Empty(subquery.Joins);
                var condition = Assert.Single(subquery.WhereClause.FilterConditions);
                Assert.False(condition.UseOrOperator);
                var predicate = Assert.IsType<SqlBinaryExpression>(condition.Predicate);
                Assert.Equal(SqlExpressionType.Equal, predicate.NodeType);
                AssertColumn(predicate.Left, result.FromSource.Alias, "department_code");
                AssertColumn(predicate.Right, subquery.FromSource.Alias, "department_code");

                var aggregateProjection = Assert.Single(subquery.SelectColumnCollection.SelectColumns);
                Assert.Equal("Col1", aggregateProjection.Alias);
                var count = Assert.IsType<SqlAggregateFunctionExpression>(aggregateProjection.ColumnExpression);
                Assert.Equal(SqlAggregateFunction.Count, count.Function);
                Assert.Empty(count.Arguments);
            });

        var model = Assert.IsType<SqlMemberInitExpression>(result.QueryShape);
        Assert.Collection(model.Bindings,
            binding =>
            {
                Assert.Equal("EmployeeNumber", binding.MemberName);
                AssertColumn(binding.SqlExpression, result.FromSource.Alias, "employee_id");
            },
            binding =>
            {
                Assert.Equal("ColleagueCount", binding.MemberName);
                Assert.IsType<SqlDerivedTableExpression>(binding.SqlExpression);
            });
    }

    [Fact]
    public void Convert_SelectManyWithIndependentSource_AddsCrossJoinAndSelectsInnerModel()
    {
        var query = Employees().SelectMany(IndependentEmployeesSelector());

        var result = Convert(query);
        var join = Assert.Single(result.Joins);

        AssertTable(result.FromSource.QuerySource, "employees");
        AssertTable(join.QuerySource, "employees");
        Assert.Equal(SqlJoinType.Cross, join.JoinType);
        Assert.Null(join.JoinCondition);
        Assert.False(join.IsNavigationJoin);
        Assert.Null(join.JoinName);

        Assert.Collection(result.SelectColumnCollection.SelectColumns,
            column =>
            {
                Assert.Equal(nameof(Employee.Id), column.Alias);
                AssertColumn(column.ColumnExpression, join.Alias, "employee_id");
            },
            column =>
            {
                Assert.Equal(nameof(Employee.Department), column.Alias);
                AssertColumn(column.ColumnExpression, join.Alias, "department_code");
            },
            column =>
            {
                Assert.Equal(nameof(Employee.Name), column.Alias);
                AssertColumn(column.ColumnExpression, join.Alias, "employee_name");
            });

        var model = Assert.IsType<SqlDataSourceQueryShapeExpression>(result.QueryShape);
        Assert.Equal(join.Alias, model.DataSourceAlias);
        Assert.Collection(Assert.IsType<SqlMemberInitExpression>(model.ShapeExpression).Bindings,
            binding =>
            {
                Assert.Equal(nameof(Employee.Id), binding.MemberName);
                AssertColumn(binding.SqlExpression, join.Alias, "employee_id");
            },
            binding =>
            {
                Assert.Equal(nameof(Employee.Department), binding.MemberName);
                AssertColumn(binding.SqlExpression, join.Alias, "department_code");
            },
            binding =>
            {
                Assert.Equal(nameof(Employee.Name), binding.MemberName);
                AssertColumn(binding.SqlExpression, join.Alias, "employee_name");
            });
    }

    [Fact]
    public void Convert_SelectManyWithResultSelector_ProjectsBothCrossJoinedSources()
    {
        var query = Employees().SelectMany(
            IndependentEmployeesSelector(),
            (employee, colleague) => new
            {
                EmployeeNumber = employee.Id,
                ColleagueName = colleague.Name
            });

        var result = Convert(query);
        var join = Assert.Single(result.Joins);

        Assert.Equal(SqlJoinType.Cross, join.JoinType);
        Assert.Null(join.JoinCondition);
        Assert.False(join.IsNavigationJoin);
        Assert.Null(join.JoinName);
        Assert.Collection(result.SelectColumnCollection.SelectColumns,
            column =>
            {
                Assert.Equal("EmployeeNumber", column.Alias);
                AssertColumn(column.ColumnExpression, result.FromSource.Alias, "employee_id");
            },
            column =>
            {
                Assert.Equal("ColleagueName", column.Alias);
                AssertColumn(column.ColumnExpression, join.Alias, "employee_name");
            });

        var model = Assert.IsType<SqlMemberInitExpression>(result.QueryShape);
        Assert.Collection(model.Bindings,
            binding =>
            {
                Assert.Equal("EmployeeNumber", binding.MemberName);
                AssertColumn(binding.SqlExpression, result.FromSource.Alias, "employee_id");
            },
            binding =>
            {
                Assert.Equal("ColleagueName", binding.MemberName);
                AssertColumn(binding.SqlExpression, join.Alias, "employee_name");
            });
    }

    [Theory]
    [InlineData(false, SqlJoinType.Inner)]
    [InlineData(true, SqlJoinType.Left)]
    public void Convert_SelectManyWithCorrelatedSource_ResolvesPredicateAsJoinCondition(
        bool defaultIfEmpty, SqlJoinType expectedJoinType)
    {
        var query = Employees().SelectMany(
            CorrelatedEmployeesSelector(defaultIfEmpty),
            (employee, colleague) => new
            {
                EmployeeNumber = employee.Id,
                ColleagueName = colleague.Name
            });

        var result = Convert(query);
        var join = Assert.Single(result.Joins);

        AssertTable(join.QuerySource, "employees");
        Assert.Equal(expectedJoinType, join.JoinType);
        Assert.False(join.IsNavigationJoin);
        Assert.Null(join.JoinName);
        var predicate = Assert.IsType<SqlBinaryExpression>(join.JoinCondition);
        Assert.Equal(SqlExpressionType.Equal, predicate.NodeType);
        AssertColumn(predicate.Left, join.Alias, "department_code");
        AssertColumn(predicate.Right, result.FromSource.Alias, "department_code");
        Assert.Null(result.WhereClause);
        Assert.Collection(result.SelectColumnCollection.SelectColumns,
            column =>
            {
                Assert.Equal("EmployeeNumber", column.Alias);
                AssertColumn(column.ColumnExpression, result.FromSource.Alias, "employee_id");
            },
            column =>
            {
                Assert.Equal("ColleagueName", column.Alias);
                AssertColumn(column.ColumnExpression, join.Alias, "employee_name");
            });
    }

    [Fact]
    public void Convert_GroupJoinThenDefaultIfEmptySelectMany_ProducesLeftJoin()
    {
        var employees = Employees();
        var colleagues = Employees();
        var query =
            from employee in employees
            join colleague in colleagues
                on employee.Department equals colleague.Department into colleagueGroup
            from colleague in colleagueGroup.DefaultIfEmpty()
            select new
            {
                EmployeeNumber = employee.Id,
                ColleagueName = colleague.Name
            };

        var result = Convert(query);
        var join = Assert.Single(result.Joins);

        AssertTable(result.FromSource.QuerySource, "employees");
        AssertTable(join.QuerySource, "employees");
        Assert.Equal(SqlJoinType.Left, join.JoinType);
        Assert.False(join.IsNavigationJoin);
        Assert.Null(join.JoinName);
        var predicate = Assert.IsType<SqlBinaryExpression>(join.JoinCondition);
        Assert.Equal(SqlExpressionType.Equal, predicate.NodeType);
        AssertColumn(predicate.Left, result.FromSource.Alias, "department_code");
        AssertColumn(predicate.Right, join.Alias, "department_code");
        Assert.Collection(result.SelectColumnCollection.SelectColumns,
            column =>
            {
                Assert.Equal("EmployeeNumber", column.Alias);
                AssertColumn(column.ColumnExpression, result.FromSource.Alias, "employee_id");
            },
            column =>
            {
                Assert.Equal("ColleagueName", column.Alias);
                AssertColumn(column.ColumnExpression, join.Alias, "employee_name");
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

    [Fact]
    public void Convert_DistinctAfterTake_TakesTheRowsFirstThenMakesThemDistinct()
    {
        // SQL runs DISTINCT before TOP, so "select distinct top (3)" would be "3 distinct values", not C#'s
        // "3 rows, then their distinct values"
        var query = Employees().Select(employee => new { employee.Name }).Take(3).Distinct();

        var result = Convert(query);

        Assert.True(result.IsDistinct);
        Assert.Null(result.Top);
        var inner = Assert.IsType<SqlDerivedTableExpression>(result.FromSource.QuerySource);
        Assert.Equal(3, inner.Top);
        Assert.False(inner.IsDistinct);
    }

    [Fact]
    public void Convert_TakeAfterDistinct_TakesFromTheDistinctRows()
    {
        var query = Employees().Select(employee => new { employee.Name }).Distinct().Take(3);

        var result = Convert(query);

        // SQL applies DISTINCT before TOP, so no wrap is needed: one flat "select distinct top (3)"
        Assert.True(result.IsDistinct);
        Assert.Equal(3, result.Top);
        Assert.IsNotType<SqlDerivedTableExpression>(result.FromSource.QuerySource);
    }

    [Fact]
    public void Convert_DistinctAfterProjection_MarksProjectedQueryDistinct()
    {
        var query = Employees()
            .Select(employee => new { Team = employee.Department, EmployeeName = employee.Name })
            .Distinct();

        var result = Convert(query);

        Assert.True(result.IsDistinct);
        Assert.Collection(result.SelectColumnCollection.SelectColumns,
            column =>
            {
                Assert.Equal("Team", column.Alias);
                AssertColumn(column.ColumnExpression, result.FromSource.Alias, "department_code");
            },
            column =>
            {
                Assert.Equal("EmployeeName", column.Alias);
                AssertColumn(column.ColumnExpression, result.FromSource.Alias, "employee_name");
            });
    }

    [Fact]
    public void Convert_Union_StoresBothProjectedBranchesInOrder()
    {
        var sales = Employees()
            .Where(employee => employee.Department == "Sales")
            .Select(employee => new { Team = employee.Department, EmployeeNumber = employee.Id });
        var support = Employees()
            .Where(employee => employee.Department == "Support")
            .Select(employee => new { Team = employee.Department, EmployeeNumber = employee.Id });

        var union = Assert.IsType<SqlUnionQueryExpression>(ConvertExpression(sales.Union(support).Expression));

        Assert.Collection(union.Unions,
            item => AssertUnionBranch(item, "Sales"),
            item => AssertUnionBranch(item, "Support"));
    }

    [Fact]
    public void Convert_AnyWithPredicate_ProducesExistsOverFilteredLiteralProjection()
    {
        Expression<Func<Employee, bool>> predicate = employee => employee.Id > 10;
        var call = QueryablePredicateCall(nameof(Queryable.Any), predicate);

        var exists = Assert.IsType<SqlExistsExpression>(ConvertExpression(call));
        var subquery = exists.SubQuery;

        AssertTable(subquery.FromSource.QuerySource, "employees");
        var condition = Assert.Single(subquery.WhereClause.FilterConditions);
        Assert.False(condition.UseOrOperator);
        var comparison = Assert.IsType<SqlBinaryExpression>(condition.Predicate);
        Assert.Equal(SqlExpressionType.GreaterThan, comparison.NodeType);
        AssertColumn(comparison.Left, subquery.FromSource.Alias, "employee_id");
        Assert.Equal(10, Assert.IsType<SqlLiteralExpression>(comparison.Right).LiteralValue);
        var projection = Assert.Single(subquery.SelectColumnCollection.SelectColumns);
        Assert.Equal("Col1", projection.Alias);
        Assert.Equal(1, Assert.IsType<SqlLiteralExpression>(projection.ColumnExpression).LiteralValue);
        Assert.True(subquery.SelectColumnCollection.IsScalar);
    }

    [Theory]
    [InlineData(nameof(Queryable.First))]
    [InlineData(nameof(Queryable.FirstOrDefault))]
    public void Convert_FirstFamilyWithPredicate_FiltersAndTakesOne(string methodName)
    {
        Expression<Func<Employee, bool>> predicate = employee => employee.Department == "Sales";

        var result = Assert.IsType<SqlDerivedTableExpression>(
            ConvertExpression(QueryablePredicateCall(methodName, predicate)));

        Assert.Equal(1, result.Top);
        var comparison = Assert.IsType<SqlBinaryExpression>(
            Assert.Single(result.WhereClause.FilterConditions).Predicate);
        Assert.Equal(SqlExpressionType.Equal, comparison.NodeType);
        AssertColumn(comparison.Left, result.FromSource.Alias, "department_code");
        Assert.Equal("Sales", Assert.IsType<SqlLiteralExpression>(comparison.Right).LiteralValue);
        AssertEmployeeProjection(result, result.FromSource.Alias);
    }

    [Theory]
    [InlineData(nameof(Queryable.Single))]
    [InlineData(nameof(Queryable.SingleOrDefault))]
    public void Convert_SingleFamilyWithPredicate_FiltersAndTakesTwo(string methodName)
    {
        Expression<Func<Employee, bool>> predicate = employee => employee.Department == "Sales";

        var result = Assert.IsType<SqlDerivedTableExpression>(
            ConvertExpression(QueryablePredicateCall(methodName, predicate)));

        Assert.Equal(2, result.Top);
        var comparison = Assert.IsType<SqlBinaryExpression>(
            Assert.Single(result.WhereClause.FilterConditions).Predicate);
        Assert.Equal(SqlExpressionType.Equal, comparison.NodeType);
        AssertColumn(comparison.Left, result.FromSource.Alias, "department_code");
        Assert.Equal("Sales", Assert.IsType<SqlLiteralExpression>(comparison.Right).LiteralValue);
        AssertEmployeeProjection(result, result.FromSource.Alias);
    }

    [Theory]
    [InlineData(false, SortDirection.Ascending, SortDirection.Descending)]
    [InlineData(true, SortDirection.Descending, SortDirection.Ascending)]
    public void Convert_OrderByThenBy_PreservesKeyOrderAndDirections(
        bool descendingFirst, SortDirection firstDirection, SortDirection secondDirection)
    {
        var employees = Employees();
        var query = descendingFirst
            ? employees.OrderByDescending(employee => employee.Department).ThenBy(employee => employee.Id)
            : employees.OrderBy(employee => employee.Department).ThenByDescending(employee => employee.Id);

        var result = Convert(query);

        Assert.Collection(result.OrderByClause.OrderByColumns,
            first =>
            {
                Assert.Equal(firstDirection, first.Direction);
                AssertColumn(first.ColumnExpression, result.FromSource.Alias, "department_code");
            },
            second =>
            {
                Assert.Equal(secondDirection, second.Direction);
                AssertColumn(second.ColumnExpression, result.FromSource.Alias, "employee_id");
            });
    }

    [Fact]
    public void Convert_SkipWithoutTake_RecordsOnlyRowOffset()
    {
        var result = Convert(Employees().OrderBy(employee => employee.Id).Skip(5));

        Assert.Equal(5, result.RowOffset);
        Assert.Null(result.RowsPerPage);
        Assert.Null(result.Top);
        AssertColumn(Assert.Single(result.OrderByClause.OrderByColumns).ColumnExpression,
            result.FromSource.Alias, "employee_id");
    }

    [Theory]
    [InlineData(5)]
    [InlineData(0)]
    public void Convert_TakeWithoutSkip_RecordsRequestedTop(int count)
    {
        var result = Convert(Employees().Take(count));

        Assert.Equal(count, result.Top);
        Assert.Null(result.RowOffset);
        Assert.Null(result.RowsPerPage);
    }

    [Fact]
    public void Convert_SkipThenTake_RecordsOffsetAndPageSize()
    {
        var result = Convert(Employees().OrderBy(employee => employee.Id).Skip(5).Take(3));

        Assert.Equal(5, result.RowOffset);
        Assert.Equal(3, result.RowsPerPage);
        Assert.Null(result.Top);
        var order = Assert.Single(result.OrderByClause.OrderByColumns);
        Assert.Equal(SortDirection.Ascending, order.Direction);
        AssertColumn(order.ColumnExpression, result.FromSource.Alias, "employee_id");
    }

    private static SqlDerivedTableExpression Convert(IQueryable query)
        => Assert.IsType<SqlDerivedTableExpression>(LinqToSqlTestConverter.Convert(query.Expression, EmployeeMapping));

    private static SqlExpression ConvertExpression(Expression expression)
        => LinqToSqlTestConverter.Convert(expression, EmployeeMapping);

    private static Expression<Func<Employee, IEnumerable<Employee>>> IndependentEmployeesSelector()
        => Expression.Lambda<Func<Employee, IEnumerable<Employee>>>(
            Employees().Expression,
            Expression.Parameter(typeof(Employee), "employee"));

    private static Expression<Func<Employee, IEnumerable<Employee>>> CorrelatedEmployeesSelector(bool defaultIfEmpty)
    {
        var employee = Expression.Parameter(typeof(Employee), "employee");
        var colleague = Expression.Parameter(typeof(Employee), "colleague");
        var predicate = Expression.Lambda<Func<Employee, bool>>(
            Expression.Equal(
                Expression.Property(colleague, nameof(Employee.Department)),
                Expression.Property(employee, nameof(Employee.Department))),
            colleague);
        Expression collection = Expression.Call(
            typeof(Queryable),
            nameof(Queryable.Where),
            [typeof(Employee)],
            Employees().Expression,
            Expression.Quote(predicate));
        if (defaultIfEmpty)
        {
            collection = Expression.Call(
                typeof(Queryable),
                nameof(Queryable.DefaultIfEmpty),
                [typeof(Employee)],
                collection);
        }

        return Expression.Lambda<Func<Employee, IEnumerable<Employee>>>(collection, employee);
    }

    private static MethodCallExpression QueryablePredicateCall(
        string methodName, Expression<Func<Employee, bool>> predicate)
        => Expression.Call(
            typeof(Queryable),
            methodName,
            [typeof(Employee)],
            Employees().Expression,
            Expression.Quote(predicate));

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

    private static void AssertJoinEquality(
        SqlExpression expression,
        Guid leftAlias, string leftColumn,
        Guid rightAlias, string rightColumn)
    {
        var equality = Assert.IsType<SqlBinaryExpression>(expression);
        Assert.Equal(SqlExpressionType.Equal, equality.NodeType);
        AssertColumn(equality.Left, leftAlias, leftColumn);
        AssertColumn(equality.Right, rightAlias, rightColumn);
    }

    private static void AssertTable(SqlExpression expression, string tableName)
        => Assert.Equal(tableName, Assert.IsType<SqlTableExpression>(expression).SqlTable.TableName);

    private static void AssertEmployeeProjection(SqlDerivedTableExpression query, Guid alias)
    {
        Assert.Collection(query.SelectColumnCollection.SelectColumns,
            column =>
            {
                Assert.Equal(nameof(Employee.Id), column.Alias);
                AssertColumn(column.ColumnExpression, alias, "employee_id");
            },
            column =>
            {
                Assert.Equal(nameof(Employee.Department), column.Alias);
                AssertColumn(column.ColumnExpression, alias, "department_code");
            },
            column =>
            {
                Assert.Equal(nameof(Employee.Name), column.Alias);
                AssertColumn(column.ColumnExpression, alias, "employee_name");
            });
    }

    private static void AssertUnionBranch(UnionItem item, string department)
    {
        Assert.Equal(SqlUnionType.Union, item.UnionType);
        var branch = item.DerivedTable;
        AssertTable(branch.FromSource.QuerySource, "employees");
        var comparison = Assert.IsType<SqlBinaryExpression>(
            Assert.Single(branch.WhereClause.FilterConditions).Predicate);
        Assert.Equal(SqlExpressionType.Equal, comparison.NodeType);
        AssertColumn(comparison.Left, branch.FromSource.Alias, "department_code");
        Assert.Equal(department, Assert.IsType<SqlLiteralExpression>(comparison.Right).LiteralValue);
        Assert.Collection(branch.SelectColumnCollection.SelectColumns,
            column =>
            {
                Assert.Equal("Team", column.Alias);
                AssertColumn(column.ColumnExpression, branch.FromSource.Alias, "department_code");
            },
            column =>
            {
                Assert.Equal("EmployeeNumber", column.Alias);
                AssertColumn(column.ColumnExpression, branch.FromSource.Alias, "employee_id");
            });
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
