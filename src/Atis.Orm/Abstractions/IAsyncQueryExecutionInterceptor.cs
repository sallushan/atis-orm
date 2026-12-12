using System.Threading;
using System.Threading.Tasks;

namespace Atis.Orm.Abstractions
{
    /// <summary>
    ///     <para>
    ///         An <see cref="IQueryExecutionInterceptor"/> that can do its work without blocking a thread, for a
    ///         guard that has to run queries of its own (for example <see cref="IQueryExecutingContext.AffectedRows{TEntity}"/>
    ///         to check that no row about to be updated is frozen).
    ///     </para>
    ///     <para>
    ///         In an asynchronous execution <see cref="QueryExecutingAsync"/> is called and awaited; in a synchronous one
    ///         <see cref="IQueryExecutionInterceptor.QueryExecuting"/> is called, as before. Implement both, and make
    ///         them do the same check; the base class <see cref="AsyncQueryExecutionInterceptor"/> does that for you.
    ///         An interceptor that is not an <see cref="IAsyncQueryExecutionInterceptor"/> keeps working in an
    ///         asynchronous execution: its synchronous method is called, in registration order with the others.
    ///     </para>
    ///     <para>
    ///         One difference to know about. When any registered interceptor is asynchronous, an asynchronous execution
    ///         runs its interceptors inside the returned task (or on the first step of the returned
    ///         <c>IAsyncEnumerable</c>) instead of while the call is made, so a refusal surfaces when the task is
    ///         awaited or the sequence is enumerated. That is where an exception belongs for an asynchronous call, and
    ///         it is the only way to await a hook. With no asynchronous interceptor registered, nothing changes.
    ///     </para>
    /// </summary>
    public interface IAsyncQueryExecutionInterceptor : IQueryExecutionInterceptor
    {
        /// <summary>The asynchronous <see cref="IQueryExecutionInterceptor.QueryExecuting"/>.</summary>
        /// <param name="context">The expression, its kind of operation and, for a write, its target.</param>
        /// <param name="cancellationToken">The token of the execution this hook is part of.</param>
        Task QueryExecutingAsync(IQueryExecutingContext context, CancellationToken cancellationToken);
    }

    /// <summary>
    ///     Base class for an asynchronous interceptor. Override <see cref="QueryExecutingAsync"/> with the check; the
    ///     synchronous <see cref="QueryExecuting"/> waits for it, so a synchronous execution does the same thing.
    /// </summary>
    public abstract class AsyncQueryExecutionInterceptor : IAsyncQueryExecutionInterceptor
    {
        /// <inheritdoc />
        public virtual void QueryExecuting(IQueryExecutingContext context)
        {
            // Only reached from a synchronous execution, where blocking is the only option.
            this.QueryExecutingAsync(context, CancellationToken.None).GetAwaiter().GetResult();
        }

        /// <inheritdoc />
        public abstract Task QueryExecutingAsync(IQueryExecutingContext context, CancellationToken cancellationToken);
    }
}
