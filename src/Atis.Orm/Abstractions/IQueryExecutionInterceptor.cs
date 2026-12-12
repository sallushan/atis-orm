using System.Linq.Expressions;

namespace Atis.Orm.Abstractions
{
    /// <summary>
    ///     <para>
    ///         A guard that sees every query just before it runs, so a consumer can validate it (refuse a
    ///         table, require a filter, reject a shape, refuse an update that would touch a frozen row)
    ///         without knowing anything about the database. Throw to stop the query; nothing has reached the
    ///         database by then.
    ///     </para>
    ///     <para>
    ///         <strong>It runs on every execution, on a cache hit as well as a miss</strong> -- that is
    ///         the point of it, and what separates it from an expression preprocessor, which only runs
    ///         when a query is compiled. Because of that, an implementation must be cheap on the common path:
    ///         look at <see cref="IQueryExecutingContext.Operation"/> and
    ///         <see cref="IQueryExecutingContext.EntityType"/> first and return at once for everything the
    ///         guard does not care about.
    ///     </para>
    ///     <para>
    ///         It <em>may run queries of its own</em>, through the context it was created for, and they run
    ///         inside the caller's transaction. For an update or delete,
    ///         <see cref="IQueryExecutingContext.AffectedRows{TEntity}"/> hands over the rows the operation
    ///         would touch as a query to add conditions to, and <see cref="IQueryExecutingContext.Query{TEntity}"/>
    ///         starts a query over any other table. Those queries <strong>do not pass through the interceptors</strong>,
    ///         so a guard never meets itself. In an asynchronous execution such a check blocks the thread while it
    ///         runs, unless the interceptor implements <see cref="IAsyncQueryExecutionInterceptor"/>, which is awaited instead.
    ///     </para>
    ///     <para>
    ///         It runs before the compiled-query cache is consulted. A query that is refused is therefore
    ///         never compiled and never cached, and the interceptor sees exactly the same thing the first
    ///         time as the hundredth. That is also why there is no SQL here: on the first run there is none yet.
    ///     </para>
    ///     <para>
    ///         It observes and refuses; it does not rewrite. To change an expression, use an
    ///         <c>IExpressionPreprocessor</c> -- a change made here would not be part of the cache key.
    ///     </para>
    ///     <para>
    ///         An entity save (<c>Save</c>, insert, update, delete of one entity) is executed as an
    ///         insert, update or delete expression like any other, so it passes through here too, once per
    ///         statement. To act on the entity itself, before its values are read, use the persister's own
    ///         save hooks.
    ///     </para>
    ///     <para>
    ///         Implementations are <strong>scoped</strong>: one is created for each context, so it can take
    ///         what it needs from the context in its constructor (the current user, the data context to query
    ///         with) and keep it in a field. Several can be registered; they run in registration order, and
    ///         the first one to throw stops the rest. Register with
    ///         <see cref="OrmServiceBuilder.AddQueryExecutionInterceptor{TImplementation}"/>.
    ///     </para>
    /// </summary>
    public interface IQueryExecutionInterceptor
    {
        /// <summary>
        ///     Called with what is about to run, for every way of running it: enumerating, the synchronous
        ///     and asynchronous forms, and opening a streaming reader. This includes the LINQ based insert,
        ///     update and delete.
        /// </summary>
        /// <param name="context">The expression, its kind of operation and, for a write, its target.</param>
        void QueryExecuting(IQueryExecutingContext context);
    }
}