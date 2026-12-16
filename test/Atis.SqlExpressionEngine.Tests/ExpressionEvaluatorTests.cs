using System.Linq.Expressions;
using Atis.SqlExpressionEngine.Services;

namespace Atis.SqlExpressionEngine.Tests;

public class ExpressionEvaluatorTests
{
    private readonly ExpressionEvaluator evaluator = new();

    [Fact]
    public void Evaluate_ArrayInitializer_ReturnsElementValuesInOrder()
    {
        var captured = 7;
        Expression<Func<int[]>> expression = () => new[] { captured, 3 };

        Assert.True(evaluator.CanEvaluate(expression.Body));
        Assert.Equal(new[] { 7, 3 }, Assert.IsType<int[]>(evaluator.Evaluate(expression.Body)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void Evaluate_ArrayBound_AllocatesDefaultInitializedElements(int length)
    {
        Expression<Func<int[]>> expression = () => new int[length];

        Assert.True(evaluator.CanEvaluate(expression.Body));
        Assert.Equal(new int[length], Assert.IsType<int[]>(evaluator.Evaluate(expression.Body)));
    }

    [Fact]
    public void Evaluate_MultipleArrayBounds_AllocatesEachDimension()
    {
        Expression<Func<string[,]>> expression = () => new string[2, 3];

        var array = Assert.IsType<string[,]>(evaluator.Evaluate(expression.Body));

        Assert.Equal(2, array.GetLength(0));
        Assert.Equal(3, array.GetLength(1));
        Assert.All(array.Cast<string?>(), item => Assert.Null(item));
    }

    [Fact]
    public void Evaluate_NegativeArrayBound_ThrowsOverflowException()
    {
        var length = -1;
        Expression<Func<int[]>> expression = () => new int[length];

        Assert.Throws<OverflowException>(() => evaluator.Evaluate(expression.Body));
    }

    [Fact]
    public void CanEvaluate_ArrayBoundDependsOnLambdaParameter_ReturnsFalse()
    {
        Expression<Func<int, int[]>> expression = length => new int[length];

        Assert.False(evaluator.CanEvaluate(expression.Body));
    }

    [Fact]
    public void Evaluate_MemberOfCapturedParameterlessDelegateResult_InvokesDelegate()
    {
        var calls = 0;
        Func<string> load = () =>
        {
            calls++;
            return "customer";
        };
        Expression<Func<int>> expression = () => load().Length;

        Assert.True(evaluator.IsVariable(expression.Body));
        Assert.Equal(0, calls);
        Assert.Equal(8, Assert.IsType<int>(evaluator.Evaluate(expression.Body)));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void CanEvaluate_InvocationWithArguments_ReturnsFalse()
    {
        Func<int, int> increment = value => value + 1;
        Expression<Func<int>> expression = () => increment(3);

        Assert.False(evaluator.CanEvaluate(expression.Body));
        Assert.False(evaluator.IsVariable(expression.Body));
    }

    [Fact]
    public void Evaluate_InvocationWithArguments_RejectsItBeforeReadingDelegateTarget()
    {
        var source = new DelegateSource();
        Expression<Func<int>> expression = () => source.Callback(3);

        Assert.Throws<NotSupportedException>(() => evaluator.Evaluate(expression.Body));
        Assert.Equal(0, source.CallbackReads);
    }

    [Fact]
    public void Evaluate_OrdinaryMethodCall_RejectsItWithoutExecutingTheMethod()
    {
        Func<int> callback = () => throw new InvalidOperationException("Unexpected invocation.");
        Expression<Func<int>> expression = () => Call(callback);

        Assert.False(evaluator.CanEvaluate(expression.Body));
        Assert.Throws<NotSupportedException>(() => evaluator.Evaluate(expression.Body));
    }

    private static int Call(Func<int> callback) => callback();

    private sealed class DelegateSource
    {
        public int CallbackReads { get; private set; }

        public Func<int, int> Callback
        {
            get
            {
                CallbackReads++;
                return value => value + 1;
            }
        }
    }
}
