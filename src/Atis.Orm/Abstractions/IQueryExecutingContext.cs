using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;

namespace Atis.Orm.Abstractions
{
    /// <summary>What a query is about to do to the database.</summary>
    public enum QueryOperation
    {
        /// <summary>Reads rows, or computes something over them (count, any, first...).</summary>
        Select,
        /// <summary>Inserts a row (a LINQ insert, or an entity save that is an insert).</summary>
        Insert,
        /// <summary>Updates rows (a bulk update, or an entity save that is an update).</summary>
        Update,
        /// <summary>Deletes rows (a bulk delete, or an entity delete).</summary>
        Delete,
    }

    /// <summary>
    ///     <para>
    ///         What an <see cref="IQueryExecutionInterceptor"/> is told about the query that is about to run:
    ///         the expression, what kind of operation it is, and the means to run checking queries of its own.
    ///     </para>
    ///     <para>
    ///         The queries it hands out (<see cref="AffectedRows{TEntity}"/>, <see cref="Query{TEntity}"/>) run on
    ///         the same connection and transaction as the query being checked, and <strong>do not pass through the
    ///         interceptors</strong>, so a guard can never trigger itself.
    ///     </para>
    ///     <para>
    ///         The context is only valid while the interceptor is being called: do not keep it in a field.
    ///     </para>
    /// </summary>
    public interface IQueryExecutingContext
    {
        /// <summary>The expression exactly as the caller built it.</summary>
        Expression Expression { get; }

        /// <summary>What the query does.</summary>
        QueryOperation Operation { get; }

        /// <summary>
        ///     The entity the insert, update or delete writes to; <c>null</c> for a select, where there can
        ///     be any number of tables involved.
        /// </summary>
        Type EntityType { get; }

        /// <summary>
        ///     The rows an update or delete would touch, as a query you can add conditions to and run: the query
        ///     the operation is built on, narrowed by its predicate, and narrowed to the target table when the
        ///     operation names one in a multi-table query. Not intercepted.
        /// </summary>
        /// <typeparam name="TEntity">Must be <see cref="EntityType"/>.</typeparam>
        /// <exception cref="InvalidOperationException">The operation is not an update or a delete.</exception>
        IQueryable<TEntity> AffectedRows<TEntity>();

        /// <summary>
        ///     A query over any table, for a check that is about something other than the rows being changed. Not intercepted.
        /// </summary>
        IQueryable<TEntity> Query<TEntity>();

        /// <summary>
        ///     The member assignments of an update, <c>x =&gt; new T { A = .., B = .. }</c> read as a list, so a
        ///     guard can ask "does this update touch column A?" without walking the tree itself.
        /// </summary>
        /// <exception cref="InvalidOperationException">The operation is not an update.</exception>
        IReadOnlyList<MemberBinding> GetUpdateBindings();
    }
}
