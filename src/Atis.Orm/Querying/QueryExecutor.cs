using Atis.Expressions;
using Atis.SqlExpressionEngine.Abstractions;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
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
        private IAsyncQueryProvider uninterceptedProvider;

        public QueryExecutor(IDatabaseAdapter dbAdapter, ICompiledQueryCacheProvider queryCacheProvider, IQueryCompiler queryCompiler, IExpressionVariableValuesExtractor expressionVariableValuesExtractor, INavigationInitializer navigationInitializer, IQueryContext queryContext, IEnumerable<IQueryExecutionInterceptor> interceptors = null, IReflectionService reflectionService = null)
        {
            // Only used to build the queries an interceptor asks for (IQueryExecutingContext.AffectedRows),
            // so it is optional: an executor made by hand, with no interceptors, never needs it.
            this.reflectionService = reflectionService;
            this.interceptors = interceptors?.ToArray() ?? new IQueryExecutionInterceptor[0];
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
            IExecutionContext executionContext = this.GetExecutionContext(expression);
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
                return this.dbAdapter.Execute<TResult>(childAware.Sql, childAware.DbParameters, this.WrapWithNavigationInitializer(dr => childAware.ChildAwareElementFactory(dr, childCollections)));
            }
            else
            {
                return this.dbAdapter.Execute<TResult>(executionContext.Sql, executionContext.DbParameters, this.WrapWithNavigationInitializer(executionContext.ElementFactory));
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
            var executionContext = this.GetExecutionContext(expression);
            return await this.ExecuteAsyncCore<Task<T>>(executionContext, cancellationToken).ConfigureAwait(false);
        }

        private IAsyncEnumerable<T> ExecuteStream<T>(Expression expression)
        {
            return new DeferredAsyncEnumerable<T>(async cancellationToken =>
            {
                await this.RunInterceptorsAsync(expression, cancellationToken).ConfigureAwait(false);
                var executionContext = this.GetExecutionContext(expression);
                return this.ExecuteAsyncCore<IAsyncEnumerable<T>>(executionContext, cancellationToken);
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
            var executionContext = this.GetExecutionContext(expression);
            // No navigation initializer: the caller's factory does not build an entity, so there are no
            // navigation properties to initialize and nothing for the wrapper to do but add a delegate.
            return this.dbAdapter.OpenReader(executionContext.Sql, executionContext.DbParameters, elementFactory);
        }

        /// <inheritdoc/>
        public virtual async Task<IDbReaderSession> OpenReaderAsync(Expression expression, Func<IDataReader, object> elementFactory, CancellationToken cancellationToken)
        {
            if (elementFactory is null)
                throw new ArgumentNullException(nameof(elementFactory));

            await this.RunInterceptorsAsync(expression, cancellationToken).ConfigureAwait(false);
            var executionContext = this.GetExecutionContext(expression);
            return await this.dbAdapter.OpenReaderAsync(executionContext.Sql, executionContext.DbParameters, elementFactory, cancellationToken).ConfigureAwait(false);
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
        {
            ICompiledQuery compiledQuery = this.GetOrAddCompiledQuery(expression, out bool cacheHit);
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
            return executionContext;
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
