using Atis.SqlExpressionEngine;
using Atis.SqlExpressionEngine.SqlExpressions;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Text;

using Atis.Orm.Abstractions;
using Atis.Orm.Annotations;
using Atis.Orm.Functions;
namespace Atis.Orm.Metadata
{
    /// <inheritdoc />
    public class OrmModel : IOrmModel, Atis.SqlExpressionEngine.Abstractions.IContextualMemberProvider
    {
        private readonly ConcurrentDictionary<Type, EntityMetadata> metadataMap = new ConcurrentDictionary<Type, EntityMetadata>();
        private readonly ConcurrentDictionary<Type, EntityCrudMetadata> crudMetadataMap = new ConcurrentDictionary<Type, EntityCrudMetadata>();
        private readonly ConcurrentDictionary<MemberInfo, string> contextualKeys = new ConcurrentDictionary<MemberInfo, string>();
        private readonly ConcurrentDictionary<MethodInfo, SqlFunctionMetadata> sqlFunctions = new ConcurrentDictionary<MethodInfo, SqlFunctionMetadata>();
        private readonly IEntityMetadataBuilder entityMetadataBuilder;
        private readonly IContextualMemberAnnotationReader contextualAnnotationReader;
        private readonly ISqlFunctionAnnotationReader sqlFunctionAnnotationReader;
        private volatile bool _modelCreated = false;
        private readonly object _modelCreatedLock = new object();

        /// <summary>
        ///     Constructs the model.
        /// </summary>
        /// <param name="entityMetadataBuilder">
        ///     Derives a mapping from annotations for an entity that <c>OnModelCreating</c> never
        ///     configured, and decides which types are entities at all — see <see cref="CanBeEntity"/>.
        /// </param>
        /// <param name="contextualAnnotationReader">
        ///     Reads the annotation that marks a context value. Defaults to the attribute-based reader.
        /// </param>
        public OrmModel(
            IEntityMetadataBuilder entityMetadataBuilder,
            IContextualMemberAnnotationReader contextualAnnotationReader = null,
            ISqlFunctionAnnotationReader sqlFunctionAnnotationReader = null)
        {
            this.entityMetadataBuilder = entityMetadataBuilder ?? throw new ArgumentNullException(nameof(entityMetadataBuilder));
            this.contextualAnnotationReader = contextualAnnotationReader ?? new ContextualMemberAnnotationReader();
            this.sqlFunctionAnnotationReader = sqlFunctionAnnotationReader ?? new SqlFunctionAnnotationReader();
            this.filterResolver = new Lazy<Atis.Orm.Filters.QueryFilterResolver>(() => new Atis.Orm.Filters.QueryFilterResolver(this));
        }

        // Written only while the model is being built (one thread, under the initialization lock), read afterwards.
        // The array is replaced whole on every add, so a reader never sees a half-changed list.
        private volatile Atis.Orm.Filters.QueryFilterDefinition[] queryFilters = new Atis.Orm.Filters.QueryFilterDefinition[0];

        /// <inheritdoc />
        public void AddQueryFilter(Atis.Orm.Filters.QueryFilterDefinition filter)
        {
            if (filter == null) throw new ArgumentNullException(nameof(filter));
            var current = this.queryFilters;
            var updated = new Atis.Orm.Filters.QueryFilterDefinition[current.Length + 1];
            Array.Copy(current, updated, current.Length);
            updated[current.Length] = filter;
            this.queryFilters = updated;
        }

        /// <inheritdoc />
        public IReadOnlyList<Atis.Orm.Filters.QueryFilterDefinition> QueryFilters => this.queryFilters;

        // Built on first use, once, after the model is built (it checks every registered filter). If a filter is
        // refused, the same error is raised on every use.
        private readonly Lazy<Atis.Orm.Filters.QueryFilterResolver> filterResolver;

        private Atis.Orm.Filters.QueryFilterResolver FilterResolver => this.filterResolver.Value;

        /// <inheritdoc />
        public bool HasFilters => this.queryFilters.Length > 0;

        /// <inheritdoc />
        public bool TryGetFilter(Type entityType, out System.Linq.Expressions.LambdaExpression filter)
        {
            if (this.queryFilters.Length == 0)
            {
                filter = null;
                return false;
            }
            return this.FilterResolver.TryGetFilter(entityType, out filter);
        }

        /// <summary>
        ///     Checks the registered filters now rather than at the first query, so a filter that would freeze a value
        ///     stops the application at startup. Called by <see cref="OrmModelSource"/> once the model is built.
        /// </summary>
        public void ValidateQueryFilters()
        {
            if (this.queryFilters.Length > 0)
                _ = this.FilterResolver;
        }

        /// <inheritdoc />
        public void AddSqlFunction(SqlFunctionMetadata metadata)
        {
            if (metadata == null) throw new ArgumentNullException(nameof(metadata));
            this.sqlFunctions[metadata.Method] = metadata;
        }

        /// <inheritdoc />
        /// <remarks>Fluent/provider registrations win; annotations are only an on-demand discovery fallback.</remarks>
        public bool TryGetSqlFunction(MethodInfo method, out SqlFunctionMetadata metadata)
        {
            if (method == null) throw new ArgumentNullException(nameof(method));
            method = SqlFunctionMetadata.Normalize(method);
            if (this.sqlFunctions.TryGetValue(method, out metadata))
                return true;
            if (!this.sqlFunctionAnnotationReader.TryGetSqlFunction(method, out metadata))
                return false;
            this.sqlFunctions.TryAdd(method, metadata);
            return true;
        }

        /// <inheritdoc />
        public void AddContextualValue(MemberInfo member, string key)
        {
            if (member == null) throw new ArgumentNullException(nameof(member));
            if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("A context key must not be blank.", nameof(key));
            this.contextualKeys[member] = key;
        }

        /// <inheritdoc />
        /// <remarks>
        ///     Fluent configuration first, then the annotation, so a fluent call overrides an attribute as it
        ///     does everywhere else in the model.
        /// </remarks>
        public bool TryGetContextualKey(MemberInfo member, out string key)
        {
            if (member == null) throw new ArgumentNullException(nameof(member));
            if (this.contextualKeys.TryGetValue(member, out key))
                return true;
            key = this.contextualAnnotationReader.GetKey(member);
            return key != null;
        }

        /// <inheritdoc />
        /// <remarks>
        ///     <para>
        ///         The caller has established that <paramref name="type"/> is an entity, so this derives
        ///         the mapping from annotations rather than failing. That is what lets a navigation reach
        ///         a target no entry point ever named: the metadata builder emits a bare
        ///         <c>QueryRootExpression</c> for the target, and this is where the converter turns it
        ///         into a table.
        ///     </para>
        ///     <para>
        ///         Never overwrites a mapping <c>OnModelCreating</c> configured — the model is fully
        ///         built before it can be resolved, so a configured entry is always already present.
        ///     </para>
        /// </remarks>
        public EntityMetadata GetRequiredEntity(Type type)
        {
            if (type == null) throw new ArgumentNullException(nameof(type));
            if (!this.CanBeEntity(type))
                throw new InvalidOperationException(
                    $"'{type.Name}' is not an entity. Mark it with [{nameof(DbTableAttribute)}] or configure " +
                    $"it in OnModelCreating.");
            return this.metadataMap.GetOrAdd(type, this.entityMetadataBuilder.Build);
        }

        /// <inheritdoc />
        public void Add(EntityMetadata metadata)
        {
            if (metadata == null) throw new ArgumentNullException(nameof(metadata));
            this.metadataMap[metadata.ClrType] = metadata;
        }

        /// <summary>
        ///     <para>
        ///         Runs <paramref name="modelInitializer"/> exactly once for the lifetime of this model,
        ///         however many threads arrive together, and returns only once it has finished.
        ///     </para>
        ///     <para>
        ///         Deliberately not on <see cref="IOrmModel"/>. Initialization is the concern of whoever
        ///         owns the model's construction — today only <see cref="OrmModelSource"/>, which holds
        ///         this concrete type. Everyone else receives a model that is already initialized and has
        ///         no business re-initializing it.
        ///     </para>
        /// </summary>
        public void EnsureModelInitialized(Action modelInitializer)
        {
            // this is double-check locking pattern and intentional,
            // first check: fast path, avoids acquiring the lock
            // second check: to block two threads simultaneously going through same code
            if (!_modelCreated)
            {
                lock (_modelCreatedLock)
                {
                    if (!_modelCreated)
                    {
                        modelInitializer();
                        _modelCreated = true;
                    }
                }
            }
        }

        /// <inheritdoc />
        public void AddCrud(EntityCrudMetadata crudMetadata)
        {
            if (crudMetadata == null) throw new ArgumentNullException(nameof(crudMetadata));
            this.crudMetadataMap[crudMetadata.ClrType] = crudMetadata;
        }

        /// <inheritdoc />
        public EntityCrudMetadata GetOrAddCrud(Type type, Func<Type, EntityCrudMetadata> factory)
        {
            if (type == null) throw new ArgumentNullException(nameof(type));
            if (factory == null) throw new ArgumentNullException(nameof(factory));
            return this.crudMetadataMap.GetOrAdd(type, factory);
        }

        /// <inheritdoc />
        /// <remarks>
        ///     <para>
        ///         Two ways to be an entity, one per clause. Already in the map covers everything
        ///         <c>OnModelCreating</c> configured and everything already derived. Otherwise the builder
        ///         decides, because recognising an entity is a question about annotations and the builder
        ///         is what reads them — keeping that half here would put the annotation vocabulary inside
        ///         the store, and force a consumer with their own annotations to replace the model as well
        ///         as the builder.
        ///     </para>
        /// </remarks>
        public bool CanBeEntity(Type type)
        {
            if (type is null)
                throw new ArgumentNullException(nameof(type));
            return this.metadataMap.ContainsKey(type) || this.entityMetadataBuilder.CanBuild(type);
        }
    }
}
