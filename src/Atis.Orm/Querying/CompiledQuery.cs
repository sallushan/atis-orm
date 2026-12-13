using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Diagnostics;

using Atis.Orm.Abstractions;
using Atis.Orm.DataAccess;
using Atis.Orm.Translation;
namespace Atis.Orm.Querying
{
    /// <summary>
    ///     <para>
    ///         Shared state and value-resolution policy for the two compiled-query shapes. The concrete
    ///         shape is chosen once, at compile time, from
    ///         <see cref="SqlTranslationResult.RequiresPerExecutionRendering"/>:
    ///         <see cref="SimpleCompiledQuery"/> renders its SQL once, <see cref="ExpandableCompiledQuery"/>
    ///         re-renders every execution. Both instances are immutable, so a compiled query shared in the
    ///         singleton cache is safe to execute concurrently.
    ///     </para>
    /// </summary>
    public abstract class CompiledQueryBase : ICompiledQuery
    {
        private readonly bool isNonQuery;
        private readonly Func<IDataReader, object> elementFactory;

        /// <inheritdoc />
        public string Id { get; protected set; }

        protected CompiledQueryBase(bool isNonQuery, Func<IDataReader, object> elementFactory)
        {
            this.isNonQuery = isNonQuery;
            this.elementFactory = elementFactory;
        }

        public abstract IExecutionContext GetExecutionContext(IReadOnlyDictionary<string, object> parameterValuesByIdentity, bool useInitialValues, IQueryContext queryContext = null);

        protected IExecutionContext CreateExecutionContext(string sql, IReadOnlyList<DbParameter> dbParameters)
        {
            return new ExecutionContext(sql, dbParameters, this.isNonQuery, this.elementFactory);
        }

        /// <summary>
        ///     <para>
        ///         Resolves the value bound to <paramref name="queryParameter"/> for one execution. Literals
        ///         and cache-miss executions keep their translation-time <see cref="IQueryParameter.InitialValue"/>;
        ///         on a cache hit, non-literal parameters are rebound by identity lookup (order-independent,
        ///         because the SqlExpression tree may be reshaped after emission).
        ///     </para>
        ///     <para>
        ///         A cache hit re-extracts values from the <em>original</em> expression, never a re-preprocessed
        ///         one, so an identity the original tree does not carry has nothing to rebind against — that is
        ///         a parameter a preprocessor introduced (an inlined static, a calculated-property constant).
        ///         Such a parameter falls back to its <see cref="IQueryParameter.InitialValue"/>, i.e. it
        ///         behaves as a literal frozen when the query first compiled. Per the shape-determinism
        ///         contract on <see cref="Atis.Expressions.IExpressionPreprocessor"/> an injected value is
        ///         stable configuration, so the frozen value is the right one; a preprocessor that injects
        ///         something genuinely per-execution is violating that contract, and no single execution can
        ///         detect it.
        ///     </para>
        ///     <para>
        ///         The third source is the <see cref="IQueryContext"/>, for parameters that carry a
        ///         <see cref="IQueryParameter.ContextKey"/>. It is asked on every execution and never falls back
        ///         to <see cref="IQueryParameter.InitialValue"/>: freezing the first caller's value would hand it
        ///         to everyone after.
        ///     </para>
        /// </summary>
        protected static object ResolveValue(IQueryParameter queryParameter, IReadOnlyDictionary<string, object> parameterValuesByIdentity, bool useInitialValues, IQueryContext queryContext)
        {
            // Checked first, ahead of useInitialValues: a contextual parameter has no translation-time value
            // (its InitialValue is null), so even the first execution has to ask the context.
            if (queryParameter.ContextKey != null)
                return ResolveContextValue(queryParameter.ContextKey, queryContext);
            if (useInitialValues || queryParameter.IsLiteral)
                return queryParameter.InitialValue;
            if (parameterValuesByIdentity != null
                && queryParameter.ParameterIdentity != null
                && parameterValuesByIdentity.TryGetValue(queryParameter.ParameterIdentity, out var reboundValue))
                return reboundValue;
            return queryParameter.InitialValue;
        }

        private static object ResolveContextValue(string key, IQueryContext queryContext)
        {
            if (queryContext is null)
                throw new InvalidOperationException($"The query uses the context value '{key}' but no IQueryContext was supplied to resolve it.");
            if (!queryContext.TryGetValue(key, out var value))
                throw new InvalidOperationException($"The query uses the context value '{key}' but the IQueryContext has no value under that key.");
            return value;
        }
    }

    /// <summary>
    ///     <para>
    ///         Compiled query whose SQL text is value-independent: the text and the placeholder names are
    ///         rendered once. Each execution only rebuilds the <see cref="DbParameter"/>s with that
    ///         execution's values.
    ///     </para>
    /// </summary>
    public sealed class SimpleCompiledQuery : CompiledQueryBase
    {
        private readonly string sql;
        // For a non-expandable query the markers are 1:1 with QueryParameters, in the same order, and the
        // renderer assigns index = position. So this list IS the placeholder plan: element i binds @p{i}.
        private readonly IReadOnlyList<IQueryParameter> orderedParameters;
        private readonly IDbParameterFactory parameterFactory;

        public SimpleCompiledQuery(SqlTranslationResult translation, ICommandRenderer renderer, IDbParameterFactory parameterFactory, bool isNonQuery, Func<IDataReader, object> elementFactory)
            : base(isNonQuery, elementFactory)
        {
            if (translation is null)
                throw new ArgumentNullException(nameof(translation));
            Debug.Assert(!translation.RequiresPerExecutionRendering, "SimpleCompiledQuery is only valid for a translation whose SQL text does not depend on this execution's values.");
            if (renderer is null)
                throw new ArgumentNullException(nameof(renderer));
            // The SQL text is value-independent here, so render it once with any resolver.
            this.sql = renderer.Render(translation.Fragments, p => p.InitialValue).Sql;
            this.Id = CompiledQueryIdentity.FromFragments(translation.Fragments);
            this.orderedParameters = translation.QueryParameters;
            this.parameterFactory = parameterFactory ?? throw new ArgumentNullException(nameof(parameterFactory));
        }

        public override IExecutionContext GetExecutionContext(IReadOnlyDictionary<string, object> parameterValuesByIdentity, bool useInitialValues, IQueryContext queryContext = null)
        {
            var dbParameters = new DbParameter[this.orderedParameters.Count];
            for (int i = 0; i < this.orderedParameters.Count; i++)
            {
                var queryParameter = this.orderedParameters[i];
                var value = ResolveValue(queryParameter, parameterValuesByIdentity, useInitialValues, queryContext);
                dbParameters[i] = this.parameterFactory.CreateDbParameter(i, queryParameter, value);
            }
            return this.CreateExecutionContext(this.sql, dbParameters);
        }
    }

    /// <summary>
    ///     <para>
    ///         A query with child collections: the compiled main query plus one compiled query per child collection. All
    ///         of them are rebound from the same expression on every execution.
    ///     </para>
    /// </summary>
    public sealed class ChildAwareCompiledQuery : ICompiledQuery
    {
        private readonly ICompiledQuery parent;
        private readonly IReadOnlyList<ICompiledQuery> children;
        private readonly Func<IDataReader, ChildCollections, object> childAwareElementFactory;

        /// <inheritdoc />
        public string Id { get; }

        /// <summary>
        ///     Initializes a new instance of the <see cref="ChildAwareCompiledQuery"/> class. A <c>null</c> entry in
        ///     <paramref name="children"/> is a child query that is not run.
        /// </summary>
        public ChildAwareCompiledQuery(ICompiledQuery parent, IReadOnlyList<ICompiledQuery> children, Func<IDataReader, ChildCollections, object> childAwareElementFactory)
        {
            this.parent = parent ?? throw new ArgumentNullException(nameof(parent));
            this.children = children ?? throw new ArgumentNullException(nameof(children));
            this.childAwareElementFactory = childAwareElementFactory ?? throw new ArgumentNullException(nameof(childAwareElementFactory));
            var childIds = new string[children.Count];
            for (var i = 0; i < childIds.Length; i++)
                childIds[i] = children[i]?.Id;
            this.Id = CompiledQueryIdentity.Combine(parent.Id, childIds);
        }

        public IExecutionContext GetExecutionContext(IReadOnlyDictionary<string, object> parameterValuesByIdentity, bool useInitialValues, IQueryContext queryContext = null)
        {
            var parentContext = this.parent.GetExecutionContext(parameterValuesByIdentity, useInitialValues, queryContext);
            var childContexts = new IExecutionContext[this.children.Count];
            for (var i = 0; i < childContexts.Length; i++)
                childContexts[i] = this.children[i]?.GetExecutionContext(parameterValuesByIdentity, useInitialValues, queryContext);
            return new ChildAwareExecutionContext(parentContext, childContexts, this.childAwareElementFactory);
        }
    }

    /// <summary>
    ///     <para>
    ///         Compiled query whose SQL text depends on the values bound at execution time - an expandable
    ///         parameter whose placeholder count follows a collection's length, an optional term that
    ///         disappears when its guard has no value, or a comparison spelled two ways. The fragments are
    ///         re-rendered on every execution.
    ///     </para>
    /// </summary>
    public sealed class ExpandableCompiledQuery : CompiledQueryBase
    {
        private readonly IReadOnlyList<ICommandFragment> fragments;
        private readonly ICommandRenderer renderer;

        public ExpandableCompiledQuery(SqlTranslationResult translation, ICommandRenderer renderer, bool isNonQuery, Func<IDataReader, object> elementFactory)
            : base(isNonQuery, elementFactory)
        {
            if (translation is null)
                throw new ArgumentNullException(nameof(translation));
            this.fragments = translation.Fragments;
            this.Id = CompiledQueryIdentity.FromFragments(translation.Fragments);
            this.renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
        }

        public override IExecutionContext GetExecutionContext(IReadOnlyDictionary<string, object> parameterValuesByIdentity, bool useInitialValues, IQueryContext queryContext = null)
        {
            var rendered = this.renderer.Render(this.fragments, p => ResolveValue(p, parameterValuesByIdentity, useInitialValues, queryContext));
            return this.CreateExecutionContext(rendered.Sql, rendered.DbParameters);
        }
    }
}
