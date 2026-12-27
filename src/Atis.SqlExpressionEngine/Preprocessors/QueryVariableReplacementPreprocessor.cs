using Atis.Expressions;
using System;
using System.Linq.Expressions;
using System.Linq;
using System.Reflection;

namespace Atis.SqlExpressionEngine.Preprocessors
{
    /// <summary>
    ///     <para>
    ///         Represents a preprocessor that replaces query variables in an expression tree with their corresponding expressions.
    ///     </para>
    /// </summary>
    public class QueryVariableReplacementPreprocessor : ExpressionVisitor, IExpressionPreprocessor
    {
        /// <summary>
        ///     <para>
        ///         Determines whether the specified type is a query type.
        ///     </para>
        /// </summary>
        /// <param name="type">The type to check.</param>
        /// <returns><c>true</c> if the specified type is a query type; otherwise, <c>false</c>.</returns>
        protected virtual bool IsQueryType(Type type)
        {
            return typeof(IQueryable).IsAssignableFrom(type);
        }

        /// <inheritdoc />
        public Expression Preprocess(Expression node)
        {
            return this.Visit(node);
        }

        /// <inheritdoc />
        public override Expression Visit(Expression node)
        {
            if (node is null) return null;

            var updatedNode = base.Visit(node);

            if (this.IsQueryType(updatedNode.Type) &&
                updatedNode is MemberExpression memberExpr &&
                TryGetContainer(memberExpr.Expression, out var container))
            {
                // The query is held by a captured value: `closure.query`, or deeper, `closure.dbc.Customers`
                // (a captured object that holds the query), or a static member.
                var propInfo = memberExpr.Member as PropertyInfo;
                if (propInfo != null)
                    return (propInfo.GetValue(container) as IQueryable)?.Expression
                        ?? throw new InvalidOperationException($"Property {propInfo.Name} is not initialized or is not of type {typeof(IQueryable)}");
                var fieldInfo = memberExpr.Member as FieldInfo;
                if (fieldInfo != null)
                    return (fieldInfo.GetValue(container) as IQueryable)?.Expression
                        ?? throw new InvalidOperationException($"Field {fieldInfo.Name} is not initialized or is not of type {typeof(IQueryable)}");
                throw new InvalidOperationException($"Member {memberExpr.Member.Name} is not a property or field");
            }
            else if (this.IsQueryType(updatedNode.Type) &&
                     updatedNode is ConstantExpression constExpr2 &&
                     constExpr2.Value is IQueryable q &&
                     q.Expression == updatedNode)
            {
                return Expression.Call(typeof(QueryExtensions), nameof(QueryExtensions.DataSet), new Type[] { updatedNode.Type.GetGenericArguments().First() }, Expression.Constant(q.Provider));
            }

            return updatedNode;
        }

        /// <summary>
        ///     Reads the object that holds the query member: a non-null constant, a static member (no container,
        ///     <paramref name="container"/> is <c>null</c>), or a chain of property / field reads that starts at one
        ///     of those. Anything else (a lambda parameter, a method call) is not a captured value.
        /// </summary>
        private static bool TryGetContainer(Expression expression, out object container)
        {
            container = null;
            switch (expression)
            {
                case null:
                    // a static member
                    return true;
                case ConstantExpression constant:
                    container = constant.Value;
                    return container != null;
                case MemberExpression member when member.Member is PropertyInfo || member.Member is FieldInfo:
                    if (!TryGetContainer(member.Expression, out var parent))
                        return false;
                    container = member.Member is PropertyInfo property ? property.GetValue(parent) : ((FieldInfo)member.Member).GetValue(parent);
                    if (container is null)
                        throw new InvalidOperationException($"Member {member.Member.Name} is null, so the query it should hold cannot be read.");
                    return true;
                default:
                    return false;
            }
        }


        /// <inheritdoc />
        public void Initialize()
        {
            // do nothing
        }
    }
}
