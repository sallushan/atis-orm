using System.Linq.Expressions;
using Atis.SqlExpressionEngine.Preprocessors;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    [TestClass]
    public class SpanContainsRewriterTests
    {
        private static readonly System.Reflection.MethodInfo SpanContains = typeof(MemoryExtensions)
            .GetMethods()
            .First(m => m.Name == nameof(MemoryExtensions.Contains) && m.GetParameters().Length == 2
                        && m.GetParameters()[0].ParameterType.IsGenericType
                        && m.GetParameters()[0].ParameterType.GetGenericTypeDefinition() == typeof(ReadOnlySpan<>))
            .MakeGenericMethod(typeof(int));

        private static readonly System.Reflection.MethodInfo ToSpan = typeof(ReadOnlySpan<int>)
            .GetMethods()
            .First(m => m.Name == "op_Implicit" && m.GetParameters()[0].ParameterType == typeof(int[]));

        [TestMethod]
        public void Span_contains_over_an_array_is_rewritten_to_Enumerable_Contains()
        {
            var id = Expression.Parameter(typeof(int), "id");
            var array = Expression.Constant(new[] { 1, 2, 3 });
            var spanForm = Expression.Call(SpanContains, Expression.Call(ToSpan, array), id);

            var result = new SpanContainsRewriterPreprocessor().Preprocess(spanForm);

            var call = (MethodCallExpression)result;
            Assert.AreEqual(typeof(Enumerable), call.Method.DeclaringType);
            Assert.AreEqual("Contains", call.Method.Name);
            Assert.AreSame(array, call.Arguments[0]);
            Assert.AreSame(id, call.Arguments[1]);
        }

        [TestMethod]
        public void Span_contains_over_an_array_conversion_node_is_also_rewritten()
        {
            var id = Expression.Parameter(typeof(int), "id");
            var array = Expression.Constant(new[] { 1, 2, 3 });
            var spanForm = Expression.Call(SpanContains, Expression.Convert(array, typeof(ReadOnlySpan<int>), ToSpan), id);

            var result = (MethodCallExpression)new SpanContainsRewriterPreprocessor().Preprocess(spanForm);

            Assert.AreEqual(typeof(Enumerable), result.Method.DeclaringType);
        }

        [TestMethod]
        public void Ordinary_Enumerable_Contains_is_left_untouched()
        {
            var id = Expression.Parameter(typeof(int), "id");
            var expr = Expression.Call(typeof(Enumerable), nameof(Enumerable.Contains), new[] { typeof(int) },
                Expression.Constant(new[] { 1, 2 }), id);

            Assert.AreSame(expr, new SpanContainsRewriterPreprocessor().Preprocess(expr));
        }
    }
}
