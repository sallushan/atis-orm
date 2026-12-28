using Atis.Expressions;
using Atis.SqlExpressionEngine.Abstractions;
using Atis.SqlExpressionEngine.Internal;
using Atis.SqlExpressionEngine.SqlExpressions;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;

namespace Atis.SqlExpressionEngine.ExpressionConverters
{
    /// <summary>
    ///     <para>
    ///         Factory class for creating converters that transform binary expressions into SQL expressions.
    ///     </para>
    /// </summary>
    public class BinaryExpressionConverterFactory : LinqToSqlExpressionConverterFactoryBase<BinaryExpression>
    {
        /// <summary>
        ///     <para>
        ///         Initializes a new instance of the <see cref="BinaryExpressionConverterFactory"/> class.
        ///     </para>
        /// </summary>
        public BinaryExpressionConverterFactory() : base()
        {
        }

        /// <inheritdoc/>
        public override IReadOnlyList<Type> GetConverterDependencyTypes()
        {
            // a string '+' casts its non-string operands, see BinaryExpressionConverter.Convert
            return base.GetConverterDependencyTypes().Concat(new[] { typeof(ISqlDataTypeFactory) }).ToArray();
        }

        /// <inheritdoc/>
        public override bool TryCreate(IConverterDependencies converterDependencies, Expression expression, ExpressionConverterBase<Expression, SqlExpression>[] converterStack, out ExpressionConverterBase<Expression, SqlExpression> converter)
        {
            if (expression is BinaryExpression binaryExpression)
            {
                var d = this.GetConverterDependencies(converterDependencies);
                var sqlDataTypeFactory = converterDependencies.GetRequired<ISqlDataTypeFactory>();
                converter = new BinaryExpressionConverter(sqlDataTypeFactory, d, binaryExpression, converterStack);
                return true;
            }
            converter = null;
            return false;
        }
    }
    /// <summary>
    ///     <para>
    ///         Converter class for transforming binary expressions into SQL expressions.
    ///     </para>
    /// </summary>
    public class BinaryExpressionConverter : LinqToNonSqlQueryConverterBase<BinaryExpression>
    {
        /// <summary>
        ///     <para>
        ///         Initializes a new instance of the <see cref="BinaryExpressionConverter"/> class.
        ///     </para>
        /// </summary>
        /// <param name="converterDependencies">The conversion dependencies.</param>
        /// <param name="expression">The binary expression to be converted.</param>
        /// <param name="converterStack">The stack of converters representing the parent chain for context-aware conversion.</param>
        public BinaryExpressionConverter(LinqToSqlExpressionConverterDependencies converterDependencies, BinaryExpression expression, ExpressionConverterBase<Expression, SqlExpression>[] converterStack)
            : this(sqlDataTypeFactory: null, converterDependencies, expression, converterStack)
        {
        }

        /// <summary>
        ///     <para>
        ///         Initializes a new instance of the <see cref="BinaryExpressionConverter"/> class, with the data type
        ///         factory used to cast the non-string operands of a string <c>+</c>.
        ///     </para>
        /// </summary>
        public BinaryExpressionConverter(ISqlDataTypeFactory sqlDataTypeFactory, LinqToSqlExpressionConverterDependencies converterDependencies, BinaryExpression expression, ExpressionConverterBase<Expression, SqlExpression>[] converterStack)
            : base(converterDependencies, expression, converterStack)
        {
            this.sqlDataTypeFactory = sqlDataTypeFactory;
        }

        private readonly ISqlDataTypeFactory sqlDataTypeFactory;

        /// <inheritdoc />
        public override SqlExpression Convert(SqlExpression[] convertedChildren)
        {
            var left = convertedChildren[0];
            var right = convertedChildren[1];
            if (this.IsStringConcatenation())
            {
                // C# turns `text + number` into string.Concat(object, object), so the number is a string by the time
                // it is joined. SQL '+' does the opposite: with a string and a number it converts the STRING to the
                // number ('ann' + 1 fails). So every operand that was not a string in C# is cast to a string first.
                left = this.CastToStringIfNotString(left, this.Expression.Left);
                right = this.CastToStringIfNotString(right, this.Expression.Right);
                // A string '+' is the neutral Concat node, the same one string.Concat(...) makes, so each
                // translator writes its own join ('||', CONCAT(), '+'). The arithmetic Add node would make
                // MySQL and SQLite add the strings as numbers.
                return this.CreateConcat(left, right);
            }
            var nodeType = this.ToNullSafeComparison(this.GetSqlExpressionType(this.Expression.NodeType));
            SqlBinaryExpression result = this.SqlFactory.CreateBinary(left, right, nodeType);
            return result;
        }

        /// <summary>
        ///     <para>
        ///         C# compares NULLs as values: <c>null != 1</c> is true. In SQL it is NULL, so
        ///         <c>WHERE e.ManagerId &lt;&gt; 1</c> dropped the rows with no manager. A <c>!=</c> with a side that can
        ///         be NULL becomes the neutral <see cref="SqlExpressionType.NullSafeNotEqual"/>, and the translator
        ///         picks the SQL (<c>(e.ManagerId &lt;&gt; 1 OR e.ManagerId IS NULL)</c>). Decided from the C# types
        ///         only (see <see cref="ClrNullability"/>).
        ///     </para>
        ///     <para>
        ///         <c>==</c> stays SQL's <c>=</c>. With a NULL literal or parameter the translator already writes
        ///         <c>IS NULL</c>; between two columns, two NULLs do not match, as in a join on keys (a NULL foreign key
        ///         matches nothing), and the key correlations and navigation joins keep a plain, indexable <c>=</c>.
        ///     </para>
        /// </summary>
        private SqlExpressionType ToNullSafeComparison(SqlExpressionType nodeType)
        {
            if (nodeType == SqlExpressionType.NotEqual &&
                (ClrNullability.CanBeNull(this.Expression.Left) || ClrNullability.CanBeNull(this.Expression.Right)))
                return SqlExpressionType.NullSafeNotEqual;
            return nodeType;
        }

        private SqlExpression CreateConcat(SqlExpression left, SqlExpression right)
        {
            // a + b + c is Add(Add(a, b), c): joining is associative, so every operand goes into one flat node
            var operands = new List<SqlExpression>();
            AddConcatOperands(operands, left);
            AddConcatOperands(operands, right);
            return this.SqlFactory.CreateStringFunction(SqlStringFunction.Concat, operands[0], operands.Skip(1).ToArray());
        }

        private static void AddConcatOperands(List<SqlExpression> operands, SqlExpression operand)
        {
            // string.Concat(string[]) keeps its values as one collection operand; that node stays whole
            if (operand is SqlStringFunctionExpression concat
                && concat.StringFunction == SqlStringFunction.Concat
                && !(concat.StringExpression is SqlCollectionExpression))
            {
                operands.Add(concat.StringExpression);
                if (concat.Arguments != null)
                    operands.AddRange(concat.Arguments);
            }
            else
                operands.Add(operand);
        }

        private bool IsStringConcatenation()
            => this.Expression.NodeType == ExpressionType.Add && this.Expression.Type == typeof(string);

        private SqlExpression CastToStringIfNotString(SqlExpression converted, Expression operand)
        {
            // look through the (object) box C# adds around the non-string operand
            while (operand.NodeType == ExpressionType.Convert || operand.NodeType == ExpressionType.ConvertChecked)
                operand = ((UnaryExpression)operand).Operand;
            if (operand.Type == typeof(string))
                return converted;
            if (this.sqlDataTypeFactory is null)
                throw new InvalidOperationException($"'{operand.Type}' is added to a string, which needs a cast to a string, but no {nameof(ISqlDataTypeFactory)} was given to {nameof(BinaryExpressionConverter)}.");
            // same type as ToString(): -1 means max length
            return this.SqlFactory.CreateCast(converted, this.sqlDataTypeFactory.CreateNonUnicodeString(-1));
        }

        /// <summary>
        ///     <para>
        ///         Gets the SQL expression type corresponding to the specified binary expression type.
        ///     </para>
        /// </summary>
        /// <param name="nodeType">The type of the binary expression.</param>
        /// <returns>The corresponding SQL expression type.</returns>
        /// <exception cref="NotSupportedException">Thrown when the binary operator is not supported.</exception>
        protected virtual SqlExpressionType GetSqlExpressionType(ExpressionType nodeType)
        {
            switch (nodeType)
            {
                case ExpressionType.Add:
                    return SqlExpressionType.Add;
                case ExpressionType.Subtract:
                    return SqlExpressionType.Subtract;
                case ExpressionType.Multiply:
                    return SqlExpressionType.Multiply;
                case ExpressionType.Divide:
                    return SqlExpressionType.Divide;
                case ExpressionType.Modulo:
                    return SqlExpressionType.Modulus;
                case ExpressionType.LessThan:
                    return SqlExpressionType.LessThan;
                case ExpressionType.LessThanOrEqual:
                    return SqlExpressionType.LessThanOrEqual;
                case ExpressionType.GreaterThan:
                    return SqlExpressionType.GreaterThan;
                case ExpressionType.GreaterThanOrEqual:
                    return SqlExpressionType.GreaterThanOrEqual;
                case ExpressionType.Equal:
                    return SqlExpressionType.Equal;
                case ExpressionType.NotEqual:
                    return SqlExpressionType.NotEqual;
                case ExpressionType.AndAlso:
                    return SqlExpressionType.AndAlso;
                case ExpressionType.OrElse:
                    return SqlExpressionType.OrElse;
                case ExpressionType.Coalesce:
                    return SqlExpressionType.Coalesce;
                default:
                    throw new NotSupportedException($"The binary operator '{nodeType}' is not supported.");
            }
        }
    }
}
