using Atis.SqlExpressionEngine;
using System;
using System.Collections.Generic;
using System.Reflection;

using Atis.Orm.Abstractions;
namespace Atis.Orm.Metadata
{
    public class ModelBuilder
    {
        private readonly IEntityMetadataBuilder _entityMetadataBuilder;
        private readonly IEntityCrudMetadataFactory _entityCrudMetadataFactory;
        private readonly IOrmModel _ormModel;
        private readonly Dictionary<Type, MutableEntityMetadata> _mutableEntityMetadata = new Dictionary<Type, MutableEntityMetadata>();
        private readonly Dictionary<MethodInfo, SqlFunctionBuilder> _sqlFunctions = new Dictionary<MethodInfo, SqlFunctionBuilder>();

        public bool AllClrProperties { get; set; } = false;

        public ModelBuilder(IEntityMetadataBuilder entityMetadataBuilder, IOrmModel ormModel)
            : this(entityMetadataBuilder, crudMetadataFactory: null, ormModel: ormModel)
        {
        }

        /// <param name="crudMetadataFactory">
        ///     Seeds the persistence side of each mapping from annotations, so that a fluent call
        ///     overrides an annotation rather than the other way round. When <c>null</c>, every column
        ///     starts out as <see cref="ColumnKind.Regular"/> and only fluent configuration applies.
        /// </param>
        public ModelBuilder(IEntityMetadataBuilder entityMetadataBuilder, IEntityCrudMetadataFactory crudMetadataFactory, IOrmModel ormModel)
        {
            _entityMetadataBuilder = entityMetadataBuilder ?? throw new ArgumentNullException(nameof(entityMetadataBuilder));
            _entityCrudMetadataFactory = crudMetadataFactory;
            _ormModel = ormModel ?? throw new ArgumentNullException(nameof(ormModel));
        }

        public EntityBuilder<T> Entity<T>()
        {
            if (!this._mutableEntityMetadata.TryGetValue(typeof(T), out var existing))
            {
                var seeded = _entityMetadataBuilder.Build(typeof(T));
                var crudSeeded = _entityCrudMetadataFactory?.Build(typeof(T));
                var mutable = new MutableEntityMetadata(seeded, crudSeeded);
                _mutableEntityMetadata.Add(typeof(T), mutable);
                existing = mutable;
            }
            var builder = new EntityBuilder<T>(existing);
            return builder;
        }

        public EntityBuilder<T> Entity<T>(Action<EntityBuilder<T>> configure)
        {
            if (configure == null) throw new ArgumentNullException(nameof(configure));
            var builder = Entity<T>();
            configure(builder);
            return builder;
        }

        /// <summary>
        ///     Configures a CLR marker method as a SQL function. Explicit configuration wins over annotations.
        /// </summary>
        public SqlFunctionBuilder SqlFunction(MethodInfo method)
        {
            if (method == null) throw new ArgumentNullException(nameof(method));
            method = Functions.SqlFunctionMetadata.Normalize(method);
            if (!this._sqlFunctions.TryGetValue(method, out var builder))
            {
                builder = new SqlFunctionBuilder(method);
                this._sqlFunctions.Add(method, builder);
            }
            return builder;
        }

        /// <summary>Strongly typed overload for configuring a marker method without executing it.</summary>
        public SqlFunctionBuilder SqlFunction<TResult>(System.Linq.Expressions.Expression<Func<TResult>> methodCall)
            => this.SqlFunction(GetMethod(methodCall));

        /// <summary>Strongly typed overload for a void marker method.</summary>
        public SqlFunctionBuilder SqlFunction(System.Linq.Expressions.Expression<Action> methodCall)
            => this.SqlFunction(GetMethod(methodCall));

        private static MethodInfo GetMethod(System.Linq.Expressions.LambdaExpression methodCall)
        {
            if (methodCall == null) throw new ArgumentNullException(nameof(methodCall));
            var body = methodCall.Body;
            while (body is System.Linq.Expressions.UnaryExpression unary
                   && body.NodeType == System.Linq.Expressions.ExpressionType.Convert)
                body = unary.Operand;
            if (!(body is System.Linq.Expressions.MethodCallExpression call))
                throw new ArgumentException($"'{methodCall}' must contain one method call.", nameof(methodCall));
            return call.Method;
        }

        /// <summary>
        ///     <para>
        ///         Marks a static member as a value the execution context supplies, for a class that cannot
        ///         carry <c>[ContextualValue]</c>: <c>mb.ContextualValue(() =&gt; Current.UserId, "CurrentUserId")</c>.
        ///         The key defaults to the member's name. Wins over an annotation on the same member.
        ///     </para>
        /// </summary>
        public ModelBuilder ContextualValue<TValue>(System.Linq.Expressions.Expression<Func<TValue>> member, string key = null)
        {
            return this.AddContextualValue(member, key);
        }

        /// <summary>
        ///     Marks an instance member as a context value, for every instance of <typeparamref name="TOwner"/>:
        ///     <c>mb.ContextualValue&lt;RequestInfo&gt;(r =&gt; r.UserId, "CurrentUserId")</c>.
        /// </summary>
        public ModelBuilder ContextualValue<TOwner, TValue>(System.Linq.Expressions.Expression<Func<TOwner, TValue>> member, string key = null)
        {
            return this.AddContextualValue(member, key);
        }

        private ModelBuilder AddContextualValue(System.Linq.Expressions.LambdaExpression member, string key)
        {
            if (member == null) throw new ArgumentNullException(nameof(member));
            var body = member.Body;
            // A value-typed member arrives wrapped in a Convert when the lambda is typed as object.
            while (body is System.Linq.Expressions.UnaryExpression unary && body.NodeType == System.Linq.Expressions.ExpressionType.Convert)
                body = unary.Operand;
            if (!(body is System.Linq.Expressions.MemberExpression memberExpression))
                throw new ArgumentException($"'{member}' must be a plain property or field access.", nameof(member));
            this._contextualValues.Add((memberExpression.Member, key ?? memberExpression.Member.Name));
            return this;
        }

        private readonly List<(System.Reflection.MemberInfo Member, string Key)> _contextualValues = new List<(System.Reflection.MemberInfo, string)>();

        private readonly List<Atis.Orm.Filters.QueryFilterDefinition> _queryFilters = new List<Atis.Orm.Filters.QueryFilterDefinition>();

        /// <summary>
        ///     <para>
        ///         Registers a global query filter: a condition added to every query that reads <typeparamref name="T"/>,
        ///         wherever the table appears (the main query, a join, a subquery, a navigation) and to LINQ
        ///         <c>Update</c> and <c>Delete</c> too. It cannot be switched off.
        ///     </para>
        ///     <para>
        ///         <typeparamref name="T"/> can be an entity, a base class or an interface; a filter for an interface
        ///         applies to every entity that implements it. Several filters for one entity are all applied.
        ///     </para>
        ///     <para>
        ///         A value that changes per request (the current tenant, say) must come from a context value:
        ///         <c>mb.QueryFilter&lt;Customer&gt;(c =&gt; c.TenantId == SqlContext.Get&lt;int&gt;("TenantId"))</c>. A plain captured
        ///         variable would be read once and reused.
        ///     </para>
        /// </summary>
        public ModelBuilder QueryFilter<T>(System.Linq.Expressions.Expression<Func<T, bool>> predicate) where T : class
        {
            if (predicate == null) throw new ArgumentNullException(nameof(predicate));
            this._queryFilters.Add(new Atis.Orm.Filters.QueryFilterDefinition(typeof(T), predicate));
            return this;
        }

        internal void Build()
        {
            foreach (var sqlFunction in this._sqlFunctions.Values)
                _ormModel.AddSqlFunction(sqlFunction.Build());

            foreach (var queryFilter in _queryFilters)
                _ormModel.AddQueryFilter(queryFilter);

            foreach (var (member, key) in _contextualValues)
                _ormModel.AddContextualValue(member, key);

            foreach (var mutableMetadata in _mutableEntityMetadata.Values)
            {
                _ormModel.Add(mutableMetadata.Build());
                _ormModel.AddCrud(mutableMetadata.BuildCrud());
            }
        }
    }
}
