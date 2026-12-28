using System;
using System.Linq.Expressions;
using Atis.Expressions;
using Atis.SqlExpressionEngine.Internal;

namespace Atis.SqlExpressionEngine.Preprocessors
{
    /// <summary>
    ///     <para>
    ///         Pushes a <c>!</c> down to the comparisons under it when one of them reads a value that can be NULL, so
    ///         the negation keeps C#'s answer for the NULL rows.
    ///     </para>
    ///     <para>
    ///         In C# a comparison with a null is false (<c>null &gt; 0</c>, <c>null == 1</c>), so its negation is
    ///         true. In SQL the comparison is NULL and <c>NOT</c> of it is NULL too: <c>WHERE NOT (e.ManagerId &gt; 0)</c>
    ///         dropped the rows with no manager. After the push-down:
    ///     </para>
    ///     <list type="bullet">
    ///         <item><c>!(a == b)</c> is <c>a != b</c> and <c>!(a != b)</c> is <c>a == b</c> (the binary converter
    ///         writes a <c>!=</c> with a side that can be NULL as a NULL-safe not-equal);</item>
    ///         <item><c>!(a &gt; b)</c> is <c>a &lt;= b || a == null || b == null</c>, with a null test only for a side
    ///         that can be NULL; the same for <c>&gt;=</c>, <c>&lt;</c>, <c>&lt;=</c>;</item>
    ///         <item><c>!(p &amp;&amp; q)</c> is <c>!p || !q</c>, <c>!(p || q)</c> is <c>!p &amp;&amp; !q</c>, <c>!!p</c> is
    ///         <c>p</c>. These hold in SQL's three-valued logic as well, so nothing else changes.</item>
    ///     </list>
    ///     <para>
    ///         A <c>!</c> over anything else, or over comparisons that cannot read a NULL, is left as it is. Only the
    ///         C# types are read (see <see cref="ClrNullability"/>), never a value, so the rewrite is the same on every
    ///         execution.
    ///     </para>
    /// </summary>
    public class NullSafeNegationPreprocessor : ExpressionVisitor, IExpressionPreprocessor
    {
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
        protected override Expression VisitUnary(UnaryExpression node)
        {
            if (node.NodeType == ExpressionType.Not && node.Type == typeof(bool) && node.Method == null &&
                NeedsNullHandling(node.Operand))
                return this.Visit(Negate(node.Operand));
            return base.VisitUnary(node);
        }

        private static bool NeedsNullHandling(Expression expression)
        {
            switch (expression.NodeType)
            {
                case ExpressionType.Not:
                    return expression.Type == typeof(bool) && ((UnaryExpression)expression).Method == null &&
                           NeedsNullHandling(((UnaryExpression)expression).Operand);
                case ExpressionType.AndAlso:
                case ExpressionType.OrElse:
                    var logical = (BinaryExpression)expression;
                    return NeedsNullHandling(logical.Left) || NeedsNullHandling(logical.Right);
                case ExpressionType.Equal:
                case ExpressionType.NotEqual:
                case ExpressionType.GreaterThan:
                case ExpressionType.GreaterThanOrEqual:
                case ExpressionType.LessThan:
                case ExpressionType.LessThanOrEqual:
                    var comparison = (BinaryExpression)expression;
                    return comparison.Type == typeof(bool) &&
                           (ClrNullability.CanBeNull(comparison.Left) || ClrNullability.CanBeNull(comparison.Right));
                default:
                    return false;
            }
        }

        private static Expression Negate(Expression expression)
        {
            if (!NeedsNullHandling(expression))
                return Expression.Not(expression);

            switch (expression.NodeType)
            {
                case ExpressionType.Not:
                    return ((UnaryExpression)expression).Operand;
                case ExpressionType.AndAlso:
                {
                    var and = (BinaryExpression)expression;
                    return Expression.OrElse(Negate(and.Left), Negate(and.Right));
                }
                case ExpressionType.OrElse:
                {
                    var or = (BinaryExpression)expression;
                    return Expression.AndAlso(Negate(or.Left), Negate(or.Right));
                }
                case ExpressionType.Equal:
                {
                    var equal = (BinaryExpression)expression;
                    return Expression.MakeBinary(ExpressionType.NotEqual, equal.Left, equal.Right);
                }
                case ExpressionType.NotEqual:
                {
                    var notEqual = (BinaryExpression)expression;
                    return Expression.MakeBinary(ExpressionType.Equal, notEqual.Left, notEqual.Right);
                }
                default:
                {
                    // an ordering comparison: the opposite comparison, or a side is NULL
                    var comparison = (BinaryExpression)expression;
                    Expression result = Expression.MakeBinary(Opposite(comparison.NodeType), comparison.Left, comparison.Right);
                    if (ClrNullability.CanBeNull(comparison.Left))
                        result = Expression.OrElse(result, IsNull(comparison.Left));
                    if (ClrNullability.CanBeNull(comparison.Right))
                        result = Expression.OrElse(result, IsNull(comparison.Right));
                    return result;
                }
            }
        }

        private static Expression IsNull(Expression operand)
            => Expression.Equal(operand, Expression.Constant(null, operand.Type));

        private static ExpressionType Opposite(ExpressionType comparison)
        {
            switch (comparison)
            {
                case ExpressionType.GreaterThan: return ExpressionType.LessThanOrEqual;
                case ExpressionType.GreaterThanOrEqual: return ExpressionType.LessThan;
                case ExpressionType.LessThan: return ExpressionType.GreaterThanOrEqual;
                case ExpressionType.LessThanOrEqual: return ExpressionType.GreaterThan;
                default: throw new ArgumentOutOfRangeException(nameof(comparison), comparison, null);
            }
        }
    }
}
