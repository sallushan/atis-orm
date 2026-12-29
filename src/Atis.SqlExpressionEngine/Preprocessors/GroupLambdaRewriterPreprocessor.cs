using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using Atis.Expressions;

namespace Atis.SqlExpressionEngine.Preprocessors
{
    /// <summary>
    ///     <para>
    ///         Moves the lambda of a query method called on a query of groups into its own <c>Where</c> or
    ///         <c>Select</c>, so the groups are filtered or projected first and the method then runs over the result:
    ///     </para>
    ///     <list type="bullet">
    ///         <item><c>groups.Count(g =&gt; ...)</c> becomes <c>groups.Where(g =&gt; ...).Count()</c>; the same for
    ///         <c>LongCount</c>, <c>Any</c>, <c>First</c>, <c>FirstOrDefault</c>, <c>Single</c>,
    ///         <c>SingleOrDefault</c>, <c>Last</c> and <c>LastOrDefault</c>.</item>
    ///         <item><c>groups.Max(g =&gt; g.Count())</c> becomes <c>groups.Select(g =&gt; g.Count()).Max()</c>; the same
    ///         for <c>Min</c>, <c>Sum</c> and <c>Average</c>.</item>
    ///     </list>
    ///     <para>
    ///         Both spellings mean the same in C#. The converters of these methods read their lambda parameter as a
    ///         row of the source, so on groups <c>g</c> was not a group (<c>g.Count()</c> failed), and a condition on
    ///         the groups went to WHERE, where SQL does not allow an aggregate. <c>Where</c> and <c>Select</c> already
    ///         read <c>g</c> as a group and put a condition on the groups in HAVING.
    ///     </para>
    ///     <para>
    ///         It also inlines a LINQ <c>let</c> over a group (<c>groups.Select(g =&gt; new { g, c = g.Count() })</c>
    ///         followed by lambdas that read <c>x.g</c> and <c>x.c</c>), see <see cref="GroupLetInliner"/>.
    ///     </para>
    ///     <para>
    ///         Only the shape is read, never a value, so the rewrite is the same on every execution.
    ///     </para>
    /// </summary>
    public class GroupLambdaRewriterPreprocessor : ExpressionVisitor, IExpressionPreprocessor
    {
        private static readonly HashSet<string> PredicateMethods = new HashSet<string>
        {
            nameof(Queryable.Count), nameof(Queryable.LongCount), nameof(Queryable.Any),
            nameof(Queryable.First), nameof(Queryable.FirstOrDefault),
            nameof(Queryable.Single), nameof(Queryable.SingleOrDefault),
            nameof(Queryable.Last), nameof(Queryable.LastOrDefault),
        };

        private static readonly HashSet<string> SelectorMethods = new HashSet<string>
        {
            nameof(Queryable.Sum), nameof(Queryable.Min), nameof(Queryable.Max), nameof(Queryable.Average),
        };

        /// <inheritdoc />
        public void Initialize()
        {
        }

        /// <inheritdoc />
        public Expression Preprocess(Expression node)
        {
            return this.Visit(node);
        }

        /// <inheritdoc />
        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (GroupLetInliner.TryInline(node, out var inlined))
                return this.Visit(inlined);
            var visited = base.VisitMethodCall(node);
            if (visited is MethodCallExpression call && TryRewrite(call, out var rewritten))
                return rewritten;
            return visited;
        }

        private static bool TryRewrite(MethodCallExpression call, out Expression rewritten)
        {
            rewritten = null;
            var declaringType = call.Method.DeclaringType;
            if (declaringType != typeof(Queryable) && declaringType != typeof(Enumerable))
                return false;
            if (call.Arguments.Count != 2)
                return false;

            var isPredicate = PredicateMethods.Contains(call.Method.Name);
            if (!isPredicate && !SelectorMethods.Contains(call.Method.Name))
                return false;

            var lambdaArgument = call.Arguments[1];
            var lambda = (lambdaArgument as UnaryExpression)?.Operand as LambdaExpression ?? lambdaArgument as LambdaExpression;
            if (lambda == null || lambda.Parameters.Count != 1)
                return false;
            var groupType = lambda.Parameters[0].Type;
            if (!groupType.IsGenericType || groupType.GetGenericTypeDefinition() != typeof(IGrouping<,>))
                return false;

            var source = call.Arguments[0];
            var isQueryable = declaringType == typeof(Queryable);

            // groups.Where(g => ...) / groups.Select(g => ...)
            var innerName = isPredicate ? nameof(Queryable.Where) : nameof(Queryable.Select);
            var innerGenericArguments = isPredicate ? new[] { groupType } : new[] { groupType, lambda.ReturnType };
            var innerMethod = declaringType.GetMethods()
                .Where(m => m.Name == innerName && m.IsGenericMethodDefinition &&
                            m.GetGenericArguments().Length == innerGenericArguments.Length &&
                            m.GetParameters().Length == 2 &&
                            LambdaParameterCount(m.GetParameters()[1].ParameterType, isQueryable) == 1)
                .Single()
                .MakeGenericMethod(innerGenericArguments);
            var innerCall = Expression.Call(innerMethod, source, lambdaArgument);

            // then the method itself, with no lambda, over what Where / Select returned
            var elementType = isPredicate ? groupType : lambda.ReturnType;
            var outerMethod = FindOverloadWithoutLambda(declaringType, call.Method.Name, innerCall.Type, elementType, call.Method.ReturnType);
            if (outerMethod == null)
                return false;

            rewritten = Expression.Call(outerMethod, innerCall);
            return true;
        }

        private static int LambdaParameterCount(Type parameterType, bool isQueryable)
        {
            var delegateType = isQueryable
                ? (parameterType.IsGenericType ? parameterType.GetGenericArguments()[0] : null)
                : parameterType;
            if (delegateType == null || !delegateType.IsGenericType)
                return -1;
            // Func<T, TResult> has one input; Func<T, int, TResult> (with index) has two
            return delegateType.GetGenericArguments().Length - 1;
        }

        private static MethodInfo FindOverloadWithoutLambda(Type declaringType, string name, Type sourceType, Type elementType, Type returnType)
        {
            foreach (var method in declaringType.GetMethods())
            {
                if (method.Name != name || method.GetParameters().Length != 1)
                    continue;

                MethodInfo candidate = method;
                if (method.IsGenericMethodDefinition)
                {
                    if (method.GetGenericArguments().Length != 1)
                        continue;
                    try
                    {
                        candidate = method.MakeGenericMethod(elementType);
                    }
                    catch (ArgumentException)
                    {
                        // a generic constraint the element type does not meet
                        continue;
                    }
                }

                // the return type picks the overload Sum / Average must use, e.g. Sum(IQueryable<decimal?>)
                if (candidate.ReturnType == returnType && candidate.GetParameters()[0].ParameterType.IsAssignableFrom(sourceType))
                    return candidate;
            }
            return null;
        }
    }
}
