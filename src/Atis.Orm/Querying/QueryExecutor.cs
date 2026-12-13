using Atis.Expressions;
using Atis.SqlExpressionEngine.Abstractions;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Atis.Orm.Abstractions;
using Atis.Orm.DataAccess;
namespace Atis.Orm.Querying
{
    public class QueryExecutor : IQueryExecutor
    {
        private readonly IDatabaseAdapter dbAdapter;
        private readonly ICompiledQueryCacheProvider queryCacheProvider;
        private readonly IQueryCompiler queryCompiler;
        private readonly IExpressionVariableValuesExtractor expressionVariableValuesExtractor;
        private readonly INavigationInitializer navigationInitializer;
        private readonly IQueryContext queryContext;

        private readonly IQueryExecutionInterceptor[] interceptors;
        private readonly IReflectionService reflectionService;
        private readonly IQueryExecutionObserver[] observers;
        private IAsyncQueryProvider uninterceptedProvider;

        public QueryExecutor(IDatabaseAdapter dbAdapter, ICompiledQueryCacheProvider queryCacheProvider, IQueryCompiler queryCompiler, IExpressionVariableValuesExtractor expressionVariableValuesExtractor, INavigationInitializer navigationInitializer, IQueryContext queryContext, IEnumerable<IQueryExecutionInterceptor> interceptors = null, IReflectionService reflectionService = null, IEnumerable<IQueryExecutionObserver> observers = null)
        {
            // Only used to build the queries an interceptor asks for (IQueryExecutingContext.AffectedRows),
            // so it is optional: an executor made by hand, with no interceptors, never needs it.
            this.reflectionService = reflectionService;
            this.interceptors = interceptors?.ToArray() ?? new IQueryExecutionInterceptor[0];
            this.observers = observers?.ToArray() ?? new IQueryExecutionObserver[0];
            this.queryContext = queryContext ?? throw new ArgumentNullException(nameof(queryContext));
            this.dbAdapter = dbAdapter ?? throw new ArgumentNullException(nameof(dbAdapter));
            this.queryCacheProvider = queryCacheProvider ?? throw new ArgumentNullException(nameof(queryCacheProvider));
            this.queryCompiler = queryCompiler ?? throw new ArgumentNullException(nameof(queryCompiler));
            this.expressionVariableValuesExtractor = expressionVariableValuesExtractor ?? throw new ArgumentNullException(nameof(expressionVariableValuesExtractor));
            this.navigationInitializer = navigationInitializer ?? throw new ArgumentNullException(nameof(navigationInitializer));
        }

        public virtual TResult Execute<TResult>(Expression expression)
        {
            this.RunInterceptors(expression);
            var observation = this.BeginObservation(expression, QueryExecutionStyle.Single);
            if (observation is null)
                return this.ExecuteCore<TResult>(expression, null);

            try
            {
                var result = this.ExecuteCore<TResult>(expression, observation);
                observation.DatabaseReturned();
                // A list comes back as a sequence that only calls the database when it is enumerated, so it
                // reports itself at the end of that; anything else has already run.
                if (observation.TryObserveSequence(result, out var observedSequence))
                    return observedSequence;
                observation.Completed(result);
                return result;
            }
            catch (Exception ex)
            {
                observation.Failed(ex);
                throw;
            }
        }

        private TResult ExecuteCore<TResult>(Expression expression, QueryObservation observation)
        {
            IExecutionContext executionContext = observation is null ? this.GetExecutionContext(expression) : this.GetExecutionContext(expression, observation);
            observation?.DatabaseStarting();
            if (executionContext.IsNonQuery)
            {
                var result = this.dbAdapter.ExecuteNonQuery(executionContext.Sql, executionContext.DbParameters);
                return (TResult)(object)result;
            }
            else if (executionContext is IChildAwareExecutionContext childAware)
            {
                // The child queries are read completely before the main query is opened, so no two readers are ever
                // open at once, and each main row finds its collections ready when its object is constructed.
                var childCollections = this.LoadChildCollections(childAware);
                return this.ExecuteOne<TResult>(expression, childAware.Sql, childAware.DbParameters, this.WrapWithNavigationInitializer(dr => childAware.ChildAwareElementFactory(dr, childCollections)));
            }
            else
            {
                return this.ExecuteOne<TResult>(expression, executionContext.Sql, executionContext.DbParameters, this.WrapWithNavigationInitializer(executionContext.ElementFactory));
            }
        }

        private enum RowRule { None, First, Single, SingleOrDefault }

        /// <summary>
        ///     Tells <c>Single</c> / <c>SingleOrDefault</c> (which must see every row the query returned, to
        ///     reject a second one) apart from everything else (which takes the first row and stops).
        ///     Only the outermost call counts; a <c>Single</c> nested in a sub query is the database's to enforce.
        /// </summary>
        private static RowRule GetRowRule(Expression expression)
        {
            if (expression is MethodCallExpression call && call.Method.DeclaringType == typeof(Queryable))
            {
                if (call.Method.Name == nameof(Queryable.First))
                    return RowRule.First;
                if (call.Method.Name == nameof(Queryable.Single))
                    return RowRule.Single;
                if (call.Method.Name == nameof(Queryable.SingleOrDefault))
                    return RowRule.SingleOrDefault;
            }
            return RowRule.None;
        }

        private TResult ExecuteOne<TResult>(Expression expression, string sql, IEnumerable<DbParameter> dbParameters, Func<IDataReader, object> elementFactory)
        {
            var mode = GetRowRule(expression);
            if (mode == RowRule.None)
                return this.dbAdapter.Execute<TResult>(sql, dbParameters, elementFactory);

            // The query asks for TOP 2, so this reads at most two rows.
            using (var rows = this.dbAdapter.ExecuteEnumerable<TResult>(sql, dbParameters, elementFactory).GetEnumerator())
            {
                if (!rows.MoveNext())
                {
                    if (mode == RowRule.Single || mode == RowRule.First)
                        throw new InvalidOperationException("Sequence contains no elements");
                    return default;
                }
                var only = rows.Current;
                if (mode == RowRule.First)
                    return only;
                if (rows.MoveNext())
                    throw new InvalidOperationException("Sequence contains more than one element");
                return only;
            }
        }

        private async Task<T> ExecuteOneAsync<T>(RowRule mode, IExecutionContext executionContext, CancellationToken cancellationToken)
        {
            IAsyncEnumerable<T> source;
            if (executionContext is IChildAwareExecutionContext childAware)
            {
                var childCollections = await this.LoadChildCollectionsAsync(childAware, cancellationToken).ConfigureAwait(false);
                source = this.dbAdapter.ExecuteEnumerableAsync<T>(childAware.Sql, childAware.DbParameters, this.WrapWithNavigationInitializer(dr => childAware.ChildAwareElementFactory(dr, childCollections)));
            }
            else
            {
                source = this.dbAdapter.ExecuteEnumerableAsync<T>(executionContext.Sql, executionContext.DbParameters, this.WrapWithNavigationInitializer(executionContext.ElementFactory));
            }

            var rows = source.GetAsyncEnumerator(cancellationToken);
            try
            {
                if (!await rows.MoveNextAsync().ConfigureAwait(false))
                {
                    if (mode == RowRule.Single || mode == RowRule.First)
                        throw new InvalidOperationException("Sequence contains no elements");
                    return default;
                }
                var only = rows.Current;
                if (mode == RowRule.First)
                    return only;
                if (await rows.MoveNextAsync().ConfigureAwait(false))
                    throw new InvalidOperationException("Sequence contains more than one element");
                return only;
            }
            finally
            {
                await rows.DisposeAsync().ConfigureAwait(false);
            }
        }

        private static readonly MethodInfo ExecuteTaskMethod = typeof(QueryExecutor).GetMethod(nameof(ExecuteTaskAsync), BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly MethodInfo ExecuteStreamMethod = typeof(QueryExecutor).GetMethod(nameof(ExecuteStream), BindingFlags.NonPublic | BindingFlags.Instance);

        /// <summary>
        ///     The caller gets <typeparamref name="TResult"/> back synchronously (a <c>Task&lt;T&gt;</c> or an
        ///     <c>IAsyncEnumerable&lt;T&gt;</c>), so the interceptors run inside it: awaited before the task does its
        ///     work, or on the first step of the sequence. A refusal therefore surfaces when the task is awaited or the
        ///     sequence is enumerated.
        /// </summary>
        public virtual TResult ExecuteAsync<TResult>(Expression expression, CancellationToken cancellationToken)
        {
            var resultType = typeof(TResult);
            if (resultType.IsGenericType)
            {
                var definition = resultType.GetGenericTypeDefinition();
                var elementType = resultType.GetGenericArguments()[0];
                if (definition == typeof(Task<>))
                    return (TResult)ExecuteTaskMethod.MakeGenericMethod(elementType).Invoke(this, new object[] { expression, cancellationToken });
                if (definition == typeof(IAsyncEnumerable<>))
                    return (TResult)ExecuteStreamMethod.MakeGenericMethod(elementType).Invoke(this, new object[] { expression });
            }
            throw new InvalidOperationException($"Expected TResult to be Task<T> or IAsyncEnumerable<T>, but got {resultType.Name}");
        }

        private async Task<T> ExecuteTaskAsync<T>(Expression expression, CancellationToken cancellationToken)
        {
            await this.RunInterceptorsAsync(expression, cancellationToken).ConfigureAwait(false);
            var rowRule = GetRowRule(expression);
            var observation = this.BeginObservation(expression, QueryExecutionStyle.Single);
            if (observation is null)
            {
                var plainContext = this.GetExecutionContext(expression);
                if (rowRule != RowRule.None && !plainContext.IsNonQuery)
                    return await this.ExecuteOneAsync<T>(rowRule, plainContext, cancellationToken).ConfigureAwait(false);
                return await this.ExecuteAsyncCore<Task<T>>(plainContext, cancellationToken).ConfigureAwait(false);
            }

            try
            {
                var executionContext = this.GetExecutionContext(expression, observation);
                observation.DatabaseStarting();
                var result = rowRule != RowRule.None && !executionContext.IsNonQuery
                    ? await this.ExecuteOneAsync<T>(rowRule, executionContext, cancellationToken).ConfigureAwait(false)
                    : await this.ExecuteAsyncCore<Task<T>>(executionContext, cancellationToken).ConfigureAwait(false);
                observation.Completed(result);
                return result;
            }
            catch (Exception ex)
            {
                observation.Failed(ex);
                throw;
            }
        }

        private IAsyncEnumerable<T> ExecuteStream<T>(Expression expression)
        {
            return new DeferredAsyncEnumerable<T>(async cancellationToken =>
            {
                await this.RunInterceptorsAsync(expression, cancellationToken).ConfigureAwait(false);
                var observation = this.BeginObservation(expression, QueryExecutionStyle.Sequence);
                if (observation is null)
                {
                    var plainContext = this.GetExecutionContext(expression);
                    return this.ExecuteAsyncCore<IAsyncEnumerable<T>>(plainContext, cancellationToken);
                }

                try
                {
                    var executionContext = this.GetExecutionContext(expression, observation);
                    // The sequence reports itself when the caller has read it to the end, stopped, or failed.
                    return new ObservedAsyncEnumerable<T>(this.ExecuteAsyncCore<IAsyncEnumerable<T>>(executionContext, cancellationToken), observation);
                }
                catch (Exception ex)
                {
                    observation.Failed(ex);
                    throw;
                }
            });
        }

        private TResult ExecuteAsyncCore<TResult>(IExecutionContext executionContext, CancellationToken cancellationToken)
        {
            if (executionContext.IsNonQuery)
            {
                var result = this.dbAdapter.ExecuteNonQueryAsync(executionContext.Sql, executionContext.DbParameters, cancellationToken);
                return (TResult)(object)result;
            }
            else if (executionContext is IChildAwareExecutionContext childAware)
            {
                return this.ExecuteChildAwareAsync<TResult>(childAware, cancellationToken);
            }
            else
            {
                return this.dbAdapter.ExecuteAsync<TResult>(executionContext.Sql, executionContext.DbParameters, this.WrapWithNavigationInitializer(executionContext.ElementFactory), cancellationToken);
            }
        }


        private static readonly MethodInfo OpenStreamChildAwareMethod = typeof(QueryExecutor).GetMethod(nameof(StreamChildAware), BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly MethodInfo OpenTaskChildAwareMethod = typeof(QueryExecutor).GetMethod(nameof(TaskChildAwareAsync), BindingFlags.NonPublic | BindingFlags.Instance);

        /// <summary>
        ///     Async execution of a query with child collections. The child queries cannot be awaited here because the
        ///     caller gets <typeparamref name="TResult"/> back synchronously (an <c>IAsyncEnumerable&lt;T&gt;</c> or a
        ///     <c>Task&lt;T&gt;</c>), so the loading is deferred into it.
        /// </summary>
        private TResult ExecuteChildAwareAsync<TResult>(IChildAwareExecutionContext childAware, CancellationToken cancellationToken)
        {
            var resultType = typeof(TResult);
            if (resultType.IsGenericType)
            {
                var definition = resultType.GetGenericTypeDefinition();
                var elementType = resultType.GetGenericArguments()[0];
                if (definition == typeof(IAsyncEnumerable<>))
                    return (TResult)OpenStreamChildAwareMethod.MakeGenericMethod(elementType).Invoke(this, new object[] { childAware });
                if (definition == typeof(Task<>))
                    return (TResult)OpenTaskChildAwareMethod.MakeGenericMethod(elementType).Invoke(this, new object[] { childAware, cancellationToken });
            }
            throw new InvalidOperationException($"Expected TResult to be Task<T> or IAsyncEnumerable<T>, but got {resultType.Name}");
        }

        private IAsyncEnumerable<T> StreamChildAware<T>(IChildAwareExecutionContext childAware)
        {
            return new DeferredAsyncEnumerable<T>(async cancellationToken =>
            {
                var childCollections = await this.LoadChildCollectionsAsync(childAware, cancellationToken).ConfigureAwait(false);
                return this.dbAdapter.ExecuteAsync<IAsyncEnumerable<T>>(childAware.Sql, childAware.DbParameters, this.WrapWithNavigationInitializer(dr => childAware.ChildAwareElementFactory(dr, childCollections)), cancellationToken);
            });
        }

        private async Task<T> TaskChildAwareAsync<T>(IChildAwareExecutionContext childAware, CancellationToken cancellationToken)
        {
            var childCollections = await this.LoadChildCollectionsAsync(childAware, cancellationToken).ConfigureAwait(false);
            return await this.dbAdapter.ExecuteAsync<Task<T>>(childAware.Sql, childAware.DbParameters, this.WrapWithNavigationInitializer(dr => childAware.ChildAwareElementFactory(dr, childCollections)), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        ///     Runs every child query and reads it completely, grouping its rows by the link value of their parent.
        /// </summary>
        protected virtual ChildCollections LoadChildCollections(IChildAwareExecutionContext childAware)
        {
            var childCollections = new ChildCollections(childAware.ChildQueries.Count);
            for (var i = 0; i < childAware.ChildQueries.Count; i++)
            {
                var childQuery = childAware.ChildQueries[i];
                if (childQuery is null)
                    continue;
                var rows = this.dbAdapter.ExecuteEnumerable<ChildRow>(childQuery.Sql, childQuery.DbParameters, this.WrapChildRowFactory(childQuery.ElementFactory));
                foreach (var row in rows)
                    childCollections.Add(i, row);
            }
            return childCollections;
        }

        /// <summary>The asynchronous <see cref="LoadChildCollections"/>.</summary>
        protected virtual async Task<ChildCollections> LoadChildCollectionsAsync(IChildAwareExecutionContext childAware, CancellationToken cancellationToken)
        {
            var childCollections = new ChildCollections(childAware.ChildQueries.Count);
            for (var i = 0; i < childAware.ChildQueries.Count; i++)
            {
                var childQuery = childAware.ChildQueries[i];
                if (childQuery is null)
                    continue;
                var rows = this.dbAdapter.ExecuteEnumerableAsync<ChildRow>(childQuery.Sql, childQuery.DbParameters, this.WrapChildRowFactory(childQuery.ElementFactory));
                var enumerator = rows.GetAsyncEnumerator(cancellationToken);
                try
                {
                    while (await enumerator.MoveNextAsync().ConfigureAwait(false))
                        childCollections.Add(i, enumerator.Current);
                }
                finally
                {
                    await enumerator.DisposeAsync().ConfigureAwait(false);
                }
            }
            return childCollections;
        }

        /// <summary>
        ///     The child items are entities like any other, so their lazy navigation properties are initialized too.
        /// </summary>
        protected virtual Func<IDataReader, object> WrapChildRowFactory(Func<IDataReader, object> rowFactory)
        {
            return dr =>
            {
                var row = (ChildRow)rowFactory(dr);
                this.navigationInitializer.Initialize(row.Item);
                return row;
            };
        }

        /// <inheritdoc/>
        public virtual IDbReaderSession OpenReader(Expression expression, Func<IDataReader, object> elementFactory)
        {
            if (elementFactory is null)
                throw new ArgumentNullException(nameof(elementFactory));

            this.RunInterceptors(expression);
            var observation = this.BeginObservation(expression, QueryExecutionStyle.Reader);
            if (observation is null)
            {
                var plainContext = this.GetExecutionContext(expression);
                return this.dbAdapter.OpenReader(plainContext.Sql, plainContext.DbParameters, elementFactory);
            }

            try
            {
                var executionContext = this.GetExecutionContext(expression, observation);
                observation.DatabaseStarting();
                // No navigation initializer: the caller's factory does not build an entity, so there are no
                // navigation properties to initialize and nothing for the wrapper to do but add a delegate.
                var session = this.dbAdapter.OpenReader(executionContext.Sql, executionContext.DbParameters, elementFactory);
                observation.Completed(null);
                return session;
            }
            catch (Exception ex)
            {
                observation.Failed(ex);
                throw;
            }
        }

        /// <inheritdoc/>
        public virtual async Task<IDbReaderSession> OpenReaderAsync(Expression expression, Func<IDataReader, object> elementFactory, CancellationToken cancellationToken)
        {
            if (elementFactory is null)
                throw new ArgumentNullException(nameof(elementFactory));

            await this.RunInterceptorsAsync(expression, cancellationToken).ConfigureAwait(false);
            var observation = this.BeginObservation(expression, QueryExecutionStyle.Reader);
            if (observation is null)
            {
                var plainContext = this.GetExecutionContext(expression);
                return await this.dbAdapter.OpenReaderAsync(plainContext.Sql, plainContext.DbParameters, elementFactory, cancellationToken).ConfigureAwait(false);
            }

            try
            {
                var executionContext = this.GetExecutionContext(expression, observation);
                observation.DatabaseStarting();
                var session = await this.dbAdapter.OpenReaderAsync(executionContext.Sql, executionContext.DbParameters, elementFactory, cancellationToken).ConfigureAwait(false);
                observation.Completed(null);
                return session;
            }
            catch (Exception ex)
            {
                observation.Failed(ex);
                throw;
            }
        }

        /// <summary>
        ///     Wraps the (singleton-cached) element factory so that each materialized object has its
        ///     lazy navigation properties initialized via the scoped <see cref="INavigationInitializer"/>.
        ///     The wrapper only constructs lazy queries/delegates (no DB I/O), so it is safe to run while
        ///     the parent reader is open.
        /// </summary>
        protected virtual Func<IDataReader, object> WrapWithNavigationInitializer(Func<IDataReader, object> elementFactory)
        {
            return dr =>
            {
                var obj = elementFactory(dr);
                this.navigationInitializer.Initialize(obj);
                return obj;
            };
        }

        /// <summary>
        ///     The synchronous form of <see cref="RunInterceptorsAsync"/>, for synchronous executions: every interceptor runs
        ///     its synchronous <see cref="IQueryExecutionInterceptor.QueryExecuting"/>, so nothing blocks on an asynchronous
        ///     method (which could deadlock under a synchronization context).
        /// </summary>
        private void RunInterceptors(Expression expression)
        {
            if (this.interceptors.Length == 0)
                return;
            var interception = new QueryExecutingContext(expression, this);
            for (var i = 0; i < this.interceptors.Length; i++)
                this.interceptors[i].QueryExecuting(interception);
        }

        /// <summary>
        ///     Runs the interceptors for an asynchronous execution, awaiting those that are asynchronous. Every path calls an interceptor step before
        ///     <see cref="GetExecutionContext"/>, so a refused query is never compiled or cached, and the
        ///     interceptors see the same thing on a cache miss as on a hit. An interceptor that is
        ///     asynchronous is awaited, any other runs its synchronous method.
        /// </summary>
        private async Task RunInterceptorsAsync(Expression expression, CancellationToken cancellationToken)
        {
            if (this.interceptors.Length == 0)
                return;
            var interception = new QueryExecutingContext(expression, this);
            for (var i = 0; i < this.interceptors.Length; i++)
            {
                if (this.interceptors[i] is IAsyncQueryExecutionInterceptor asyncInterceptor)
                    await asyncInterceptor.QueryExecutingAsync(interception, cancellationToken).ConfigureAwait(false);
                else
                    this.interceptors[i].QueryExecuting(interception);
            }
        }

        /// <summary>
        ///     A copy of this executor that runs no interceptors. It serves the queries an interceptor makes of
        ///     its own (<see cref="IQueryExecutingContext"/>), which must not be intercepted again. It shares the
        ///     database adapter, so those queries run on the same connection and transaction. Override it in a
        ///     derived executor to hand out a copy of the derived type.
        /// </summary>
        protected virtual QueryExecutor CreateUninterceptedExecutor()
        {
            return new QueryExecutor(this.dbAdapter, this.queryCacheProvider, this.queryCompiler, this.expressionVariableValuesExtractor, this.navigationInitializer, this.queryContext, null, this.reflectionService);
        }

        /// <summary>
        ///     A query that executes without interception: <paramref name="expression"/> over the entity, or the
        ///     whole table when it is <c>null</c>. The unintercepted executor is made the first time it is needed.
        /// </summary>
        internal IQueryable<TEntity> CreateUninterceptedQuery<TEntity>(Expression expression)
        {
            if (this.reflectionService is null)
                throw new InvalidOperationException("This executor was created without a reflection service, so it cannot build queries for an interceptor.");
            if (this.uninterceptedProvider is null)
                this.uninterceptedProvider = new OrmQueryProvider(this.reflectionService, this.CreateUninterceptedExecutor());
            return expression is null
                ? new OrmQueryable<TEntity>(this.uninterceptedProvider)
                : new OrmQueryable<TEntity>(this.uninterceptedProvider, expression);
        }

        /// <summary>Compiles (or finds) the query and binds its values; the interceptors have already run.</summary>
        protected virtual IExecutionContext GetExecutionContext(Expression expression)
            => this.GetExecutionContext(expression, null);

        /// <summary>
        ///     The body of <see cref="GetExecutionContext(Expression)"/>. With an <paramref name="observation"/> it also times the
        ///     compile and tells the observation what it found; without one it does nothing extra.
        /// </summary>
        private IExecutionContext GetExecutionContext(Expression expression, QueryObservation observation)
        {
            var lookupStart = observation is null ? 0 : Stopwatch.GetTimestamp();
            ICompiledQuery compiledQuery = this.GetOrAddCompiledQuery(expression, out bool cacheHit);
            // On a hit the lookup is not worth reporting; on a miss it is the translation and compile.
            var compileTicks = observation is null || cacheHit ? 0 : Stopwatch.GetTimestamp() - lookupStart;
            IReadOnlyDictionary<string, object> parameterValuesByIdentity = null;
            if (cacheHit)
            {
                // Always the original tree, never a re-preprocessed one. Values are rebound by identity, so
                // the variable nodes preprocessing would add, drop or reorder are irrelevant here; and any
                // parameter the original tree cannot satisfy falls back to its translation-time value in
                // CompiledQueryBase.ResolveValue, i.e. behaves as a literal frozen at the first compile.
                parameterValuesByIdentity = this.expressionVariableValuesExtractor.ExtractVariableValuesByIdentity(expression);
            }
            IExecutionContext executionContext = compiledQuery.GetExecutionContext(parameterValuesByIdentity, useInitialValues: !cacheHit, queryContext: this.queryContext);
            observation?.Prepared(cacheHit, compileTicks, compiledQuery, executionContext);
            return executionContext;
        }

        /// <summary>
        ///     Starts noting down one execution for the observers, or returns <c>null</c> when there are none, in which case
        ///     nothing is timed or allocated.
        /// </summary>
        private QueryObservation BeginObservation(Expression expression, QueryExecutionStyle style)
        {
            return this.observers.Length == 0 ? null : new QueryObservation(this, this.observers, expression, style);
        }

        protected virtual ICompiledQuery GetOrAddCompiledQuery(Expression expression, out bool cacheHit)
        {
            if (!this.queryCacheProvider.TryGet(expression, out ICompiledQuery compiledQuery))
            {
                compiledQuery = this.queryCompiler.Compile(expression);
                this.queryCacheProvider.Add(expression, compiledQuery);
                cacheHit = false;
            }
            else
            {
                cacheHit = true;
            }
            return compiledQuery;
        }
    }
}
