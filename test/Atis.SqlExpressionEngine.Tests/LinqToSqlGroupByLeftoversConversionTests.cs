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
///     The GroupBy paths <see cref="LinqToSqlQueryConversionTests"/> does not reach:
///     <see cref="GroupByQueryMethodExpressionConverter"/> (element selector, result selector, what is wrapped),
///     <see cref="GroupByKeyExpressionConverter"/> and its factory, <see cref="GroupFieldConverter"/> (<c>SelectField</c>),
///     the group-aware aggregates of <see cref="AggregateMethodExpressionConverter"/> and
///     <see cref="AggregateStringFunctionConverter"/>, and how <see cref="SqlExpressionVisitor"/> treats the group by list.
///     The query roots are real <see cref="QueryRootExpression"/> nodes, so no stand-in rewriting is needed.
/// </summary>
public class LinqToSqlGroupByLeftoversConversionTests
{
    private static readonly EntityMetadata EmployeeMapping = new(
        typeof(Employee),
        new SqlTable("employees"),
        [
            new TableColumn("employee_id", nameof(Employee.Id)),
            new TableColumn("department_code", nameof(Employee.Department)),
            new TableColumn("employee_name", nameof(Employee.Name)),
            new TableColumn("employee_salary", nameof(Employee.Salary))
        ],
        new Dictionary<string, NavigationInfo>(),
        new Dictionary<string, LambdaExpression>());

    private readonly VariableIdentityProvider identityProvider = new();

    private static IQueryable<Employee> Employees()
        => new EnumerableQuery<Employee>(new QueryRootExpression(typeof(Employee)));

    // ---- GroupBy: element selector and result selector ----

    [Fact]
    public void Convert_GroupByWithElementSelector_GroupsByTheKeyAndAggregatesTheElement()
    {
        var query = Employees()
            .GroupBy(employee => employee.Department, employee => employee.Salary)
            .Select(group => new { Team = group.Key, Total = group.Sum(salary => salary) });

        var result = Convert(query);
        var alias = result.FromSource.Alias;

        AssertColumn(Assert.Single(result.GroupByClause), alias, "department_code");
        Assert.Equal(["Team", "Total"], Aliases(result));
        AssertColumn(Projected(result, "Team"), alias, "department_code");
        AssertColumn(Assert.Single(Aggregate(result, "Total", SqlAggregateFunction.Sum).Arguments), alias, "employee_salary");
    }

    [Fact]
    public void Convert_GroupByWithResultSelector_ProjectsTheResultSelectorMembers()
    {
        var query = Employees().GroupBy(
            employee => employee.Department,
            (team, members) => new { Team = team, Size = members.Count() });

        var result = Convert(query);
        var alias = result.FromSource.Alias;

        AssertColumn(Assert.Single(result.GroupByClause), alias, "department_code");
        Assert.Equal(["Team", "Size"], Aliases(result));
        AssertColumn(Projected(result, "Team"), alias, "department_code");
        Assert.Empty(Aggregate(result, "Size", SqlAggregateFunction.Count).Arguments);
    }

    [Fact]
    public void Convert_GroupByOnExpressionKey_GroupsByTheWholeExpression()
    {
        var query = Employees()
            .GroupBy(employee => employee.Id / 10)
            .Select(group => new { Bucket = group.Key, Size = group.Count() });

        var result = Convert(query);
        var alias = result.FromSource.Alias;

        var key = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.GroupByClause));
        Assert.Equal(SqlExpressionType.Divide, key.NodeType);
        AssertColumn(key.Left, alias, "employee_id");
        Assert.Equal(10, Assert.IsType<SqlLiteralExpression>(key.Right).LiteralValue);
        var bucket = Assert.IsType<SqlBinaryExpression>(Projected(result, "Bucket"));
        Assert.Equal(SqlExpressionType.Divide, bucket.NodeType);
    }

    [Fact]
    public void Convert_GroupByWithResultSelectorUsingOnlyTheKey_ProjectsTheKeyColumn()
    {
        var query = Employees().GroupBy(
            employee => employee.Department,
            (team, members) => new { Team = team });

        var result = Convert(query);

        AssertColumn(Assert.Single(result.GroupByClause), result.FromSource.Alias, "department_code");
        // The member name is kept, as in the same projection written as a Select (it used to come out as Col1).
        var column = Assert.Single(result.SelectColumnCollection.SelectColumns);
        Assert.Equal("Team", column.Alias);
        AssertColumn(column.ColumnExpression, result.FromSource.Alias, "department_code");
    }

    [Fact]
    public void Convert_GroupByWithElementAndResultSelectors_AggregatesTheElementOfEachGroup()
    {
        var query = Employees().GroupBy(
            employee => employee.Department,
            employee => employee.Salary,
            (team, salaries) => new { Team = team, Total = salaries.Sum(salary => salary), Size = salaries.Count() });

        var result = Convert(query);
        var alias = result.FromSource.Alias;

        AssertColumn(Assert.Single(result.GroupByClause), alias, "department_code");
        Assert.Equal(["Team", "Total", "Size"], Aliases(result));
        AssertColumn(Projected(result, "Team"), alias, "department_code");
        AssertColumn(Assert.Single(Aggregate(result, "Total", SqlAggregateFunction.Sum).Arguments), alias, "employee_salary");
        Assert.Empty(Aggregate(result, "Size", SqlAggregateFunction.Count).Arguments);
    }

    // ---- GroupBy: what ends up where ----

    [Fact]
    public void Convert_WhereBeforeGroupBy_StaysInTheWhereClause()
    {
        var query = Employees()
            .Where(employee => employee.Id > 5)
            .GroupBy(employee => employee.Department)
            .Select(group => new { Team = group.Key, Size = group.Count() });

        var result = Convert(query);

        Assert.Null(result.HavingClause);
        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        AssertColumn(predicate.Left, result.FromSource.Alias, "employee_id");
        AssertColumn(Assert.Single(result.GroupByClause), result.FromSource.Alias, "department_code");
    }

    [Fact]
    public void Convert_PlainWhereDirectlyAfterGroupBy_BecomesHavingNotWhere()
    {
        var query = Employees()
            .GroupBy(employee => employee.Department)
            .Where(group => group.Count() > 3)
            .Select(group => group.Key);

        var result = Convert(query);

        Assert.Null(result.WhereClause);
        var having = Assert.IsType<SqlFilterClauseExpression>(result.HavingClause);
        var condition = Assert.Single(having.FilterConditions);
        Assert.False(condition.UseOrOperator);
        var predicate = Assert.IsType<SqlBinaryExpression>(condition.Predicate);
        Assert.Equal(SqlExpressionType.GreaterThan, predicate.NodeType);
        Assert.Equal(SqlAggregateFunction.Count, Assert.IsType<SqlAggregateFunctionExpression>(predicate.Left).Function);
        Assert.Equal(3, Assert.IsType<SqlLiteralExpression>(predicate.Right).LiteralValue);
    }

    [Fact]
    public void Convert_HavingOnAggregateOfAColumn_UsesTheGroupedSourceColumnAsOperand()
    {
        var query = Employees()
            .GroupBy(employee => employee.Department)
            .Where(group => group.Sum(employee => employee.Salary) > 1000m)
            .Select(group => group.Key);

        var result = Convert(query);

        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.HavingClause.FilterConditions).Predicate);
        var sum = Assert.IsType<SqlAggregateFunctionExpression>(predicate.Left);
        Assert.Equal(SqlAggregateFunction.Sum, sum.Function);
        AssertColumn(Assert.Single(sum.Arguments), result.FromSource.Alias, "employee_salary");
    }

    [Fact]
    public void Convert_SelectOverGroupFollowedByWhere_FiltersTheProjectedColumnsOfAnInnerGroupedQuery()
    {
        var query = Employees()
            .GroupBy(employee => employee.Department)
            .Select(group => new { Team = group.Key, Size = group.Count() })
            .Where(row => row.Size > 1);

        var result = Convert(query);

        var inner = Assert.IsType<SqlDerivedTableExpression>(result.FromSource.QuerySource);
        AssertColumn(Assert.Single(inner.GroupByClause), inner.FromSource.Alias, "department_code");
        Assert.Empty(result.GroupByClause);
        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        AssertColumn(predicate.Left, result.FromSource.Alias, "Size");
    }

    [Fact]
    public void Convert_GroupByOverATakenQuery_GroupsTheTakenRowsFromAnInnerQuery()
    {
        var query = Employees()
            .OrderBy(employee => employee.Id)
            .Take(10)
            .GroupBy(employee => employee.Department)
            .Select(group => new { Team = group.Key, Size = group.Count() });

        var result = Convert(query);

        var inner = Assert.IsType<SqlDerivedTableExpression>(result.FromSource.QuerySource);
        Assert.Equal(10, inner.Top);
        AssertColumn(Assert.Single(result.GroupByClause), result.FromSource.Alias, "Department");
    }

    [Fact]
    public void Convert_OrderByAfterGroupedProjection_OrdersByTheProjectedColumn()
    {
        var query = Employees()
            .GroupBy(employee => employee.Department)
            .Select(group => new { Team = group.Key, Size = group.Count() })
            .OrderByDescending(row => row.Size);

        var result = Convert(query);

        var order = Assert.Single(result.OrderByClause.OrderByColumns);
        Assert.Equal(SortDirection.Descending, order.Direction);
        Assert.Equal("Size", Assert.IsType<SqlAliasExpression>(order.ColumnExpression).ColumnAlias);
    }

    // ---- GroupBy: operand binding (variable identity) ----

    [Fact]
    public void Convert_CapturedVariableInTheGroupKey_KeepsItsIdentityInTheGroupByAndTheProjection()
    {
        var offset = 4;
        var query = Employees()
            .GroupBy(employee => employee.Id + offset)
            .Select(group => new { Bucket = group.Key });

        var result = Convert(query, identityProvider);

        var inGroupBy = Parameter(Assert.IsType<SqlBinaryExpression>(Assert.Single(result.GroupByClause)).Right);
        var inSelect = Parameter(Assert.IsType<SqlBinaryExpression>(Projected(result, "Bucket")).Right);
        Assert.Equal(4, inGroupBy.Value);
        Assert.Equal(identityProvider.GetIdentity(FindMember(query.Expression, nameof(offset)).First()), inGroupBy.Identity);
        Assert.Equal(inGroupBy.Identity, inSelect.Identity);
    }

    [Fact]
    public void Convert_SameVariableInTheGroupKeyAndInHaving_SharesOneIdentity()
    {
        var limit = 6;
        var query = Employees()
            .GroupBy(employee => employee.Id + limit)
            .Having(group => group.Count() > limit)
            .Select(group => group.Key);

        var result = Convert(query, identityProvider);

        var inKey = Parameter(Assert.IsType<SqlBinaryExpression>(Assert.Single(result.GroupByClause)).Right);
        var inHaving = Parameter(Assert.IsType<SqlBinaryExpression>(
            Assert.Single(result.HavingClause.FilterConditions).Predicate).Right);
        Assert.Equal(inKey.Identity, inHaving.Identity);
    }

    [Fact]
    public void Convert_TwoDifferentVariablesInTheGroupKeyAndInHaving_KeepTwoIdentities()
    {
        var inKeyValue = 2;
        var inHavingValue = 2;
        var query = Employees()
            .GroupBy(employee => employee.Id + inKeyValue)
            .Having(group => group.Count() > inHavingValue)
            .Select(group => group.Key);

        var result = Convert(query, identityProvider);

        var inKey = Parameter(Assert.IsType<SqlBinaryExpression>(Assert.Single(result.GroupByClause)).Right);
        var inHaving = Parameter(Assert.IsType<SqlBinaryExpression>(
            Assert.Single(result.HavingClause.FilterConditions).Predicate).Right);
        Assert.NotEqual(inKey.Identity, inHaving.Identity);
    }

    // ---- Key member ----

    [Fact]
    public void Convert_MemberOfACompositeKey_ProjectsThatKeyColumnOnly()
    {
        var query = Employees()
            .GroupBy(employee => new { Team = employee.Department, employee.Name })
            .Select(group => new { group.Key.Team, Size = group.Count() });

        var result = Convert(query);
        var alias = result.FromSource.Alias;

        Assert.Collection(result.GroupByClause,
            key => AssertColumn(key, alias, "department_code"),
            key => AssertColumn(key, alias, "employee_name"));
        Assert.Equal(["Team", "Size"], Aliases(result));
        AssertColumn(Projected(result, "Team"), alias, "department_code");
    }

    [Fact]
    public void Convert_CompositeKeyNextToAggregates_KeepsKeyColumnsThenAggregatesInOrder()
    {
        var query = Employees()
            .GroupBy(employee => new { employee.Department, employee.Name })
            .Select(group => new { group.Key, Size = group.Count() });

        var result = Convert(query);

        Assert.Equal(["Department", "Name", "Size"], Aliases(result));
        AssertColumn(Projected(result, "Department"), result.FromSource.Alias, "department_code");
        AssertColumn(Projected(result, "Name"), result.FromSource.Alias, "employee_name");
        Aggregate(result, "Size", SqlAggregateFunction.Count);
    }

    [Fact]
    public void Convert_KeyUsedInAComparisonInsideHaving_ComparesTheKeyColumn()
    {
        var query = Employees()
            .GroupBy(employee => employee.Department)
            .Where(group => group.Key == "Sales")
            .Select(group => group.Key);

        var result = Convert(query);

        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.HavingClause.FilterConditions).Predicate);
        Assert.Equal(SqlExpressionType.Equal, predicate.NodeType);
        AssertColumn(predicate.Left, result.FromSource.Alias, "department_code");
        Assert.Equal("Sales", Assert.IsType<SqlLiteralExpression>(predicate.Right).LiteralValue);
    }

    [Fact]
    public void KeyFactory_MemberNotNamedKey_IsNotClaimed()
    {
        var parameter = Expression.Parameter(typeof(IGrouping<string, Employee>), "group");
        var member = Expression.Property(Expression.Constant(new Keyed("x")), nameof(Keyed.Other));

        Assert.False(KeyFactory().TryCreate(null!, member, [], out var converter));
        Assert.Null(converter);
        Assert.NotNull(parameter);
    }

    [Fact]
    public void KeyFactory_KeyMemberOfANonGroupingType_IsNotClaimed()
    {
        var member = Expression.Property(Expression.Constant(new Keyed("x")), nameof(Keyed.Key));

        Assert.False(KeyFactory().TryCreate(null!, member, [], out var converter));
        Assert.Null(converter);
    }

    [Fact]
    public void KeyFactory_ExpressionThatIsNotAMember_IsNotClaimed()
    {
        Assert.False(KeyFactory().TryCreate(null!, Expression.Constant(1), [], out var converter));
        Assert.Null(converter);
    }

    // ---- SelectField ----

    [Fact]
    public void Convert_SelectFieldOnAGroup_ProjectsTheSelectorOverTheGroupedRow()
    {
        var query = Employees()
            .GroupBy(employee => employee.Department)
            .Select(group => new { Team = group.Key, Doubled = group.SelectField(employee => employee.Id * 2) });

        var result = Convert(query);
        var alias = result.FromSource.Alias;

        Assert.Equal(["Team", "Doubled"], Aliases(result));
        var doubled = Assert.IsType<SqlBinaryExpression>(Projected(result, "Doubled"));
        Assert.Equal(SqlExpressionType.Multiply, doubled.NodeType);
        AssertColumn(doubled.Left, alias, "employee_id");
        Assert.Equal(2, Assert.IsType<SqlLiteralExpression>(doubled.Right).LiteralValue);
    }

    [Fact]
    public void Convert_SelectFieldTwiceOnTheSameGroup_BindsEachRowParameterSeparately()
    {
        var query = Employees()
            .GroupBy(employee => employee.Department)
            .Select(group => new
            {
                Id = group.SelectField(employee => employee.Id),
                Name = group.SelectField(person => person.Name)
            });

        var result = Convert(query);

        AssertColumn(Projected(result, "Id"), result.FromSource.Alias, "employee_id");
        AssertColumn(Projected(result, "Name"), result.FromSource.Alias, "employee_name");
    }

    [Fact]
    public void Convert_SelectFieldInsideAnAggregate_FeedsTheAggregateAsItsOperand()
    {
        var query = Employees()
            .GroupBy(employee => employee.Department)
            .Select(group => new
            {
                Total = group.Sum(employee => employee.Id),
                Direct = group.SelectField(employee => employee.Id)
            });

        var result = Convert(query);

        AssertColumn(Assert.Single(Aggregate(result, "Total", SqlAggregateFunction.Sum).Arguments), result.FromSource.Alias, "employee_id");
        AssertColumn(Projected(result, "Direct"), result.FromSource.Alias, "employee_id");
    }

    [Fact]
    public void Convert_SelectFieldOutsideAGroup_ThrowsWithTheTypeItGot()
    {
        var query = Employees().Select(employee => ((IGrouping<string, Employee>)null!).SelectField(row => row.Id));

        var exception = Assert.Throws<InvalidOperationException>(() => Convert(query));

        Assert.Contains("'SelectField' can only be used on the group of a GroupBy query", exception.Message);
        Assert.Contains("but got ", exception.Message);
    }

    [Fact]
    public void SelectField_CalledDirectly_Throws()
    {
        var group = (IGrouping<string, Employee>)null!;

        Assert.Throws<Atis.SqlExpressionEngine.Exceptions.DirectCallNotSupportedException>(
            () => group.SelectField(employee => employee.Id));
    }

    [Fact]
    public void FieldFactory_SameNamedMethodOfAnotherType_IsNotClaimed()
    {
        var call = Expression.Call(typeof(Decoy), nameof(QueryExtensions.SelectField), null,
            Expression.Constant(1));

        Assert.False(new GroupFieldConverterFactory().TryCreate(null!, call, [], out var converter));
        Assert.Null(converter);
    }

    [Fact]
    public void FieldFactory_ExpressionThatIsNotACall_IsNotClaimed()
    {
        Assert.False(new GroupFieldConverterFactory().TryCreate(null!, Expression.Constant(1), [], out var converter));
        Assert.Null(converter);
    }

    // ---- Aggregates over a group ----

    [Fact]
    public void Convert_AverageOfADecimalOverAGroup_IsNotCast()
    {
        var query = Employees().GroupBy(employee => employee.Department)
            .Select(group => new { Mean = group.Average(employee => employee.Salary) });

        var result = Convert(query);

        AssertColumn(Assert.Single(Aggregate(result, "Mean", SqlAggregateFunction.Avg).Arguments), result.FromSource.Alias, "employee_salary");
    }

    [Fact]
    public void Convert_SumOfAnExpressionOverAGroup_KeepsTheWholeExpressionAsOperand()
    {
        var query = Employees().GroupBy(employee => employee.Department)
            .Select(group => new { Total = group.Sum(employee => employee.Id * 2) });

        var result = Convert(query);

        var operand = Assert.IsType<SqlBinaryExpression>(Assert.Single(Aggregate(result, "Total", SqlAggregateFunction.Sum).Arguments));
        Assert.Equal(SqlExpressionType.Multiply, operand.NodeType);
        AssertColumn(operand.Left, result.FromSource.Alias, "employee_id");
    }

    [Fact]
    public void Convert_CountOfAGroupInsideAnArithmeticExpression_KeepsTheAggregateAsAnOperand()
    {
        var query = Employees().GroupBy(employee => employee.Department)
            .Select(group => new { Next = group.Count() + 1 });

        var result = Convert(query);

        var sum = Assert.IsType<SqlBinaryExpression>(Projected(result, "Next"));
        Assert.Equal(SqlExpressionType.Add, sum.NodeType);
        Assert.Equal(SqlAggregateFunction.Count, Assert.IsType<SqlAggregateFunctionExpression>(sum.Left).Function);
        Assert.Equal(1, Assert.IsType<SqlLiteralExpression>(sum.Right).LiteralValue);
    }

    [Fact]
    public void Convert_CountWithPredicateOverAGroup_UsesTheVariableIdentityOfACapturedValue()
    {
        var minimum = 9;
        var query = Employees().GroupBy(employee => employee.Department)
            .Select(group => group.Count(employee => employee.Id > minimum));

        var result = Convert(query, identityProvider);

        var aggregate = Assert.IsType<SqlAggregateFunctionExpression>(
            Assert.Single(result.SelectColumnCollection.SelectColumns).ColumnExpression);
        var test = Assert.IsType<SqlBinaryExpression>(Assert.IsType<SqlConditionalExpression>(Assert.Single(aggregate.Arguments)).Test);
        var parameter = Parameter(test.Right);
        Assert.Equal(9, parameter.Value);
        Assert.Equal(identityProvider.GetIdentity(FindMember(query.Expression, nameof(minimum)).First()), parameter.Identity);
    }

    // ---- String aggregates over a group ----

    [Fact]
    public void Convert_GroupedStringJoinWithoutOrdering_HasOnlyTheSeparatorAsArgument()
    {
        var query = Employees().GroupBy(employee => employee.Department)
            .Select(group => string.Join(", ", group.Select(employee => employee.Name)));

        var result = Convert(query);

        var aggregate = Assert.IsType<SqlStringFunctionExpression>(
            Assert.Single(result.SelectColumnCollection.SelectColumns).ColumnExpression);
        Assert.Equal(SqlStringFunction.JoinAggregate, aggregate.StringFunction);
        AssertColumn(aggregate.StringExpression, result.FromSource.Alias, "employee_name");
        Assert.Equal(", ", Assert.IsType<SqlLiteralExpression>(Assert.Single(aggregate.Arguments)).LiteralValue);
    }

    [Fact]
    public void Convert_GroupedStringJoinWithOneOrderBy_PutsASingleOrderingAfterTheSeparator()
    {
        var query = Employees().GroupBy(employee => employee.Department)
            .Select(group => string.Join("|", group.OrderBy(employee => employee.Id).Select(employee => employee.Name)));

        var result = Convert(query);
        var aggregate = Assert.IsType<SqlStringFunctionExpression>(
            Assert.Single(result.SelectColumnCollection.SelectColumns).ColumnExpression);

        Assert.Null(result.OrderByClause);
        Assert.Equal(2, aggregate.Arguments.Count);
        var ordering = Assert.IsType<SqlOrderByClauseExpression>(aggregate.Arguments[1]);
        var column = Assert.Single(ordering.OrderByColumns);
        Assert.Equal(SortDirection.Ascending, column.Direction);
        AssertColumn(column.ColumnExpression, result.FromSource.Alias, "employee_id");
    }

    [Fact]
    public void Convert_GroupedStringJoinWithASecondOrderBy_StartsTheOrderingOver()
    {
        var query = Employees().GroupBy(employee => employee.Department)
            .Select(group => string.Join("|", group.OrderBy(employee => employee.Id)
                .OrderByDescending(employee => employee.Name).Select(employee => employee.Name)));

        var result = Convert(query);
        var aggregate = Assert.IsType<SqlStringFunctionExpression>(
            Assert.Single(result.SelectColumnCollection.SelectColumns).ColumnExpression);

        var ordering = Assert.IsType<SqlOrderByClauseExpression>(aggregate.Arguments[1]);
        var column = Assert.Single(ordering.OrderByColumns);
        Assert.Equal(SortDirection.Descending, column.Direction);
        AssertColumn(column.ColumnExpression, result.FromSource.Alias, "employee_name");
    }

    [Fact]
    public void Convert_GroupedStringJoinWithThenByDescending_KeepsBothOrderingColumnsInOrder()
    {
        var query = Employees().GroupBy(employee => employee.Department)
            .Select(group => string.Join("|", group.OrderBy(employee => employee.Name)
                .ThenByDescending(employee => employee.Id).Select(employee => employee.Name)));

        var result = Convert(query);
        var aggregate = Assert.IsType<SqlStringFunctionExpression>(
            Assert.Single(result.SelectColumnCollection.SelectColumns).ColumnExpression);

        var ordering = Assert.IsType<SqlOrderByClauseExpression>(aggregate.Arguments[1]);
        Assert.Collection(ordering.OrderByColumns,
            first =>
            {
                Assert.Equal(SortDirection.Ascending, first.Direction);
                AssertColumn(first.ColumnExpression, result.FromSource.Alias, "employee_name");
            },
            second =>
            {
                Assert.Equal(SortDirection.Descending, second.Direction);
                AssertColumn(second.ColumnExpression, result.FromSource.Alias, "employee_id");
            });
    }

    [Fact]
    public void Convert_GroupedStringConcatWithoutOrdering_HasNoArguments()
    {
        var query = Employees().GroupBy(employee => employee.Department)
            .Select(group => string.Concat(group.Select(employee => employee.Name)));

        var result = Convert(query);

        var aggregate = Assert.IsType<SqlStringFunctionExpression>(
            Assert.Single(result.SelectColumnCollection.SelectColumns).ColumnExpression);
        Assert.Equal(SqlStringFunction.ConcatAggregate, aggregate.StringFunction);
        Assert.True(aggregate.Arguments == null || aggregate.Arguments.Count == 0);
    }

    [Fact]
    public void Convert_GroupedStringConcatWithOrdering_PutsTheOrderingAsTheOnlyArgument()
    {
        var query = Employees().GroupBy(employee => employee.Department)
            .Select(group => string.Concat(group.OrderByDescending(employee => employee.Id).Select(employee => employee.Name)));

        var result = Convert(query);
        var aggregate = Assert.IsType<SqlStringFunctionExpression>(
            Assert.Single(result.SelectColumnCollection.SelectColumns).ColumnExpression);

        var ordering = Assert.IsType<SqlOrderByClauseExpression>(Assert.Single(aggregate.Arguments));
        var column = Assert.Single(ordering.OrderByColumns);
        Assert.Equal(SortDirection.Descending, column.Direction);
        AssertColumn(column.ColumnExpression, result.FromSource.Alias, "employee_id");
    }

    [Fact]
    public void Convert_GroupedStringJoinNextToTheKey_ProjectsBothInOrder()
    {
        var query = Employees().GroupBy(employee => employee.Department)
            .Select(group => new { Team = group.Key, Names = string.Join(",", group.Select(employee => employee.Name)) });

        var result = Convert(query);

        Assert.Equal(["Team", "Names"], Aliases(result));
        AssertColumn(Projected(result, "Team"), result.FromSource.Alias, "department_code");
        Assert.IsType<SqlStringFunctionExpression>(Projected(result, "Names"));
    }

    [Fact]
    public void StringAggregateFactory_NullReflectionService_Throws()
        => Assert.Equal("reflectionService",
            Assert.Throws<ArgumentNullException>(() => new AggregateStringFunctionConverterFactory(null!)).ParamName);

    [Fact]
    public void StringAggregateFactory_JoinOverAPlainSequence_IsNotClaimed()
    {
        var names = Expression.Constant(new List<string> { "a" });
        var call = Expression.Call(typeof(string), nameof(string.Join), null, Expression.Constant(","), names);

        Assert.False(StringFactory().TryCreate(null!, call, [], out var converter));
        Assert.Null(converter);
    }

    [Fact]
    public void StringAggregateFactory_JoinOverASelectOfANonGroupParameter_IsNotClaimed()
    {
        Expression<Func<List<Employee>, string>> lambda = list => string.Join(",", list.Select(employee => employee.Name));

        Assert.False(StringFactory().TryCreate(null!, lambda.Body, [], out var converter));
        Assert.Null(converter);
    }

    [Fact]
    public void StringAggregateFactory_OtherStringMethod_IsNotClaimed()
    {
        var call = Expression.Call(typeof(string).GetMethod(nameof(string.Concat), [typeof(string), typeof(string)])!,
            Expression.Constant("a"), Expression.Constant("b"));

        Assert.False(StringFactory().TryCreate(null!, call, [], out var converter));
        Assert.Null(converter);
    }

    [Fact]
    public void StringAggregateFactory_ConcatOfASelectOnAGroupParameter_IsClaimed()
    {
        Expression<Func<IGrouping<string, Employee>, string>> lambda =
            group => string.Concat(group.Select(employee => employee.Name));
        var dependencies = new Dependencies();

        Assert.True(StringFactory().TryCreate(dependencies, lambda.Body, [], out var converter));
        Assert.IsType<AggregateStringFunctionConverter>(converter);
    }

    // ---- GroupBy factory ----

    [Theory]
    [InlineData(nameof(Queryable.GroupBy), true)]
    [InlineData(nameof(Queryable.Select), false)]
    [InlineData(nameof(Queryable.Where), false)]
    public void GroupByFactory_ClaimsOnlyMethodsNamedGroupBy(string method, bool claimed)
    {
        var call = method == nameof(Queryable.GroupBy)
            ? Employees().GroupBy(employee => employee.Department).Expression
            : method == nameof(Queryable.Select)
                ? Employees().Select(employee => employee.Id).Expression
                : Employees().Where(employee => employee.Id > 1).Expression;
        var dependencies = new Dependencies();

        var created = new GroupByQueryMethodExpressionConverterFactory()
            .TryCreate(dependencies, call, [], out var converter);

        Assert.Equal(claimed, created);
        Assert.Equal(claimed, converter is GroupByQueryMethodExpressionConverter);
    }

    // ---- Visitor and Update: the group by list ----

    [Fact]
    public void Visit_GroupedQueryWithAnUnchangedTree_ReturnsTheSameQuery()
    {
        var result = Convert(Employees().GroupBy(employee => employee.Department).Select(group => group.Key));

        Assert.Same(result, new PlainSqlVisitor().Visit(result));
    }

    [Fact]
    public void Visit_ReplacingAGroupByKey_RebuildsTheQueryWithTheNewKeyInOrder()
    {
        var result = Convert(Employees()
            .GroupBy(employee => new { employee.Department, employee.Name })
            .Select(group => group.Key));
        var second = result.GroupByClause[1];
        var replacement = new SqlLiteralExpression("replaced");

        var visited = Assert.IsType<SqlDerivedTableExpression>(new ReplaceVisitor(second, replacement).Visit(result));

        Assert.NotSame(result, visited);
        Assert.Equal(2, visited.GroupByClause.Count);
        Assert.Same(result.GroupByClause[0], visited.GroupByClause[0]);
        Assert.Same(replacement, visited.GroupByClause[1]);
        Assert.Same(result.GroupByClause[1], second);
    }

    [Fact]
    public void Update_SameGroupByList_ReturnsTheSameQuery()
    {
        var result = Convert(Employees().GroupBy(employee => employee.Department).Select(group => group.Key));

        var updated = result.Update(result.CteDataSources, result.FromSource, result.Joins, result.WhereClause,
            result.GroupByClause.ToArray(), result.HavingClause, result.OrderByClause, result.SelectColumnCollection);

        Assert.Same(result, updated);
    }

    [Fact]
    public void Update_DifferentGroupByList_ReturnsANewQueryWithOnlyThatPartChanged()
    {
        var result = Convert(Employees().GroupBy(employee => employee.Department).Select(group => group.Key));
        var replacement = new SqlLiteralExpression(1);

        var updated = result.Update(result.CteDataSources, result.FromSource, result.Joins, result.WhereClause,
            [replacement], result.HavingClause, result.OrderByClause, result.SelectColumnCollection);

        Assert.NotSame(result, updated);
        Assert.Same(replacement, Assert.Single(updated.GroupByClause));
        Assert.Same(result.FromSource, updated.FromSource);
        Assert.Same(result.SelectColumnCollection, updated.SelectColumnCollection);
    }

    [Fact]
    public void Constructor_NullGroupByList_BecomesAnEmptyList()
    {
        var result = Convert(Employees().Select(employee => employee.Id));

        var rebuilt = result.Update(result.CteDataSources, result.FromSource, result.Joins, result.WhereClause,
            null!, result.HavingClause, result.OrderByClause, result.SelectColumnCollection);

        Assert.Empty(rebuilt.GroupByClause);
    }

    // ---- helpers ----

    private static GroupByKeyExpressionConverterFactory KeyFactory() => new(new ReflectionService());

    private static AggregateStringFunctionConverterFactory StringFactory() => new(new ReflectionService());

    private static IEnumerable<Expression> FindMember(Expression root, string name)
    {
        var finder = new MemberFinder(name);
        finder.Visit(root);
        return finder.Found.Count > 0 ? finder.Found : throw new InvalidOperationException($"Member '{name}' not found.");
    }

    private static SqlDerivedTableExpression Convert(IQueryable query, IVariableIdentityProvider? provider = null)
        => Assert.IsType<SqlDerivedTableExpression>(
            LinqToSqlTestConverter.ConvertWithMappings(query.Expression, [EmployeeMapping], provider));

    private static IEnumerable<string> Aliases(SqlDerivedTableExpression query)
        => query.SelectColumnCollection.SelectColumns.Select(column => column.Alias);

    private static SqlExpression Projected(SqlDerivedTableExpression query, string alias)
        => Assert.Single(query.SelectColumnCollection.SelectColumns, column => column.Alias == alias).ColumnExpression;

    private static SqlAggregateFunctionExpression Aggregate(
        SqlDerivedTableExpression query, string alias, SqlAggregateFunction function)
    {
        var aggregate = Assert.IsType<SqlAggregateFunctionExpression>(Projected(query, alias));
        Assert.Equal(function, aggregate.Function);
        return aggregate;
    }

    private static SqlParameterExpression Parameter(SqlExpression expression)
        => Assert.IsType<SqlParameterExpression>(expression);

    private static void AssertColumn(SqlExpression expression, Guid sourceAlias, string columnName)
    {
        var column = Assert.IsType<SqlDataSourceColumnExpression>(expression);
        Assert.Equal(sourceAlias, column.DataSourceAlias);
        Assert.Equal(columnName, column.ColumnName);
    }

    /// <summary>The services a factory asks for when it does claim an expression.</summary>
    private sealed class Dependencies : IConverterDependencies
    {
        private readonly Dictionary<Type, object> services = new()
        {
            [typeof(ISqlExpressionFactory)] = new SqlExpressionFactory(),
            [typeof(IReflectionService)] = new ReflectionService(),
            [typeof(ILambdaParameterToDataSourceMapper)] = new LambdaParameterToDataSourceMapper(),
            [typeof(Microsoft.Extensions.Logging.ILogger)] = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance
        };

        public T GetRequired<T>() where T : class => (T)services[typeof(T)];

        public bool TryGetValue<T>(out T value) where T : class
        {
            var found = services.TryGetValue(typeof(T), out var service);
            value = (T)service!;
            return found;
        }

        public bool ContainsType(Type type) => services.ContainsKey(type);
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

    private sealed class ReplaceVisitor(SqlExpression from, SqlExpression to) : SqlExpressionVisitor
    {
        public override SqlExpression Visit(SqlExpression node) => node == from ? to : base.Visit(node);
    }

    private static class Decoy
    {
        public static int SelectField(int value) => value;
    }

    private sealed record Keyed(string Key)
    {
        public string Other => Key;
    }

    private sealed record Employee(int Id, string Department, string Name, decimal Salary);
}
