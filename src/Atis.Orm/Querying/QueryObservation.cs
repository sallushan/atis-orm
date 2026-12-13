using Atis.Orm.Abstractions;
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace Atis.Orm.Querying
{
    /// <summary>
    ///     What the <see cref="QueryExecutor"/> notes down while one execution runs, so it can tell the
    ///     <see cref="IQueryExecutionObserver"/>s when it ends. It exists <strong>only when an observer is registered</strong>:
    ///     the executor holds a <c>null</c> otherwise and every call on it is a null check, which is what keeps the cost of
    ///     the feature at zero for a consumer that does not use it.
    /// </summary>
    internal sealed class QueryObservation
    {
        private readonly QueryExecutor executor;
        private readonly IQueryExecutionObserver[] observers;
        private readonly Expression expression;
        private QueryExecutionStyle style;
        private readonly long startTimestamp;

        private long compileTicks;
        private long databaseStart;
        private long databaseTicks;
        private long carriedTicks;
        private bool databaseFinished;
        private bool firstRowSeen;
        private long firstRowTicks;
        private bool cacheHit;
        private string queryId;
        private string sql;
        private bool isNonQuery;
        private int childQueryCount;
        private int? rowsAffected;
        private int reported;

        public QueryObservation(QueryExecutor executor, IQueryExecutionObserver[] observers, Expression expression, QueryExecutionStyle style)
        {
            this.executor = executor;
            this.observers = observers;
            this.expression = expression;
            this.style = style;
            this.startTimestamp = Stopwatch.GetTimestamp();
        }

        /// <summary>The query was found or compiled and its values bound.</summary>
        public void Prepared(bool cacheHit, long compileTicks, ICompiledQuery compiledQuery, IExecutionContext executionContext)
        {
            this.cacheHit = cacheHit;
            this.compileTicks = compileTicks;
            this.queryId = compiledQuery.Id;
            this.sql = executionContext.Sql;
            this.isNonQuery = executionContext.IsNonQuery;
            if (executionContext is IChildAwareExecutionContext childAware)
            {
                var count = 0;
                for (var i = 0; i < childAware.ChildQueries.Count; i++)
                    if (childAware.ChildQueries[i] != null)
                        count++;
                this.childQueryCount = count;
            }
        }

        /// <summary>The call into the database layer starts now (again, if a sequence is enumerated after the call that made it).</summary>
        public void DatabaseStarting() => this.databaseStart = Stopwatch.GetTimestamp();

        private static readonly ConcurrentDictionary<Type, Func<object, QueryObservation, object>> SequenceWrappers
            = new ConcurrentDictionary<Type, Func<object, QueryObservation, object>>();

        private static readonly MethodInfo WrapSequenceMethod = typeof(QueryObservation)
            .GetMethod(nameof(WrapSequence), BindingFlags.NonPublic | BindingFlags.Static);

        private static object WrapSequence<T>(object sequence, QueryObservation observation)
            => new ObservedEnumerable<T>((IEnumerable<T>)sequence, observation);

        /// <summary>
        ///     A synchronous list comes back as an <c>IEnumerable&lt;T&gt;</c> that has not called the database yet: that
        ///     happens when the caller enumerates it. When <typeparamref name="TResult"/> is such a sequence, hands back one that
        ///     reports the execution when it has been enumerated, and returns <c>true</c>.
        /// </summary>
        public bool TryObserveSequence<TResult>(TResult result, out TResult observed)
        {
            observed = result;
            var type = typeof(TResult);
            // The type check comes first: it is cheap and it rules out int, bool and the like without boxing them.
            if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(IEnumerable<>))
                return false;
            // TResult is not declared nullable, so look at it as an object. It can only be a sequence here.
            if ((object)result == null)
                return false;

            var wrap = SequenceWrappers.GetOrAdd(type.GetGenericArguments()[0], elementType =>
                (Func<object, QueryObservation, object>)Delegate.CreateDelegate(
                    typeof(Func<object, QueryObservation, object>),
                    WrapSequenceMethod.MakeGenericMethod(elementType)));
            observed = (TResult)wrap(result, this);
            this.style = QueryExecutionStyle.Sequence;
            return true;
        }

        /// <summary>
        ///     The call that made the result has returned, but the database may not have been asked yet (a sync list). What
        ///     it took so far (loading child collections, say) is kept, and the clock stops until the sequence is enumerated.
        /// </summary>
        public void DatabaseReturned()
        {
            if (this.databaseStart != 0)
                this.carriedTicks += Stopwatch.GetTimestamp() - this.databaseStart;
            this.databaseStart = 0;
        }

        /// <summary>
        ///     The caller has just been handed the first row of a sequence. Everything before this was the database working
        ///     out its answer (and the first row crossing the wire); everything after it is reading the rest.
        /// </summary>
        public void FirstRowReturned()
        {
            if (this.firstRowSeen || this.databaseStart == 0)
                return;
            this.firstRowSeen = true;
            this.firstRowTicks = this.carriedTicks + (Stopwatch.GetTimestamp() - this.databaseStart);
        }

        /// <summary>The call into the database layer is over.</summary>
        public void DatabaseFinished()
        {
            if (this.databaseFinished)
                return;
            this.databaseFinished = true;
            this.databaseTicks = this.carriedTicks + (this.databaseStart != 0 ? Stopwatch.GetTimestamp() - this.databaseStart : 0);
            // A sequence with no rows never had a first row: all of its time was spent waiting for the answer.
            if (this.style == QueryExecutionStyle.Sequence && !this.firstRowSeen)
            {
                this.firstRowSeen = true;
                this.firstRowTicks = this.databaseTicks;
            }
        }

        /// <summary>The execution succeeded. <paramref name="result"/> is what the caller gets, used for the rows a write affected.</summary>
        public void Completed(object result)
        {
            this.DatabaseFinished();
            if (this.isNonQuery && result is int rows)
                this.rowsAffected = rows;
            this.Report(null);
        }

        /// <summary>The execution failed with <paramref name="exception"/>.</summary>
        public void Failed(Exception exception)
        {
            this.DatabaseFinished();
            this.Report(exception);
        }

        private void Report(Exception exception)
        {
            // An execution is reported once, whichever of the end-of-sequence, disposal or failure comes first.
            if (Interlocked.Exchange(ref this.reported, 1) != 0)
                return;

            var total = Stopwatch.GetTimestamp() - this.startTimestamp;
            var context = new QueryExecutingContext(this.expression, this.executor);
            var info = new QueryExecutionInfo(
                this.expression,
                context.Operation,
                context.EntityType,
                this.queryId,
                this.cacheHit,
                this.style,
                ToTimeSpan(this.compileTicks),
                ToTimeSpan(this.databaseTicks),
                ToTimeSpan(total),
                this.sql,
                exception is null ? this.rowsAffected : null,
                this.childQueryCount,
                exception,
                this.style == QueryExecutionStyle.Sequence && this.firstRowSeen ? ToTimeSpan(this.firstRowTicks) : (TimeSpan?)null);

            for (var i = 0; i < this.observers.Length; i++)
            {
                try
                {
                    this.observers[i].QueryExecuted(info);
                }
                catch (Exception ex)
                {
                    // Statistics must never break a query.
                    Trace.TraceError("An IQueryExecutionObserver threw and was ignored: " + ex);
                }
            }
        }

        private static TimeSpan ToTimeSpan(long stopwatchTicks)
            => TimeSpan.FromTicks((long)(stopwatchTicks * (TimeSpan.TicksPerSecond / (double)Stopwatch.Frequency)));
    }

    /// <summary>The synchronous twin of <see cref="ObservedAsyncEnumerable{T}"/>.</summary>
    internal sealed class ObservedEnumerable<T> : IEnumerable<T>
    {
        private readonly IEnumerable<T> inner;
        private readonly QueryObservation observation;

        public ObservedEnumerable(IEnumerable<T> inner, QueryObservation observation)
        {
            this.inner = inner;
            this.observation = observation;
        }

        public IEnumerator<T> GetEnumerator()
        {
            this.observation.DatabaseStarting();
            return new Enumerator(this.inner.GetEnumerator(), this.observation);
        }

        IEnumerator IEnumerable.GetEnumerator() => this.GetEnumerator();

        private sealed class Enumerator : IEnumerator<T>
        {
            private readonly IEnumerator<T> inner;
            private readonly QueryObservation observation;

            public Enumerator(IEnumerator<T> inner, QueryObservation observation)
            {
                this.inner = inner;
                this.observation = observation;
            }

            public T Current => this.inner.Current;

            object IEnumerator.Current => this.Current;

            public bool MoveNext()
            {
                try
                {
                    var hasRow = this.inner.MoveNext();
                    if (hasRow)
                        this.observation.FirstRowReturned();
                    else
                        this.observation.Completed(null);
                    return hasRow;
                }
                catch (Exception ex)
                {
                    this.observation.Failed(ex);
                    throw;
                }
            }

            public void Reset() => this.inner.Reset();

            public void Dispose()
            {
                try
                {
                    this.inner.Dispose();
                }
                finally
                {
                    // A no-op when the sequence already ran to its end or failed; the report of an early stop otherwise.
                    this.observation.Completed(null);
                }
            }
        }
    }

    /// <summary>
    ///     Wraps the sequence of a streamed query so that its execution is reported when the caller has read it to the end,
    ///     has failed, or has disposed it early.
    /// </summary>
    internal sealed class ObservedAsyncEnumerable<T> : IAsyncEnumerable<T>
    {
        private readonly IAsyncEnumerable<T> inner;
        private readonly QueryObservation observation;

        public ObservedAsyncEnumerable(IAsyncEnumerable<T> inner, QueryObservation observation)
        {
            this.inner = inner;
            this.observation = observation;
        }

        public IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = default)
        {
            this.observation.DatabaseStarting();
            return new Enumerator(this.inner.GetAsyncEnumerator(cancellationToken), this.observation);
        }

        private sealed class Enumerator : IAsyncEnumerator<T>
        {
            private readonly IAsyncEnumerator<T> inner;
            private readonly QueryObservation observation;

            public Enumerator(IAsyncEnumerator<T> inner, QueryObservation observation)
            {
                this.inner = inner;
                this.observation = observation;
            }

            public T Current => this.inner.Current;

            public async ValueTask<bool> MoveNextAsync()
            {
                try
                {
                    var hasRow = await this.inner.MoveNextAsync().ConfigureAwait(false);
                    if (hasRow)
                        this.observation.FirstRowReturned();
                    else
                        this.observation.Completed(null);
                    return hasRow;
                }
                catch (Exception ex)
                {
                    this.observation.Failed(ex);
                    throw;
                }
            }

            public async ValueTask DisposeAsync()
            {
                try
                {
                    await this.inner.DisposeAsync().ConfigureAwait(false);
                }
                finally
                {
                    // A no-op when the sequence already ran to its end or failed; the report of an early stop otherwise.
                    this.observation.Completed(null);
                }
            }
        }
    }
}
