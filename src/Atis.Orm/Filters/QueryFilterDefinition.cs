using System;
using System.Linq.Expressions;

namespace Atis.Orm.Filters
{
    /// <summary>
    ///     <para>
    ///         One global query filter as it was registered: a condition that must hold for every row of
    ///         <see cref="TargetType"/> (and of every type that derives from or implements it) wherever that table
    ///         appears in a query.
    ///     </para>
    ///     <para>
    ///         This is only the registration. Working out which filters apply to which entity, and putting them into
    ///         a query, is done later from the finished model.
    ///     </para>
    /// </summary>
    public sealed class QueryFilterDefinition
    {
        /// <summary>Creates the definition. <paramref name="predicate"/> is a lambda of one parameter that returns <see cref="bool"/>.</summary>
        public QueryFilterDefinition(Type targetType, LambdaExpression predicate)
        {
            this.TargetType = targetType ?? throw new ArgumentNullException(nameof(targetType));
            this.Predicate = predicate ?? throw new ArgumentNullException(nameof(predicate));
            if (targetType.IsValueType)
                throw new ArgumentException($"A query filter can only target a class or an interface, but '{targetType.Name}' is a value type.", nameof(targetType));
            if (predicate.Parameters.Count != 1 || predicate.Parameters[0].Type != targetType || predicate.ReturnType != typeof(bool))
                throw new ArgumentException($"A query filter must be a lambda of the form (({targetType.Name} x) => bool), but was '{predicate}'.", nameof(predicate));
        }

        /// <summary>The entity type, base type or interface the filter was registered for.</summary>
        public Type TargetType { get; }

        /// <summary>The condition, written against one parameter of <see cref="TargetType"/>.</summary>
        public LambdaExpression Predicate { get; }
    }
}
