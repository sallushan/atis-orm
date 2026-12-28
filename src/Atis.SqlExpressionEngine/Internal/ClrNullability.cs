using System;
using System.Linq.Expressions;

namespace Atis.SqlExpressionEngine.Internal
{
    /// <summary>
    ///     <para>
    ///         Whether a C# value can be NULL once it is SQL, decided from its C# type only, never from a value: the
    ///         query is cached by its shape, so a rule that read values would bake one caller's answer into the next
    ///         caller's SQL.
    ///     </para>
    /// </summary>
    internal static class ClrNullability
    {
        /// <summary>
        ///     <para>
        ///         A <see cref="Nullable{T}"/>, a <c>string</c>, a <c>byte[]</c>, or another reference type (an
        ///         entity reached through a navigation, whose LEFT JOIN can give NULLs).
        ///     </para>
        ///     <para>
        ///         A captured query or list, or a collection navigation, is a row source, not a value, so it does not
        ///         count; <c>string</c> and <c>byte[]</c> are sequences too, but they are column values.
        ///     </para>
        /// </summary>
        public static bool CanBeNull(Type type)
            => Nullable.GetUnderlyingType(type) != null ||
               type == typeof(string) ||
               type == typeof(byte[]) ||
               (!type.IsValueType && !typeof(System.Collections.IEnumerable).IsAssignableFrom(type));

        /// <summary>
        ///     <para>
        ///         As <see cref="CanBeNull(Type)"/>, looking through the conversions C# adds: in
        ///         <c>e.ManagerId == 1</c> the <c>1</c> is <c>Convert(1, int?)</c>, which is never NULL.
        ///     </para>
        /// </summary>
        public static bool CanBeNull(Expression expression)
        {
            while (expression.NodeType == ExpressionType.Convert || expression.NodeType == ExpressionType.ConvertChecked)
            {
                var operand = ((UnaryExpression)expression).Operand;
                if (operand.Type.IsValueType && Nullable.GetUnderlyingType(operand.Type) == null)
                    return false;
                expression = operand;
            }
            return CanBeNull(expression.Type);
        }
    }
}
