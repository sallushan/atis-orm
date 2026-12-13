using System;
using System.Linq.Expressions;

namespace Atis.Orm.Filters
{
    /// <summary>
    ///     Answers "which global filter applies to this entity?" from the filters registered in the model.
    /// </summary>
    public interface IQueryFilterProvider
    {
        /// <summary>
        ///     <c>false</c> when no filter was registered at all. Callers check this first so a model without
        ///     filters pays nothing.
        /// </summary>
        bool HasFilters { get; }

        /// <summary>
        ///     Finds the single condition that applies to <paramref name="entityType"/>: every registered filter whose
        ///     target is that type, one of its base types or one of its interfaces, rebuilt for the entity and
        ///     joined with AND.
        /// </summary>
        /// <param name="entityType">A concrete entity type.</param>
        /// <param name="filter">A lambda of the form <c>(entityType x) =&gt; bool</c>, or <c>null</c>.</param>
        /// <returns><c>true</c> when at least one filter applies.</returns>
        bool TryGetFilter(Type entityType, out LambdaExpression filter);
    }
}
