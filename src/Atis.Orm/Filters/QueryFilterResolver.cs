using Atis.Orm.Abstractions;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;

namespace Atis.Orm.Filters
{
    /// <summary>
    ///     <para>
    ///         Turns the registered <see cref="QueryFilterDefinition"/>s into one condition per entity type.
    ///     </para>
    ///     <list type="number">
    ///         <item>Picks the filters whose target is the entity, a base type of it, or an interface it implements.</item>
    ///         <item>Rebuilds a base-type or interface filter against the entity itself, so the rest of the engine only ever sees the entity's own members.</item>
    ///         <item>Joins them with AND and remembers the result, so the work is done once per entity type.</item>
    ///     </list>
    ///     <para>
    ///         On creation it also checks every filter for values that would be read once and then reused for every
    ///         later query (a captured variable, <c>DateTime.UtcNow</c>). The only per-request values a filter may use
    ///         are context values: <c>SqlContext.Get</c> or a member marked as contextual. The error names the filter,
    ///         because a filter that freezes a tenant id would quietly show one tenant's rows to another.
    ///     </para>
    /// </summary>
    public sealed class QueryFilterResolver : IQueryFilterProvider
    {
        private readonly IOrmModel model;
        private readonly ConcurrentDictionary<Type, LambdaExpression> resolved = new ConcurrentDictionary<Type, LambdaExpression>();

        /// <summary>Creates the resolver and validates every registered filter. Call it once the model is fully built.</summary>
        public QueryFilterResolver(IOrmModel model)
        {
            this.model = model ?? throw new ArgumentNullException(nameof(model));
            foreach (var definition in model.QueryFilters)
                this.EnsureNoFrozenValues(definition);
        }

        /// <inheritdoc />
        public bool HasFilters => this.model.QueryFilters.Count > 0;

        /// <inheritdoc />
        public bool TryGetFilter(Type entityType, out LambdaExpression filter)
        {
            if (entityType == null) throw new ArgumentNullException(nameof(entityType));
            if (!this.HasFilters)
            {
                filter = null;
                return false;
            }
            filter = this.resolved.GetOrAdd(entityType, this.Build);
            return filter != null;
        }

        private LambdaExpression Build(Type entityType)
        {
            var parameter = Expression.Parameter(entityType, "x");
            Expression combined = null;
            foreach (var definition in this.model.QueryFilters)
            {
                if (!definition.TargetType.IsAssignableFrom(entityType))
                    continue;
                var body = new RebindToEntityVisitor(definition.Predicate.Parameters[0], parameter).Visit(definition.Predicate.Body);
                combined = combined == null ? body : Expression.AndAlso(combined, body);
            }
            return combined == null ? null : Expression.Lambda(combined, parameter);
        }

        private void EnsureNoFrozenValues(QueryFilterDefinition definition)
        {
            var checker = new FrozenValueFinder(definition.Predicate.Parameters[0], this.model);
            checker.Visit(definition.Predicate.Body);
            if (checker.Problem != null)
                throw new InvalidOperationException(
                    $"The query filter for '{definition.TargetType.Name}' ({definition.Predicate}) uses {checker.Problem}. " +
                    $"A filter is compiled once and reused, so this value would be read once and then reused for every later query. " +
                    $"Take per-request values from a context value instead: SqlContext.Get<T>(\"key\") or a member marked with [ContextualValue].");
        }

        /// <summary>Moves a filter written for a base type or interface onto the entity's own parameter and members.</summary>
        private sealed class RebindToEntityVisitor : ExpressionVisitor
        {
            private readonly ParameterExpression from;
            private readonly ParameterExpression to;

            public RebindToEntityVisitor(ParameterExpression from, ParameterExpression to)
            {
                this.from = from;
                this.to = to;
            }

            protected override Expression VisitMember(MemberExpression node)
            {
                if (node.Expression == this.from && this.from.Type != this.to.Type)
                {
                    // x.IsDeleted on the interface becomes x.IsDeleted on the entity: the engine maps entity members to columns.
                    MemberInfo own = (MemberInfo)this.to.Type.GetProperty(node.Member.Name, BindingFlags.Public | BindingFlags.Instance)
                                     ?? this.to.Type.GetField(node.Member.Name, BindingFlags.Public | BindingFlags.Instance);
                    if (own == null)
                        throw new InvalidOperationException(
                            $"The query filter for '{this.from.Type.Name}' reads '{node.Member.Name}', but '{this.to.Type.Name}' has no public member of that name.");
                    return Expression.MakeMemberAccess(this.to, own);
                }
                return base.VisitMember(node);
            }

            protected override Expression VisitParameter(ParameterExpression node)
            {
                if (node != this.from)
                    return base.VisitParameter(node);
                return this.from.Type == this.to.Type ? (Expression)this.to : Expression.Convert(this.to, this.from.Type);
            }
        }

        /// <summary>Finds a value that is fixed when the filter is first used, not read again for each query.</summary>
        private sealed class FrozenValueFinder : ExpressionVisitor
        {
            private readonly IOrmModel model;

            public FrozenValueFinder(ParameterExpression filterParameter, IOrmModel model)
            {
                this.model = model;
            }

            public string Problem { get; private set; }

            protected override Expression VisitMember(MemberExpression node)
            {
                if (this.Problem != null)
                    return node;

                // a context value anywhere in the chain (Current.TenantId, request.TenantId) is read again per query
                for (Expression e = node; e is MemberExpression m; e = m.Expression)
                {
                    if (this.model.TryGetContextualKey(m.Member, out _))
                        return node;
                }

                var root = RootOf(node);
                if (root is ParameterExpression)
                    return node;   // a column of the row (or of a row inside a subquery in the filter)

                if (root == null)
                {
                    // static member: fine only when it can never change (a const or a static readonly field)
                    var fixedForever = node.Expression == null && node.Member is FieldInfo f && (f.IsLiteral || f.IsInitOnly);
                    if (!fixedForever)
                        this.Problem = $"'{node}', a static value that can change";
                    return node;
                }

                if (root is ConstantExpression)
                {
                    // a closure (a captured variable) or an object the filter captured
                    this.Problem = $"'{node}', a captured variable";
                    return node;
                }

                // the chain starts from something else, such as SqlContext.Get<T>(..).Member; judge what it starts from
                return base.VisitMember(node);
            }

            private static Expression RootOf(Expression node)
            {
                while (node is MemberExpression m)
                    node = m.Expression;
                while (node is UnaryExpression u && (u.NodeType == ExpressionType.Convert || u.NodeType == ExpressionType.ConvertChecked || u.NodeType == ExpressionType.TypeAs))
                    node = u.Operand;
                return node;
            }
        }
    }
}
