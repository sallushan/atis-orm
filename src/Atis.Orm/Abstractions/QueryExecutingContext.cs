using Atis.Orm.Querying;
using Atis.SqlExpressionEngine;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;

namespace Atis.Orm.Abstractions
{
    /// <summary>
    ///     The context of one interception. Created by the <see cref="QueryExecutor"/> for the length of the
    ///     interceptor calls and then dropped, so the executor it holds is not kept alive by it.
    /// </summary>
    internal sealed class QueryExecutingContext : IQueryExecutingContext
    {
        private readonly QueryExecutor executor;
        private readonly MethodCallExpression dml;

        public QueryExecutingContext(Expression expression, QueryExecutor executor)
        {
            this.Expression = expression ?? throw new ArgumentNullException(nameof(expression));
            this.executor = executor ?? throw new ArgumentNullException(nameof(executor));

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

        /// <inheritdoc />
        public Expression Expression { get; }

        /// <inheritdoc />
        public QueryOperation Operation { get; }

        /// <inheritdoc />
        public Type EntityType { get; }

        /// <inheritdoc />
        public IQueryable<TEntity> AffectedRows<TEntity>()
        {
            if (this.Operation != QueryOperation.Update && this.Operation != QueryOperation.Delete)
                throw new InvalidOperationException($"{nameof(AffectedRows)} is only available for an update or a delete, not for {this.Operation}.");
            if (typeof(TEntity) != this.EntityType)
                throw new InvalidOperationException($"The rows affected are '{this.EntityType.Name}' rows, not '{typeof(TEntity).Name}'.");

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

            return this.executor.CreateUninterceptedQuery<TEntity>(rows);
        }

        /// <inheritdoc />
        public IQueryable<TEntity> Query<TEntity>()
        {
            return this.executor.CreateUninterceptedQuery<TEntity>(null);
        }

        /// <inheritdoc />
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
