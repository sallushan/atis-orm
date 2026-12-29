using System.Linq.Expressions;
using System.Reflection;
using Atis.Expressions;
using Atis.SqlExpressionEngine.Abstractions;
using Atis.SqlExpressionEngine.ExpressionExtensions;
using Atis.SqlExpressionEngine.Preprocessors;
using Atis.SqlExpressionEngine.Services;
using Atis.SqlExpressionEngine.SqlExpressions;

namespace Atis.SqlExpressionEngine.Tests;

/// <summary>
///     The preprocessors under <c>Preprocessors/</c> that no other test file reaches. The navigation ones
///     (<see cref="NavigateToOnePreprocessor"/>, <see cref="NavigateToManyPreprocessor"/>) are covered by
///     <see cref="LinqToSqlNavigationPreprocessedConversionTests"/> and are left out here. Every group asks the same
///     questions: what does it rewrite, what does it leave alone (the very same node comes back), is the result the
///     same shape whatever the variable values are, is the caller's own variable node reused (that node is what a cache
///     hit rebinds), what does a bad input say, and does a second run find nothing left to do. A few tests at the end
///     run the preprocessed tree through the converter. No ORM layer is involved.
/// </summary>
public class LinqToSqlPreprocessorTests
{
    private static readonly EntityMetadata EmployeeMapping = new(
        typeof(Employee),
        new SqlTable("employees"),
        [
            new TableColumn("employee_id", nameof(Employee.Id), true),
            new TableColumn("employee_name", nameof(Employee.Name)),
            new TableColumn("employee_age", nameof(Employee.Age))
        ],
        new Dictionary<string, NavigationInfo>(),
        new Dictionary<string, LambdaExpression>());

    private readonly VariableIdentityProvider identityProvider = new();

    private static IQueryable<Employee> Employees()
        => new EnumerableQuery<Employee>(new QueryRootExpression(typeof(Employee)));

    // ---- AllToAnyRewriterPreprocessor ----

    [Fact]
    public void AllToAny_QueryableAll_BecomesNotAnyOverTheNegatedPredicate()
    {
        IQueryable<int> numbers = new[] { 1, 2 }.AsQueryable();
        Expression<Func<bool>> tested = () => numbers.All(n => n > 0);
        var allCall = (MethodCallExpression)tested.Body;
        var original = (LambdaExpression)((UnaryExpression)allCall.Arguments[1]).Operand;

        var result = Run(new AllToAnyRewriterPreprocessor(), tested.Body);

        var not = Assert.IsAssignableFrom<UnaryExpression>(result);
        Assert.Equal(ExpressionType.Not, not.NodeType);
        var any = Assert.IsAssignableFrom<MethodCallExpression>(not.Operand);
        Assert.Equal(typeof(Enumerable), any.Method.DeclaringType);
        Assert.Equal("Any", any.Method.Name);
        Assert.Equal(typeof(int), any.Method.GetGenericArguments()[0]);
        // the source and the lambda parameter are the caller's own nodes
        Assert.Same(allCall.Arguments[0], any.Arguments[0]);
        var predicate = Assert.IsAssignableFrom<LambdaExpression>(any.Arguments[1]);
        Assert.Same(original.Parameters[0], predicate.Parameters[0]);
        var negated = Assert.IsAssignableFrom<UnaryExpression>(predicate.Body);
        Assert.Equal(ExpressionType.Not, negated.NodeType);
        Assert.Same(original.Body, negated.Operand);
    }

    [Fact]
    public void AllToAny_EnumerableAllOverALocalList_IsLeftAlone()
    {
        // A captured list reads no lambda parameter: only the IN pattern of a local list's Any is translated, and
        // !Any(!..) is not that pattern, so the All is left as it is.
        IEnumerable<int> numbers = new[] { 1, 2 };
        Expression<Func<bool>> tested = () => numbers.All(n => n > 0);

        var result = Run(new AllToAnyRewriterPreprocessor(), tested.Body);

        Assert.Same(tested.Body, result);
    }

    [Fact]
    public void AllToAny_EnumerableAllOnAGroup_BecomesNotAnyOverTheNegatedPredicate()
    {
        // g.All(..) on a group is Enumerable.All with an unquoted lambda
        var tested = Employees().GroupBy(e => e.Age).Select(g => g.All(x => x.Id > 1));

        var result = Run(new AllToAnyRewriterPreprocessor(), tested.Expression);

        Assert.DoesNotContain(Find<MethodCallExpression>(result), call => call.Method.Name == "All");
        var any = Assert.Single(Find<MethodCallExpression>(result), call => call.Method.Name == "Any");
        Assert.Equal(typeof(Enumerable), any.Method.DeclaringType);
        Assert.IsAssignableFrom<ParameterExpression>(any.Arguments[0]);
        var predicate = Assert.IsAssignableFrom<LambdaExpression>(any.Arguments[1]);
        Assert.Equal(ExpressionType.Not, predicate.Body.NodeType);
        Assert.Contains(Find<UnaryExpression>(result), not => not.NodeType == ExpressionType.Not && not.Operand == any);
    }

    [Theory]
    [InlineData("nullable value")]
    [InlineData("string")]
    public void AllToAny_ACheckThatReadsAValueThatCanBeNull_FindsTheFailingRowsWithAConditional(string kind)
    {
        // in SQL NOT (NULL > x) is not true, so a plain Not would skip the NULL rows; the conditional sends a NULL
        // check to its "true" branch: the row fails, as in C#
        var tested = kind == "string"
            ? Employees().Where(e => Employees().All(x => x.Name == "a"))
            : Employees().Where(e => Employees().All(x => x.CreatedOn > new DateTime(2020, 1, 1)));

        var result = Run(new AllToAnyRewriterPreprocessor(), tested.Expression);

        var any = Assert.Single(Find<MethodCallExpression>(result), call => call.Method.Name == "Any");
        var predicate = Assert.IsAssignableFrom<LambdaExpression>(any.Arguments[1]);
        var failing = Assert.IsAssignableFrom<ConditionalExpression>(predicate.Body);
        Assert.Equal(false, Assert.IsAssignableFrom<ConstantExpression>(failing.IfTrue).Value);
        Assert.Equal(true, Assert.IsAssignableFrom<ConstantExpression>(failing.IfFalse).Value);
        Assert.IsAssignableFrom<BinaryExpression>(failing.Test);
    }

    [Fact]
    public void AllToAny_ACheckThatReadsAByteArray_FindsTheFailingRowsWithAConditional()
    {
        // byte[] is an IEnumerable like a row source, but it is a column value that can be NULL
        IQueryable<Document> documents = Array.Empty<Document>().AsQueryable();
        Expression<Func<bool>> tested = () => documents.All(d => d.Content != null);

        var result = Run(new AllToAnyRewriterPreprocessor(), tested.Body);

        var any = Assert.Single(Find<MethodCallExpression>(result), call => call.Method.Name == "Any");
        var predicate = Assert.IsAssignableFrom<LambdaExpression>(any.Arguments[1]);
        Assert.IsAssignableFrom<ConditionalExpression>(predicate.Body);
    }

    private sealed class Document
    {
        public int Id { get; set; }
        public byte[]? Content { get; set; }
    }

    // ---- NullSafeNegation ----

    private static Expression WhereBody(Expression result)
    {
        var where = Assert.Single(Find<MethodCallExpression>(result), call => call.Method.Name == "Where");
        return Assert.IsAssignableFrom<LambdaExpression>(((UnaryExpression)where.Arguments[1]).Operand).Body;
    }

    [Fact]
    public void NullSafeNegation_ANegatedComparisonOnANullable_IsTheOppositeComparisonOrNull()
    {
        var cutoff = new DateTime(2020, 1, 1);
        var tested = Employees().Where(e => !(e.CreatedOn > cutoff));

        var body = WhereBody(Run(new NullSafeNegationPreprocessor(), tested.Expression));

        // e.CreatedOn <= cutoff || e.CreatedOn == null; the converted cutoff is never null, so it has no test
        var or = Assert.IsAssignableFrom<BinaryExpression>(body);
        Assert.Equal(ExpressionType.OrElse, or.NodeType);
        Assert.Equal(ExpressionType.LessThanOrEqual, or.Left.NodeType);
        var isNull = Assert.IsAssignableFrom<BinaryExpression>(or.Right);
        Assert.Equal(ExpressionType.Equal, isNull.NodeType);
        Assert.Null(Assert.IsAssignableFrom<ConstantExpression>(isNull.Right).Value);
    }

    [Fact]
    public void NullSafeNegation_ANegatedEquality_BecomesNotEqual()
    {
        var tested = Employees().Where(e => !(e.Name == "a"));

        var body = WhereBody(Run(new NullSafeNegationPreprocessor(), tested.Expression));

        Assert.Equal(ExpressionType.NotEqual, body.NodeType);
    }

    [Fact]
    public void NullSafeNegation_ANegatedAnd_IsPushedDownToBothSides()
    {
        var tested = Employees().Where(e => !(e.Name == "a" && e.Age > 1));

        var body = WhereBody(Run(new NullSafeNegationPreprocessor(), tested.Expression));

        // !(a && b) is !a || !b; the int side cannot be NULL and keeps its plain Not
        var or = Assert.IsAssignableFrom<BinaryExpression>(body);
        Assert.Equal(ExpressionType.OrElse, or.NodeType);
        Assert.Equal(ExpressionType.NotEqual, or.Left.NodeType);
        Assert.Equal(ExpressionType.Not, or.Right.NodeType);
    }

    [Fact]
    public void NullSafeNegation_ANegatedOr_IsPushedDownToBothSides()
    {
        var tested = Employees().Where(e => !(e.Name == "a" || e.Label == "b"));

        var body = WhereBody(Run(new NullSafeNegationPreprocessor(), tested.Expression));

        // !(a || b) is !a && !b
        var and = Assert.IsAssignableFrom<BinaryExpression>(body);
        Assert.Equal(ExpressionType.AndAlso, and.NodeType);
        Assert.Equal(ExpressionType.NotEqual, and.Left.NodeType);
        Assert.Equal(ExpressionType.NotEqual, and.Right.NodeType);
    }

    [Fact]
    public void NullSafeNegation_ANegatedNotEqual_BecomesEqual()
    {
        var tested = Employees().Where(e => !(e.Name != e.Label));

        var body = WhereBody(Run(new NullSafeNegationPreprocessor(), tested.Expression));

        var equal = Assert.IsAssignableFrom<BinaryExpression>(body);
        Assert.Equal(ExpressionType.Equal, equal.NodeType);
        Assert.Equal(nameof(Employee.Name), Assert.IsAssignableFrom<MemberExpression>(equal.Left).Member.Name);
        Assert.Equal(nameof(Employee.Label), Assert.IsAssignableFrom<MemberExpression>(equal.Right).Member.Name);
    }

    [Fact]
    public void NullSafeNegation_TheNullableOnTheRight_GetsItsOwnNullTest()
    {
        var cutoff = new DateTime(2020, 1, 1);
        var tested = Employees().Where(e => !(cutoff >= e.CreatedOn));

        var body = WhereBody(Run(new NullSafeNegationPreprocessor(), tested.Expression));

        // cutoff < e.CreatedOn || e.CreatedOn == null
        var or = Assert.IsAssignableFrom<BinaryExpression>(body);
        Assert.Equal(ExpressionType.OrElse, or.NodeType);
        Assert.Equal(ExpressionType.LessThan, or.Left.NodeType);
        var isNull = Assert.IsAssignableFrom<BinaryExpression>(or.Right);
        Assert.Equal(nameof(Employee.CreatedOn), Assert.IsAssignableFrom<MemberExpression>(isNull.Left).Member.Name);
    }

    [Theory]
    [InlineData(ExpressionType.GreaterThan, ExpressionType.LessThanOrEqual)]
    [InlineData(ExpressionType.GreaterThanOrEqual, ExpressionType.LessThan)]
    [InlineData(ExpressionType.LessThan, ExpressionType.GreaterThanOrEqual)]
    [InlineData(ExpressionType.LessThanOrEqual, ExpressionType.GreaterThan)]
    public void NullSafeNegation_EachNegatedComparison_IsItsOpposite(ExpressionType comparison, ExpressionType opposite)
    {
        var parameter = Expression.Parameter(typeof(Employee), "e");
        var column = Expression.Property(parameter, nameof(Employee.CreatedOn));
        var cutoff = Expression.Constant(new DateTime(2020, 1, 1), typeof(DateTime?));
        var predicate = Expression.Lambda<Func<Employee, bool>>(Expression.Not(Expression.MakeBinary(comparison, column, cutoff)), parameter);
        var tested = Employees().Where(predicate);

        var body = WhereBody(Run(new NullSafeNegationPreprocessor(), tested.Expression));

        // the constant is a typed DateTime? here, so both sides get a null test: (opposite || col == null) || const == null
        var outer = Assert.IsAssignableFrom<BinaryExpression>(body);
        Assert.Equal(ExpressionType.OrElse, outer.NodeType);
        var inner = Assert.IsAssignableFrom<BinaryExpression>(outer.Left);
        Assert.Equal(ExpressionType.OrElse, inner.NodeType);
        Assert.Equal(opposite, inner.Left.NodeType);
    }

    [Fact]
    public void NullSafeNegation_ADoubleNegation_IsDropped()
    {
        var tested = Employees().Where(e => !!(e.CreatedOn > DateTime.MinValue));

        var body = WhereBody(Run(new NullSafeNegationPreprocessor(), tested.Expression));

        Assert.Equal(ExpressionType.GreaterThan, body.NodeType);
    }

    [Theory]
    [InlineData("int comparison")]
    [InlineData("method call")]
    public void NullSafeNegation_ANegationThatCannotReadANull_IsLeftAlone(string kind)
    {
        var tested = kind == "int comparison"
            ? Employees().Where(e => !(e.Age > 1))
            : Employees().Where(e => !e.Name.StartsWith("a"));

        var result = Run(new NullSafeNegationPreprocessor(), tested.Expression);

        Assert.Same(tested.Expression, result);
    }

    [Fact]
    public void AllToAny_ACheckThatCannotReadANull_KeepsThePlainNot()
    {
        var tested = Employees().Where(e => Employees().All(x => x.Age > e.Id));

        var result = Run(new AllToAnyRewriterPreprocessor(), tested.Expression);

        var any = Assert.Single(Find<MethodCallExpression>(result), call => call.Method.Name == "Any");
        var predicate = Assert.IsAssignableFrom<LambdaExpression>(any.Arguments[1]);
        Assert.Equal(ExpressionType.Not, predicate.Body.NodeType);
    }

    [Fact]
    public void AllToAny_EnumerableAllOnAFilteredGroup_IsRewritten()
    {
        var tested = Employees().GroupBy(e => e.Age).Select(g => g.Where(x => x.Name != "x").All(x => x.Id > 1));

        var result = Run(new AllToAnyRewriterPreprocessor(), tested.Expression);

        Assert.DoesNotContain(Find<MethodCallExpression>(result), call => call.Method.Name == "All");
        Assert.Single(Find<MethodCallExpression>(result), call => call.Method.Name == "Any");
    }

    [Fact]
    public void AllToAny_AnyCall_IsLeftAlone()
    {
        IQueryable<int> numbers = new[] { 1, 2 }.AsQueryable();
        Expression<Func<bool>> tested = () => numbers.Any(n => n > 0);

        Assert.Same(tested.Body, Run(new AllToAnyRewriterPreprocessor(), tested.Body));
    }

    [Fact]
    public void AllToAny_AllInsideAnotherAll_RewritesBothAndStacksTheNegations()
    {
        IQueryable<int> outer = new[] { 1, 2 }.AsQueryable();
        IQueryable<int> inner = new[] { 3, 4 }.AsQueryable();
        Expression<Func<bool>> tested = () => outer.All(n => inner.All(m => m > n));

        var result = Run(new AllToAnyRewriterPreprocessor(), tested.Body);

        var outerAny = Assert.IsAssignableFrom<MethodCallExpression>(Assert.IsAssignableFrom<UnaryExpression>(result).Operand);
        var outerPredicate = Assert.IsAssignableFrom<LambdaExpression>(outerAny.Arguments[1]);
        // outer predicate: !( !Any(inner, m => !(m > n)) )
        var negatedInner = Assert.IsAssignableFrom<UnaryExpression>(outerPredicate.Body);
        var innerNot = Assert.IsAssignableFrom<UnaryExpression>(negatedInner.Operand);
        Assert.Equal("Any", Assert.IsAssignableFrom<MethodCallExpression>(innerNot.Operand).Method.Name);
        Assert.DoesNotContain(Find<MethodCallExpression>(result), call => call.Method.Name == "All");
    }

    [Fact]
    public void AllToAny_AllInsideAWhere_IsRewrittenInsideTheLambda()
    {
        IQueryable<int> numbers = new[] { 1, 2 }.AsQueryable();
        var tested = Employees().Where(e => numbers.All(n => n > e.Age));

        var result = Run(new AllToAnyRewriterPreprocessor(), tested.Expression);

        Assert.DoesNotContain(Find<MethodCallExpression>(result), call => call.Method.Name == "All");
        Assert.Single(Find<MethodCallExpression>(result), call => call.Method.Name == "Any");
    }

    [Fact]
    public void AllToAny_RunTwice_FindsNothingLeftToRewrite()
    {
        IQueryable<int> numbers = new[] { 1, 2 }.AsQueryable();
        Expression<Func<bool>> tested = () => numbers.All(n => n > 0);
        var once = Run(new AllToAnyRewriterPreprocessor(), tested.Body);

        Assert.Same(once, Run(new AllToAnyRewriterPreprocessor(), once));
    }

    // ---- ConvertExpressionReplacementPreprocessor ----

    [Fact]
    public void ConvertReplacement_MemberReadThroughABaseTypeCast_IsReadFromTheRealType()
    {
        var parameter = Expression.Parameter(typeof(Derived), "d");
        var tested = Expression.MakeMemberAccess(
            Expression.Convert(parameter, typeof(Base)), typeof(Base).GetProperty(nameof(Base.Name))!);

        var result = Assert.IsAssignableFrom<MemberExpression>(Run(new ConvertExpressionReplacementPreprocessor(), tested));

        Assert.Same(parameter, result.Expression);
        Assert.Equal(typeof(Derived), ((PropertyInfo)result.Member).ReflectedType);
        Assert.Equal(nameof(Base.Name), result.Member.Name);
    }

    [Fact]
    public void ConvertReplacement_MemberReadThroughAnInterfaceCast_IsReadFromTheRealType()
    {
        var parameter = Expression.Parameter(typeof(Employee), "e");
        var tested = Expression.MakeMemberAccess(
            Expression.Convert(parameter, typeof(IHasName)), typeof(IHasName).GetProperty(nameof(IHasName.Name))!);

        var result = Assert.IsAssignableFrom<MemberExpression>(Run(new ConvertExpressionReplacementPreprocessor(), tested));

        Assert.Same(parameter, result.Expression);
        Assert.Equal(typeof(Employee), ((PropertyInfo)result.Member).ReflectedType);
    }

    [Fact]
    public void ConvertReplacement_MemberReadThroughATypeAs_IsAlsoReadFromTheRealType()
    {
        var parameter = Expression.Parameter(typeof(Derived), "d");
        var tested = Expression.MakeMemberAccess(
            Expression.TypeAs(parameter, typeof(Base)), typeof(Base).GetProperty(nameof(Base.Name))!);

        var result = Assert.IsAssignableFrom<MemberExpression>(Run(new ConvertExpressionReplacementPreprocessor(), tested));

        Assert.Same(parameter, result.Expression);
    }

    [Fact]
    public void ConvertReplacement_CastToADerivedTypeThatTheOperandCannotRead_IsLeftAlone()
    {
        var parameter = Expression.Parameter(typeof(Base), "b");
        var tested = Expression.MakeMemberAccess(
            Expression.Convert(parameter, typeof(Derived)), typeof(Derived).GetProperty(nameof(Derived.Extra))!);

        Assert.Same(tested, Run(new ConvertExpressionReplacementPreprocessor(), tested));
    }

    [Fact]
    public void ConvertReplacement_NullableValueOverACast_IsLeftAlone()
    {
        // (int?)e.Age).Value: the operand type is int, which has no Value property
        var age = Expression.Property(Expression.Parameter(typeof(Employee), "e"), nameof(Employee.Age));
        var tested = Expression.Property(Expression.Convert(age, typeof(int?)), nameof(Nullable<int>.Value));

        Assert.Same(tested, Run(new ConvertExpressionReplacementPreprocessor(), tested));
    }

    [Fact]
    public void ConvertReplacement_PlainMemberRead_IsLeftAlone()
    {
        Expression<Func<Employee, int>> tested = e => e.Age;

        Assert.Same(tested.Body, Run(new ConvertExpressionReplacementPreprocessor(), tested.Body));
    }

    [Fact]
    public void ConvertReplacement_ChainOverACast_RewritesTheInnerReadAndKeepsTheOuterOneOnIt()
    {
        var parameter = Expression.Parameter(typeof(Derived), "d");
        var name = Expression.MakeMemberAccess(
            Expression.Convert(parameter, typeof(Base)), typeof(Base).GetProperty(nameof(Base.Name))!);
        var tested = Expression.Property(name, nameof(string.Length));

        var result = Assert.IsAssignableFrom<MemberExpression>(Run(new ConvertExpressionReplacementPreprocessor(), tested));

        var inner = Assert.IsAssignableFrom<MemberExpression>(result.Expression);
        Assert.Same(parameter, inner.Expression);
        Assert.Equal(nameof(string.Length), result.Member.Name);
    }

    [Fact]
    public void ConvertReplacement_RunTwice_FindsNothingLeftToRewrite()
    {
        var parameter = Expression.Parameter(typeof(Derived), "d");
        var tested = Expression.MakeMemberAccess(
            Expression.Convert(parameter, typeof(Base)), typeof(Base).GetProperty(nameof(Base.Name))!);
        var once = Run(new ConvertExpressionReplacementPreprocessor(), tested);

        Assert.Same(once, Run(new ConvertExpressionReplacementPreprocessor(), once));
    }

    // ---- InValuesExpressionReplacementPreprocessor ----

    [Fact]
    public void InValues_StaticContainsOverAVariableCollection_BecomesAnInValuesNode()
    {
        IEnumerable<int> ids = new[] { 1, 2, 3 };
        Expression<Func<Employee, bool>> tested = e => ids.Contains(e.Id);
        var call = (MethodCallExpression)tested.Body;

        var result = Assert.IsType<InValuesExpression>(Run(InValuesPreprocessor(), tested.Body));

        // both operands are the caller's own nodes, so the collection rebinds by its identity on a cache hit
        Assert.Same(call.Arguments[1], result.Expression);
        Assert.Same(call.Arguments[0], result.Values);
    }

    [Fact]
    public void InValues_ContainsOverAnInlineArrayWithAVariableInside_KeepsTheArrayNodeAsTheValues()
    {
        var department = 7;
        Expression<Func<Employee, bool>> tested = e => Enumerable.Contains<int>(new[] { 1, department, 3 }, e.Id);
        var call = (MethodCallExpression)tested.Body;

        var result = Assert.IsType<InValuesExpression>(Run(InValuesPreprocessor(), tested.Body));

        Assert.Same(call.Arguments[0], result.Values);
    }

    [Fact]
    public void InValues_ContainsOverAnInlineArrayThatReadsTheRow_IsLeftAlone()
    {
        Expression<Func<Employee, bool>> tested = e => Enumerable.Contains<int>(new[] { 1, e.Age }, e.Id);

        Assert.Same(tested.Body, Run(InValuesPreprocessor(), tested.Body));
    }

    [Fact]
    public void InValues_ContainsOverACollectionThatReadsTheRow_IsLeftAlone()
    {
        Expression<Func<Employee, bool>> tested = e => e.Scores.Contains(e.Id);

        Assert.Same(tested.Body, Run(InValuesPreprocessor(), tested.Body));
    }

    [Fact]
    public void InValues_InstanceListContains_IsLeftAlone()
    {
        // only the static two-argument form is matched; the instance form has one argument
        var ids = new List<int> { 1, 2 };
        Expression<Func<Employee, bool>> tested = e => ids.Contains(e.Id);

        Assert.Same(tested.Body, Run(InValuesPreprocessor(), tested.Body));
    }

    [Fact]
    public void InValues_AnyWithTheElementOnTheLeft_BecomesAnInValuesNodeOverTheOtherSide()
    {
        IEnumerable<int> ids = new[] { 1, 2, 3 };
        Expression<Func<Employee, bool>> tested = e => ids.Any(y => y == e.Id);
        var call = (MethodCallExpression)tested.Body;
        var equality = (BinaryExpression)((LambdaExpression)call.Arguments[1]).Body;

        var result = Assert.IsType<InValuesExpression>(Run(InValuesPreprocessor(), tested.Body));

        Assert.Same(equality.Right, result.Expression);
        Assert.Same(call.Arguments[0], result.Values);
    }

    [Fact]
    public void InValues_AnyWithTheElementOnTheRight_BecomesAnInValuesNodeOverTheOtherSide()
    {
        IEnumerable<int> ids = new[] { 1, 2, 3 };
        Expression<Func<Employee, bool>> tested = e => ids.Any(y => e.Id == y);
        var call = (MethodCallExpression)tested.Body;
        var equality = (BinaryExpression)((LambdaExpression)call.Arguments[1]).Body;

        var result = Assert.IsType<InValuesExpression>(Run(InValuesPreprocessor(), tested.Body));

        Assert.Same(equality.Left, result.Expression);
    }

    [Fact]
    public void InValues_QueryableAnyWithAQuotedLambda_BecomesAnInValuesNode()
    {
        IQueryable<int> ids = new[] { 1, 2, 3 }.AsQueryable();
        Expression<Func<Employee, bool>> tested = e => ids.Any(y => y == e.Id);

        var result = Assert.IsType<InValuesExpression>(Run(InValuesPreprocessor(), tested.Body));

        Assert.IsAssignableFrom<MemberExpression>(result.Values);
    }

    [Fact]
    public void InValues_AnyThatIsNotAnEqualityOnTheElement_IsLeftAlone()
    {
        IEnumerable<int> ids = new[] { 1, 2, 3 };
        Expression<Func<Employee, bool>> greater = e => ids.Any(y => y > e.Id);
        Expression<Func<Employee, bool>> unrelated = e => ids.Any(y => e.Id == 5);
        Expression<Func<Employee, bool>> noPredicate = e => ids.Any();

        Assert.Same(greater.Body, Run(InValuesPreprocessor(), greater.Body));
        Assert.Same(unrelated.Body, Run(InValuesPreprocessor(), unrelated.Body));
        Assert.Same(noPredicate.Body, Run(InValuesPreprocessor(), noPredicate.Body));
    }

    [Fact]
    public void InValues_AnyOverACollectionThatReadsTheRow_IsLeftAlone()
    {
        Expression<Func<Employee, bool>> tested = e => e.Scores.Any(y => y == e.Id);

        Assert.Same(tested.Body, Run(InValuesPreprocessor(), tested.Body));
    }

    [Fact]
    public void InValues_ContainsInsideAWhere_IsRewrittenInsideTheLambda()
    {
        IEnumerable<int> ids = new[] { 1, 2, 3 };
        var tested = Employees().Where(e => ids.Contains(e.Id));

        var result = Run(InValuesPreprocessor(), tested.Expression);

        Assert.Single(Find<InValuesExpression>(result));
        Assert.DoesNotContain(Find<MethodCallExpression>(result), call => call.Method.Name == "Contains");
    }

    [Fact]
    public void InValues_DifferentCollectionLengths_GiveTheSameShape()
    {
        static Expression Build(IEnumerable<int> ids)
        {
            Expression<Func<Employee, bool>> tested = e => ids.Contains(e.Id);
            return tested.Body;
        }

        var few = Run(InValuesPreprocessor(), Build([1]));
        var many = Run(InValuesPreprocessor(), Build([1, 2, 3, 4, 5]));

        Assert.Equal(few.ToString(), many.ToString());
    }

    [Fact]
    public void InValues_CanEvaluateOverride_DecidesWhichCollectionsAreRewritten()
    {
        IEnumerable<int> ids = new[] { 1, 2, 3 };
        Expression<Func<Employee, bool>> tested = e => ids.Contains(e.Id);

        var never = new ConfigurableInValuesPreprocessor(canEvaluate: false);
        var always = new ConfigurableInValuesPreprocessor(canEvaluate: true);

        Assert.Same(tested.Body, Run(never, tested.Body));
        Assert.IsType<InValuesExpression>(Run(always, tested.Body));
    }

    [Fact]
    public void InValues_RunTwice_FindsNothingLeftToRewrite()
    {
        IEnumerable<int> ids = new[] { 1, 2, 3 };
        Expression<Func<Employee, bool>> tested = e => ids.Contains(e.Id);
        var once = Run(InValuesPreprocessor(), tested.Body);

        Assert.Same(once, Run(InValuesPreprocessor(), once));
    }

    // ---- NavigationNullEqualityPreprocessor ----

    [Theory]
    [InlineData(ExpressionType.Equal)]
    [InlineData(ExpressionType.NotEqual)]
    public void NavigationNull_NavigationComparedToNull_ComparesThePrimaryKeyInstead(ExpressionType comparison)
    {
        var navigation = NavigationToDepartment();
        var nullConstant = Expression.Constant(null, typeof(Department));
        var tested = Expression.MakeBinary(comparison, navigation, nullConstant);

        var result = Assert.IsAssignableFrom<BinaryExpression>(Run(NullEquality(DepartmentModel()), tested));

        Assert.Equal(comparison, result.NodeType);
        Assert.Same(nullConstant, result.Right);
        // cast to object so a non-nullable key can still be compared with null
        var cast = Assert.IsAssignableFrom<UnaryExpression>(result.Left);
        Assert.Equal(typeof(object), cast.Type);
        var key = Assert.IsAssignableFrom<MemberExpression>(cast.Operand);
        Assert.Equal(nameof(Department.Id), key.Member.Name);
        Assert.Same(navigation, key.Expression);
    }

    [Fact]
    public void NavigationNull_ThePrimaryKeyColumnWins_EvenWhenItIsNotTheFirstColumn()
    {
        var model = new SimpleModel(DepartmentEntity(
            new TableColumn("dept_title", nameof(Department.Title)),
            new TableColumn("dept_id", nameof(Department.Id), true)));
        var tested = Expression.Equal(NavigationToDepartment(), Expression.Constant(null, typeof(Department)));

        var result = (BinaryExpression)Run(NullEquality(model), tested);

        var key = (MemberExpression)((UnaryExpression)result.Left).Operand;
        Assert.Equal(nameof(Department.Id), key.Member.Name);
    }

    [Fact]
    public void NavigationNull_NoPrimaryKey_UsesTheFirstColumn()
    {
        var model = new SimpleModel(DepartmentEntity(
            new TableColumn("dept_title", nameof(Department.Title)),
            new TableColumn("dept_id", nameof(Department.Id))));
        var tested = Expression.Equal(NavigationToDepartment(), Expression.Constant(null, typeof(Department)));

        var result = (BinaryExpression)Run(NullEquality(model), tested);

        var key = (MemberExpression)((UnaryExpression)result.Left).Operand;
        Assert.Equal(nameof(Department.Title), key.Member.Name);
    }

    [Fact]
    public void NavigationNull_EntityWithoutColumns_ThrowsAndNamesTheType()
    {
        var tested = Expression.Equal(NavigationToDepartment(), Expression.Constant(null, typeof(Department)));

        var exception = Assert.Throws<InvalidOperationException>(
            () => Run(NullEquality(new SimpleModel(DepartmentEntity())), tested));

        Assert.Contains("No columns are defined", exception.Message);
        Assert.Contains(nameof(Department), exception.Message);
    }

    [Fact]
    public void NavigationNull_ColumnWhoseModelPropertyDoesNotExist_ThrowsAndNamesTheProperty()
    {
        var model = new SimpleModel(DepartmentEntity(new TableColumn("dept_x", "Missing")));
        var tested = Expression.Equal(NavigationToDepartment(), Expression.Constant(null, typeof(Department)));

        var exception = Assert.Throws<InvalidOperationException>(() => Run(NullEquality(model), tested));

        Assert.Contains("MemberInfo was not found", exception.Message);
        Assert.Contains("Missing", exception.Message);
    }

    [Fact]
    public void NavigationNull_NavigationTypeTheModelDoesNotMap_SurfacesTheModelsError()
    {
        var tested = Expression.Equal(NavigationToDepartment(), Expression.Constant(null, typeof(Department)));

        var exception = Assert.Throws<InvalidOperationException>(() => Run(NullEquality(new SimpleModel()), tested));

        Assert.Contains("No test entity mapping", exception.Message);
    }

    [Fact]
    public void NavigationNull_NullOnTheLeft_IsLeftAlone()
    {
        var tested = Expression.Equal(Expression.Constant(null, typeof(Department)), NavigationToDepartment());

        Assert.Same(tested, Run(NullEquality(DepartmentModel()), tested));
    }

    [Fact]
    public void NavigationNull_NavigationComparedToSomethingElse_IsLeftAlone()
    {
        var somethingElse = Expression.Constant(new Department(), typeof(Department));
        var tested = Expression.Equal(NavigationToDepartment(), somethingElse);
        var twoNavigations = Expression.Equal(NavigationToDepartment(), NavigationToDepartment());

        Assert.Same(tested, Run(NullEquality(DepartmentModel()), tested));
        Assert.Same(twoNavigations, Run(NullEquality(DepartmentModel()), twoNavigations));
    }

    [Fact]
    public void NavigationNull_OrdinaryMemberComparedToNull_IsLeftAlone()
    {
        Expression<Func<Employee, bool>> tested = e => e.Name == null;

        Assert.Same(tested.Body, Run(NullEquality(DepartmentModel()), tested.Body));
    }

    [Fact]
    public void NavigationNull_NotNullGuardAroundAMemberOfTheNavigation_DropsTheGuard()
    {
        var navigation = NavigationToDepartment();
        var title = Expression.Property(navigation, nameof(Department.Title));
        var tested = Expression.Condition(
            Expression.NotEqual(navigation, Expression.Constant(null, typeof(Department))),
            title,
            Expression.Constant(null, typeof(string)));

        var result = Run(NullEquality(DepartmentModel()), tested);

        // the whole conditional is replaced by its true branch; the guard is never rewritten to a key compare
        Assert.Same(title, result);
    }

    [Fact]
    public void NavigationNull_ConditionThatIsNotTheNotNullGuard_IsVisitedLikeAnyOther()
    {
        var navigation = NavigationToDepartment();
        var tested = Expression.Condition(
            Expression.Equal(navigation, Expression.Constant(null, typeof(Department))),
            Expression.Constant("none"),
            Expression.Property(navigation, nameof(Department.Title)));

        var result = Assert.IsAssignableFrom<ConditionalExpression>(Run(NullEquality(DepartmentModel()), tested));

        var test = Assert.IsAssignableFrom<BinaryExpression>(result.Test);
        Assert.IsAssignableFrom<UnaryExpression>(test.Left);
    }

    [Fact]
    public void NavigationNull_GetFirstPrimaryKeyOverride_ChoosesTheComparedMember()
    {
        var tested = Expression.Equal(NavigationToDepartment(), Expression.Constant(null, typeof(Department)));
        var preprocessor = new TitleKeyNullEquality(DepartmentModel(), new ReflectionService());

        var result = (BinaryExpression)Run(preprocessor, tested);

        var key = (MemberExpression)((UnaryExpression)result.Left).Operand;
        Assert.Equal(nameof(Department.Title), key.Member.Name);
    }

    [Fact]
    public void NavigationNull_RunTwice_FindsNothingLeftToRewrite()
    {
        var tested = Expression.Equal(NavigationToDepartment(), Expression.Constant(null, typeof(Department)));
        var once = Run(NullEquality(DepartmentModel()), tested);

        Assert.Same(once, Run(NullEquality(DepartmentModel()), once));
    }

    [Fact]
    public void NavigationNull_Constructor_RejectsMissingDependencies()
    {
        Assert.Equal("model", Assert.Throws<ArgumentNullException>(
            () => new NavigationNullEqualityPreprocessor(null!, new ReflectionService())).ParamName);
        Assert.Equal("reflectionService", Assert.Throws<ArgumentNullException>(
            () => new NavigationNullEqualityPreprocessor(DepartmentModel(), null!)).ParamName);
    }

    // ---- ContextualValueRewriterPreprocessor ----

    [Fact]
    public void Contextual_MemberTheModelMarks_BecomesAContextualNodeOfTheMembersType()
    {
        Expression<Func<Employee, bool>> tested = e => e.Age == Ambient.TenantId;

        var result = Run(ContextualPreprocessor(), tested.Body);

        var equality = Assert.IsAssignableFrom<BinaryExpression>(result);
        var contextual = Assert.IsType<ContextualExpression>(equality.Right);
        Assert.Equal("tenant", contextual.Key);
        Assert.Equal(typeof(int), contextual.Type);
        // the rest of the tree is untouched
        Assert.Same(((BinaryExpression)tested.Body).Left, equality.Left);
    }

    [Fact]
    public void Contextual_SqlContextGetWithALiteralKey_BecomesAContextualNode()
    {
        Expression<Func<Employee, bool>> tested = e => e.Name == SqlContext.Get<string>("userName");

        var equality = (BinaryExpression)Run(ContextualPreprocessor(), tested.Body);

        var contextual = Assert.IsType<ContextualExpression>(equality.Right);
        Assert.Equal("userName", contextual.Key);
        Assert.Equal(typeof(string), contextual.Type);
    }

    [Fact]
    public void Contextual_SqlContextGetWithAConstantStringField_IsAcceptedAsLiteral()
    {
        Expression<Func<Employee, bool>> tested = e => e.Name == SqlContext.Get<string>(KeyConstant);

        var equality = (BinaryExpression)Run(ContextualPreprocessor(), tested.Body);

        Assert.Equal("fromConst", Assert.IsType<ContextualExpression>(equality.Right).Key);
    }

    [Fact]
    public void Contextual_SqlContextGetWithAKeyReadFromAVariable_ThrowsAndExplainsWhy()
    {
        var key = "tenant";
        Expression<Func<Employee, bool>> tested = e => e.Age == SqlContext.Get<int>(key);

        var exception = Assert.Throws<InvalidOperationException>(() => Run(ContextualPreprocessor(), tested.Body));

        Assert.Contains("must be written as a literal string", exception.Message);
        Assert.Contains(".key", exception.Message);
        Assert.Contains("frozen to the first execution's value", exception.Message);
    }

    [Fact]
    public void Contextual_SqlContextGetWithANullKey_ThrowsTheSameError()
    {
        Expression<Func<Employee, bool>> tested = e => e.Age == SqlContext.Get<int>(null!);

        var exception = Assert.Throws<InvalidOperationException>(() => Run(ContextualPreprocessor(), tested.Body));

        Assert.Contains("must be written as a literal string", exception.Message);
    }

    [Fact]
    public void Contextual_MemberTheModelDoesNotMark_IsLeftAlone()
    {
        Expression<Func<Employee, bool>> tested = e => e.Age == Ambient.NotContextual;

        Assert.Same(tested.Body, Run(ContextualPreprocessor(), tested.Body));
    }

    [Fact]
    public void Contextual_GetMethodOfAnotherType_IsLeftAlone()
    {
        Expression<Func<Employee, bool>> tested = e => e.Age == NotSqlContext.Get<int>("tenant");

        Assert.Same(tested.Body, Run(ContextualPreprocessor(), tested.Body));
    }

    [Fact]
    public void Contextual_InsideAWhere_IsRewrittenInsideTheLambda()
    {
        var tested = Employees().Where(e => e.Age == Ambient.TenantId);

        var result = Run(ContextualPreprocessor(), tested.Expression);

        Assert.Single(Find<ContextualExpression>(result));
    }

    [Fact]
    public void Contextual_KeyFromTheModelThatIsBlank_ThrowsFromTheNodeConstructor()
    {
        var model = new FakeContextualMembers(_ => "  ");
        Expression<Func<Employee, bool>> tested = e => e.Age == Ambient.TenantId;

        var exception = Assert.Throws<ArgumentException>(
            () => Run(new ContextualValueRewriterPreprocessor(model), tested.Body));

        Assert.Equal("key", exception.ParamName);
    }

    [Fact]
    public void Contextual_TwoQueriesWithDifferentValuesAroundTheSameKey_GiveEqualNodes()
    {
        var first = Build(1);
        var second = Build(2);

        var firstNode = Assert.IsType<ContextualExpression>(((BinaryExpression)first).Right);
        var secondNode = Assert.IsType<ContextualExpression>(((BinaryExpression)second).Right);
        Assert.Equal(firstNode, secondNode);
        Assert.Equal(firstNode.GetHashCode(), secondNode.GetHashCode());
        Assert.Equal(firstNode.Identity, secondNode.Identity);

        static Expression Build(int unrelated)
        {
            Expression<Func<Employee, bool>> tested = e => e.Id == unrelated || e.Age == SqlContext.Get<int>("tenant");
            var or = (BinaryExpression)tested.Body;
            return Run(ContextualPreprocessor(), or.Right);
        }
    }

    [Fact]
    public void Contextual_RunTwice_FindsNothingLeftToRewrite()
    {
        Expression<Func<Employee, bool>> tested = e => e.Age == Ambient.TenantId;
        var once = Run(ContextualPreprocessor(), tested.Body);

        Assert.Same(once, Run(ContextualPreprocessor(), once));
    }

    [Fact]
    public void Contextual_Constructor_RejectsAMissingProvider()
        => Assert.Equal("model", Assert.Throws<ArgumentNullException>(
            () => new ContextualValueRewriterPreprocessor(null!)).ParamName);

    // ---- QueryMethodGenericTypeReplacementPreprocessor ----

    [Fact]
    public void GenericType_WhereOnAnInterfaceTypeArgument_IsRetypedToTheRealElementType()
    {
        var (call, parameter) = WhereOnInterface();

        var result = Assert.IsAssignableFrom<MethodCallExpression>(Run(GenericTypePreprocessor(), call));

        Assert.Equal(typeof(Employee), result.Method.GetGenericArguments()[0]);
        var lambda = (LambdaExpression)((UnaryExpression)result.Arguments[1]).Operand;
        var newParameter = Assert.Single(lambda.Parameters);
        Assert.Equal(typeof(Employee), newParameter.Type);
        Assert.Equal(parameter.Name, newParameter.Name);
        Assert.NotSame(parameter, newParameter);
        // the body reads the new parameter, not the old one
        var equality = (BinaryExpression)lambda.Body;
        Assert.Same(newParameter, ((MemberExpression)equality.Left).Expression);
    }

    [Fact]
    public void GenericType_SelectWhereBothTypeArgumentsAreTheInterface_RetypesBoth()
    {
        var source = new QueryRootExpression(typeof(Employee));
        var parameter = Expression.Parameter(typeof(IHasName), "x");
        var identity = Expression.Lambda<Func<IHasName, IHasName>>(parameter, parameter);
        var call = Expression.Call(typeof(Queryable), nameof(Queryable.Select),
            [typeof(IHasName), typeof(IHasName)], source, Expression.Quote(identity));

        var result = Assert.IsAssignableFrom<MethodCallExpression>(Run(GenericTypePreprocessor(), call));

        Assert.Equal([typeof(Employee), typeof(Employee)], result.Method.GetGenericArguments());
    }

    [Fact]
    public void GenericType_SelectWithAnotherResultType_RetypesOnlyTheSourceArgument()
    {
        var source = new QueryRootExpression(typeof(Employee));
        var parameter = Expression.Parameter(typeof(IHasName), "x");
        var selector = Expression.Lambda<Func<IHasName, string>>(Expression.Property(parameter, nameof(IHasName.Name)), parameter);
        var call = Expression.Call(typeof(Queryable), nameof(Queryable.Select),
            [typeof(IHasName), typeof(string)], source, Expression.Quote(selector));

        var result = Assert.IsAssignableFrom<MethodCallExpression>(Run(GenericTypePreprocessor(), call));

        Assert.Equal([typeof(Employee), typeof(string)], result.Method.GetGenericArguments());
    }

    [Fact]
    public void GenericType_ParametersOfAnotherTypeInTheLambda_AreKept()
    {
        // Select((x, index) => ...): only the parameter typed as the interface is replaced
        var source = new QueryRootExpression(typeof(Employee));
        var element = Expression.Parameter(typeof(IHasName), "x");
        var index = Expression.Parameter(typeof(int), "index");
        var selector = Expression.Lambda<Func<IHasName, int, string>>(
            Expression.Property(element, nameof(IHasName.Name)), element, index);
        var call = Expression.Call(typeof(Queryable), nameof(Queryable.Select),
            [typeof(IHasName), typeof(string)], source, Expression.Quote(selector));

        var result = Assert.IsAssignableFrom<MethodCallExpression>(Run(GenericTypePreprocessor(), call));

        var lambda = (LambdaExpression)((UnaryExpression)result.Arguments[1]).Operand;
        Assert.Equal([typeof(Employee), typeof(int)], lambda.Parameters.Select(p => p.Type));
        Assert.Same(index, lambda.Parameters[1]);
    }

    [Fact]
    public void GenericType_WhereOrFromQueryExtensions_IsRetypedToo()
    {
        var source = new QueryRootExpression(typeof(Employee));
        var parameter = Expression.Parameter(typeof(IHasName), "x");
        var predicate = Expression.Lambda<Func<IHasName, bool>>(Expression.Constant(true), parameter);
        var call = Expression.Call(typeof(QueryExtensions), nameof(QueryExtensions.WhereOr),
            [typeof(IHasName)], source, Expression.Quote(predicate));

        var result = Assert.IsAssignableFrom<MethodCallExpression>(Run(GenericTypePreprocessor(), call));

        Assert.Equal(typeof(Employee), result.Method.GetGenericArguments()[0]);
    }

    [Fact]
    public void GenericType_SchemaAndUnionAll_AreNotQueryMethodsForThisPreprocessor()
    {
        var source = new QueryRootExpression(typeof(Employee));
        var schema = Expression.Call(typeof(QueryExtensions), nameof(QueryExtensions.Schema), [typeof(IHasName)], source);
        var union = Expression.Call(typeof(QueryExtensions), nameof(QueryExtensions.UnionAll), [typeof(IHasName)], source, source);

        Assert.Same(schema, Run(GenericTypePreprocessor(), schema));
        Assert.Same(union, Run(GenericTypePreprocessor(), union));
    }

    [Fact]
    public void GenericType_ElementTypeAlreadyMatches_IsLeftAlone()
    {
        Expression<Func<Employee, bool>> predicate = e => e.Age > 1;
        var call = Expression.Call(typeof(Queryable), nameof(Queryable.Where),
            [typeof(Employee)], new QueryRootExpression(typeof(Employee)), Expression.Quote(predicate));

        Assert.Same(call, Run(GenericTypePreprocessor(), call));
    }

    [Fact]
    public void GenericType_EnumerableCallWithADirectLambda_IsRetypedAndKeepsItsLambda()
    {
        // delegates are contravariant, so a Func<IHasName, bool> still fits; only the type argument is corrected
        IEnumerable<Employee> employees = new List<Employee>();
        var parameter = Expression.Parameter(typeof(IHasName), "x");
        var predicate = Expression.Lambda<Func<IHasName, bool>>(Expression.Constant(true), parameter);
        var call = Expression.Call(typeof(Enumerable), nameof(Enumerable.Where),
            [typeof(IHasName)], Expression.Constant(employees, typeof(IEnumerable<Employee>)), predicate);

        var result = Assert.IsAssignableFrom<MethodCallExpression>(Run(GenericTypePreprocessor(), call));

        Assert.Equal(typeof(Employee), result.Method.GetGenericArguments()[0]);
        Assert.Same(predicate, result.Arguments[1]);
    }

    [Fact]
    public void GenericType_NotAQueryMethod_IsLeftAlone()
    {
        Expression<Func<Employee, bool>> tested = e => e.Name.Contains("a");

        Assert.Same(tested.Body, Run(GenericTypePreprocessor(), tested.Body));
    }

    [Fact]
    public void GenericType_IsQueryMethodOverride_DecidesWhichCallsAreFixed()
    {
        var (call, _) = WhereOnInterface();

        Assert.Same(call, Run(new NoQueryMethodsPreprocessor(new ReflectionService()), call));
    }

    [Fact]
    public void GenericType_QueryCallInsideALambda_IsRetypedToo()
    {
        var (inner, _) = WhereOnInterface();
        var outer = Expression.Call(typeof(Queryable), nameof(Queryable.Any), [typeof(Employee)],
            Expression.Convert(inner, typeof(IQueryable<Employee>)));

        var result = Run(GenericTypePreprocessor(), outer);

        var fixedInner = Assert.Single(Find<MethodCallExpression>(result), call => call.Method.Name == nameof(Queryable.Where));
        Assert.Equal(typeof(Employee), fixedInner.Method.GetGenericArguments()[0]);
    }

    [Fact]
    public void GenericType_RunTwice_FindsNothingLeftToRewrite()
    {
        var (call, _) = WhereOnInterface();
        var once = Run(GenericTypePreprocessor(), call);

        Assert.Same(once, Run(GenericTypePreprocessor(), once));
    }

    // ---- QueryRootNormalizationPreprocessor ----

    [Fact]
    public void QueryRoot_DataSetCall_BecomesAQueryRootNode()
    {
        var provider = Employees().Provider;
        var call = Expression.Call(typeof(QueryExtensions), nameof(QueryExtensions.DataSet),
            [typeof(Employee)], Expression.Constant(provider));

        var result = Assert.IsType<QueryRootExpression>(Run(new QueryRootNormalizationPreprocessor(), call));

        Assert.Equal(typeof(Employee), result.EntityType);
        Assert.False(result.IsFiltered);
    }

    [Fact]
    public void QueryRoot_DataSetOnDifferentProviders_GivesTheSameShape()
    {
        Expression Build() => Expression.Call(typeof(QueryExtensions), nameof(QueryExtensions.DataSet),
            [typeof(Employee)], Expression.Constant(Employees().Provider));

        var first = Assert.IsType<QueryRootExpression>(Run(new QueryRootNormalizationPreprocessor(), Build()));
        var second = Assert.IsType<QueryRootExpression>(Run(new QueryRootNormalizationPreprocessor(), Build()));

        // the provider value is never read or kept
        Assert.Equal(first.EntityType, second.EntityType);
        Assert.Equal(first.IsFiltered, second.IsFiltered);
        Assert.Empty(Find<ConstantExpression>(first));
    }

    [Fact]
    public void QueryRoot_TableCall_BecomesSchemaOverAQueryRoot()
    {
        var call = Expression.Call(typeof(QueryExtensions), nameof(QueryExtensions.Table), [typeof(Employee)]);

        var result = Assert.IsAssignableFrom<MethodCallExpression>(Run(new QueryRootNormalizationPreprocessor(), call));

        Assert.Equal(nameof(QueryExtensions.Schema), result.Method.Name);
        Assert.Equal(typeof(Employee), result.Method.GetGenericArguments()[0]);
        Assert.Equal(typeof(Employee), Assert.IsType<QueryRootExpression>(Assert.Single(result.Arguments)).EntityType);
        Assert.Equal(typeof(Employee), result.Type);
    }

    [Fact]
    public void QueryRoot_DataSetUnderAWhere_IsNormalizedInsideTheCall()
    {
        var dataSet = Expression.Call(typeof(QueryExtensions), nameof(QueryExtensions.DataSet),
            [typeof(Employee)], Expression.Constant(Employees().Provider));
        Expression<Func<Employee, bool>> predicate = e => e.Age > 1;
        var tested = Expression.Call(typeof(Queryable), nameof(Queryable.Where),
            [typeof(Employee)], dataSet, Expression.Quote(predicate));

        var result = Assert.IsAssignableFrom<MethodCallExpression>(Run(new QueryRootNormalizationPreprocessor(), tested));

        Assert.IsType<QueryRootExpression>(result.Arguments[0]);
        Assert.Same(tested.Arguments[1], result.Arguments[1]);
    }

    [Fact]
    public void QueryRoot_DataSetInsideASubquery_IsNormalizedToo()
    {
        var provider = Employees().Provider;
        var inner = Expression.Call(typeof(QueryExtensions), nameof(QueryExtensions.DataSet),
            [typeof(Employee)], Expression.Constant(provider));
        var parameter = Expression.Parameter(typeof(Employee), "e");
        var predicate = Expression.Lambda<Func<Employee, bool>>(
            Expression.Call(typeof(Queryable), nameof(Queryable.Any), [typeof(Employee)], inner), parameter);
        var tested = Expression.Call(typeof(Queryable), nameof(Queryable.Where),
            [typeof(Employee)], new QueryRootExpression(typeof(Employee)), Expression.Quote(predicate));

        var result = Run(new QueryRootNormalizationPreprocessor(), tested);

        Assert.Equal(2, Find<QueryRootExpression>(result).Count);
        Assert.DoesNotContain(Find<MethodCallExpression>(result), call => call.Method.Name == nameof(QueryExtensions.DataSet));
    }

    [Fact]
    public void QueryRoot_TableInsideAFromLambda_IsNormalizedToo()
    {
        var provider = Employees().Provider;
        Expression<Func<IQueryable<Employee>>> sources = () => provider.From(() => QueryExtensions.Table<Employee>()).Select(row => row.Id)
            .Select(id => new Employee { Id = id }).AsQueryable();
        var tested = sources.Body;

        var result = Run(new QueryRootNormalizationPreprocessor(), tested);

        Assert.DoesNotContain(Find<MethodCallExpression>(result), call => call.Method.Name == nameof(QueryExtensions.Table));
        Assert.Single(Find<QueryRootExpression>(result));
    }

    [Fact]
    public void QueryRoot_DataSetOfAnotherClass_IsLeftAlone()
    {
        var call = Expression.Call(typeof(OtherQueryExtensions), nameof(OtherQueryExtensions.DataSet),
            [typeof(Employee)], Expression.Constant(Employees().Provider));

        Assert.Same(call, Run(new QueryRootNormalizationPreprocessor(), call));
    }

    [Fact]
    public void QueryRoot_RunTwice_FindsNothingLeftToRewrite()
    {
        var call = Expression.Call(typeof(QueryExtensions), nameof(QueryExtensions.Table), [typeof(Employee)]);
        var once = Run(new QueryRootNormalizationPreprocessor(), call);

        Assert.Same(once, Run(new QueryRootNormalizationPreprocessor(), once));
    }

    // ---- QueryVariableReplacementPreprocessor ----

    [Fact]
    public void QueryVariable_CapturedQueryVariable_IsReplacedByTheQueriesOwnExpression()
    {
        var query = Employees();
        Expression<Func<IQueryable<Employee>>> tested = () => query;

        var result = Run(new QueryVariableReplacementPreprocessor(), tested.Body);

        Assert.Same(query.Expression, result);
    }

    [Fact]
    public void QueryVariable_FieldOfAConstantHolder_IsReplacedByTheQueriesOwnExpression()
    {
        var holder = new QueryHolder { QueryField = Employees() };
        var tested = Expression.Field(Expression.Constant(holder), nameof(QueryHolder.QueryField));

        var result = Run(new QueryVariableReplacementPreprocessor(), tested);

        Assert.Same(holder.QueryField!.Expression, result);
    }

    [Fact]
    public void QueryVariable_PropertyOfAConstantHolder_IsReplacedByTheQueriesOwnExpression()
    {
        var holder = new QueryHolder { QueryProperty = Employees() };
        var tested = Expression.Property(Expression.Constant(holder), nameof(QueryHolder.QueryProperty));

        var result = Run(new QueryVariableReplacementPreprocessor(), tested);

        Assert.Same(holder.QueryProperty!.Expression, result);
    }

    [Fact]
    public void QueryVariable_QueryHeldByAMemberOfACapturedObject_IsReplacedByTheQueriesOwnExpression()
    {
        var holder = new QueryHolder { QueryProperty = Employees() };
        Expression<Func<IQueryable<Employee>>> tested = () => holder.QueryProperty!;

        var result = Run(new QueryVariableReplacementPreprocessor(), tested.Body);

        Assert.Same(holder.QueryProperty!.Expression, result);
    }

    [Fact]
    public void QueryVariable_AQueryReadThroughANullObject_ThrowsAndNamesTheNullMember()
    {
        QueryHolder? holder = null;
        Expression<Func<IQueryable<Employee>>> tested = () => holder!.QueryProperty!;

        var exception = Assert.Throws<InvalidOperationException>(() => Run(new QueryVariableReplacementPreprocessor(), tested.Body));

        Assert.Equal("Member holder is null, so the query it should hold cannot be read.", exception.Message);
    }

    [Fact]
    public void QueryVariable_AQueryReadFromALambdaParameter_IsLeftAlone()
    {
        Expression<Func<QueryHolder, IQueryable<Employee>>> tested = h => h.QueryProperty!;

        Assert.Same(tested.Body, Run(new QueryVariableReplacementPreprocessor(), tested.Body));
    }

    [Fact]
    public void QueryVariable_UninitializedField_ThrowsAndNamesTheField()
    {
        var tested = Expression.Field(Expression.Constant(new QueryHolder()), nameof(QueryHolder.QueryField));

        var exception = Assert.Throws<InvalidOperationException>(() => Run(new QueryVariableReplacementPreprocessor(), tested));

        Assert.Contains("Field QueryField is not initialized", exception.Message);
    }

    [Fact]
    public void QueryVariable_UninitializedProperty_ThrowsAndNamesTheProperty()
    {
        var tested = Expression.Property(Expression.Constant(new QueryHolder()), nameof(QueryHolder.QueryProperty));

        var exception = Assert.Throws<InvalidOperationException>(() => Run(new QueryVariableReplacementPreprocessor(), tested));

        Assert.Contains("Property QueryProperty is not initialized", exception.Message);
    }

    [Fact]
    public void QueryVariable_MemberThatIsNotAQuery_IsLeftAlone()
    {
        var tested = Expression.Field(Expression.Constant(new QueryHolder()), nameof(QueryHolder.Count));

        Assert.Same(tested, Run(new QueryVariableReplacementPreprocessor(), tested));
    }

    [Fact]
    public void QueryVariable_QueryRootNode_IsLeftAlone()
    {
        var root = new QueryRootExpression(typeof(Employee));

        Assert.Same(root, Run(new QueryVariableReplacementPreprocessor(), root));
    }

    [Fact]
    public void QueryVariable_ConstantQueryWhoseExpressionIsNotItself_IsLeftAlone()
    {
        var tested = Expression.Constant(Employees());

        Assert.Same(tested, Run(new QueryVariableReplacementPreprocessor(), tested));
    }

    [Fact]
    public void QueryVariable_InMemoryQuery_BecomesADataSetCallOnItsProvider()
    {
        var inMemory = new[] { new Employee() }.AsQueryable();
        var tested = inMemory.Where(e => e.Age > 1).Expression;

        var result = Assert.IsAssignableFrom<MethodCallExpression>(Run(new QueryVariableReplacementPreprocessor(), tested));

        var dataSet = Assert.IsAssignableFrom<MethodCallExpression>(result.Arguments[0]);
        Assert.Equal(typeof(QueryExtensions), dataSet.Method.DeclaringType);
        Assert.Equal(nameof(QueryExtensions.DataSet), dataSet.Method.Name);
        Assert.Equal(typeof(Employee), dataSet.Method.GetGenericArguments()[0]);
        Assert.Same(inMemory.Provider, Assert.IsType<ConstantExpression>(Assert.Single(dataSet.Arguments)).Value);
    }

    [Fact]
    public void QueryVariable_ThenQueryRootNormalization_EndsAtAQueryRootNode()
    {
        // the pair the preprocessor loop runs: variable -> DataSet call -> query root
        var inMemory = new[] { new Employee() }.AsQueryable();

        var variable = Run(new QueryVariableReplacementPreprocessor(), inMemory.Expression);
        var normalized = Run(new QueryRootNormalizationPreprocessor(), variable);

        Assert.Equal(typeof(Employee), Assert.IsType<QueryRootExpression>(normalized).EntityType);
    }

    [Fact]
    public void QueryVariable_NullNode_ComesBackNull()
        => Assert.Null(new QueryVariableReplacementPreprocessor().Visit((Expression)null!));

    [Fact]
    public void QueryVariable_IsQueryTypeOverride_DecidesWhatIsAQuery()
    {
        var query = Employees();
        Expression<Func<IQueryable<Employee>>> tested = () => query;

        Assert.Same(tested.Body, Run(new NoQueryTypesPreprocessor(), tested.Body));
    }

    [Fact]
    public void QueryVariable_RunTwice_FindsNothingLeftToRewrite()
    {
        var inMemory = new[] { new Employee() }.AsQueryable();
        var once = Run(new QueryVariableReplacementPreprocessor(), inMemory.Expression);

        Assert.Same(once, Run(new QueryVariableReplacementPreprocessor(), once));
    }

    // ---- SpanContainsRewriterPreprocessor ----

    [Fact]
    public void SpanContains_ArrayContainsWrittenAsASpanCall_BecomesEnumerableContains()
    {
        int[] ids = [1, 2, 3];
        Expression<Func<Employee, bool>> tested = e => ids.Contains(e.Id);
        var original = (MethodCallExpression)tested.Body;
        // on .NET 10 the compiler binds an array Contains to MemoryExtensions
        Assert.Equal("System.MemoryExtensions", original.Method.DeclaringType!.FullName);

        var result = Assert.IsAssignableFrom<MethodCallExpression>(Run(new SpanContainsRewriterPreprocessor(), tested.Body));

        Assert.Equal(typeof(Enumerable), result.Method.DeclaringType);
        Assert.Equal(nameof(Enumerable.Contains), result.Method.Name);
        Assert.Equal(typeof(int), result.Method.GetGenericArguments()[0]);
        Assert.Equal(typeof(int[]), result.Arguments[0].Type);
        // the value is the caller's own node
        Assert.Same(original.Arguments[1], result.Arguments[1]);
    }

    [Fact]
    public void SpanContains_TheArrayIsTheCallersOwnVariableNode()
    {
        int[] ids = [1, 2, 3];
        Expression<Func<Employee, bool>> tested = e => ids.Contains(e.Id);
        var original = (MethodCallExpression)tested.Body;
        var spanArgument = original.Arguments[0];
        var arrayNode = spanArgument is UnaryExpression unary ? unary.Operand : ((MethodCallExpression)spanArgument).Arguments[0];

        var result = (MethodCallExpression)Run(new SpanContainsRewriterPreprocessor(), tested.Body);

        Assert.Same(arrayNode, result.Arguments[0]);
    }

    [Fact]
    public void SpanContains_OrdinaryEnumerableContains_IsLeftAlone()
    {
        IEnumerable<int> ids = [1, 2, 3];
        Expression<Func<Employee, bool>> tested = e => ids.Contains(e.Id);

        Assert.Same(tested.Body, Run(new SpanContainsRewriterPreprocessor(), tested.Body));
    }

    [Fact]
    public void SpanContains_StringContains_IsLeftAlone()
    {
        Expression<Func<Employee, bool>> tested = e => e.Name.Contains("a");

        Assert.Same(tested.Body, Run(new SpanContainsRewriterPreprocessor(), tested.Body));
    }

    [Fact]
    public void SpanContains_SpanOverSomethingThatIsNotAnArray_IsLeftAlone()
    {
        // MemoryExtensions.Contains over a span made from a string: the span's source is not an array
        var name = Expression.Property(Expression.Parameter(typeof(Employee), "e"), nameof(Employee.Name));
        var toSpan = typeof(string).GetMethod("op_Implicit", [typeof(string)])!;
        var contains = typeof(MemoryExtensions).GetMethods()
            .Single(m => m.Name == nameof(MemoryExtensions.Contains) && m.GetParameters().Length == 2
                && m.GetParameters()[0].ParameterType.Name.StartsWith("ReadOnlySpan"))
            .MakeGenericMethod(typeof(char));
        var tested = Expression.Call(contains, Expression.Call(toSpan, name), Expression.Constant('a'));

        Assert.Same(tested, Run(new SpanContainsRewriterPreprocessor(), tested));
    }

    [Fact]
    public void SpanContains_RunTwice_FindsNothingLeftToRewrite()
    {
        int[] ids = [1, 2, 3];
        Expression<Func<Employee, bool>> tested = e => ids.Contains(e.Id);
        var once = Run(new SpanContainsRewriterPreprocessor(), tested.Body);

        Assert.Same(once, Run(new SpanContainsRewriterPreprocessor(), once));
    }

    // ---- SpecificationCallRewriterPreprocessor ----

    [Fact]
    public void Specification_VariableSpecification_IsReplacedByItsPredicateOverTheCallersRow()
    {
        var specification = new AdultSpec();
        Expression<Func<Employee, bool>> tested = e => specification.IsSatisfiedBy(e);
        var row = tested.Parameters[0];

        var result = Assert.IsAssignableFrom<BinaryExpression>(Run(SpecificationPreprocessor(), tested.Body));

        Assert.Equal(ExpressionType.GreaterThanOrEqual, result.NodeType);
        var age = Assert.IsAssignableFrom<MemberExpression>(result.Left);
        Assert.Equal(nameof(Employee.Age), age.Member.Name);
        // the specification's own row parameter is gone: the member reads the caller's row
        Assert.Same(row, age.Expression);
    }

    [Fact]
    public void Specification_CalledOnANavigationOfTheRow_ReadsThroughThatExpression()
    {
        var specification = new DepartmentIsBigSpec();
        Expression<Func<Employee, bool>> tested = e => specification.IsSatisfiedBy(e.Department);
        var call = (MethodCallExpression)tested.Body;

        var result = Assert.IsAssignableFrom<BinaryExpression>(Run(SpecificationPreprocessor(), tested.Body));

        var id = Assert.IsAssignableFrom<MemberExpression>(result.Left);
        Assert.Same(call.Arguments[0], id.Expression);
    }

    [Fact]
    public void Specification_ConstructorArgumentNamedLikeAProperty_IsKeptAsTheCallersOwnNode()
    {
        Expression<Func<Employee, bool>> tested = e => new AgeAtLeastSpec(e.MinAge).IsSatisfiedBy(e);
        var call = (MethodCallExpression)tested.Body;
        var constructorArgument = ((NewExpression)call.Object!).Arguments[0];

        var result = Assert.IsAssignableFrom<BinaryExpression>(Run(SpecificationPreprocessor(), tested.Body));

        // ctor parameter "minimum" matches the public property "Minimum" (case-insensitive): the argument node replaces
        // the property read, so a variable argument keeps its identity
        Assert.Same(constructorArgument, result.Right);
    }

    [Fact]
    public void Specification_ConstructorArgumentWithoutAMatchingProperty_IsReadAtRewriteTimeAndFrozen()
    {
        // Pins the current behaviour, which breaks the "never read a variable's value" contract on
        // IExpressionPreprocessor: the argument value is evaluated and baked into a new specification instance.
        var limit = 30;
        Expression<Func<Employee, bool>> tested = e => new AgeCapSpec(limit).IsSatisfiedBy(e);

        var result = Assert.IsAssignableFrom<BinaryExpression>(Run(SpecificationPreprocessor(), tested.Body));

        var frozen = Assert.IsAssignableFrom<MemberExpression>(result.Right);
        var holder = Assert.IsType<ConstantExpression>(frozen.Expression);
        Assert.IsType<AgeCapSpec>(holder.Value);
        limit = 99;
        Assert.Equal(30, Expression.Lambda<Func<int>>(frozen).Compile()());
    }

    [Fact]
    public void Specification_ConstructorArgumentThatCannotBeEvaluated_ThrowsAndNamesSpecAndArgument()
    {
        Expression<Func<Employee, bool>> tested = e => new AgeCapSpec(e.Age).IsSatisfiedBy(e);

        var exception = Assert.Throws<InvalidOperationException>(() => Run(SpecificationPreprocessor(), tested.Body));

        Assert.Contains("unable to get the value of one argument", exception.Message);
        Assert.Contains(nameof(AgeCapSpec), exception.Message);
        Assert.Contains("limit", exception.Message);
        Assert.NotNull(exception.InnerException);
    }

    [Fact]
    public void Specification_ConstructorThatRejectsTheNullItIsGivenForAMatchedArgument_ThrowsWithTheInnerError()
    {
        // arguments matched to properties are passed to the constructor as null, so a constructor that checks them fails
        Expression<Func<Employee, bool>> tested = e => new StrictSpec(e.Name).IsSatisfiedBy(e);

        var exception = Assert.Throws<InvalidOperationException>(() => Run(SpecificationPreprocessor(), tested.Body));

        Assert.Contains("Specification was mentioned as 'NewExpression'", exception.Message);
        Assert.NotNull(exception.InnerException);
    }

    [Fact]
    public void Specification_ParameterlessConstructor_IsEvaluatedAsAnInstance()
    {
        Expression<Func<Employee, bool>> tested = e => new AdultSpec().IsSatisfiedBy(e);

        var result = Assert.IsAssignableFrom<BinaryExpression>(Run(SpecificationPreprocessor(), tested.Body));

        Assert.Equal(ExpressionType.GreaterThanOrEqual, result.NodeType);
    }

    [Fact]
    public void Specification_SpecificationThatCannotBeEvaluated_ThrowsWithGuidance()
    {
        Expression<Func<Employee, bool>> tested = e => SpecFactory.Make(e.Age).IsSatisfiedBy(e);

        var exception = Assert.Throws<InvalidOperationException>(() => Run(SpecificationPreprocessor(), tested.Body));

        Assert.Contains("trying to get the specification instance", exception.Message);
        Assert.Contains(nameof(AdultSpec), exception.Message);
        Assert.NotNull(exception.InnerException);
    }

    [Fact]
    public void Specification_ToExpressionReturningNull_ThrowsAndNamesTheSpecification()
    {
        var specification = new NullExpressionSpec();
        Expression<Func<Employee, bool>> tested = e => specification.IsSatisfiedBy(e);

        var exception = Assert.Throws<InvalidOperationException>(() => Run(SpecificationPreprocessor(), tested.Body));

        Assert.Contains(nameof(NullExpressionSpec), exception.Message);
        Assert.Contains("ToExpression", exception.Message);
        Assert.Contains("returning null", exception.Message);
    }

    [Fact]
    public void Specification_NullSpecificationVariable_ThrowsAClearError()
    {
        AdultSpec? specification = null;
        Expression<Func<Employee, bool>> tested = e => specification!.IsSatisfiedBy(e);

        var exception = Assert.Throws<InvalidOperationException>(() => Run(SpecificationPreprocessor(), tested.Body));

        Assert.Equal($"The specification instance of type '{typeof(AdultSpec)}' is null. Assign a specification object before using it in a query.", exception.Message);
    }

    [Fact]
    public void Specification_SpecificationInsideASpecification_NeedsASecondRun()
    {
        var specification = new NestedSpec();
        Expression<Func<Employee, bool>> tested = e => specification.IsSatisfiedBy(e);

        var once = Run(SpecificationPreprocessor(), tested.Body);
        var twice = Run(SpecificationPreprocessor(), once);

        // the replaced body is not visited again, so the inner call survives one run and goes in the next
        Assert.Single(Find<MethodCallExpression>(once), call => call.Method.Name == nameof(IExpressionSpecification.IsSatisfiedBy));
        Assert.DoesNotContain(Find<MethodCallExpression>(twice), call => call.Method.Name == nameof(IExpressionSpecification.IsSatisfiedBy));
        Assert.Same(twice, Run(SpecificationPreprocessor(), twice));
    }

    [Fact]
    public void Specification_OtherMethodCalls_AreLeftAlone()
    {
        Expression<Func<Employee, bool>> tested = e => e.Name.StartsWith("a");

        Assert.Same(tested.Body, Run(SpecificationPreprocessor(), tested.Body));
    }

    [Fact]
    public void Specification_InsideAWhere_IsRewrittenInsideTheLambda()
    {
        var specification = new AdultSpec();
        var tested = Employees().Where(e => specification.IsSatisfiedBy(e));

        var result = Run(SpecificationPreprocessor(), tested.Expression);

        Assert.DoesNotContain(Find<MethodCallExpression>(result), call => call.Method.Name == nameof(IExpressionSpecification.IsSatisfiedBy));
    }

    // ---- WhereBuilderRewriterPreprocessor ----

    [Fact]
    public void WhereBuilder_Equal_BecomesAnOptionalEqualityOverTheCallersNodes()
    {
        string? name = "Ann";
        Expression<Func<Employee, bool>> tested = e => WhereBuilder.Equal(e.Name, name);
        var call = (MethodCallExpression)tested.Body;

        var result = Assert.IsType<OptionalPredicateExpression>(Run(new WhereBuilderRewriterPreprocessor(), tested.Body));

        Assert.Equal(OptionalGuardKind.NullOnly, result.GuardKind);
        // the value node is both the guard and the compared operand: one node, so one rebindable variable
        Assert.Same(call.Arguments[1], result.Guard);
        var equality = Assert.IsAssignableFrom<BinaryExpression>(result.Predicate);
        Assert.Equal(ExpressionType.Equal, equality.NodeType);
        Assert.Same(call.Arguments[0], equality.Left);
        Assert.Same(call.Arguments[1], equality.Right);
    }

    [Theory]
    [InlineData(nameof(WhereBuilder.Contains), nameof(string.Contains))]
    [InlineData(nameof(WhereBuilder.StartsWith), nameof(string.StartsWith))]
    [InlineData(nameof(WhereBuilder.EndsWith), nameof(string.EndsWith))]
    public void WhereBuilder_TextMatch_BecomesAnOptionalStringMethodCall(string builderMethod, string stringMethod)
    {
        var (column, value) = ColumnAndValue();
        var call = Expression.Call(typeof(WhereBuilder).GetMethod(builderMethod)!, column, value);

        var result = Assert.IsType<OptionalPredicateExpression>(Run(new WhereBuilderRewriterPreprocessor(), call));

        Assert.Equal(OptionalGuardKind.NullOnly, result.GuardKind);
        Assert.Same(value, result.Guard);
        var text = Assert.IsAssignableFrom<MethodCallExpression>(result.Predicate);
        Assert.Equal(typeof(string), text.Method.DeclaringType);
        Assert.Equal(stringMethod, text.Method.Name);
        Assert.Same(column, text.Object);
        Assert.Same(value, Assert.Single(text.Arguments));
    }

    [Fact]
    public void WhereBuilder_LikePattern_BecomesAnOptionalLikePatternNode()
    {
        var (column, value) = ColumnAndValue();
        var call = Expression.Call(typeof(WhereBuilder).GetMethod(nameof(WhereBuilder.LikePattern))!, column, value);

        var result = Assert.IsType<OptionalPredicateExpression>(Run(new WhereBuilderRewriterPreprocessor(), call));

        Assert.Equal(OptionalGuardKind.NullOnly, result.GuardKind);
        var like = Assert.IsType<LikePatternExpression>(result.Predicate);
        Assert.Same(column, like.Expression);
        Assert.Same(value, like.Pattern);
        Assert.Same(value, result.Guard);
    }

    [Theory]
    [InlineData(nameof(WhereBuilder.ContainsAny), LikeMatchMode.Contains)]
    [InlineData(nameof(WhereBuilder.StartsWithAny), LikeMatchMode.StartsWith)]
    [InlineData(nameof(WhereBuilder.EndsWithAny), LikeMatchMode.EndsWith)]
    [InlineData(nameof(WhereBuilder.LikePatternAny), LikeMatchMode.Pattern)]
    public void WhereBuilder_MultiValueTextMatch_BecomesAnOptionalLikeAnyThatIsDroppedWhenEmpty(string builderMethod, LikeMatchMode mode)
    {
        IEnumerable<string>? terms = new[] { "a", "b" };
        Expression<Func<IEnumerable<string>>> termsNode = () => terms;
        var column = Expression.Property(Expression.Parameter(typeof(Employee), "e"), nameof(Employee.Name));
        var call = Expression.Call(typeof(WhereBuilder).GetMethod(builderMethod)!, column, termsNode.Body);

        var result = Assert.IsType<OptionalPredicateExpression>(Run(new WhereBuilderRewriterPreprocessor(), call));

        Assert.Equal(OptionalGuardKind.NullOrEmptyCollection, result.GuardKind);
        Assert.Same(termsNode.Body, result.Guard);
        var like = Assert.IsType<LikeAnyExpression>(result.Predicate);
        Assert.Equal(mode, like.MatchMode);
        Assert.Same(column, like.Expression);
        Assert.Same(termsNode.Body, like.Values);
    }

    [Fact]
    public void WhereBuilder_In_BecomesAnOptionalInValuesDroppedWhenNullOrEmpty()
    {
        IEnumerable<int> ids = new[] { 1, 2 };
        Expression<Func<Employee, bool>> tested = e => WhereBuilder.In(e.Id, ids);
        var call = (MethodCallExpression)tested.Body;

        var result = Assert.IsType<OptionalPredicateExpression>(Run(new WhereBuilderRewriterPreprocessor(), tested.Body));

        Assert.Equal(OptionalGuardKind.NullOrEmptyCollection, result.GuardKind);
        Assert.Same(call.Arguments[1], result.Guard);
        var inValues = Assert.IsType<InValuesExpression>(result.Predicate);
        Assert.Same(call.Arguments[0], inValues.Expression);
        Assert.Same(call.Arguments[1], inValues.Values);
    }

    [Fact]
    public void WhereBuilder_NotIn_WrapsTheInValuesNodeInANot()
    {
        IEnumerable<int> ids = new[] { 1, 2 };
        Expression<Func<Employee, bool>> tested = e => WhereBuilder.NotIn(e.Id, ids);

        var result = Assert.IsType<OptionalPredicateExpression>(Run(new WhereBuilderRewriterPreprocessor(), tested.Body));

        Assert.Equal(OptionalGuardKind.NullOrEmptyCollection, result.GuardKind);
        var not = Assert.IsAssignableFrom<UnaryExpression>(result.Predicate);
        Assert.Equal(ExpressionType.Not, not.NodeType);
        Assert.IsType<InValuesExpression>(not.Operand);
    }

    [Fact]
    public void WhereBuilder_DateRange_BecomesTwoIndependentOptionalBoundsJoinedWithAnd()
    {
        DateTime? from = new DateTime(2026, 1, 1);
        DateTime? to = new DateTime(2026, 1, 31);
        Expression<Func<Employee, bool>> tested = e => WhereBuilder.DateRange(e.CreatedOn, from, to);
        var call = (MethodCallExpression)tested.Body;

        var result = Assert.IsAssignableFrom<BinaryExpression>(Run(new WhereBuilderRewriterPreprocessor(), tested.Body));

        Assert.Equal(ExpressionType.AndAlso, result.NodeType);
        var lower = Assert.IsType<OptionalPredicateExpression>(result.Left);
        var upper = Assert.IsType<OptionalPredicateExpression>(result.Right);
        Assert.Equal(OptionalGuardKind.NullOnly, lower.GuardKind);
        Assert.Equal(OptionalGuardKind.NullOnly, upper.GuardKind);
        Assert.Same(call.Arguments[1], lower.Guard);
        Assert.Same(call.Arguments[2], upper.Guard);

        var lowerBound = Assert.IsAssignableFrom<BinaryExpression>(lower.Predicate);
        Assert.Equal(ExpressionType.GreaterThanOrEqual, lowerBound.NodeType);
        Assert.Same(call.Arguments[0], lowerBound.Left);
        Assert.Same(call.Arguments[1], lowerBound.Right);

        // the upper bound is half open against the next midnight, and the raw variable node goes inside it unchanged
        var upperBound = Assert.IsAssignableFrom<BinaryExpression>(upper.Predicate);
        Assert.Equal(ExpressionType.LessThan, upperBound.NodeType);
        Assert.Same(call.Arguments[0], upperBound.Left);
        var next = Assert.IsType<NextDayBoundaryExpression>(upperBound.Right);
        Assert.Same(call.Arguments[2], next.Value);
    }

    [Fact]
    public void WhereBuilder_DelimitedWithoutADelimiter_SplitsOnComma()
    {
        var csv = "a,b";
        Expression<Func<IEnumerable<string>>> tested = () => WhereBuilder.Delimited(csv);
        var call = (MethodCallExpression)tested.Body;

        var result = Assert.IsType<DelimitedValuesExpression>(Run(new WhereBuilderRewriterPreprocessor(), tested.Body));

        Assert.Equal(",", result.Delimiter);
        Assert.Same(call.Arguments[0], result.Values);
    }

    [Fact]
    public void WhereBuilder_DelimitedWithALiteralDelimiter_UsesIt()
    {
        var csv = "a;b";
        Expression<Func<IEnumerable<string>>> tested = () => WhereBuilder.Delimited(csv, ";");

        var result = Assert.IsType<DelimitedValuesExpression>(Run(new WhereBuilderRewriterPreprocessor(), tested.Body));

        Assert.Equal(";", result.Delimiter);
    }

    [Fact]
    public void WhereBuilder_DelimitedWithADelimiterReadFromAVariable_ThrowsAndExplainsWhy()
    {
        var csv = "a;b";
        var separator = ";";
        Expression<Func<IEnumerable<string>>> tested = () => WhereBuilder.Delimited(csv, separator);

        var exception = Assert.Throws<InvalidOperationException>(() => Run(new WhereBuilderRewriterPreprocessor(), tested.Body));

        Assert.Contains("must be written as a literal string", exception.Message);
        Assert.Contains(nameof(WhereBuilder.Delimited), exception.Message);
        Assert.Contains("baked into the compiled query", exception.Message);
    }

    [Fact]
    public void WhereBuilder_DelimitedWithAnEmptyDelimiter_ThrowsAndExplainsWhy()
    {
        var csv = "a;b";
        Expression<Func<IEnumerable<string>>> tested = () => WhereBuilder.Delimited(csv, "");

        var exception = Assert.Throws<InvalidOperationException>(() => Run(new WhereBuilderRewriterPreprocessor(), tested.Body));

        Assert.Contains("must not be empty", exception.Message);
    }

    [Fact]
    public void WhereBuilder_DelimitedInsideIn_ArrivesAlreadyRewrittenAsTheValues()
    {
        var csv = "a,b";
        Expression<Func<Employee, bool>> tested = e => WhereBuilder.In(e.Name, WhereBuilder.Delimited(csv));
        var delimitedCall = (MethodCallExpression)((MethodCallExpression)tested.Body).Arguments[1];

        var result = Assert.IsType<OptionalPredicateExpression>(Run(new WhereBuilderRewriterPreprocessor(), tested.Body));

        var delimited = Assert.IsType<DelimitedValuesExpression>(result.Guard);
        Assert.Same(delimited, Assert.IsType<InValuesExpression>(result.Predicate).Values);
        Assert.Same(delimitedCall.Arguments[0], delimited.Values);
    }

    [Fact]
    public void WhereBuilder_ValueSuppliedOrNot_GivesTheSameShape()
    {
        // value-blind: the guard is tested at render time, so null and non-null rewrite to the same tree
        static Expression Build(string? name)
        {
            Expression<Func<Employee, bool>> tested = e => WhereBuilder.Equal(e.Name, name);
            return Run(new WhereBuilderRewriterPreprocessor(), tested.Body);
        }

        Assert.Equal(Build(null).ToString(), Build("Ann").ToString());
    }

    [Fact]
    public void WhereBuilder_OtherMethodCalls_AreLeftAlone()
    {
        Expression<Func<Employee, bool>> tested = e => e.Name.Contains("a");

        Assert.Same(tested.Body, Run(new WhereBuilderRewriterPreprocessor(), tested.Body));
    }

    [Fact]
    public void WhereBuilder_InsideAWhere_IsRewrittenInsideTheLambda()
    {
        string? name = "Ann";
        var tested = Employees().Where(e => WhereBuilder.Equal(e.Name, name));

        var result = Run(new WhereBuilderRewriterPreprocessor(), tested.Expression);

        Assert.Single(Find<OptionalPredicateExpression>(result));
        Assert.DoesNotContain(Find<MethodCallExpression>(result), call => call.Method.DeclaringType == typeof(WhereBuilder));
    }

    [Fact]
    public void WhereBuilder_RunTwice_FindsNothingLeftToRewrite()
    {
        string? name = "Ann";
        Expression<Func<Employee, bool>> tested = e => WhereBuilder.Equal(e.Name, name);
        var once = Run(new WhereBuilderRewriterPreprocessor(), tested.Body);

        Assert.Same(once, Run(new WhereBuilderRewriterPreprocessor(), once));
    }

    // ---- CalculatedPropertyPreprocessorBase ----

    [Fact]
    public void CalculatedProperty_MatchedMember_IsReplacedByTheBodyOverTheOwnersExpression()
    {
        Expression<Func<Employee, string>> label = e => e.Name + "!";
        var preprocessor = new CalculatedProperties((nameof(Employee.Label), label));
        var row = Expression.Parameter(typeof(Employee), "row");
        var tested = Expression.Property(row, nameof(Employee.Label));

        var result = Assert.IsAssignableFrom<BinaryExpression>(Run(preprocessor, tested));

        var name = Assert.IsAssignableFrom<MemberExpression>(result.Left);
        Assert.Equal(nameof(Employee.Name), name.Member.Name);
        Assert.Same(row, name.Expression);
    }

    [Fact]
    public void CalculatedProperty_MemberOfANavigation_ReadsThroughTheNavigationNode()
    {
        Expression<Func<Department, int>> total = d => d.Id * 2;
        var preprocessor = new CalculatedProperties((nameof(Department.Total), total));
        var row = Expression.Parameter(typeof(Employee), "row");
        var department = Expression.Property(row, nameof(Employee.Department));
        var tested = Expression.Property(department, nameof(Department.Total));

        var result = Assert.IsAssignableFrom<BinaryExpression>(Run(preprocessor, tested));

        Assert.Same(department, ((MemberExpression)result.Left).Expression);
    }

    [Fact]
    public void CalculatedProperty_MemberThatIsNotCalculated_IsLeftAlone()
    {
        var preprocessor = new CalculatedProperties();
        Expression<Func<Employee, int>> tested = e => e.Age;

        Assert.Same(tested.Body, Run(preprocessor, tested.Body));
    }

    [Fact]
    public void CalculatedProperty_ExpressionWithoutParameters_ThrowsAndNamesTheMember()
    {
        Expression<Func<string>> noParameters = () => "x";
        var preprocessor = new CalculatedProperties((nameof(Employee.Label), noParameters));
        var tested = Expression.Property(Expression.Parameter(typeof(Employee), "row"), nameof(Employee.Label));

        var exception = Assert.Throws<InvalidOperationException>(() => Run(preprocessor, tested));

        Assert.Contains("does not have any parameters", exception.Message);
        Assert.Contains(nameof(Employee.Label), exception.Message);
    }

    [Fact]
    public void CalculatedProperty_ReplacementThatFails_ThrowsWrappedAndNamesTheMember()
    {
        // a static member has no owner expression to put in place of the lambda parameter
        Expression<Func<Employee, string>> label = e => e.Name + "!";
        var preprocessor = new CalculatedProperties((nameof(Employee.StaticThing), label));
        var tested = Expression.Property(null, typeof(Employee), nameof(Employee.StaticThing));

        var exception = Assert.Throws<InvalidOperationException>(() => Run(preprocessor, tested));

        Assert.Contains("An error occurred while extracting the expression for the calculated property", exception.Message);
        Assert.Contains(nameof(Employee.StaticThing), exception.Message);
        Assert.NotNull(exception.InnerException);
    }

    [Fact]
    public void CalculatedProperty_CalculatedPropertyInsideACalculatedProperty_NeedsASecondRun()
    {
        Expression<Func<Employee, string>> label = e => e.Name + "!";
        Expression<Func<Employee, string>> label2 = e => e.Label + "?";
        var preprocessor = new CalculatedProperties((nameof(Employee.Label), label), (nameof(Employee.Label2), label2));
        var tested = Expression.Property(Expression.Parameter(typeof(Employee), "row"), nameof(Employee.Label2));

        var once = Run(preprocessor, tested);
        var twice = Run(preprocessor, once);

        Assert.Contains(Find<MemberExpression>(once), member => member.Member.Name == nameof(Employee.Label));
        Assert.DoesNotContain(Find<MemberExpression>(twice), member => member.Member.Name == nameof(Employee.Label));
        Assert.Same(twice, Run(preprocessor, twice));
    }

    // ---- what every preprocessor leaves alone, and Initialize ----

    public static IEnumerable<object[]> AllPreprocessors()
    {
        yield return Entry("AllToAny", () => new AllToAnyRewriterPreprocessor());
        yield return Entry("GroupLambda", () => new GroupLambdaRewriterPreprocessor());
        yield return Entry("NullSafeNegation", () => new NullSafeNegationPreprocessor());
        yield return Entry("ConvertReplacement", () => new ConvertExpressionReplacementPreprocessor());
        yield return Entry("InValues", () => InValuesPreprocessor());
        yield return Entry("NavigationNull", () => NullEquality(DepartmentModel()));
        yield return Entry("Contextual", () => ContextualPreprocessor());
        yield return Entry("GenericType", () => GenericTypePreprocessor());
        yield return Entry("QueryRoot", () => new QueryRootNormalizationPreprocessor());
        yield return Entry("QueryVariable", () => new QueryVariableReplacementPreprocessor());
        yield return Entry("SpanContains", () => new SpanContainsRewriterPreprocessor());
        yield return Entry("Specification", () => SpecificationPreprocessor());
        yield return Entry("WhereBuilder", () => new WhereBuilderRewriterPreprocessor());
        yield return Entry("CalculatedProperty", () => new CalculatedProperties());

        static object[] Entry(string name, Func<IExpressionPreprocessor> factory) => [name, factory];
    }

    [Theory]
    [MemberData(nameof(AllPreprocessors))]
    public void Preprocess_AnExpressionNoneOfThemIsInterestedIn_ReturnsTheSameInstance(string name, Func<IExpressionPreprocessor> factory)
    {
        Expression<Func<Employee, bool>> tested = e => e.Age > 3 && e.Name == "x";
        var preprocessor = factory();

        // Initialize is a no-op everywhere, and calling it again between runs changes nothing
        preprocessor.Initialize();
        var first = preprocessor.Preprocess(tested.Body);
        preprocessor.Initialize();
        var second = preprocessor.Preprocess(tested.Body);

        Assert.True(ReferenceEquals(tested.Body, first), name);
        Assert.True(ReferenceEquals(tested.Body, second), name);
    }

    // ---- the nodes the preprocessors produce: constructor guards and visitor behaviour ----

    [Fact]
    public void InValuesNode_Constructor_RequiresTheTestedExpression()
        => Assert.Equal("expression", Assert.Throws<ArgumentNullException>(
            () => new InValuesExpression(null!, Expression.Constant(1))).ParamName);

    [Fact]
    public void InValuesNode_Visited_KeepsItselfWhenNothingChangesAndRebuildsWhenAChildDoes()
    {
        var tested = Expression.Constant(1);
        var values = Expression.Constant(new[] { 1, 2 });
        var node = new InValuesExpression(tested, values);

        Assert.Same(node, new IdentityVisitor().Visit(node));
        var changed = Assert.IsType<InValuesExpression>(new ConstantNumberReplacer().Visit(node));
        Assert.NotSame(node, changed);
        Assert.Equal(99, ((ConstantExpression)changed.Expression).Value);
        Assert.Same(values, changed.Values);
        Assert.Equal(typeof(bool), node.Type);
        Assert.Equal(ExpressionType.Extension, node.NodeType);
    }

    [Fact]
    public void OptionalPredicateNode_Constructor_RequiresGuardAndPredicate_AndDefaultsToNullOnly()
    {
        Assert.Equal("guard", Assert.Throws<ArgumentNullException>(
            () => new OptionalPredicateExpression(null!, Expression.Constant(true))).ParamName);
        Assert.Equal("predicate", Assert.Throws<ArgumentNullException>(
            () => new OptionalPredicateExpression(Expression.Constant(1), null!)).ParamName);
        Assert.Equal(OptionalGuardKind.NullOnly,
            new OptionalPredicateExpression(Expression.Constant(1), Expression.Constant(true)).GuardKind);
    }

    [Fact]
    public void OptionalPredicateNode_Visited_KeepsItselfWhenNothingChangesAndKeepsTheGuardKindWhenRebuilt()
    {
        var node = new OptionalPredicateExpression(
            Expression.Constant(1), Expression.Constant(true), OptionalGuardKind.NullOrEmptyCollection);

        Assert.Same(node, new IdentityVisitor().Visit(node));
        var changed = Assert.IsType<OptionalPredicateExpression>(new ConstantNumberReplacer().Visit(node));
        Assert.NotSame(node, changed);
        Assert.Equal(99, ((ConstantExpression)changed.Guard).Value);
        Assert.Same(node.Predicate, changed.Predicate);
        Assert.Equal(OptionalGuardKind.NullOrEmptyCollection, changed.GuardKind);
        Assert.Equal(typeof(bool), node.Type);
    }

    [Fact]
    public void LikeAnyNode_Constructor_RequiresBothOperands()
    {
        Assert.Equal("expression", Assert.Throws<ArgumentNullException>(
            () => new LikeAnyExpression(null!, Expression.Constant("a"), LikeMatchMode.Contains)).ParamName);
        Assert.Equal("values", Assert.Throws<ArgumentNullException>(
            () => new LikeAnyExpression(Expression.Constant("a"), null!, LikeMatchMode.Contains)).ParamName);
    }

    [Fact]
    public void LikeAnyNode_Visited_KeepsItselfWhenNothingChangesAndKeepsTheMatchModeWhenRebuilt()
    {
        var node = new LikeAnyExpression(Expression.Constant(1), Expression.Constant("a"), LikeMatchMode.StartsWith);

        Assert.Same(node, new IdentityVisitor().Visit(node));
        var changed = Assert.IsType<LikeAnyExpression>(new ConstantNumberReplacer().Visit(node));
        Assert.NotSame(node, changed);
        Assert.Equal(99, ((ConstantExpression)changed.Expression).Value);
        Assert.Same(node.Values, changed.Values);
        Assert.Equal(LikeMatchMode.StartsWith, changed.MatchMode);
        Assert.Equal(typeof(bool), node.Type);
    }

    [Fact]
    public void LikePatternNode_Constructor_RequiresBothOperands()
    {
        Assert.Equal("expression", Assert.Throws<ArgumentNullException>(
            () => new LikePatternExpression(null!, Expression.Constant("a"))).ParamName);
        Assert.Equal("pattern", Assert.Throws<ArgumentNullException>(
            () => new LikePatternExpression(Expression.Constant("a"), null!)).ParamName);
    }

    [Fact]
    public void LikePatternNode_Visited_KeepsItselfWhenNothingChangesAndRebuildsWhenAChildDoes()
    {
        var node = new LikePatternExpression(Expression.Constant(1), Expression.Constant("a%"));

        Assert.Same(node, new IdentityVisitor().Visit(node));
        var changed = Assert.IsType<LikePatternExpression>(new ConstantNumberReplacer().Visit(node));
        Assert.NotSame(node, changed);
        Assert.Equal(99, ((ConstantExpression)changed.Expression).Value);
        Assert.Same(node.Pattern, changed.Pattern);
    }

    [Fact]
    public void DelimitedValuesNode_Constructor_RejectsMissingValuesMissingAndEmptyDelimiters()
    {
        Assert.Equal("values", Assert.Throws<ArgumentNullException>(
            () => new DelimitedValuesExpression(null!, ",")).ParamName);
        Assert.Equal("delimiter", Assert.Throws<ArgumentNullException>(
            () => new DelimitedValuesExpression(Expression.Constant("a"), null!)).ParamName);
        Assert.Equal("delimiter", Assert.Throws<ArgumentException>(
            () => new DelimitedValuesExpression(Expression.Constant("a"), "")).ParamName);
    }

    [Fact]
    public void DelimitedValuesNode_Visited_KeepsItselfWhenNothingChangesAndKeepsTheDelimiterWhenRebuilt()
    {
        var node = new DelimitedValuesExpression(Expression.Constant(1), ";");

        Assert.Same(node, new IdentityVisitor().Visit(node));
        var changed = Assert.IsType<DelimitedValuesExpression>(new ConstantNumberReplacer().Visit(node));
        Assert.NotSame(node, changed);
        Assert.Equal(99, ((ConstantExpression)changed.Values).Value);
        Assert.Equal(";", changed.Delimiter);
        Assert.Equal(typeof(IEnumerable<string>), node.Type);
    }

    [Fact]
    public void NextDayBoundaryNode_Constructor_RequiresTheValue_AndIsANullableDate()
    {
        Assert.Equal("value", Assert.Throws<ArgumentNullException>(() => new NextDayBoundaryExpression(null!)).ParamName);
        Assert.Equal(typeof(DateTime?), new NextDayBoundaryExpression(Expression.Constant(1)).Type);
    }

    [Fact]
    public void NextDayBoundaryNode_Visited_KeepsItselfWhenNothingChangesAndRebuildsWhenTheValueDoes()
    {
        var node = new NextDayBoundaryExpression(Expression.Constant(1));

        Assert.Same(node, new IdentityVisitor().Visit(node));
        var changed = Assert.IsType<NextDayBoundaryExpression>(new ConstantNumberReplacer().Visit(node));
        Assert.NotSame(node, changed);
        Assert.Equal(99, ((ConstantExpression)changed.Value).Value);
    }

    [Fact]
    public void QueryRootNode_Constructor_RequiresTheEntityType_AndIsAQueryOfIt()
    {
        Assert.Equal("entityType", Assert.Throws<ArgumentNullException>(() => new QueryRootExpression(null!)).ParamName);
        var node = new QueryRootExpression(typeof(Employee));
        Assert.Equal(typeof(IQueryable<Employee>), node.Type);
        Assert.False(node.IsFiltered);
        Assert.Same(node, new IdentityVisitor().Visit(node));
    }

    [Fact]
    public void QueryRootNode_AsFiltered_MakesOneFilteredCopyAndKeepsAFilteredOne()
    {
        var node = new QueryRootExpression(typeof(Employee));

        var filtered = node.AsFiltered();

        Assert.NotSame(node, filtered);
        Assert.True(filtered.IsFiltered);
        Assert.Equal(typeof(Employee), filtered.EntityType);
        Assert.Same(filtered, filtered.AsFiltered());
    }

    [Fact]
    public void ContextualNode_Constructor_RejectsABlankKeyAndAMissingType()
    {
        Assert.Equal("key", Assert.Throws<ArgumentException>(() => new ContextualExpression("", typeof(int))).ParamName);
        Assert.Equal("key", Assert.Throws<ArgumentException>(() => new ContextualExpression(" ", typeof(int))).ParamName);
        Assert.Equal("key", Assert.Throws<ArgumentException>(() => new ContextualExpression(null!, typeof(int))).ParamName);
        Assert.Equal("type", Assert.Throws<ArgumentNullException>(() => new ContextualExpression("k", null!)).ParamName);
    }

    [Fact]
    public void ContextualNode_SameKeyAndType_AreEqual_AndADifferentTypeIsNot()
    {
        var node = new ContextualExpression("tenant", typeof(int));

        Assert.Equal(node, new ContextualExpression("tenant", typeof(int)));
        Assert.NotEqual(node, new ContextualExpression("tenant", typeof(long)));
        Assert.NotEqual(node, new ContextualExpression("other", typeof(int)));
        Assert.Equal("context:tenant", node.Identity);
        Assert.Equal("context:tenant", node.StructuralKey);
        Assert.Equal("context(tenant)", node.ToString());
        Assert.Same(node, new IdentityVisitor().Visit(node));
    }

    // ---- through the converter ----

    [Fact]
    public void Convert_AllOverAQuery_BecomesNotExists()
    {
        var others = Employees();
        var tested = Employees().Where(e => others.All(o => o.Age > e.Age));

        var result = ConvertQuery(tested.Expression, new QueryVariableReplacementPreprocessor(), new AllToAnyRewriterPreprocessor());

        var predicate = Assert.Single(result.WhereClause.FilterConditions).Predicate;
        var not = Assert.IsType<SqlNotExpression>(predicate);
        Assert.IsType<SqlExistsExpression>(not.Operand);
    }

    [Fact]
    public void Convert_ContainsOverAVariableCollection_KeepsTheCallersVariableIdentityOnTheValues()
    {
        IEnumerable<int> ids = new[] { 1, 2, 3 };
        Expression<Func<Employee, bool>> predicate = e => ids.Contains(e.Id);
        var original = ((MethodCallExpression)predicate.Body).Arguments[0];

        var result = ConvertQuery(Employees().Where(predicate).Expression, InValuesPreprocessor());

        var inValues = Assert.IsType<SqlInValuesExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        var values = Assert.IsType<SqlParameterExpression>(inValues.Values);
        Assert.Same(ids, values.Value);
        Assert.Equal(identityProvider.GetIdentity(original), values.Identity);
    }

    [Fact]
    public void Convert_ArrayContainsOnDotNet10_WorksOnceTheSpanFormIsRewritten()
    {
        int[] ids = [1, 2, 3];
        var tested = Employees().Where(e => ids.Contains(e.Id));

        var result = ConvertQuery(tested.Expression, new SpanContainsRewriterPreprocessor(), InValuesPreprocessor());

        var inValues = Assert.IsType<SqlInValuesExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        Assert.Same(ids, Assert.IsType<SqlParameterExpression>(inValues.Values).Value);
    }

    [Fact]
    public void Convert_SpecificationInAWhere_FiltersOnThePredicateTheSpecificationDeclares()
    {
        var specification = new AdultSpec();
        var tested = Employees().Where(e => specification.IsSatisfiedBy(e));

        var result = ConvertQuery(tested.Expression, SpecificationPreprocessor());

        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(result.WhereClause.FilterConditions).Predicate);
        Assert.Equal(SqlExpressionType.GreaterThanOrEqual, predicate.NodeType);
        var column = Assert.IsType<SqlDataSourceColumnExpression>(predicate.Left);
        Assert.Equal("employee_age", column.ColumnName);
        Assert.Equal(18, Assert.IsType<SqlLiteralExpression>(predicate.Right).LiteralValue);
    }

    [Fact]
    public void Convert_QueryVariableOverAnInMemoryQuery_StartsFromTheEntitysTable()
    {
        var inMemory = new[] { new Employee() }.AsQueryable();
        var tested = inMemory.Where(e => e.Age > 1);

        var result = ConvertQuery(tested.Expression,
            new QueryVariableReplacementPreprocessor(), new QueryRootNormalizationPreprocessor());

        Assert.Equal("employees", Assert.IsType<SqlTableExpression>(result.FromSource.QuerySource).SqlTable.TableName);
    }

    // ---- helpers ----

    private const string KeyConstant = "fromConst";

    private static Expression Run(IExpressionPreprocessor preprocessor, Expression expression)
    {
        preprocessor.Initialize();
        return preprocessor.Preprocess(expression);
    }

    private SqlDerivedTableExpression ConvertQuery(Expression expression, params IExpressionPreprocessor[] preprocessors)
    {
        foreach (var preprocessor in preprocessors)
            expression = Run(preprocessor, expression);
        return Assert.IsType<SqlDerivedTableExpression>(
            LinqToSqlTestConverter.ConvertWithMappings(expression, [EmployeeMapping], identityProvider));
    }

    private static List<T> Find<T>(Expression root) where T : Expression
    {
        var finder = new NodeFinder<T>();
        finder.Visit(root);
        return finder.Found;
    }

    private static InValuesExpressionReplacementPreprocessor InValuesPreprocessor() => new(new ExpressionEvaluator());

    private static NavigationNullEqualityPreprocessor NullEquality(IModel model) => new(model, new ReflectionService());

    private static ContextualValueRewriterPreprocessor ContextualPreprocessor()
        => new(new FakeContextualMembers(member =>
            member.DeclaringType == typeof(Ambient) && member.Name == nameof(Ambient.TenantId) ? "tenant" : null));

    private static QueryMethodGenericTypeReplacementPreprocessor GenericTypePreprocessor() => new(new ReflectionService());

    private static SpecificationCallRewriterPreprocessor SpecificationPreprocessor()
        => new(new ReflectionService(), new ExpressionEvaluator());

    private static (MethodCallExpression Call, ParameterExpression Parameter) WhereOnInterface()
    {
        var parameter = Expression.Parameter(typeof(IHasName), "x");
        var predicate = Expression.Lambda<Func<IHasName, bool>>(
            Expression.Equal(Expression.Property(parameter, nameof(IHasName.Name)), Expression.Constant("a")), parameter);
        // the source is a query of Employee, typed through covariance as the query of the interface
        var call = Expression.Call(typeof(Queryable), nameof(Queryable.Where),
            [typeof(IHasName)], new QueryRootExpression(typeof(Employee)), Expression.Quote(predicate));
        return (call, parameter);
    }

    private static (Expression Column, Expression Value) ColumnAndValue()
    {
        string? text = "a";
        Expression<Func<string?>> value = () => text;
        var column = Expression.Property(Expression.Parameter(typeof(Employee), "e"), nameof(Employee.Name));
        return (column, value.Body);
    }

    private static Expression NavigationToDepartment()
        => new NavigationMemberExpression(Expression.Parameter(typeof(Employee), "e"), nameof(Employee.Department), typeof(Department));

    private static SimpleModel DepartmentModel() => new(DepartmentEntity(
        new TableColumn("dept_id", nameof(Department.Id), true),
        new TableColumn("dept_title", nameof(Department.Title))));

    private static EntityMetadata DepartmentEntity(params TableColumn[] columns)
        => new(typeof(Department), new SqlTable("departments"), columns,
            new Dictionary<string, NavigationInfo>(), new Dictionary<string, LambdaExpression>());

    private sealed class NodeFinder<T> : ExpressionVisitor where T : Expression
    {
        public List<T> Found { get; } = [];

        public override Expression? Visit(Expression? node)
        {
            if (node is T match)
                Found.Add(match);
            return base.Visit(node);
        }
    }

    private sealed class IdentityVisitor : ExpressionVisitor;

    private sealed class ConstantNumberReplacer : ExpressionVisitor
    {
        protected override Expression VisitConstant(ConstantExpression node)
            => node.Value is 1 ? Expression.Constant(99) : node;
    }

    private sealed class SimpleModel(params EntityMetadata[] entities) : IModel
    {
        public bool CanBeEntity(Type type) => entities.Any(entity => entity.ClrType == type);

        public EntityMetadata GetRequiredEntity(Type type)
            => entities.FirstOrDefault(entity => entity.ClrType == type)
               ?? throw new InvalidOperationException($"No test entity mapping for {type}.");
    }

    private sealed class FakeContextualMembers(Func<MemberInfo, string?> keys) : IContextualMemberProvider
    {
        public bool TryGetContextualKey(MemberInfo member, out string key)
        {
            key = keys(member)!;
            return key is not null;
        }
    }

    private sealed class ConfigurableInValuesPreprocessor(bool canEvaluate) : InValuesExpressionReplacementPreprocessor(new ExpressionEvaluator())
    {
        protected override bool CanEvaluate(Expression arrayExpr) => canEvaluate;
    }

    private sealed class TitleKeyNullEquality(IModel model, IReflectionService reflection) : NavigationNullEqualityPreprocessor(model, reflection)
    {
        protected override MemberInfo GetFirstPrimaryKey(Type navigationTableSourceType)
            => navigationTableSourceType.GetProperty(nameof(Department.Title))!;
    }

    private sealed class NoQueryMethodsPreprocessor(IReflectionService reflection) : QueryMethodGenericTypeReplacementPreprocessor(reflection)
    {
        protected override bool IsQueryMethod(MethodCallExpression node) => false;
    }

    private sealed class NoQueryTypesPreprocessor : QueryVariableReplacementPreprocessor
    {
        protected override bool IsQueryType(Type type) => false;
    }

    private sealed class CalculatedProperties : CalculatedPropertyPreprocessorBase
    {
        private readonly Dictionary<string, LambdaExpression> expressions;

        public CalculatedProperties(params (string Member, LambdaExpression Expression)[] expressions)
            => this.expressions = expressions.ToDictionary(x => x.Member, x => x.Expression);

        protected override bool TryGetCalculatedExpression(MemberExpression memberExpression, out LambdaExpression calculatedPropertyExpression)
        {
            calculatedPropertyExpression = null!;
            return expressions.TryGetValue(memberExpression.Member.Name, out calculatedPropertyExpression!);
        }
    }

    private static class Ambient
    {
        public static int TenantId => 0;
        public static int NotContextual => 0;
    }

    private static class NotSqlContext
    {
        public static T Get<T>(string key) => default!;
    }

    private static class OtherQueryExtensions
    {
        public static IQueryable<T> DataSet<T>(IQueryProvider provider) => throw new NotSupportedException();
    }

    private static class SpecFactory
    {
        public static AdultSpec Make(int unused) => new();
    }

    private sealed class QueryHolder
    {
        public IQueryable<Employee>? QueryField;
        public IQueryable<Employee>? QueryProperty { get; set; }
        public int Count = 0;
    }

    private sealed class AdultSpec : ExpressionSpecificationBase<Employee>
    {
        public override Expression<Func<Employee, bool>> ToExpression() => e => e.Age >= 18;
    }

    private sealed class DepartmentIsBigSpec : ExpressionSpecificationBase<Department>
    {
        public override Expression<Func<Department, bool>> ToExpression() => d => d.Id > 100;
    }

    private sealed class AgeAtLeastSpec : ExpressionSpecificationBase<Employee>
    {
        public AgeAtLeastSpec(int minimum) => Minimum = minimum;

        public int Minimum { get; }

        public override Expression<Func<Employee, bool>> ToExpression() => e => e.Age >= Minimum;
    }

    private sealed class AgeCapSpec : ExpressionSpecificationBase<Employee>
    {
        private readonly int cap;

        public AgeCapSpec(int limit) => cap = limit;

        public override Expression<Func<Employee, bool>> ToExpression() => e => e.Age <= cap;
    }

    private sealed class StrictSpec : ExpressionSpecificationBase<Employee>
    {
        public StrictSpec(string name) => Name = name ?? throw new ArgumentNullException(nameof(name));

        public string Name { get; }

        public override Expression<Func<Employee, bool>> ToExpression() => e => e.Name == Name;
    }

    private sealed class NullExpressionSpec : ExpressionSpecificationBase<Employee>
    {
        public override Expression<Func<Employee, bool>> ToExpression() => null!;
    }

    private sealed class NestedSpec : ExpressionSpecificationBase<Employee>
    {
        public override Expression<Func<Employee, bool>> ToExpression() => e => new AdultSpec().IsSatisfiedBy(e) && e.Id > 0;
    }

    private interface IHasName
    {
        string Name { get; }
    }

    private class Base
    {
        public string Name { get; set; } = "";
    }

    private sealed class Derived : Base
    {
        public int Extra { get; set; }
    }

    private sealed class Employee : IHasName
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public int Age { get; set; }
        public int MinAge { get; set; }
        public DateTime? CreatedOn { get; set; }
        public string Label { get; set; } = "";
        public string Label2 { get; set; } = "";
        public static string StaticThing { get; set; } = "";
        public Department Department { get; set; } = null!;
        public List<int> Scores { get; set; } = [];
    }

    private sealed class Department
    {
        public int Id { get; set; }
        public string Title { get; set; } = "";
        public int Total { get; set; }
    }
}
