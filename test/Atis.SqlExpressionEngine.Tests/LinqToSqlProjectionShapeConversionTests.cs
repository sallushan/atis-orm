using System.Linq.Expressions;
using Atis.SqlExpressionEngine.ExpressionExtensions;
using Atis.SqlExpressionEngine.Services;
using Atis.SqlExpressionEngine.SqlExpressions;
using Atis.SqlExpressionEngine.Visitors;

namespace Atis.SqlExpressionEngine.Tests;

/// <summary>
///     Projection shapes: <c>new { ... }</c> (<see cref="NewExpression"/>), <c>new T { ... }</c>
///     (<see cref="MemberInitExpression"/>), LINQ <c>let</c> (a <c>Select</c> whose first member is the
///     lambda parameter) and member access on those shapes. Both constructors produce a
///     <see cref="SqlMemberInitExpression"/>, so that node is tested here too.
/// </summary>
public class LinqToSqlProjectionShapeConversionTests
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

    private static Expression<Func<T>> Lambda<T>(Expression<Func<T>> expression) => expression;

    // ---- NewExpression (anonymous type) ----

    [Fact]
    public void Convert_AnonymousType_ProducesOneBindingPerMemberInDeclarationOrder()
    {
        var number = 7;
        var text = "abc";
        var tested = Lambda(() => new { Zeta = number, Alpha = text, Fixed = 3 });

        var result = Assert.IsType<SqlMemberInitExpression>(ConvertPlain(tested.Body));

        Assert.Equal(SqlExpressionType.MemberInit, result.NodeType);
        Assert.False(result.IsScalar);
        Assert.Collection(result.Bindings,
            binding =>
            {
                Assert.Equal("Zeta", binding.MemberName);
                Assert.True(binding.Projectable);
                var parameter = Assert.IsType<SqlParameterExpression>(binding.SqlExpression);
                Assert.Equal(7, parameter.Value);
                Assert.Equal(identityProvider.GetIdentity(Assert.IsAssignableFrom<MemberExpression>(
                    Assert.IsType<NewExpression>(tested.Body).Arguments[0])), parameter.Identity);
            },
            binding =>
            {
                Assert.Equal("Alpha", binding.MemberName);
                Assert.Equal("abc", Assert.IsType<SqlParameterExpression>(binding.SqlExpression).Value);
            },
            binding =>
            {
                Assert.Equal("Fixed", binding.MemberName);
                Assert.Equal(3, Assert.IsType<SqlLiteralExpression>(binding.SqlExpression).LiteralValue);
            });
    }

    [Fact]
    public void Convert_NestedAnonymousType_NestsTheShapeUnderTheMemberName()
    {
        var number = 1;
        var tested = Lambda(() => new { Outer = 5, Inner = new { Deep = number, Flag = true } });

        var result = Assert.IsType<SqlMemberInitExpression>(ConvertPlain(tested.Body));

        Assert.Equal(["Outer", "Inner"], result.Bindings.Select(x => x.MemberName));
        var inner = Assert.IsType<SqlMemberInitExpression>(result.Bindings[1].SqlExpression);
        Assert.Equal(["Deep", "Flag"], inner.Bindings.Select(x => x.MemberName));
        Assert.True(result.TryResolveMember("Inner", out var resolved));
        Assert.Same(inner, resolved);
        Assert.True(inner.TryResolveMember("Deep", out var deep));
        Assert.IsType<SqlParameterExpression>(deep);
    }

    [Fact]
    public void Convert_PositionalRecord_NamesTheBindingsAfterTheConstructorParametersIgnoringCase()
    {
        var number = 4;
        var tested = Lambda(() => new Pair(number, "x"));

        var result = Assert.IsType<SqlMemberInitExpression>(ConvertPlain(tested.Body));

        // The constructor parameter is "first" / "second"; the property is "First" / "Second".
        Assert.Equal(["First", "Second"], result.Bindings.Select(x => x.MemberName));
        Assert.Equal(4, Assert.IsType<SqlParameterExpression>(result.Bindings[0].SqlExpression).Value);
        Assert.Equal("x", Assert.IsType<SqlLiteralExpression>(result.Bindings[1].SqlExpression).LiteralValue);
    }

    [Fact]
    public void Convert_ConstructorParameterMatchingAPublicField_UsesTheFieldName()
    {
        var tested = Lambda(() => new FieldHolder(9));

        var result = Assert.IsType<SqlMemberInitExpression>(ConvertPlain(tested.Body));

        Assert.Equal("Amount", Assert.Single(result.Bindings).MemberName);
    }

    [Fact]
    public void Convert_ConstructorParameterWithNoMatchingMember_IsRejectedNamingTheParameter()
    {
        var tested = Lambda(() => new Mismatched(1));

        var exception = Assert.Throws<InvalidOperationException>(() => ConvertPlain(tested.Body));

        Assert.Contains("are not set", exception.Message);
        Assert.Contains("'seed'", exception.Message);
        Assert.Contains(nameof(Mismatched), exception.Message);
    }

    [Fact]
    public void Convert_ConstructorParameterMatchingTwoMembersByCase_IsRejectedBecauseTheMatchIsNotUnique()
    {
        var tested = Lambda(() => new Ambiguous(1));

        var exception = Assert.Throws<InvalidOperationException>(() => ConvertPlain(tested.Body));

        Assert.Contains("'value'", exception.Message);
    }

    [Fact]
    public void Convert_ParameterlessConstructorCall_IsRejectedBecauseThereIsNothingToProject()
    {
        var tested = Lambda(() => new Dto());

        var exception = Assert.Throws<InvalidOperationException>(() => ConvertPlain(tested.Body));

        Assert.Contains("Members of the new expression", exception.Message);
    }

    [Fact]
    public void Convert_AnonymousTypeWithQueryMember_KeepsTheQueryAsAQueryableNode()
    {
        var tested = Expression.New(
            typeof(QueryHolder).GetConstructors().Single(),
            Employees().Where(employee => employee.Id > 1).Expression);

        var result = Assert.IsType<SqlMemberInitExpression>(Convert(tested));

        var binding = Assert.Single(result.Bindings);
        Assert.Equal("Items", binding.MemberName);
        var queryable = Assert.IsType<SqlQueryableExpression>(binding.SqlExpression);
        AssertTable(queryable.Query.FromSource.QuerySource, "employees");
    }

    // ---- MemberInitExpression ----

    [Fact]
    public void Convert_MemberInit_ProducesBindingsInInitializerOrderAndSkipsTheConstructorCall()
    {
        var name = "Ann";
        var tested = Lambda(() => new Dto { Name = name, Id = 5 });

        var result = Assert.IsType<SqlMemberInitExpression>(ConvertPlain(tested.Body));

        Assert.Collection(result.Bindings,
            binding =>
            {
                Assert.Equal("Name", binding.MemberName);
                var parameter = Assert.IsType<SqlParameterExpression>(binding.SqlExpression);
                Assert.Equal("Ann", parameter.Value);
                var initializer = Assert.IsType<MemberInitExpression>(tested.Body);
                Assert.Equal(identityProvider.GetIdentity(((MemberAssignment)initializer.Bindings[0]).Expression), parameter.Identity);
            },
            binding =>
            {
                Assert.Equal("Id", binding.MemberName);
                Assert.Equal(5, Assert.IsType<SqlLiteralExpression>(binding.SqlExpression).LiteralValue);
            });
    }

    [Fact]
    public void Convert_MemberInitWithConstructorArguments_DoesNotTurnTheArgumentsIntoBindings()
    {
        var tested = Lambda(() => new Dto(99) { Name = "x" });

        var result = Assert.IsType<SqlMemberInitExpression>(ConvertPlain(tested.Body));

        // The constructor call is replaced by a placeholder, and its argument never becomes a column.
        var binding = Assert.Single(result.Bindings);
        Assert.Equal("Name", binding.MemberName);
    }

    [Fact]
    public void Convert_MemberInitWithNestedMemberInit_NestsTheShape()
    {
        var tested = Lambda(() => new Dto { Id = 1, Child = new Dto { Name = "inner" } });

        var result = Assert.IsType<SqlMemberInitExpression>(ConvertPlain(tested.Body));

        var child = Assert.IsType<SqlMemberInitExpression>(result.Bindings[1].SqlExpression);
        Assert.Equal("Name", Assert.Single(child.Bindings).MemberName);
    }

    [Fact]
    public void Convert_MemberInitWithNoBindings_IsRejectedByTheShapeNode()
    {
        var tested = Expression.MemberInit(Expression.New(typeof(Dto)));

        Assert.Throws<ArgumentNullException>(() => ConvertPlain(tested));
    }

    [Fact]
    public void Convert_MemberInitWithCollectionInitializer_IsRejectedBecauseOnlyAssignmentsAreProjections()
    {
        var tested = Expression.MemberInit(
            Expression.New(typeof(Dto)),
            Expression.ListBind(
                typeof(Dto).GetProperty(nameof(Dto.Tags))!,
                Expression.ElementInit(typeof(List<string>).GetMethod(nameof(List<string>.Add))!, Expression.Constant("a"))));

        Assert.ThrowsAny<Exception>(() => ConvertPlain(tested));
    }

    // ---- Projections through a query ----

    [Fact]
    public void Convert_SelectAnonymousType_ColumnAliasesFollowMemberOrderAndShapeMatchesTheColumns()
    {
        var query = Employees().Select(employee => new { employee.Name, Number = employee.Id, Dept = employee.Department });

        var result = Convert(query);

        Assert.Collection(result.SelectColumnCollection.SelectColumns,
            column => { Assert.Equal("Name", column.Alias); AssertColumn(column.ColumnExpression, result.FromSource.Alias, "employee_name"); },
            column => { Assert.Equal("Number", column.Alias); AssertColumn(column.ColumnExpression, result.FromSource.Alias, "employee_id"); },
            column => { Assert.Equal("Dept", column.Alias); AssertColumn(column.ColumnExpression, result.FromSource.Alias, "department_code"); });
        var shape = Assert.IsType<SqlMemberInitExpression>(result.QueryShape);
        Assert.Equal(["Name", "Number", "Dept"], shape.Bindings.Select(x => x.MemberName));
    }

    [Fact]
    public void Convert_SelectMemberInit_ProjectsTheInitializedMembersOnly()
    {
        var query = Employees().Select(employee => new Dto { Id = employee.Id, Name = employee.Name });

        var result = Convert(query);

        Assert.Equal(["Id", "Name"], result.SelectColumnCollection.SelectColumns.Select(x => x.Alias));
        AssertColumn(result.SelectColumnCollection.SelectColumns[1].ColumnExpression, result.FromSource.Alias, "employee_name");
    }

    [Fact]
    public void Convert_SelectNestedAnonymousType_FlattensToLeafMemberNamesAsAliases()
    {
        var query = Employees().Select(employee => new { employee.Id, Info = new { employee.Name, employee.Department } });

        var result = Convert(query);

        Assert.Equal(["Id", "Name", "Department"], result.SelectColumnCollection.SelectColumns.Select(x => x.Alias));
        AssertColumn(result.SelectColumnCollection.SelectColumns[1].ColumnExpression, result.FromSource.Alias, "employee_name");
        AssertColumn(result.SelectColumnCollection.SelectColumns[2].ColumnExpression, result.FromSource.Alias, "department_code");
    }

    [Fact]
    public void Convert_SelectPositionalRecord_UsesPropertyNamesAsAliases()
    {
        var query = Employees().Select(employee => new Pair(employee.Id, employee.Name));

        var result = Convert(query);

        Assert.Equal(["First", "Second"], result.SelectColumnCollection.SelectColumns.Select(x => x.Alias));
    }

    [Fact]
    public void Convert_SelectComputedMember_ProjectsTheExpressionUnderTheMemberAlias()
    {
        var query = Employees().Select(employee => new { Next = employee.Id + 1 });

        var result = Convert(query);

        var column = Assert.Single(result.SelectColumnCollection.SelectColumns);
        Assert.Equal("Next", column.Alias);
        var addition = Assert.IsType<SqlBinaryExpression>(column.ColumnExpression);
        Assert.Equal(SqlExpressionType.Add, addition.NodeType);
        AssertColumn(addition.Left, result.FromSource.Alias, "employee_id");
    }

    // ---- Member access on a projected shape ----

    [Fact]
    public void Convert_WhereOnAProjectedMember_ReadsTheSubQueryColumnByItsAlias()
    {
        var query = Employees()
            .Select(employee => new { Number = employee.Id, employee.Name })
            .Where(row => row.Number > 3);

        var result = Convert(query);

        // A Select followed by a Where is not merged: the projection becomes a sub-query and the member
        // is read from it by its alias.
        var source = Assert.IsType<SqlDerivedTableExpression>(result.FromSource.QuerySource);
        AssertTable(source.FromSource.QuerySource, "employees");
        Assert.Equal(["Number", "Name"], source.SelectColumnCollection.SelectColumns.Select(x => x.Alias));
        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        AssertColumn(predicate.Left, result.FromSource.Alias, "Number");
        Assert.Equal(3, Assert.IsType<SqlLiteralExpression>(predicate.Right).LiteralValue);
    }

    // ---- LINQ let ----

    [Fact]
    public void Convert_LetBinding_DoesNotAddASelectLevelAndLaterClausesReadTheLetExpression()
    {
        var query = Employees()
            .Select(employee => new { employee, Dept = employee.Department })
            .Where(row => row.Dept == "IT")
            .Select(row => row.employee.Id);

        var result = Convert(query);

        AssertTable(result.FromSource.QuerySource, "employees");
        Assert.Empty(result.Joins);
        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        AssertColumn(predicate.Left, result.FromSource.Alias, "department_code");
        Assert.Equal("IT", Assert.IsType<SqlLiteralExpression>(predicate.Right).LiteralValue);
        var projection = Assert.Single(result.SelectColumnCollection.SelectColumns);
        Assert.True(result.SelectColumnCollection.IsScalar);
        AssertColumn(projection.ColumnExpression, result.FromSource.Alias, "employee_id");
    }

    [Fact]
    public void Convert_TwoChainedLets_BothNamesStayReachable()
    {
        var query = Employees()
            .Select(employee => new { employee, First = employee.Id + 1 })
            .Select(row => new { row, Second = row.First + 1 })
            .Where(row => row.Second > 10)
            .Select(row => row.row.employee.Name);

        var result = Convert(query);

        AssertTable(result.FromSource.QuerySource, "employees");
        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        Assert.Equal(SqlExpressionType.GreaterThan, predicate.NodeType);
        // Second = (Id + 1) + 1, written out again where it is used.
        var outer = Assert.IsType<SqlBinaryExpression>(predicate.Left);
        var inner = Assert.IsType<SqlBinaryExpression>(outer.Left);
        AssertColumn(inner.Left, result.FromSource.Alias, "employee_id");
        AssertColumn(Assert.Single(result.SelectColumnCollection.SelectColumns).ColumnExpression, result.FromSource.Alias, "employee_name");
    }

    // ---- SqlMemberInitExpression guards ----

    [Fact]
    public void SqlMemberInit_NullOrEmptyBindings_AreRejected()
    {
        Assert.Throws<ArgumentNullException>(() => new SqlMemberInitExpression(null!));
        Assert.Throws<ArgumentNullException>(() => new SqlMemberInitExpression([]));
    }

    [Fact]
    public void SqlMemberInit_DuplicateMemberNames_AreRejected()
    {
        var exception = Assert.Throws<ArgumentException>(() => new SqlMemberInitExpression(
            [Assignment("A", 1), Assignment("A", 2)]));

        Assert.Contains("Duplicate", exception.Message);
    }

    [Fact]
    public void SqlMemberInit_ConstructedFromAList_IsNotAffectedByLaterChangesToThatList()
    {
        var list = new List<SqlMemberAssignment> { Assignment("A", 1) };
        var node = new SqlMemberInitExpression(list);

        list.Add(Assignment("B", 2));

        Assert.Single(node.Bindings);
        Assert.False(node.TryResolveMember("B", out _));
    }

    [Fact]
    public void SqlMemberInit_TryResolveMember_FindsOnlyKnownNamesAndRejectsNull()
    {
        var one = new SqlLiteralExpression(1);
        var node = new SqlMemberInitExpression([new SqlMemberAssignment("A", one)]);

        Assert.True(node.TryResolveMember("A", out var found));
        Assert.Same(one, found);
        Assert.False(node.TryResolveMember("a", out _)); // case-sensitive
        Assert.Throws<ArgumentNullException>(() => node.TryResolveMember(null!, out _));
    }

    [Fact]
    public void SqlMemberInit_GetScalarExpression_Throws()
    {
        var node = new SqlMemberInitExpression([Assignment("A", 1)]);

        Assert.False(node.IsScalar);
        Assert.Throws<InvalidOperationException>(() => node.GetScalarExpression());
    }

    [Fact]
    public void SqlMemberInit_AddMemberAssignment_AppendsAndKeepsTheProjectableFlag()
    {
        var node = new SqlMemberInitExpression([Assignment("A", 1)]);
        var added = new SqlLiteralExpression(2);

        node.AddMemberAssignment("B", added, projectable: false);

        Assert.Equal(["A", "B"], node.Bindings.Select(x => x.MemberName));
        Assert.False(node.Bindings[1].Projectable);
        Assert.True(node.TryResolveMember("B", out var resolved));
        Assert.Same(added, resolved);
    }

    [Fact]
    public void SqlMemberInit_AddMemberAssignment_RejectsNullsAndExistingNames()
    {
        var node = new SqlMemberInitExpression([Assignment("A", 1)]);

        Assert.Throws<ArgumentNullException>(() => node.AddMemberAssignment(null!, new SqlLiteralExpression(1), true));
        Assert.Throws<ArgumentNullException>(() => node.AddMemberAssignment("B", null!, true));
        var exception = Assert.Throws<ArgumentException>(() => node.AddMemberAssignment("A", new SqlLiteralExpression(1), true));
        Assert.Contains("'A'", exception.Message);
        Assert.Single(node.Bindings);
    }

    [Fact]
    public void SqlMemberInit_RemoveMember_RemovesItFromBindingsAndLookup()
    {
        var node = new SqlMemberInitExpression([Assignment("A", 1), Assignment("B", 2)]);

        node.RemoveMember("A");

        Assert.Equal(["B"], node.Bindings.Select(x => x.MemberName));
        Assert.False(node.TryResolveMember("A", out _));
        Assert.Throws<ArgumentNullException>(() => node.RemoveMember(null!));
        Assert.Throws<ArgumentException>(() => node.RemoveMember("A"));
    }

    [Fact]
    public void SqlMemberInit_ToString_ListsBindingsAndMarksNonProjectableOnesWithAStar()
    {
        var node = new SqlMemberInitExpression([Assignment("A", 1)]);
        node.AddMemberAssignment("B", new SqlLiteralExpression(2), projectable: false);

        var text = node.ToString();

        Assert.StartsWith("{", text);
        Assert.EndsWith("}", text);
        Assert.Contains("A = ", text);
        Assert.Contains("B = ", text);
        Assert.Single(text, '*');
    }

    // ---- Update ----

    [Fact]
    public void SqlMemberInit_UpdateWithTheSameBindings_ReturnsTheSameInstance()
    {
        var node = new SqlMemberInitExpression([Assignment("A", 1), Assignment("B", 2)]);

        Assert.Same(node, node.Update(node.Bindings));
        Assert.Same(node, node.Update(node.Bindings.ToList()));
    }

    [Fact]
    public void SqlMemberInit_UpdateWithDifferentBindings_ReturnsANewNodeAndLeavesTheOldOneAlone()
    {
        var node = new SqlMemberInitExpression([Assignment("A", 1)]);

        var updated = node.Update([Assignment("A", 9)]);

        Assert.NotSame(node, updated);
        Assert.Equal(9, Assert.IsType<SqlLiteralExpression>(Assert.Single(updated.Bindings).SqlExpression).LiteralValue);
        Assert.Equal(1, Assert.IsType<SqlLiteralExpression>(Assert.Single(node.Bindings).SqlExpression).LiteralValue);
    }

    [Fact]
    public void SqlMemberInit_UpdateWithNoBindings_IsRejectedBecauseTheNewNodeCannotBeEmpty()
    {
        var node = new SqlMemberInitExpression([Assignment("A", 1)]);

        Assert.Throws<ArgumentNullException>(() => node.Update([]));
    }

    // ---- Visitor behaviour ----

    [Fact]
    public void Visit_UnchangedMemberInit_ReturnsTheSameInstance()
    {
        var node = new SqlMemberInitExpression([Assignment("A", 1), Assignment("B", 2)]);

        Assert.Same(node, new IdentityVisitor().Visit(node));
    }

    [Fact]
    public void Visit_ChangedBinding_RebuildsTheNodeKeepingNamesAndOrderAndOtherBindings()
    {
        var untouched = new SqlMemberAssignment("A", new SqlParameterExpression(1));
        var node = new SqlMemberInitExpression([untouched, Assignment("B", 2)]);
        var replacement = new SqlParameterExpression(20);

        var result = Assert.IsType<SqlMemberInitExpression>(new LiteralVisitor(replacement).Visit(node));

        Assert.NotSame(node, result);
        Assert.Equal(["A", "B"], result.Bindings.Select(x => x.MemberName));
        Assert.Same(untouched, result.Bindings[0]);
        Assert.Same(replacement, result.Bindings[1].SqlExpression);
        Assert.Equal(2, Assert.IsType<SqlLiteralExpression>(Assert.Single(node.Bindings, x => x.MemberName == "B").SqlExpression).LiteralValue);
    }

    [Fact]
    public void Visit_ChangedBindingThatWasNotProjectable_KeepsItNotProjectable()
    {
        var node = new SqlMemberInitExpression([new SqlMemberAssignment("A", new SqlLiteralExpression(1), projectable: false)]);

        var result = Assert.IsType<SqlMemberInitExpression>(new LiteralVisitor(new SqlParameterExpression(2)).Visit(node));

        Assert.False(Assert.Single(result.Bindings).Projectable);
    }

    [Fact]
    public void Visit_MemberInitNestedInAnotherShape_IsRewrittenThroughTheOuterShape()
    {
        var inner = new SqlMemberInitExpression([Assignment("Deep", 1)]);
        var outer = new SqlMemberInitExpression([new SqlMemberAssignment("Inner", inner)]);
        var replacement = new SqlParameterExpression(5);

        var result = Assert.IsType<SqlMemberInitExpression>(new LiteralVisitor(replacement).Visit(outer));

        var rewritten = Assert.IsType<SqlMemberInitExpression>(Assert.Single(result.Bindings).SqlExpression);
        Assert.Same(replacement, Assert.Single(rewritten.Bindings).SqlExpression);
    }

    // ---- helpers ----

    private static SqlMemberAssignment Assignment(string name, int value)
        => new(name, new SqlLiteralExpression(value));

    private SqlExpression ConvertPlain(Expression expression)
        => LinqToSqlTestConverter.Convert(expression, EmployeeMapping, identityProvider);

    private static SqlExpression Convert(Expression expression)
        => LinqToSqlTestConverter.Convert(expression, EmployeeMapping);

    private static SqlDerivedTableExpression Convert(IQueryable query)
        => Assert.IsType<SqlDerivedTableExpression>(LinqToSqlTestConverter.Convert(query.Expression, EmployeeMapping));

    private static void AssertColumn(SqlExpression expression, Guid sourceAlias, string columnName)
    {
        var column = Assert.IsType<SqlDataSourceColumnExpression>(expression);
        Assert.Equal(sourceAlias, column.DataSourceAlias);
        Assert.Equal(columnName, column.ColumnName);
    }

    private static void AssertTable(SqlExpression expression, string tableName)
        => Assert.Equal(tableName, Assert.IsType<SqlTableExpression>(expression).SqlTable.TableName);

    private sealed class IdentityVisitor : SqlExpressionVisitor
    {
    }

    private sealed class LiteralVisitor(SqlExpression replacement) : SqlExpressionVisitor
    {
        protected override SqlExpression VisitSqlLiteral(SqlLiteralExpression node) => replacement;
    }

    private sealed record Employee(int Id, string Department, string Name);

    private sealed record Pair(int First, string Second);

    private sealed class FieldHolder(int amount)
    {
        public int Amount = amount;
    }

    private sealed class Mismatched(int seed)
    {
        public int Value { get; } = seed;
    }

    private sealed class Ambiguous(int value)
    {
        public int Value { get; } = value;
        public int VALUE = value;
    }

    private sealed class QueryHolder(IEnumerable<Employee> items)
    {
        public IEnumerable<Employee> Items { get; } = items;
    }

    private sealed class Dto
    {
        public Dto()
        {
        }

        public Dto(int seed)
        {
            Id = seed;
        }

        public int Id { get; set; }
        public string? Name { get; set; }
        public Dto? Child { get; set; }
        public List<string> Tags { get; } = [];
    }
}
