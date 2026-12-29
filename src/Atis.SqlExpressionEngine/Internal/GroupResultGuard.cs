using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;

namespace Atis.SqlExpressionEngine.Internal
{
    /// <summary>
    ///     <para>
    ///         Stops a query that returns a whole group to the client, with one clear message, before it is converted.
    ///     </para>
    ///     <para>
    ///         SQL returns flat rows. <c>GROUP BY</c> keeps one row per key, so the rows of a group are not in the
    ///         result, and nothing reads rows back as groups. Without this check each spelling failed somewhere else
    ///         with an internal error: <c>groups.ToList()</c> and <c>groups.First()</c> wrote SQL with the key only and
    ///         failed while reading, <c>new { g.Key, Rows = g }</c> and <c>Rows = g.ToList()</c> failed inside the
    ///         converters.
    ///     </para>
    ///     <para>
    ///         Only what the query returns is checked: its result type, and the members of its last <c>Select</c>.
    ///         A group used inside the query (<c>g.Count()</c>, <c>g.Where(..).Sum(..)</c>, a group kept in an
    ///         anonymous object and read again by a later <c>Select</c>) is not a group returned to the client.
    ///     </para>
    /// </summary>
    internal static class GroupResultGuard
    {
        // query methods that return the elements of their source as they are: the result of the query is still the
        // source's last Select
        private static readonly HashSet<string> PassThroughMethods = new HashSet<string>
        {
            nameof(Queryable.Where), nameof(Queryable.OrderBy), nameof(Queryable.OrderByDescending),
            nameof(Queryable.ThenBy), nameof(Queryable.ThenByDescending), nameof(Queryable.Take),
            nameof(Queryable.Skip), nameof(Queryable.Distinct), nameof(Queryable.Reverse),
            nameof(Queryable.First), nameof(Queryable.FirstOrDefault), nameof(Queryable.Single),
            nameof(Queryable.SingleOrDefault), nameof(Queryable.Last), nameof(Queryable.LastOrDefault),
            nameof(Queryable.ElementAt), nameof(Queryable.ElementAtOrDefault),
        };

        // methods that turn a group into a list of its rows
        private static readonly HashSet<string> MaterializingMethods = new HashSet<string>
        {
            nameof(Enumerable.ToList), nameof(Enumerable.ToArray), nameof(Enumerable.AsEnumerable),
            nameof(Queryable.AsQueryable), "ToHashSet",
        };

        /// <summary>
        ///     Throws <see cref="NotSupportedException"/> when <paramref name="query"/> returns a whole group.
        /// </summary>
        public static void Check(Expression query)
        {
            if (query is null)
                return;

            var resultType = ElementType(query.Type);
            if (IsGrouping(resultType))
                throw new NotSupportedException(
                    $"The query returns whole groups ({TypeName(resultType)}) to the client, which is not supported. " +
                    Advice);

            var projection = LastProjection(query);
            if (projection != null)
                CheckValue(projection.Body, memberName: null);
        }

        private const string Advice =
            "SQL returns flat rows, so the rows of a group cannot be read back as a group. Select the key and " +
            "aggregates instead (g.Key, g.Count(), g.Sum(..)), or read the rows first and group them in memory: " +
            "query.ToList().GroupBy(..).";

        private static LambdaExpression LastProjection(Expression query)
        {
            while (query is MethodCallExpression call &&
                   (call.Method.DeclaringType == typeof(Queryable) || call.Method.DeclaringType == typeof(Enumerable)) &&
                   call.Arguments.Count > 0)
            {
                if (call.Method.Name == nameof(Queryable.Select) && call.Arguments.Count == 2)
                {
                    var lambda = StripQuote(call.Arguments[1]) as LambdaExpression;
                    // Select(x => x) returns what the Select under it returned
                    if (lambda == null || lambda.Parameters.Count != 1 || lambda.Body != lambda.Parameters[0])
                        return lambda;
                    query = call.Arguments[0];
                    continue;
                }
                if (!PassThroughMethods.Contains(call.Method.Name))
                    return null;
                query = call.Arguments[0];
            }
            return null;
        }

        private static void CheckValue(Expression value, string memberName)
        {
            switch (value)
            {
                case NewExpression newExpression:
                    for (var i = 0; i < newExpression.Arguments.Count; i++)
                        CheckValue(newExpression.Arguments[i], newExpression.Members?[i].Name ?? memberName);
                    return;
                case MemberInitExpression memberInit:
                    CheckValue(memberInit.NewExpression, memberName);
                    foreach (var binding in memberInit.Bindings.OfType<MemberAssignment>())
                        CheckValue(binding.Expression, binding.Member.Name);
                    return;
            }

            var operand = StripConvert(value);
            if (IsGrouping(operand.Type) ||
                (operand is MethodCallExpression call &&
                 MaterializingMethods.Contains(call.Method.Name) &&
                 call.Arguments.Count == 1 &&
                 IsGrouping(StripConvert(call.Arguments[0]).Type)))
            {
                var where = memberName is null ? "as its result" : $"in member '{memberName}'";
                throw new NotSupportedException(
                    $"The projection returns a whole group to the client {where} ({value}), which is not supported. " +
                    Advice);
            }
        }

        private static bool IsGrouping(Type type)
            => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IGrouping<,>);

        private static Type ElementType(Type type)
        {
            if (type == typeof(string) || IsGrouping(type))
                return type;
            var sequence = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>)
                ? type
                : type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));
            return sequence?.GetGenericArguments()[0] ?? type;
        }

        private static string TypeName(Type type)
            => type.IsGenericType
                ? $"{type.Name.Substring(0, type.Name.IndexOf('`'))}<{string.Join(", ", type.GetGenericArguments().Select(TypeName))}>"
                : type.Name;

        private static Expression StripQuote(Expression expression)
            => expression is UnaryExpression unary && unary.NodeType == ExpressionType.Quote ? unary.Operand : expression;

        private static Expression StripConvert(Expression expression)
        {
            while (expression is UnaryExpression unary &&
                   (unary.NodeType == ExpressionType.Convert || unary.NodeType == ExpressionType.ConvertChecked || unary.NodeType == ExpressionType.TypeAs))
                expression = unary.Operand;
            return expression;
        }
    }
}
