using Atzonix.DependencyInjection;
using Atis.Expressions;
using Atis.SqlExpressionEngine;
using Atis.SqlExpressionEngine.Abstractions;
using Atis.SqlExpressionEngine.ExpressionConverters;
using Atis.SqlExpressionEngine.Postprocessors;
using Atis.SqlExpressionEngine.Services;
using Atis.SqlExpressionEngine.SqlExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Text;

using Atis.Orm.Abstractions;
using Atis.Orm.DataAccess;
using Atis.Orm.DataManipulation;
using Atis.Orm.Functions;
using Atis.Orm.Metadata;
using Atis.Orm.Preprocessing;
using Atis.Orm.Querying;
using Atis.Orm.Services;
using Atis.Orm.Translation;
namespace Atis.Orm
{
    public class OrmServiceBuilder : ServiceBuilderBase
    {
        // Maps each service type to its characteristics
        private static readonly Dictionary<Type, ServiceCharacteristic> _characteristics
            = new Dictionary<Type, ServiceCharacteristic>
            {
                { typeof(IDataContextServices),    new ServiceCharacteristic(ServiceLifetime.Scoped) },
                // The consumer's logging goes in through the factory; every component asks it for a logger of
                // its own category, so the consumer can filter by category the usual way. ILogger is the
                // translation trace's logger, which the engine's converters take as a dependency.
                // Scoped, because they come from the context's own configuration (UseLogging): that keeps
                // logging out of the process-wide provider cache key.
                { typeof(ILoggerFactory),    new ServiceCharacteristic(ServiceLifetime.Scoped) },
                { typeof(OrmLoggingOptions),    new ServiceCharacteristic(ServiceLifetime.Scoped) },
                { typeof(ILogger),    new ServiceCharacteristic(ServiceLifetime.Scoped) },
                { typeof(IExpressionEvaluator),    new ServiceCharacteristic(ServiceLifetime.Singleton) },
                { typeof(IVariableIdentityProvider),    new ServiceCharacteristic(ServiceLifetime.Singleton) },
                { typeof(IReflectionService), new ServiceCharacteristic(ServiceLifetime.Singleton) },
                { typeof(IOrmReflectionService), new ServiceCharacteristic(ServiceLifetime.Singleton) },
                { typeof(IEntityMetadataBuilder),    new ServiceCharacteristic(ServiceLifetime.Singleton) },
                { typeof(IEntityCrudMetadataFactory),    new ServiceCharacteristic(ServiceLifetime.Singleton) },
                { typeof(IExpressionCacheKeyProvider),    new ServiceCharacteristic(ServiceLifetime.Singleton) },
                { typeof(ICompiledQueryCacheProvider),    new ServiceCharacteristic(ServiceLifetime.Singleton) },
                { typeof(CompiledQueryCacheOptions),    new ServiceCharacteristic(ServiceLifetime.Singleton) },
                { typeof(ISqlDataTypeFactory),    new ServiceCharacteristic(ServiceLifetime.Singleton) },
                { typeof(ISqlExpressionFactory),    new ServiceCharacteristic(ServiceLifetime.Singleton) },
                // The store is the singleton; the model itself is scoped and comes out of
                // IDataContextServices, so resolving one is what runs OnModelCreating. Nothing can hold a
                // model that was never configured, because there is no way to get one that skips the
                // source. This mirrors EF Core, where IModelSource is a singleton and IModel is scoped and
                // registered as `p => p.GetService<IDbContextServices>().Model`.
                { typeof(IOrmModelSource),    new ServiceCharacteristic(ServiceLifetime.Singleton) },
                { typeof(IModel),    new ServiceCharacteristic(ServiceLifetime.Scoped) },
                { typeof(IOrmModel),    new ServiceCharacteristic(ServiceLifetime.Scoped) },
                { typeof(ILinqToSqlConverterFactoryProvider), new ServiceCharacteristic(ServiceLifetime.Singleton) },
                { typeof(IExpressionConverterDependencyProvider),    new ServiceCharacteristic(ServiceLifetime.Scoped) },
                { typeof(IExpressionTreeConverter<Expression, SqlExpression>), new ServiceCharacteristic(ServiceLifetime.Scoped) },
                { typeof(ILinqToSqlConverter),    new ServiceCharacteristic(ServiceLifetime.Scoped) },
                // Scoped, not singleton: translation accumulates state on the instance (the parameter
                // list, the fragment writer, the alias cache, the nesting depth), so a shared instance
                // is corrupted by concurrent translation. Scope matches its only consumer,
                // IQueryTranslator, and the rest of that chain — IQueryCompiler, IQueryExecutor,
                // IDbCommunication — so one translator per unit of work.
                { typeof(ISqlExpressionTranslator),    new ServiceCharacteristic(ServiceLifetime.Scoped) },
                // Stateless, and fixed per provider — the compiled-query cache holds SQL spelled by it.
                { typeof(ISqlNaming),    new ServiceCharacteristic(ServiceLifetime.Singleton) },
                { typeof(IElementFactoryBuilder),    new ServiceCharacteristic(ServiceLifetime.Singleton) },
                // Scoped for the same two reasons ISqlExpressionTranslator is. It takes IModel in its
                // constructor and hands it to the preprocessors it builds, so a singleton would capture one
                // scope's model forever; and those preprocessors accumulate state on themselves during a
                // run (NavigateToOnePreprocessor's node maps), so one shared instance is corrupted by two
                // contexts preprocessing at once.
                { typeof(IExpressionPreprocessorProvider),    new ServiceCharacteristic(ServiceLifetime.Scoped) },
                { typeof(ISqlExpressionPostprocessorProvider),    new ServiceCharacteristic(ServiceLifetime.Singleton) },
                { typeof(IQueryTranslator),    new ServiceCharacteristic(ServiceLifetime.Scoped) },
                { typeof(IQueryCompiler),    new ServiceCharacteristic(ServiceLifetime.Scoped) },
                // Scoped: it asks the model which members are context values, and the model is per context.
                { typeof(IExpressionVariableValuesExtractor),    new ServiceCharacteristic(ServiceLifetime.Scoped) },
                { typeof(IContextualMemberAnnotationReader),    new ServiceCharacteristic(ServiceLifetime.Singleton) },
                { typeof(ISqlFunctionAnnotationReader),    new ServiceCharacteristic(ServiceLifetime.Singleton) },
                { typeof(ISqlFunctionMetadataProvider),    new ServiceCharacteristic(ServiceLifetime.Scoped) },
                // The model itself answers; no second store of what is marked.
                { typeof(IContextualMemberProvider),    new ServiceCharacteristic(ServiceLifetime.Scoped) },
                { typeof(IDbParameterFactory),    new ServiceCharacteristic(ServiceLifetime.Singleton) },
                { typeof(IDbParameterNameGenerator),    new ServiceCharacteristic(ServiceLifetime.Singleton) },
                { typeof(ICommandRenderer),    new ServiceCharacteristic(ServiceLifetime.Singleton) },
                { typeof(IDatabaseAdapter),    new ServiceCharacteristic(ServiceLifetime.Scoped) },
                { typeof(IDbCommunication),    new ServiceCharacteristic(ServiceLifetime.Scoped) },
                // Scoped: the values it holds (logged-in user, tenant) belong to one unit of work.
                { typeof(IQueryContext),    new ServiceCharacteristic(ServiceLifetime.Scoped) },
                { typeof(IQueryExecutor),    new ServiceCharacteristic(ServiceLifetime.Scoped) },
                { typeof(IEntityPersister),    new ServiceCharacteristic(ServiceLifetime.Scoped) },
                { typeof(INavigationInitializer),    new ServiceCharacteristic(ServiceLifetime.Scoped) },
                { typeof(IQueryProvider),    new ServiceCharacteristic(ServiceLifetime.Scoped) },
                { typeof(IAsyncQueryProvider),    new ServiceCharacteristic(ServiceLifetime.Scoped) },

                // Scoped like the provider that takes them all: a preprocessor keeps state while it runs (and may hold the
                // context's model), so one shared instance would be corrupted by two contexts preprocessing at once.
                { typeof(IExpressionPreprocessor), new ServiceCharacteristic(ServiceLifetime.Scoped, allowMultiple: true) },
                // Singleton like the provider that takes them all; each one is stateless.
                { typeof(ISqlExpressionPostprocessor), new ServiceCharacteristic(ServiceLifetime.Singleton, allowMultiple: true) },
                // Scoped: a guard needs the context it runs for (the current user, a way to query), which a singleton
                // cannot hold.
                { typeof(IQueryExecutionInterceptor), new ServiceCharacteristic(ServiceLifetime.Scoped, allowMultiple: true) },
                { typeof(IEntitySaveInterceptor), new ServiceCharacteristic(ServiceLifetime.Scoped, allowMultiple: true) },
                // Scoped like the interceptors, so an observer can tag its records with who is calling.
                { typeof(IQueryExecutionObserver), new ServiceCharacteristic(ServiceLifetime.Scoped, allowMultiple: true) },
                { typeof(IExpressionConverterFactory<Expression, SqlExpression>), new ServiceCharacteristic(ServiceLifetime.Singleton, allowMultiple: true) },

                { typeof(ILambdaParameterToDataSourceMapper),    new ServiceCharacteristic(ServiceLifetime.Transient) },

                { typeof(IQueryableFactory),    new ServiceCharacteristic(ServiceLifetime.Scoped) },
            };

        public OrmServiceBuilder(IServiceCollection serviceCollection) : base(serviceCollection)
        {
        }

        public override void AddCoreServices()
        {
            // Seeded per scope by DataContext; anything needing instance-level options (connection string,
            // command timeout, ...) reads them from here rather than capturing an extension instance.
            this.TryAdd<IDataContextServices, DataContextServices>();
            // Nothing is written until the consumer calls UseLogging (see OrmLogCategories).
            this.TryAdd<ILoggerFactory>(p => p.GetRequiredService<IDataContextServices>().Configuration.FindExtension<OrmLoggingExtension>()?.LoggerFactory
                                                ?? NullLoggerFactory.Instance);
            this.TryAdd<OrmLoggingOptions>(p => p.GetRequiredService<IDataContextServices>().Configuration.FindExtension<OrmLoggingExtension>()?.Options
                                                ?? new OrmLoggingOptions());
            this.TryAdd<ILogger>(p => p.GetRequiredService<ILoggerFactory>().CreateLogger(OrmLogCategories.Translation));
            this.TryAdd<IExpressionEvaluator, ExpressionEvaluator>();
            this.TryAdd<IVariableIdentityProvider, VariableIdentityProvider>();
            this.TryAdd<IOrmReflectionService, OrmReflectionService>();
            this.TryAdd<IReflectionService>(p => p.GetRequiredService<IOrmReflectionService>());
            this.TryAdd<IEntityMetadataBuilder, EntityMetadataBuilder>();
            this.TryAdd<IEntityCrudMetadataFactory, EntityCrudMetadataFactory>();
            this.TryAdd<IExpressionCacheKeyProvider, ExpressionCacheKeyProvider>();
            // Defaults: 24 hours idle, 10,000 entries. A consumer extension that wants other limits registers its own
            // CompiledQueryCacheOptions before this runs (TryAdd keeps the first one).
            this.TryAdd<CompiledQueryCacheOptions>(p => new CompiledQueryCacheOptions());
            this.TryAdd<ICompiledQueryCacheProvider>(p => new CompiledQueryCacheProvider(
                p.GetRequiredService<IExpressionCacheKeyProvider>(),
                p.GetRequiredService<CompiledQueryCacheOptions>()));
            this.TryAdd<ISqlDataTypeFactory, SqlDataTypeFactory>();
            this.TryAdd<ISqlExpressionFactory, SqlExpressionFactory>();
            this.TryAdd<IOrmModelSource, OrmModelSource>();
            // Resolving the model is what builds it — see the lifetime note above.
            this.TryAdd<IOrmModel>(p => p.GetRequiredService<IDataContextServices>().Model);
            this.TryAdd<IModel>(p => p.GetRequiredService<IOrmModel>());
            this.TryAdd<ILinqToSqlConverterFactoryProvider, LinqToSqlConverterFactoryProvider>();
            this.TryAdd<IExpressionConverterDependencyProvider, ExpressionConverterDependencyProvider>();
            this.TryAdd<IExpressionTreeConverter<Expression, SqlExpression>, LinqToSqlExpressionTreeConverter>();
            this.TryAdd<ILinqToSqlConverter, LinqToSqlConverter>();
            this.TryAdd<IElementFactoryBuilder, ElementFactoryBuilder>();
            this.TryAdd<IExpressionPreprocessorProvider, OrmExpressionPreprocessorProvider>();
            this.TryAdd<ISqlExpressionPostprocessorProvider, SqlExpressionPostprocessorProvider>();
            // A top-level Any() converts to a bare EXISTS, which is not a statement; this makes it one.
            this.TryAdd<ISqlExpressionPostprocessor, ExistsToQueryPostprocessor>();
            this.TryAdd<ISqlNaming, SqlNaming>();
            this.TryAdd<ISqlExpressionTranslator, SqlExpressionTranslatorBase>();
            this.TryAdd<ICommandRenderer, CommandRenderer>();
            this.TryAdd<IQueryTranslator, QueryTranslator>();
            this.TryAdd<IQueryCompiler, QueryCompiler>();
            this.TryAdd<IExpressionVariableValuesExtractor, ExpressionVariableValuesExtractor>();
            this.TryAdd<IContextualMemberAnnotationReader, ContextualMemberAnnotationReader>();
            this.TryAdd<ISqlFunctionAnnotationReader, SqlFunctionAnnotationReader>();
            this.TryAdd<IContextualMemberProvider>(p => p.GetRequiredService<IOrmModel>());
            this.TryAdd<ISqlFunctionMetadataProvider>(p => p.GetRequiredService<IOrmModel>());
            this.TryAdd<IDatabaseAdapter, DatabaseAdapter>();
            this.TryAdd<IQueryContext, QueryContext>();
            this.TryAdd<IQueryExecutor, QueryExecutor>();
            this.TryAdd<IEntityPersister, EntityPersister>();
            this.TryAdd<INavigationInitializer, NavigationInitializer>();
            this.TryAdd<IQueryableFactory, QueryableFactory>();
            this.TryAdd<IAsyncQueryProvider, OrmQueryProvider>();
            this.TryAdd<IQueryProvider>(p => p.GetRequiredService<IAsyncQueryProvider>());

            this.TryAdd<ILambdaParameterToDataSourceMapper, LambdaParameterToDataSourceMapper>();

            // Specialized SQL-function metadata must be handled before the plain-function fallback.
            this.AddConverterFactory<SqlWindowConverterFactory>();
            this.AddConverterFactory<SqlFunctionTemplateConverterFactory>();
            this.AddConverterFactory<SqlFunctionConverterFactory>();
        }

        protected override IReadOnlyCollection<Type> GetCoreServiceTypes()
        {
            return new[] { typeof(IOrmModel), typeof(IEntityMetadataBuilder), typeof(IEntityCrudMetadataFactory), typeof(IAsyncQueryProvider), typeof(IDataContextServices) };
        }

        protected override ServiceCharacteristic GetServiceCharacteristic(Type serviceType)
        {
            if (_characteristics.TryGetValue(serviceType, out var characteristic))
            {
                return characteristic;
            }
            throw new InvalidOperationException($"Service type '{serviceType.FullName}' is not registered.");
        }

        public OrmServiceBuilder AddConverterFactory<TImplementation>() 
            where TImplementation : class, IExpressionConverterFactory<Expression, SqlExpression>
        {
            this.TryAdd<IExpressionConverterFactory<Expression, SqlExpression>, TImplementation>();
            return this;
        }

        /// <summary>
        ///     Registers hooks around the save of a single entity (<c>BeforeSave</c> / <c>AfterSave</c>).
        ///     See <see cref="IEntitySaveInterceptor"/>.
        /// </summary>
        public OrmServiceBuilder AddEntitySaveInterceptor<TImplementation>()
            where TImplementation : class, IEntitySaveInterceptor
        {
            this.TryAdd<IEntitySaveInterceptor, TImplementation>();
            return this;
        }

        /// <summary>
        ///     Registers a save hook made by <paramref name="factory"/> once for each context (it is called with the
        ///     context's own scope). For a hook that needs data of the context's configuration, as the
        ///     <c>OnBeforeEntitySave</c> methods do.
        /// </summary>
        public OrmServiceBuilder AddEntitySaveInterceptor(Func<IServiceProvider, IEntitySaveInterceptor> factory)
        {
            if (factory is null)
                throw new ArgumentNullException(nameof(factory));
            this.TryAdd<IEntitySaveInterceptor>(factory);
            return this;
        }

        /// <summary>The query hook twin of <see cref="AddEntitySaveInterceptor(Func{IServiceProvider, IEntitySaveInterceptor})"/>.</summary>
        public OrmServiceBuilder AddQueryExecutionInterceptor(Func<IServiceProvider, IQueryExecutionInterceptor> factory)
        {
            if (factory is null)
                throw new ArgumentNullException(nameof(factory));
            this.TryAdd<IQueryExecutionInterceptor>(factory);
            return this;
        }

        /// <summary>
        ///     Registers a hook that sees every query before it runs, on cache hits too, and can run
        ///     queries of its own to decide. See <see cref="IQueryExecutionInterceptor"/>.
        /// </summary>
        public OrmServiceBuilder AddQueryExecutionInterceptor<TImplementation>()
            where TImplementation : class, IQueryExecutionInterceptor
        {
            this.TryAdd<IQueryExecutionInterceptor, TImplementation>();
            return this;
        }

        /// <summary>
        ///     Registers an observer that is told about every query once it has finished, with its timings and whether
        ///     it came from the compiled-query cache. See <see cref="IQueryExecutionObserver"/>.
        /// </summary>
        public OrmServiceBuilder AddQueryExecutionObserver<TImplementation>()
            where TImplementation : class, IQueryExecutionObserver
        {
            this.TryAdd<IQueryExecutionObserver, TImplementation>();
            return this;
        }

        /// <summary>The factory form of <see cref="AddQueryExecutionObserver{TImplementation}"/>, made once for each context.</summary>
        public OrmServiceBuilder AddQueryExecutionObserver(Func<IServiceProvider, IQueryExecutionObserver> factory)
        {
            if (factory is null)
                throw new ArgumentNullException(nameof(factory));
            this.TryAdd<IQueryExecutionObserver>(factory);
            return this;
        }

        /// <summary>
        ///
        /// </summary>
        /// <typeparam name="TService"></typeparam>
        /// <typeparam name="TImplementation"></typeparam>
        /// <returns></returns>
        public OrmServiceBuilder AddCycledScopeConverterDependency<TService, TImplementation>() 
            where TService : class 
            where TImplementation : class, TService
        {
            this.ServiceCollection.AddTransient<TService, TImplementation>();

            return this;
        }
    }
}
