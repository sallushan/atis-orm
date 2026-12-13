using System;

namespace Atis.Orm.Abstractions
{
    /// <summary>How the result of a query reaches the caller, which decides what the times in <see cref="QueryExecutionInfo"/> cover.</summary>
    public enum QueryExecutionStyle
    {
        /// <summary>
        ///     One result: a scalar, <c>First</c>, <c>Count</c>, <c>Any</c>, or the rows affected by a write.
        ///     <see cref="QueryExecutionInfo.DatabaseTime"/> is the time for the database to answer.
        /// </summary>
        Single,

        /// <summary>
        ///     A sequence of rows, which is how every list query is read, synchronous or asynchronous. The database is called
        ///     when the caller asks for the first row, and the observer is told when the caller has read the last one, has
        ///     failed, or has stopped early. <see cref="QueryExecutionInfo.DatabaseTime"/> is then the time from the first
        ///     request to the end: for <c>ToList</c>, <c>ToListAsync</c> and the like that is the cost of the query, but for a
        ///     loop that does work on each row it <strong>also includes that work</strong>. A sequence read more than once is
        ///     reported for its first reading only.
        /// </summary>
        Sequence,

        /// <summary>
        ///     The caller asked for an open reader (for streaming a large column). The observer is told as soon as the reader is
        ///     open, so <see cref="QueryExecutionInfo.DatabaseTime"/> is only the time to open it, not to read it.
        /// </summary>
        Reader,
    }

    /// <summary>
    ///     What an <see cref="IQueryExecutionObserver"/> is told about one finished execution. A struct, so reporting
    ///     does not allocate.
    /// </summary>
    public readonly struct QueryExecutionInfo
    {
        /// <summary>Creates the record. Made by the executor; public so an observer can be tested.</summary>
        public QueryExecutionInfo(
            System.Linq.Expressions.Expression expression,
            QueryOperation operation,
            Type entityType,
            string queryId,
            bool cacheHit,
            QueryExecutionStyle style,
            TimeSpan compileTime,
            TimeSpan databaseTime,
            TimeSpan totalTime,
            string sql,
            int? rowsAffected,
            int childQueryCount,
            Exception exception,
            TimeSpan? firstRowTime = null)
        {
            this.FirstRowTime = firstRowTime;
            this.Expression = expression;
            this.Operation = operation;
            this.EntityType = entityType;
            this.QueryId = queryId;
            this.CacheHit = cacheHit;
            this.Style = style;
            this.CompileTime = compileTime;
            this.DatabaseTime = databaseTime;
            this.TotalTime = totalTime;
            this.Sql = sql;
            this.RowsAffected = rowsAffected;
            this.ChildQueryCount = childQueryCount;
            this.Exception = exception;
        }

        /// <summary>The expression exactly as the caller built it.</summary>
        public System.Linq.Expressions.Expression Expression { get; }

        /// <summary>What the query does.</summary>
        public QueryOperation Operation { get; }

        /// <summary>The entity a write targets; <c>null</c> for a select.</summary>
        public Type EntityType { get; }

        /// <summary>
        ///     Identifies the query by what it is: 32 hex characters hashed from the command text. Every execution of the same
        ///     query shape has the same id, whatever values it ran with, and so does every server and every restart, so it is
        ///     safe to store in one analytics database that many servers write to. <strong>Group statistics by this</strong>,
        ///     not by <see cref="Sql"/>: an IN list or a null comparison can render different SQL for one query.
        ///     The id changes if the ORM or the model changes the SQL it writes for the query. <c>null</c> when the query never
        ///     reached the cache (it failed before).
        /// </summary>
        public string QueryId { get; }

        /// <summary>
        ///     <c>true</c> when the compiled query was found in the cache, <c>false</c> when this execution had to translate
        ///     and compile it. Compare the two to see what compiling costs.
        /// </summary>
        public bool CacheHit { get; }

        /// <summary>How the result reached the caller; see <see cref="QueryExecutionStyle"/> for what the times then mean.</summary>
        public QueryExecutionStyle Style { get; }

        /// <summary>Time spent translating and compiling the query. <see cref="TimeSpan.Zero"/> on a cache hit.</summary>
        public TimeSpan CompileTime { get; }

        /// <summary>
        ///     Time spent in the database call, from sending the command until its result was read (for a query with child
        ///     collections, the child queries as well). See <see cref="Style"/>.
        /// </summary>
        public TimeSpan DatabaseTime { get; }

        /// <summary>
        ///     For a <see cref="QueryExecutionStyle.Sequence"/> only: how long it took, within <see cref="DatabaseTime"/>, for
        ///     the first row to reach the caller. A long time here means the database spent it working out the answer (a sort,
        ///     a group, a bad plan, a lock): look at the query plan and the indexes. <c>DatabaseTime - FirstRowTime</c> is the
        ///     time spent reading the rest, which is the size of the result, the network, and, in a <c>foreach</c>, the
        ///     caller's own work per row: look at the row count and the columns. A sequence with no rows reports its whole
        ///     <see cref="DatabaseTime"/> here, and so does one that failed before its first row. <c>null</c> for the other
        ///     styles.
        /// </summary>
        public TimeSpan? FirstRowTime { get; }

        /// <summary>
        ///     Everything the ORM did for this execution, from after the interceptors passed it until it finished: cache
        ///     lookup, compile, binding values, <see cref="DatabaseTime"/>, and building the objects. The interceptors' own
        ///     time is not in it.
        /// </summary>
        public TimeSpan TotalTime { get; }

        /// <summary>The SQL that ran. For a query with child collections, the main query's SQL. <c>null</c> if the query failed before it was built.</summary>
        public string Sql { get; }

        /// <summary>The number of rows an insert, update or delete affected; <c>null</c> for anything else, and for a failed write.</summary>
        public int? RowsAffected { get; }

        /// <summary>How many extra queries were run to load child collections; <c>0</c> for an ordinary query.</summary>
        public int ChildQueryCount { get; }

        /// <summary>The exception the execution ended with, or <c>null</c> when it succeeded.</summary>
        public Exception Exception { get; }
    }

    /// <summary>
    ///     <para>
    ///         Told about every query once it has finished, so a consumer can build statistics: which query is slow,
    ///         what compiling costs against running from the cache, how often a query runs. Unlike a command log it
    ///         knows about the compiled-query cache and groups executions by <see cref="QueryExecutionInfo.QueryId"/>.
    ///     </para>
    ///     <para>
    ///         It <em>observes only</em>: it cannot refuse or change the query (see <see cref="IQueryExecutionInterceptor"/>
    ///         for that). A query an interceptor refused never ran, so it is not reported. The queries an interceptor makes
    ///         of its own through <see cref="IQueryExecutingContext"/> are not reported either.
    ///     </para>
    ///     <para>
    ///         <strong>Keep it cheap and quick.</strong> It is called on the thread that ran the query, before the caller gets its
    ///         result back. Add to a counter or put a record on a queue and return; do the heavy work elsewhere. An exception
    ///         it throws is swallowed (and written to <see cref="System.Diagnostics.Trace"/>) so that a broken statistics hook
    ///         never breaks a query. With no observer registered the ORM does no timing at all.
    ///     </para>
    ///     <para>
    ///         Implementations are <strong>scoped</strong> like interceptors: one per context, so it can read who is calling
    ///         (the current request, the user) when it is created and tag the records with it. Several can be registered.
    ///         Register with <see cref="OrmServiceBuilder.AddQueryExecutionObserver{TImplementation}"/>, or add a short one with
    ///         <c>OnQueryExecuted</c>.
    ///     </para>
    /// </summary>
    public interface IQueryExecutionObserver
    {
        /// <summary>Called once for each execution that reached the database layer, whether it succeeded (<see cref="QueryExecutionInfo.Exception"/> is <c>null</c>) or failed.</summary>
        void QueryExecuted(QueryExecutionInfo info);
    }
}
