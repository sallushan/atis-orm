using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;

namespace Atis.SqlExpressionEngine.Preprocessors
{
    /// <summary>
    ///     <para>
    ///         Inlines a LINQ <c>let</c> over a group, the way C# means it. Query syntax such as
    ///     </para>
    ///     <code>
    ///     from e in rows group e by e.Name into g let c = g.Count() where c &gt; 1 select g.Key
    ///     </code>
    ///     <para>
    ///         compiles to <c>groups.Select(g =&gt; new { g, c = g.Count() }).Where(x =&gt; x.c &gt; 1).Select(x =&gt; x.g.Key)</c>.
    ///         The anonymous object only names expressions of the group, so it is removed and every <c>x.g</c> /
    ///         <c>x.c</c> is written as <c>g</c> / <c>g.Count()</c>:
    ///         <c>groups.Where(g =&gt; g.Count() &gt; 1).Select(g =&gt; g.Key)</c>. The engine cannot keep a group
    ///         inside a projected object, so without this the query failed with an internal error.
    ///     </para>
    ///     <para>
    ///         The whole chain above the <c>let</c> is rewritten at once, from the outermost call down: <c>Where</c>,
    ///         <c>OrderBy</c>, <c>OrderByDescending</c>, <c>ThenBy</c>, <c>ThenByDescending</c>, <c>Take</c> and
    ///         <c>Skip</c> keep the rows and are rebuilt over the groups; a further <c>let</c> (a second <c>let</c> in
    ///         query syntax, which holds the first object as a member) is folded into the first; <c>Select</c>,
    ///         <c>Count</c>, <c>LongCount</c>, <c>Any</c>, <c>All</c>, <c>Sum</c>, <c>Min</c>, <c>Max</c> and
    ///         <c>Average</c> use the <c>let</c> up. When nothing uses it up, the <c>let</c> is put back on top. Any
    ///         other method, or a use of the anonymous object itself rather than one of its members, leaves the query as
    ///         it is.
    ///     </para>
    ///     <para>
    ///         Only a <c>let</c> that keeps the group itself as a member is inlined; a projection of the key and
    ///         aggregates alone (<c>new { g.Key, c = g.Count() }</c>) already converts as a real projection.
    ///     </para>
    /// </summary>
    internal static class GroupLetInliner
    {
        private static readonly HashSet<string> RowKeepingMethods = new HashSet<string>
        {
            nameof(Queryable.Where), nameof(Queryable.OrderBy), nameof(Queryable.OrderByDescending),
            nameof(Queryable.ThenBy), nameof(Queryable.ThenByDescending), nameof(Queryable.Take), nameof(Queryable.Skip),
        };

        private static readonly HashSet<string> ConsumingMethods = new HashSet<string>
        {
            nameof(Queryable.Select), nameof(Queryable.Count), nameof(Queryable.LongCount), nameof(Queryable.Any),
            nameof(Queryable.All), nameof(Queryable.Sum), nameof(Queryable.Min), nameof(Queryable.Max),
            nameof(Queryable.Average),
        };

        /// <summary>
        ///     Rewrites <paramref name="top"/> when a chain of supported methods under it reaches a <c>let</c> over a
        ///     group; otherwise returns <c>false</c>.
        /// </summary>
        public static bool TryInline(MethodCallExpression top, out Expression rewritten)
        {
            rewritten = null;

            // walk down the chain to the first let, keeping the calls above it (outermost first)
            var chain = new List<MethodCallExpression>();
            Expression current = top;
            Let let = null;
            while (current is MethodCallExpression call && IsLinqMethod(call))
            {
                if (Let.TryReadOverGroups(call, out let))
                    break;
                if (!RowKeepingMethods.Contains(call.Method.Name) && !ConsumingMethods.Contains(call.Method.Name))
                    return false;
                chain.Add(call);
                current = call.Arguments[0];
            }
            if (let == null || chain.Count == 0)
                return false;

            // rebuild bottom-up over the groups, until a method uses the let up
            var rebuilt = let.Source;
            var consumedAt = -1;
            for (var i = chain.Count - 1; i >= 0; i--)
            {
                var call = chain[i];
                if (let.TryStack(call, out var stacked))
                {
                    let = stacked;          // the rows do not change, only the object the next lambdas read
                    continue;
                }
                if (!TryRebuildOverGroups(call, rebuilt, let, out rebuilt))
                    return false;
                if (ConsumingMethods.Contains(call.Method.Name))
                {
                    consumedAt = i;
                    break;
                }
            }

            if (consumedAt < 0)
            {
                // nothing used the let up: put it back on top, the result is the same objects as before
                rebuilt = let.ReapplyOn(rebuilt);
                if (!top.Type.IsAssignableFrom(rebuilt.Type))
                    return false;
                rewritten = rebuilt;
                return true;
            }

            // the calls above the one that used the let up keep their own lambdas; only their source changes
            for (var i = consumedAt - 1; i >= 0; i--)
            {
                var call = chain[i];
                if (!call.Arguments[0].Type.IsAssignableFrom(rebuilt.Type))
                    return false;
                var arguments = call.Arguments.ToArray();
                arguments[0] = rebuilt;
                rebuilt = call.Update(call.Object, arguments);
            }
            rewritten = rebuilt;
            return true;
        }

        private static bool TryRebuildOverGroups(MethodCallExpression call, Expression source, Let let, out Expression rebuilt)
        {
            rebuilt = null;
            if (!call.Method.IsGenericMethod)
                return false;
            var genericArguments = call.Method.GetGenericArguments();
            if (genericArguments[0] != let.ObjectType)
                return false;

            var arguments = new Expression[call.Arguments.Count];
            arguments[0] = source;
            for (var i = 1; i < call.Arguments.Count; i++)
            {
                var argument = call.Arguments[i];
                var lambda = AsLambda(argument, out var isQuoted);
                if (lambda == null || !lambda.Parameters.Any(p => p.Type == let.ObjectType))
                {
                    arguments[i] = argument;   // a count, a comparer
                    continue;
                }
                if (lambda.Parameters.Count != 1)
                    return false;               // the with-index overloads are not rewritten
                if (!let.TryInlineInto(lambda, out var inlined))
                    return false;
                arguments[i] = isQuoted ? Expression.Quote(inlined) : (Expression)inlined;
            }

            genericArguments[0] = let.GroupType;
            try
            {
                rebuilt = Expression.Call(call.Method.GetGenericMethodDefinition().MakeGenericMethod(genericArguments), arguments);
                return true;
            }
            catch (ArgumentException)
            {
                // the rebuilt arguments do not fit the method (not expected for the listed methods)
                return false;
            }
        }

        private static LambdaExpression AsLambda(Expression argument, out bool isQuoted)
        {
            isQuoted = argument is UnaryExpression quote && quote.NodeType == ExpressionType.Quote;
            return (isQuoted ? ((UnaryExpression)argument).Operand : argument) as LambdaExpression;
        }

        private static bool IsLinqMethod(MethodCallExpression call)
            => (call.Method.DeclaringType == typeof(Queryable) || call.Method.DeclaringType == typeof(Enumerable)) &&
               call.Arguments.Count > 0;

        private static bool IsGrouping(Type type)
            => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IGrouping<,>);

        /// <summary>
        ///     <c>groups.Select(g =&gt; new { g, name = expression, ... })</c>: what each member of the anonymous object
        ///     is, written over the group. A member that is an earlier let's object (a second <c>let</c>) is that
        ///     <see cref="Let"/>.
        /// </summary>
        private sealed class Let
        {
            private readonly MethodCallExpression select;
            private readonly ParameterExpression group;
            private readonly Dictionary<string, object> members;
            private readonly NewExpression construction;

            private Let(MethodCallExpression select, ParameterExpression group, Dictionary<string, object> members, NewExpression construction)
            {
                this.select = select;
                this.group = group;
                this.members = members;
                this.construction = construction;
            }

            public Expression Source => this.select.Arguments[0];

            public Type GroupType => this.group.Type;

            public Type ObjectType => this.construction.Type;

            public static bool TryReadOverGroups(MethodCallExpression call, out Let let)
            {
                let = null;
                if (!TryReadLet(call, out var lambda, out var body) || !IsGrouping(lambda.Parameters[0].Type))
                    return false;
                var members = new Dictionary<string, object>();
                for (var i = 0; i < body.Arguments.Count; i++)
                    members[MemberName(body.Members[i])] = body.Arguments[i];
                let = new Let(call, lambda.Parameters[0], members, body);
                return true;
            }

            /// <summary>A further <c>let</c> over this let's object: <c>x =&gt; new { x, m = x.g.Max(..) }</c>.</summary>
            public bool TryStack(MethodCallExpression call, out Let stacked)
            {
                stacked = null;
                if (!TryReadLet(call, out var lambda, out var body) || lambda.Parameters[0].Type != this.ObjectType)
                    return false;
                var members = new Dictionary<string, object>();
                var arguments = new Expression[body.Arguments.Count];
                for (var i = 0; i < body.Arguments.Count; i++)
                {
                    var argument = body.Arguments[i];
                    if (argument == lambda.Parameters[0])
                    {
                        members[MemberName(body.Members[i])] = this;
                        arguments[i] = this.construction;
                        continue;
                    }
                    var replacer = new MemberReplacer(lambda.Parameters[0], this, this.group);
                    var inlined = replacer.Visit(argument);
                    if (replacer.UsedWhole)
                        return false;
                    members[MemberName(body.Members[i])] = inlined;
                    arguments[i] = inlined;
                }
                stacked = new Let(call, this.group, members, Expression.New(body.Constructor, arguments, body.Members));
                // the stacked let's source is the groups this let read, not the let itself
                stacked.root = this.root ?? this;
                return true;
            }

            private Let root;

            /// <summary><c>Select(groups, g =&gt; new { ... })</c> building this let's object again over <paramref name="groups"/>.</summary>
            public Expression ReapplyOn(Expression groups)
            {
                var rootSelect = (this.root ?? this).select;
                var method = rootSelect.Method.GetGenericMethodDefinition().MakeGenericMethod(this.GroupType, this.ObjectType);
                var lambda = Expression.Lambda(this.construction, this.group);
                var isQueryable = rootSelect.Method.DeclaringType == typeof(Queryable);
                return Expression.Call(method, groups, isQueryable ? Expression.Quote(lambda) : (Expression)lambda);
            }

            /// <summary><c>x =&gt; x.c &gt; 1</c> becomes <c>g =&gt; g.Count() &gt; 1</c>, with a parameter of its own.</summary>
            public bool TryInlineInto(LambdaExpression lambda, out LambdaExpression inlined)
            {
                // every lambda gets its own group parameter: the engine maps a parameter per lambda
                var parameter = Expression.Parameter(this.GroupType, this.group.Name);
                var replacer = new MemberReplacer(lambda.Parameters[0], this, parameter);
                var body = replacer.Visit(lambda.Body);
                inlined = replacer.UsedWhole ? null : Expression.Lambda(body, parameter);
                return inlined != null;
            }

            /// <summary>What <paramref name="name"/> is: an expression over the group, or an earlier let's object.</summary>
            public object Member(string name) => this.members.TryGetValue(name, out var member) ? member : null;

            public ParameterExpression Group => this.group;

            private static bool TryReadLet(MethodCallExpression call, out LambdaExpression lambda, out NewExpression body)
            {
                lambda = null;
                body = null;
                if (call.Method.Name != nameof(Queryable.Select) || call.Arguments.Count != 2)
                    return false;
                lambda = AsLambda(call.Arguments[1], out _);
                if (lambda == null || lambda.Parameters.Count != 1)
                    return false;
                body = lambda.Body as NewExpression;
                var parameter = lambda.Parameters[0];
                return body != null && body.Members != null && body.Arguments.Any(a => a == parameter);
            }

            private static string MemberName(System.Reflection.MemberInfo member)
                => member is System.Reflection.MethodInfo getter && getter.Name.StartsWith("get_", StringComparison.Ordinal)
                    ? getter.Name.Substring(4)
                    : member.Name;
        }

        /// <summary>
        ///     Writes <c>x.member</c> (also <c>x.first.member</c> through a stacked let) as the member's expression,
        ///     with the let's group parameter replaced by <c>groupParameter</c>.
        /// </summary>
        private sealed class MemberReplacer : ExpressionVisitor
        {
            private readonly ParameterExpression parameter;
            private readonly Let let;
            private readonly ParameterExpression groupParameter;

            public MemberReplacer(ParameterExpression parameter, Let let, ParameterExpression groupParameter)
            {
                this.parameter = parameter;
                this.let = let;
                this.groupParameter = groupParameter;
            }

            /// <summary>The anonymous object itself was used, not one of its members.</summary>
            public bool UsedWhole { get; private set; }

            protected override Expression VisitMember(MemberExpression node)
            {
                if (this.Resolve(node) is Expression expression)
                    return new ParameterSwap(this.let.Group, this.groupParameter).Visit(expression);
                return base.VisitMember(node);
            }

            protected override Expression VisitParameter(ParameterExpression node)
            {
                if (node == this.parameter)
                    this.UsedWhole = true;
                return base.VisitParameter(node);
            }

            // x -> the let; x.a -> its member a (an expression, or an earlier let); anything else -> null
            private object Resolve(Expression node)
            {
                if (node == this.parameter)
                    return this.let;
                if (node is MemberExpression member && member.Expression != null && this.Resolve(member.Expression) is Let owner)
                    return owner.Member(member.Member.Name);
                return null;
            }
        }

        private sealed class ParameterSwap : ExpressionVisitor
        {
            private readonly ParameterExpression from;
            private readonly ParameterExpression to;

            public ParameterSwap(ParameterExpression from, ParameterExpression to)
            {
                this.from = from;
                this.to = to;
            }

            protected override Expression VisitParameter(ParameterExpression node) => node == this.from ? this.to : node;
        }
    }
}
