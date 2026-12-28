using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using System.Threading;

namespace Atis.Orm.Services
{
    /// <summary>
    ///     <para>
    ///         Writes an expression tree out as a string, so that two trees get the same string if and only if
    ///         they must share one compiled query.
    ///     </para>
    ///     <para>
    ///         This is a serialization, not a digest. A digest squeezes any tree into 32 bits, so two different
    ///         trees can collide and one would then run the other's SQL. Text of any length can hold everything
    ///         the tree says, and every part of it is length-prefixed or terminated, so two different trees can
    ///         never write the same text. The dictionary that holds the text also compares it in full, so a
    ///         bucket clash cannot return the wrong entry either.
    ///     </para>
    ///     <para>
    ///         What goes in follows <see cref="ExpressionEqualityComparer"/>. Writing more than it looks at only
    ///         costs extra cache entries. Writing less would let two different queries share one.
    ///     </para>
    ///     <list type="bullet">
    ///         <item>A constant is written by <b>type and value</b>. <c>== 3</c> and <c>== 4</c> are two queries,
    ///         because the literal is frozen into the compiled query and cannot be rebound.</item>
    ///         <item>A captured variable is written by <b>identity only</b>: the closure's type, the member name and
    ///         the member's type. Its value is left out, because it is rebound on every execution.</item>
    ///         <item>Types and members are written as small numbers from a process-wide table, not as names. That
    ///         keeps the text short and cheap to build. The same <see cref="MemberInfo"/> always gets the same
    ///         number inside one process, which is all a cache that lives inside one process needs.</item>
    ///     </list>
    ///     <para>
    ///         A constant the writer cannot turn into text (any object that is not a plain value) makes the query
    ///         <b>not cacheable</b>: <see cref="TryWrite"/> returns <c>null</c>.
    ///     </para>
    /// </summary>
    internal sealed class ExpressionCacheKeyWriter
    {
        private static readonly ConcurrentDictionary<MemberInfo, int> Ids = new ConcurrentDictionary<MemberInfo, int>();
        private static int nextId;

        [ThreadStatic]
        private static StringBuilder cachedBuilder;

        private const int MaxRetainedBuilderCapacity = 16 * 1024;

        private readonly StringBuilder sb;
        private bool notCacheable;

        private ExpressionCacheKeyWriter(StringBuilder sb)
        {
            this.sb = sb;
        }

        /// <summary>
        ///     Returns the key for <paramref name="expression"/>, or <c>null</c> when the tree holds something
        ///     that cannot be written as text and therefore must not be cached.
        /// </summary>
        public static string TryWrite(Expression expression)
        {
            if (expression is null)
                throw new ArgumentNullException(nameof(expression));

            var builder = cachedBuilder ?? new StringBuilder(512);
            cachedBuilder = null;
            builder.Clear();
            try
            {
                var writer = new ExpressionCacheKeyWriter(builder);
                writer.Write(expression);
                return writer.notCacheable ? null : builder.ToString();
            }
            finally
            {
                if (builder.Capacity <= MaxRetainedBuilderCapacity)
                    cachedBuilder = builder;
            }
        }

        private static int IdOf(MemberInfo member)
        {
            if (member is null)
                return 0;
            if (Ids.TryGetValue(member, out var id))
                return id;
            return Ids.GetOrAdd(member, _ => Interlocked.Increment(ref nextId));
        }

        private void Number(long value) => this.sb.Append(value).Append(',');

        private void Id(MemberInfo member) => this.Number(IdOf(member));

        private void Text(string value)
        {
            if (value is null)
            {
                this.sb.Append('~');
                return;
            }
            this.Number(value.Length);
            this.sb.Append(value);
        }

        private void List<T>(IReadOnlyList<T> items) where T : Expression
        {
            this.Number(items.Count);
            for (var i = 0; i < items.Count; i++)
                this.Write(items[i]);
        }

        private void Members(IReadOnlyList<MemberInfo> members)
        {
            if (members is null)
            {
                this.sb.Append('~');
                return;
            }
            this.Number(members.Count);
            for (var i = 0; i < members.Count; i++)
                this.Id(members[i]);
        }

        private void Write(Expression node)
        {
            if (this.notCacheable)
                return;

            if (node is null)
            {
                this.sb.Append('~');
                return;
            }

            this.sb.Append('(').Append((int)node.NodeType).Append(',');
            this.Id(node.Type);

            switch (node.NodeType)
            {
                case ExpressionType.Negate:
                case ExpressionType.NegateChecked:
                case ExpressionType.Not:
                case ExpressionType.Convert:
                case ExpressionType.ConvertChecked:
                case ExpressionType.ArrayLength:
                case ExpressionType.Quote:
                case ExpressionType.TypeAs:
                case ExpressionType.UnaryPlus:
                    {
                        var unary = (UnaryExpression)node;
                        this.Id(unary.Method);
                        this.Write(unary.Operand);
                        break;
                    }
                case ExpressionType.Add:
                case ExpressionType.AddChecked:
                case ExpressionType.Subtract:
                case ExpressionType.SubtractChecked:
                case ExpressionType.Multiply:
                case ExpressionType.MultiplyChecked:
                case ExpressionType.Divide:
                case ExpressionType.Modulo:
                case ExpressionType.And:
                case ExpressionType.AndAlso:
                case ExpressionType.Or:
                case ExpressionType.OrElse:
                case ExpressionType.LessThan:
                case ExpressionType.LessThanOrEqual:
                case ExpressionType.GreaterThan:
                case ExpressionType.GreaterThanOrEqual:
                case ExpressionType.Equal:
                case ExpressionType.NotEqual:
                case ExpressionType.Coalesce:
                case ExpressionType.ArrayIndex:
                case ExpressionType.RightShift:
                case ExpressionType.LeftShift:
                case ExpressionType.ExclusiveOr:
                case ExpressionType.Power:
                    {
                        var binary = (BinaryExpression)node;
                        this.Id(binary.Method);
                        this.Number(binary.IsLiftedToNull ? 1 : 0);
                        this.Write(binary.Conversion);
                        this.Write(binary.Left);
                        this.Write(binary.Right);
                        break;
                    }
                case ExpressionType.TypeIs:
                    {
                        var typeBinary = (TypeBinaryExpression)node;
                        this.Id(typeBinary.TypeOperand);
                        this.Write(typeBinary.Expression);
                        break;
                    }
                case ExpressionType.Constant:
                    this.WriteConstant(((ConstantExpression)node).Value);
                    break;
                case ExpressionType.Parameter:
                    this.Text(((ParameterExpression)node).Name);
                    break;
                case ExpressionType.MemberAccess:
                    {
                        var member = (MemberExpression)node;
                        if (QueryVariableReader.TryRead(member, out var heldQuery))
                        {
                            // A captured query is replaced by its own expression before translation, so what it
                            // holds is part of the shape: `q` holding all rows and `q` holding a filter are two
                            // compiled queries. The variables inside it are rebound like any other.
                            this.sb.Append('Q');
                            this.Write(heldQuery.Expression);
                        }
                        else if (member.Expression is ConstantExpression && (member.Member is PropertyInfo || member.Member is FieldInfo))
                        {
                            // A captured variable: who it is, never what it holds. The container's type is part of
                            // the identity because values are rebound by it on a cache hit
                            // (VariableIdentityProvider), so two closures with a same-named local are two variables.
                            this.sb.Append('C');
                            this.Id(member.Expression.Type);
                            this.Text(member.Member.Name);
                            this.Id(member.Member is PropertyInfo p ? p.PropertyType : ((FieldInfo)member.Member).FieldType);
                        }
                        else
                        {
                            this.sb.Append('M');
                            this.Id(member.Member);
                            this.Write(member.Expression);
                        }
                        break;
                    }
                case ExpressionType.Call:
                    {
                        var call = (MethodCallExpression)node;
                        this.Id(call.Method);
                        this.Write(call.Object);
                        if (IsRowCountMethod(call.Method))
                            this.WriteRowCountArguments(call.Arguments);
                        else
                            this.List(call.Arguments);
                        break;
                    }
                case ExpressionType.Lambda:
                    {
                        var lambda = (LambdaExpression)node;
                        this.Id(lambda.ReturnType);
                        this.List(lambda.Parameters);
                        this.Write(lambda.Body);
                        break;
                    }
                case ExpressionType.New:
                    {
                        var newExpression = (NewExpression)node;
                        this.Id(newExpression.Constructor);
                        this.Members(newExpression.Members);
                        this.List(newExpression.Arguments);
                        break;
                    }
                case ExpressionType.NewArrayInit:
                case ExpressionType.NewArrayBounds:
                    this.List(((NewArrayExpression)node).Expressions);
                    break;
                case ExpressionType.Invoke:
                    {
                        var invocation = (InvocationExpression)node;
                        this.Write(invocation.Expression);
                        this.List(invocation.Arguments);
                        break;
                    }
                case ExpressionType.MemberInit:
                    {
                        var memberInit = (MemberInitExpression)node;
                        this.Write(memberInit.NewExpression);
                        this.WriteBindings(memberInit.Bindings);
                        break;
                    }
                case ExpressionType.ListInit:
                    {
                        var listInit = (ListInitExpression)node;
                        this.Write(listInit.NewExpression);
                        this.WriteInitializers(listInit.Initializers);
                        break;
                    }
                case ExpressionType.Conditional:
                    {
                        var conditional = (ConditionalExpression)node;
                        this.Write(conditional.Test);
                        this.Write(conditional.IfTrue);
                        this.Write(conditional.IfFalse);
                        break;
                    }
                case ExpressionType.Default:
                    break;
                case ExpressionType.Extension:
                    {
                        // The runtime type tells one kind of extension node from another and the children carry the
                        // rest of the shape. State that is not a child is invisible unless the node hands it over as
                        // its StructuralKey, which is what IStructuralKeyExpression is for.
                        this.Id(node.GetType());
                        if (node is Atis.SqlExpressionEngine.Abstractions.IStructuralKeyExpression keyed && keyed.StructuralKey != null)
                        {
                            this.sb.Append('K');
                            this.WriteValue(keyed.StructuralKey);
                        }
                        else
                        {
                            this.sb.Append('-');
                        }
                        this.List(ExpressionEqualityComparer.GetExtensionChildren(node));
                        break;
                    }
                case ExpressionType.Index:
                    {
                        var index = (IndexExpression)node;
                        this.Id(index.Indexer);
                        this.Write(index.Object);
                        this.List(index.Arguments);
                        break;
                    }
                default:
                    throw new NotImplementedException($"Unhandled expression node type: {node.NodeType}");
            }

            this.sb.Append(')');
        }

        private void WriteBindings(IReadOnlyList<MemberBinding> bindings)
        {
            this.Number(bindings.Count);
            for (var i = 0; i < bindings.Count; i++)
            {
                var binding = bindings[i];
                this.Id(binding.Member);
                this.Number((int)binding.BindingType);
                switch (binding.BindingType)
                {
                    case MemberBindingType.Assignment:
                        this.Write(((MemberAssignment)binding).Expression);
                        break;
                    case MemberBindingType.ListBinding:
                        this.WriteInitializers(((MemberListBinding)binding).Initializers);
                        break;
                    case MemberBindingType.MemberBinding:
                        this.WriteBindings(((MemberMemberBinding)binding).Bindings);
                        break;
                    default:
                        throw new NotImplementedException($"Unhandled binding type: {binding}");
                }
            }
        }

        private void WriteInitializers(IReadOnlyList<ElementInit> initializers)
        {
            this.Number(initializers.Count);
            for (var i = 0; i < initializers.Count; i++)
            {
                this.Id(initializers[i].AddMethod);
                this.List(initializers[i].Arguments);
            }
        }

        /// <summary>
        ///     Skip, Take, Top and Paging. The engine copies their counts into the query as plain numbers
        ///     (<c>OFFSET 2 ROWS</c>, <c>TOP (5)</c>), not as parameters, so a count is never rebound on a cache hit.
        /// </summary>
        private static bool IsRowCountMethod(MethodInfo method)
        {
            var declaringType = method.DeclaringType;
            if (declaringType != typeof(Queryable) && declaringType != typeof(Enumerable) && declaringType != typeof(SqlExpressionEngine.QueryExtensions))
                return false;
            switch (method.Name)
            {
                case nameof(Queryable.Skip):
                case nameof(Queryable.Take):
                case nameof(SqlExpressionEngine.QueryExtensions.Top):
                case nameof(SqlExpressionEngine.QueryExtensions.Paging):
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        ///     Writes the arguments of a row count method. A count read from variables (written inside a lambda, so
        ///     it stays <c>closure.count</c> instead of becoming a constant) is written with its value as well:
        ///     the number is frozen into the compiled query, so two values are two compiled queries, exactly as
        ///     two constants are. A count that cannot be read here makes the query not cacheable rather than let
        ///     another value's SQL run.
        /// </summary>
        private void WriteRowCountArguments(IReadOnlyList<Expression> arguments)
        {
            this.Number(arguments.Count);
            for (var i = 0; i < arguments.Count; i++)
            {
                var argument = arguments[i];
                this.Write(argument);
                if (i == 0 || argument is ConstantExpression || argument.Type != typeof(int))
                    continue;
                if (TryReadCount(argument, out var count))
                {
                    this.sb.Append('K');
                    this.Number(count);
                }
                else if (!ParameterFinder.Contains(argument))
                    this.notCacheable = true;
                // a count that reads a lambda parameter (a column) is part of the shape; the engine decides on it
            }
        }

        /// <summary>Reads a count made of constants, captured variables, conversions and integer arithmetic.</summary>
        private static bool TryReadCount(Expression expression, out int count)
        {
            count = 0;
            if (!TryRead(expression, out var value) || !(value is int number))
                return false;
            count = number;
            return true;
        }

        private static bool TryRead(Expression expression, out object value)
        {
            value = null;
            switch (expression)
            {
                case ConstantExpression constant:
                    value = constant.Value;
                    return true;
                case MemberExpression member when member.Member is FieldInfo || member.Member is PropertyInfo:
                    object container = null;
                    if (member.Expression != null && (!TryRead(member.Expression, out container) || container is null))
                        return false;
                    value = member.Member is FieldInfo field ? field.GetValue(container) : ((PropertyInfo)member.Member).GetValue(container);
                    return true;
                case UnaryExpression unary when (unary.NodeType == ExpressionType.Convert || unary.NodeType == ExpressionType.ConvertChecked) && unary.Method is null:
                    if (!TryRead(unary.Operand, out var operand) || operand is null || !(operand is IConvertible))
                        return false;
                    value = System.Convert.ChangeType(operand, unary.Type, CultureInfo.InvariantCulture);
                    return true;
                case BinaryExpression binary when binary.Type == typeof(int) && binary.Method is null:
                    if (!TryRead(binary.Left, out var left) || !TryRead(binary.Right, out var right) || !(left is int l) || !(right is int r))
                        return false;
                    switch (binary.NodeType)
                    {
                        case ExpressionType.Add: value = l + r; return true;
                        case ExpressionType.Subtract: value = l - r; return true;
                        case ExpressionType.Multiply: value = l * r; return true;
                        case ExpressionType.Divide when r != 0: value = l / r; return true;
                        case ExpressionType.Modulo when r != 0: value = l % r; return true;
                        default: return false;
                    }
                default:
                    return false;
            }
        }

        private sealed class ParameterFinder : ExpressionVisitor
        {
            private bool found;

            public static bool Contains(Expression expression)
            {
                var finder = new ParameterFinder();
                finder.Visit(expression);
                return finder.found;
            }

            public override Expression Visit(Expression node) => this.found ? node : base.Visit(node);

            protected override Expression VisitParameter(ParameterExpression node)
            {
                this.found = true;
                return node;
            }
        }

        private void WriteConstant(object value)
        {
            if (value is null)
            {
                this.sb.Append('n');
                return;
            }

            // A query source (the queryable itself or its provider) is replaced by the preprocessors and is
            // never part of the compiled query, so it adds no shape beyond the node's own type.
            if (value is IQueryable || value is IQueryProvider)
            {
                this.sb.Append('q');
                return;
            }

            this.sb.Append('v');
            this.WriteValue(value);
        }

        /// <summary>
        ///     Writes a plain value by type and content. Anything else cannot be told apart from an equal-looking
        ///     object by text, so it marks the query as not cacheable instead of guessing.
        /// </summary>
        private void WriteValue(object value)
        {
            if (this.notCacheable)
                return;

            var type = value.GetType();
            this.Id(type);

            switch (value)
            {
                case string s:
                    this.Text(s);
                    return;
                case bool b:
                    this.Text(b ? "1" : "0");
                    return;
                case char c:
                    this.Number(c);
                    return;
                case sbyte _:
                case byte _:
                case short _:
                case ushort _:
                case int _:
                case uint _:
                case long _:
                case ulong _:
                case decimal _:
                    this.Text(((IFormattable)value).ToString(null, CultureInfo.InvariantCulture));
                    return;
                case double d:
                    this.Text(d.ToString("R", CultureInfo.InvariantCulture));
                    return;
                case float f:
                    this.Text(f.ToString("R", CultureInfo.InvariantCulture));
                    return;
                case Enum e:
                    this.Text(e.ToString("D"));
                    return;
                case DateTime dt:
                    this.Number(dt.Ticks);
                    this.Number((int)dt.Kind);
                    return;
                case DateTimeOffset dto:
                    this.Number(dto.UtcTicks);
                    this.Number(dto.Offset.Ticks);
                    return;
                case TimeSpan ts:
                    this.Number(ts.Ticks);
                    return;
                case Guid g:
                    this.Text(g.ToString("N"));
                    return;
                case Type t:
                    this.Id(t);
                    return;
                case byte[] bytes:
                    this.Text(Convert.ToBase64String(bytes));
                    return;
                default:
                    this.notCacheable = true;
                    return;
            }
        }
    }
}
