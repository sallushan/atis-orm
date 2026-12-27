using System.Linq;
using System.Linq.Expressions;
using System.Reflection;

namespace Atis.Orm.Services
{
    /// <summary>
    ///     <para>
    ///         Reads a query held by a captured value: <c>closure.query</c>, <c>closure.dbc.Customers</c> or a static
    ///         member. <c>QueryVariableReplacementPreprocessor</c> puts that query's own expression in place of the
    ///         member, so the compiled query depends on what the query is, not on the variable's name.
    ///     </para>
    ///     <para>
    ///         So the cache key has to include the held query's expression (two different queries in the same
    ///         variable are two compiled queries), and the values of the variables inside it have to be read again
    ///         on every execution, exactly like the variables of the outer tree.
    ///     </para>
    /// </summary>
    internal static class QueryVariableReader
    {
        /// <summary>
        ///     Returns <c>true</c> with the held query when <paramref name="member"/> is query-typed and reads a
        ///     captured value. A <c>null</c> anywhere in the chain gives <c>false</c>: the preprocessor reports it.
        /// </summary>
        public static bool TryRead(MemberExpression member, out IQueryable query)
        {
            query = null;
            if (!typeof(IQueryable).IsAssignableFrom(member.Type))
                return false;
            if (!TryReadValue(member, out var value))
                return false;
            query = value as IQueryable;
            return query != null;
        }

        private static bool TryReadValue(Expression expression, out object value)
        {
            value = null;
            switch (expression)
            {
                case ConstantExpression constant:
                    value = constant.Value;
                    return value != null;
                case MemberExpression member when member.Member is PropertyInfo || member.Member is FieldInfo:
                    object container = null;
                    if (member.Expression != null && !TryReadValue(member.Expression, out container))
                        return false;
                    value = member.Member is PropertyInfo property ? property.GetValue(container) : ((FieldInfo)member.Member).GetValue(container);
                    return value != null;
                default:
                    return false;
            }
        }
    }
}
