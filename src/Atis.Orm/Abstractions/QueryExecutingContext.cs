using Atis.SqlExpressionEngine;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;

namespace Atis.Orm.Abstractions
{
    /// <summary>What a query is about to do to the database.</summary>
    public enum QueryOperation
    {
        /// <summary>Reads rows, or computes something over them (count, any, first...).</summary>
        Select,
        /// <summary>Inserts a row (a LINQ insert, or an entity save that is an insert).</summary>
        Insert,
        /// <summary>Updates rows (a bulk update, or an entity save that is an update).</summary>
        Update,
        /// <summary>Deletes rows (a bulk delete, or an entity delete).</summary>
        Delete,
    }

    /// <summary>
    ///     <para>
    ///         What an <see cref="IQueryExecutionInterceptor"/> is told about the query that is about to run:
    ///         the expression, what kind of operation it is, and for an update or a delete, the means to ask
    ///         "which rows would this touch?".
    ///     </para>
    ///     <para>
    ///         That last question is what a guard on a bulk operation needs. A rule like "refuse the update if
    ///         any of its rows is frozen" is a query over <see cref="GetAffectedRows{TEntity}"/>, run before
    ///         the update is, in the same transaction.
    ///     </para>
    /// </summary>
    public sealed class QueryExecutingContext
    {
        private readonly IServiceProvider serviceProvider;
        private readonly MethodCallExpression dml;

        /// <summary>Creates the context for <paramref name="expression"/>.</summary>
        public QueryExecutingContext(Expression expression, IServiceProvider serviceProvider)
        {
            this.Expression = expression ?? throw new ArgumentNullException(nameof(expression));
            this.serviceProvider = serviceProvider;

            if (expression is MethodCallExpression call
                && call.Method.DeclaringType == typeof(QueryExtensions)
                && TryGetOperation(call.Method.Name, out var operation))
            {
                this.Operation = operation;
                this.dml = call;
                this.EntityType = GetTargetEntityType(call);
            }
            else
            {
                this.Operation = QueryOperation.Select;
            }
        }

        /// <summary>The expression exactly as the caller built it.</summary>
        public Expression Expression { get; }

        /// <summary>What the query does.</summary>
        public QueryOperation Operation { get; }

        /// <summary>
        ///     The entity the insert, update or delete writes to; <c>null</c> for a select, where there can
        ///     be any number of tables involved.
        /// </summary>
        public Type EntityType { get; }

        /// <summary>
        ///     <para>
        ///         The rows an update or delete would touch, as a query you can add conditions to and run:
        ///         the query the operation is built on, narrowed by its predicate, and narrowed to the target
        ///         table when the operation names one in a multi-table query.
        ///     </para>
        ///     <para>
        ///         It runs on the same context, so inside the same transaction. It is itself a select, so it
        ///         goes through the interceptors too; a guard that only acts on <see cref="QueryOperation.Update"/>
        ///         and <see cref="QueryOperation.Delete"/> never meets itself.
        ///     </para>
        /// </summary>
        /// <typeparam name="TEntity">Must be <see cref="EntityType"/>.</typeparam>
        /// <exception cref="InvalidOperationException">The operation is not an update or a delete.</exception>
        public IQueryable<TEntity> GetAffectedRows<TEntity>()
        {
            if (this.Operation != QueryOperation.Update && this.Operation != QueryOperation.Delete)
                throw new InvalidOperationException($"{nameof(GetAffectedRows)} is only available for an update or a delete, not for {this.Operation}.");
            if (typeof(TEntity) != this.EntityType)
                throw new InvalidOperationException($"The rows affected are '{this.EntityType.Name}' rows, not '{typeof(TEntity).Name}'.");
            if (this.serviceProvider is null)
                throw new InvalidOperationException("This context was created without a service provider, so it cannot build a query.");

            var call = this.dml;
            var arguments = GetArguments(call);
            var sourceType = call.Method.GetGenericArguments()[0];
            var whereMethod = typeof(Queryable).GetMethods(BindingFlags.Public | BindingFlags.Static)
                                               .Single(x => x.Name == nameof(Queryable.Where)
                                                            && x.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments().Length == 2)
                                               .MakeGenericMethod(sourceType);
            Expression rows = Expression.Call(whereMethod, arguments.Source, arguments.Predicate);

            if (arguments.TableSelection != null)
            {
                var selectMethod = typeof(Queryable).GetMethods(BindingFlags.Public | BindingFlags.Static)
                                                    .Single(x => x.Name == nameof(Queryable.Select)
                                                                 && x.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments().Length == 2)
                                                    .MakeGenericMethod(sourceType, this.EntityType);
                rows = Expression.Call(selectMethod, rows, arguments.TableSelection);
            }

            return this.serviceProvider.GetRequiredService<IQueryProvider>().CreateQuery<TEntity>(rows);
        }

        /// <summary>
        ///     The member assignments of an update, <c>x =&gt; new T { A = .., B = .. }</c> read as a list, so a
        ///     guard can ask "does this update touch column A?" without walking the tree itself.
        /// </summary>
        /// <exception cref="InvalidOperationException">The operation is not an update.</exception>
        public IReadOnlyList<MemberBinding> GetUpdateBindings()
        {
            if (this.Operation != QueryOperation.Update)
                throw new InvalidOperationException($"{nameof(GetUpdateBindings)} is only available for an update, not for {this.Operation}.");

            var fields = GetArguments(this.dml).UpdateFields;
            var body = StripLambda(fields)?.Body;
            if (body is MemberInitExpression memberInit)
                return memberInit.Bindings;
            return new MemberBinding[0];
        }

        private static bool TryGetOperation(string methodName, out QueryOperation operation)
        {
            switch (methodName)
            {
                case nameof(QueryExtensions.Insert): operation = QueryOperation.Insert; return true;
                case nameof(QueryExtensions.Update): operation = QueryOperation.Update; return true;
                case nameof(QueryExtensions.Delete): operation = QueryOperation.Delete; return true;
                default: operation = default; return false;
            }
        }

        private static Type GetTargetEntityType(MethodCallExpression call)
        {
            var typeArguments = call.Method.GetGenericArguments();
            // Update<T, R> and Delete<T, R> name the table being written (R) inside a query of shape T.
            return typeArguments.Length == 2 ? typeArguments[1] : typeArguments[0];
        }

        private struct DmlArguments
        {
            public Expression Source;
            public Expression TableSelection;
            public Expression UpdateFields;
            public Expression Predicate;
        }

        // The overloads are told apart by their generic arity: <T> has no table selection, <T, R> has one.
        private static DmlArguments GetArguments(MethodCallExpression call)
        {
            var hasSelection = call.Method.GetGenericArguments().Length == 2;
            var a = call.Arguments;
            var result = new DmlArguments { Source = a[0] };
            var next = 1;
            if (hasSelection)
                result.TableSelection = a[next++];
            if (call.Method.Name == nameof(QueryExtensions.Update))
                result.UpdateFields = a[next++];
            if (call.Method.Name != nameof(QueryExtensions.Insert))
                result.Predicate = a[next];
            return result;
        }

        private static LambdaExpression StripLambda(Expression expression)
        {
            while (expression is UnaryExpression unary && unary.NodeType == ExpressionType.Quote)
                expression = unary.Operand;
            return expression as LambdaExpression;
        }
    }
}
