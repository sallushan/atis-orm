using System;
using System.Linq;
using System.Linq.Expressions;
using Atis.Expressions;

namespace Atis.SqlExpressionEngine.Preprocessors
{
    /// <summary>
    ///     <para>
    ///         Turns the span form of <c>Contains</c> back into the ordinary <see cref="Enumerable.Contains{TSource}(System.Collections.Generic.IEnumerable{TSource}, TSource)"/> call.
    ///     </para>
    ///     <para>
    ///         Since C# 14 (the default language version of .NET 10), <c>ids.Contains(x.Id)</c> on an array binds to
    ///         <c>MemoryExtensions.Contains(ReadOnlySpan&lt;T&gt;, T)</c>, and the compiler writes the array to span step into the
    ///         expression tree as <c>op_Implicit(ids)</c>. The rest of the engine only knows the <c>Enumerable.Contains</c> shape,
    ///         so without this rewrite every array <c>Contains</c> in a query would fail on .NET 10.
    ///     </para>
    ///     <para>
    ///         Only the two-argument <c>Contains</c> over an array is rewritten. The span type is never referenced by
    ///         type, only matched by name, so this works on every target framework, including those that have no span.
    ///     </para>
    /// </summary>
    public class SpanContainsRewriterPreprocessor : ExpressionVisitor, IExpressionPreprocessor
    {
        /// <inheritdoc />
        public void Initialize()
        {
            // do nothing
        }

        /// <inheritdoc />
        public Expression Preprocess(Expression node)
        {
            return this.Visit(node);
        }

        /// <inheritdoc />
        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            var visited = base.VisitMethodCall(node);

            if (!(visited is MethodCallExpression methodCall))
                return visited;

            if (methodCall.Method.Name != "Contains" ||
                methodCall.Method.DeclaringType?.FullName != "System.MemoryExtensions" ||
                methodCall.Arguments.Count != 2)
                return visited;

            var array = TryUnwrapArray(methodCall.Arguments[0]);
            if (array == null)
                return visited;

            var elementType = array.Type.GetElementType();
            var value = methodCall.Arguments[1];

            var enumerableContains = typeof(Enumerable).GetMethods()
                .First(x => x.Name == nameof(Enumerable.Contains) && x.GetParameters().Length == 2)
                .MakeGenericMethod(elementType);

            // The element type of the array is the one the compiler picked, so the value fits it. If it ever does not
            // (a conversion this rewrite did not foresee), leave the call alone rather than guess.
            if (!enumerableContains.GetParameters()[1].ParameterType.IsAssignableFrom(value.Type))
                return visited;

            return Expression.Call(enumerableContains, array, value);
        }

        /// <summary>
        ///     Returns the array inside <c>op_Implicit(array)</c> (either a method call or a conversion carrying that
        ///     method), or <c>null</c> when the span was not made from an array.
        /// </summary>
        private static Expression TryUnwrapArray(Expression span)
        {
            Expression operand = null;

            if (span is MethodCallExpression call && call.Method.Name == "op_Implicit" && call.Arguments.Count == 1)
                operand = call.Arguments[0];
            else if (span is UnaryExpression unary && unary.NodeType == ExpressionType.Convert && unary.Method?.Name == "op_Implicit")
                operand = unary.Operand;

            return operand != null && operand.Type.IsArray && operand.Type.GetArrayRank() == 1 ? operand : null;
        }
    }
}
