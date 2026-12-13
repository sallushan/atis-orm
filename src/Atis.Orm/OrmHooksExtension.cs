using Atis.Orm.Abstractions;
using Atis.Orm.DataAccess;
using Atzonix.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Atis.Orm
{
    /// <summary>
    ///     <para>
    ///         Carries the save hooks a context was given with <c>OnBeforeEntitySave</c> / <c>OnAfterEntitySave</c>.
    ///     </para>
    ///     <para>
    ///         Like the logging extension, it keeps the hooks themselves out of the shared service provider: the
    ///         provider only learns that this kind of extension exists (which is part of its cache key), and each
    ///         context's own hook is made from the hooks held by <em>that context's</em> configuration. So two contexts
    ///         that give different methods share one provider and never see each other's.
    ///     </para>
    /// </summary>
    public sealed class EntitySaveHooksExtension : IServiceContextExtension
    {
        private readonly List<IEntitySaveInterceptor> hooks = new List<IEntitySaveInterceptor>();

        internal void Add(IEntitySaveInterceptor hook) => this.hooks.Add(hook);

        /// <inheritdoc />
        public void AddServices(IServiceCollection services)
        {
            new OrmServiceBuilder(services).AddEntitySaveInterceptor(
                provider => new ConfiguredEntitySaveInterceptor(provider.GetContextExtension<EntitySaveHooksExtension>().hooks.ToArray()));
        }
    }

    /// <summary>The query hook twin of <see cref="EntitySaveHooksExtension"/>, for <c>OnQueryExecuting</c>.</summary>
    public sealed class QueryExecutionHooksExtension : IServiceContextExtension
    {
        private readonly List<QueryHook> hooks = new List<QueryHook>();

        internal void Add(QueryHook hook) => this.hooks.Add(hook);

        /// <inheritdoc />
        public void AddServices(IServiceCollection services)
        {
            new OrmServiceBuilder(services).AddQueryExecutionInterceptor(provider =>
            {
                var hooks = provider.GetContextExtension<QueryExecutionHooksExtension>().hooks.ToArray();
                // An asynchronous execution only changes how it runs its hooks (see IAsyncQueryExecutionInterceptor)
                // when one of them has to be awaited, so a context with only plain methods keeps the old behaviour.
                return hooks.Any(x => x.Async != null)
                    ? (IQueryExecutionInterceptor)new ConfiguredAsyncQueryInterceptor(hooks)
                    : new ConfiguredQueryInterceptor(hooks);
            });
        }
    }

    /// <summary>The finished-query twin of <see cref="QueryExecutionHooksExtension"/>, for <c>OnQueryExecuted</c>.</summary>
    public sealed class QueryExecutedHooksExtension : IServiceContextExtension
    {
        private readonly List<Action<QueryExecutionInfo>> hooks = new List<Action<QueryExecutionInfo>>();

        internal void Add(Action<QueryExecutionInfo> hook) => this.hooks.Add(hook);

        /// <inheritdoc />
        public void AddServices(IServiceCollection services)
        {
            new OrmServiceBuilder(services).AddQueryExecutionObserver(
                provider => new ConfiguredQueryObserver(provider.GetContextExtension<QueryExecutedHooksExtension>().hooks.ToArray()));
        }
    }

    /// <summary>The one observer a context gets for all the <c>OnQueryExecuted</c> methods it was configured with.</summary>
    internal sealed class ConfiguredQueryObserver : IQueryExecutionObserver
    {
        private readonly Action<QueryExecutionInfo>[] hooks;

        public ConfiguredQueryObserver(Action<QueryExecutionInfo>[] hooks)
        {
            this.hooks = hooks;
        }

        public void QueryExecuted(QueryExecutionInfo info)
        {
            for (var i = 0; i < this.hooks.Length; i++)
                this.hooks[i](info);
        }
    }

    internal sealed class QueryHook
    {
        public QueryHook(Action<IQueryExecutingContext> sync, Func<IQueryExecutingContext, CancellationToken, Task> async)
        {
            this.Sync = sync;
            this.Async = async;
        }

        public Action<IQueryExecutingContext> Sync { get; }
        public Func<IQueryExecutingContext, CancellationToken, Task> Async { get; }
    }

    /// <summary>
    ///     A hook made of two methods for one kind of entity. This is the typed base class used the way the user
    ///     of the fluent methods would have used it: the methods are handed in instead of overridden.
    /// </summary>
    internal sealed class DelegateEntitySaveInterceptor<TEntity> : EntitySaveInterceptor<TEntity>
    {
        private readonly Func<TEntity, EntitySaveContext, CancellationToken, Task> before;
        private readonly Func<TEntity, EntitySaveContext, CancellationToken, Task> after;

        public DelegateEntitySaveInterceptor(
            Func<TEntity, EntitySaveContext, CancellationToken, Task> before,
            Func<TEntity, EntitySaveContext, CancellationToken, Task> after)
        {
            this.before = before;
            this.after = after;
        }

        protected override Task BeforeSaveAsync(TEntity entity, EntitySaveContext context, CancellationToken cancellationToken)
            => this.before is null ? Task.CompletedTask : this.before(entity, context, cancellationToken);

        protected override Task AfterSaveAsync(TEntity entity, EntitySaveContext context, CancellationToken cancellationToken)
            => this.after is null ? Task.CompletedTask : this.after(entity, context, cancellationToken);
    }

    /// <summary>The one hook a context gets for all the methods it was configured with, run in the order they were added.</summary>
    internal sealed class ConfiguredEntitySaveInterceptor : IAsyncEntitySaveInterceptor
    {
        private readonly IEntitySaveInterceptor[] hooks;

        public ConfiguredEntitySaveInterceptor(IEntitySaveInterceptor[] hooks)
        {
            this.hooks = hooks;
        }

        public void BeforeSave(EntitySaveContext context)
        {
            for (var i = 0; i < this.hooks.Length; i++)
                this.hooks[i].BeforeSave(context);
        }

        public void AfterSave(EntitySaveContext context)
        {
            for (var i = 0; i < this.hooks.Length; i++)
                this.hooks[i].AfterSave(context);
        }

        public async Task BeforeSaveAsync(EntitySaveContext context, CancellationToken cancellationToken)
        {
            for (var i = 0; i < this.hooks.Length; i++)
            {
                if (this.hooks[i] is IAsyncEntitySaveInterceptor asyncHook)
                    await asyncHook.BeforeSaveAsync(context, cancellationToken).ConfigureAwait(false);
                else
                    this.hooks[i].BeforeSave(context);
            }
        }

        public async Task AfterSaveAsync(EntitySaveContext context, CancellationToken cancellationToken)
        {
            for (var i = 0; i < this.hooks.Length; i++)
            {
                if (this.hooks[i] is IAsyncEntitySaveInterceptor asyncHook)
                    await asyncHook.AfterSaveAsync(context, cancellationToken).ConfigureAwait(false);
                else
                    this.hooks[i].AfterSave(context);
            }
        }
    }

    /// <summary>The query hooks of a context that are all plain methods.</summary>
    internal class ConfiguredQueryInterceptor : IQueryExecutionInterceptor
    {
        private readonly QueryHook[] hooks;

        public ConfiguredQueryInterceptor(QueryHook[] hooks)
        {
            this.hooks = hooks;
        }

        public void QueryExecuting(IQueryExecutingContext context)
        {
            for (var i = 0; i < this.hooks.Length; i++)
            {
                var hook = this.hooks[i];
                if (hook.Sync != null)
                    hook.Sync(context);
                else
                    hook.Async(context, CancellationToken.None).GetAwaiter().GetResult();
            }
        }
    }

    /// <summary>The query hooks of a context when at least one of them has to be awaited.</summary>
    internal sealed class ConfiguredAsyncQueryInterceptor : ConfiguredQueryInterceptor, IAsyncQueryExecutionInterceptor
    {
        private readonly QueryHook[] hooks;

        public ConfiguredAsyncQueryInterceptor(QueryHook[] hooks) : base(hooks)
        {
            this.hooks = hooks;
        }

        public async Task QueryExecutingAsync(IQueryExecutingContext context, CancellationToken cancellationToken)
        {
            for (var i = 0; i < this.hooks.Length; i++)
            {
                var hook = this.hooks[i];
                if (hook.Async != null)
                    await hook.Async(context, cancellationToken).ConfigureAwait(false);
                else
                    hook.Sync(context);
            }
        }
    }

    /// <summary>
    ///     Short hooks written as one method, added to a context's configuration. For several related hooks, or one that
    ///     needs services of its own, write a class instead (<see cref="EntitySaveInterceptor{TEntity}"/>,
    ///     <see cref="IQueryExecutionInterceptor"/>) and register it with <see cref="OrmServiceBuilder"/>. Both kinds can be
    ///     used together; every hook runs, in the order they were registered, the methods of a configuration as one group.
    /// </summary>
    public static class OrmHooksConfigurationExtensions
    {
        /// <summary>
        ///     Runs <paramref name="hook"/> before a <typeparamref name="TEntity"/> is saved with <c>SaveEntity</c>, with
        ///     the entity still changeable: what the hook changes is what is written. Throw to stop the save. The
        ///     <see cref="EntitySaveContext"/> says what the save does (<see cref="EntitySaveContext.State"/>).
        /// </summary>
        public static DataContextConfiguration OnBeforeEntitySave<TEntity>(
            this DataContextConfiguration config, Action<TEntity, EntitySaveContext> hook)
        {
            if (hook is null)
                throw new ArgumentNullException(nameof(hook));
            return AddEntityHook(config, new DelegateEntitySaveInterceptor<TEntity>(
                (entity, context, _) => { hook(entity, context); return Task.CompletedTask; }, null));
        }

        /// <summary>The asynchronous <see cref="OnBeforeEntitySave{TEntity}(DataContextConfiguration, Action{TEntity, EntitySaveContext})"/>; an asynchronous save awaits it.</summary>
        public static DataContextConfiguration OnBeforeEntitySave<TEntity>(
            this DataContextConfiguration config, Func<TEntity, EntitySaveContext, CancellationToken, Task> hook)
        {
            if (hook is null)
                throw new ArgumentNullException(nameof(hook));
            return AddEntityHook(config, new DelegateEntitySaveInterceptor<TEntity>(hook, null));
        }

        /// <summary>
        ///     Runs <paramref name="hook"/> after a <typeparamref name="TEntity"/> was saved and the write verified, with
        ///     the values the database generated (an identity, a computed column) already on the entity. A hook that throws
        ///     leaves the caller's transaction, if there is one, free to be rolled back.
        /// </summary>
        public static DataContextConfiguration OnAfterEntitySave<TEntity>(
            this DataContextConfiguration config, Action<TEntity, EntitySaveContext> hook)
        {
            if (hook is null)
                throw new ArgumentNullException(nameof(hook));
            return AddEntityHook(config, new DelegateEntitySaveInterceptor<TEntity>(
                null, (entity, context, _) => { hook(entity, context); return Task.CompletedTask; }));
        }

        /// <summary>The asynchronous <see cref="OnAfterEntitySave{TEntity}(DataContextConfiguration, Action{TEntity, EntitySaveContext})"/>; an asynchronous save awaits it.</summary>
        public static DataContextConfiguration OnAfterEntitySave<TEntity>(
            this DataContextConfiguration config, Func<TEntity, EntitySaveContext, CancellationToken, Task> hook)
        {
            if (hook is null)
                throw new ArgumentNullException(nameof(hook));
            return AddEntityHook(config, new DelegateEntitySaveInterceptor<TEntity>(null, hook));
        }

        /// <summary>
        ///     Runs <paramref name="hook"/> with every query just before it runs, on a cache hit as well as a miss, to
        ///     validate it. Throw to stop it. See <see cref="IQueryExecutionInterceptor"/> for what the hook may do.
        /// </summary>
        public static DataContextConfiguration OnQueryExecuting(
            this DataContextConfiguration config, Action<IQueryExecutingContext> hook)
        {
            if (hook is null)
                throw new ArgumentNullException(nameof(hook));
            return AddQueryHook(config, new QueryHook(hook, null));
        }

        /// <summary>The asynchronous <see cref="OnQueryExecuting(DataContextConfiguration, Action{IQueryExecutingContext})"/>; an asynchronous execution awaits it (see <see cref="IAsyncQueryExecutionInterceptor"/>).</summary>
        public static DataContextConfiguration OnQueryExecuting(
            this DataContextConfiguration config, Func<IQueryExecutingContext, CancellationToken, Task> hook)
        {
            if (hook is null)
                throw new ArgumentNullException(nameof(hook));
            return AddQueryHook(config, new QueryHook(null, hook));
        }

        /// <summary>
        ///     Runs <paramref name="hook"/> with the record of every query once it has finished: whether it came from the
        ///     compiled-query cache, how long compiling and the database took, and its SQL. For building statistics. The hook
        ///     runs on the thread that ran the query, so keep it quick, and see <see cref="IQueryExecutionObserver"/> for what
        ///     the times mean and for the rules an observer follows. For a class that needs services of its own, register an
        ///     <see cref="IQueryExecutionObserver"/> with <see cref="OrmServiceBuilder"/> instead.
        /// </summary>
        public static DataContextConfiguration OnQueryExecuted(
            this DataContextConfiguration config, Action<QueryExecutionInfo> hook)
        {
            if (config is null)
                throw new ArgumentNullException(nameof(config));
            if (hook is null)
                throw new ArgumentNullException(nameof(hook));
            var extension = config.FindExtension<QueryExecutedHooksExtension>();
            if (extension is null)
            {
                extension = new QueryExecutedHooksExtension();
                config.AddOrUpdateExtension(extension);
            }
            extension.Add(hook);
            return config;
        }

        private static DataContextConfiguration AddEntityHook(DataContextConfiguration config, IEntitySaveInterceptor hook)
        {
            if (config is null)
                throw new ArgumentNullException(nameof(config));
            var extension = config.FindExtension<EntitySaveHooksExtension>();
            if (extension is null)
            {
                extension = new EntitySaveHooksExtension();
                config.AddOrUpdateExtension(extension);
            }
            extension.Add(hook);
            return config;
        }

        private static DataContextConfiguration AddQueryHook(DataContextConfiguration config, QueryHook hook)
        {
            if (config is null)
                throw new ArgumentNullException(nameof(config));
            var extension = config.FindExtension<QueryExecutionHooksExtension>();
            if (extension is null)
            {
                extension = new QueryExecutionHooksExtension();
                config.AddOrUpdateExtension(extension);
            }
            extension.Add(hook);
            return config;
        }
    }
}
