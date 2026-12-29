using Atis.Expressions;
using Atis.SqlExpressionEngine.Abstractions;
using Atis.SqlExpressionEngine.SqlExpressions;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Text;

namespace Atis.SqlExpressionEngine.ExpressionConverters
{

    public class StringCompareToConverterFactory : LinqToSqlExpressionConverterFactoryBase<BinaryExpression>
    {
        public StringCompareToConverterFactory() : base()
        {
        }

        /// <inheritdoc />
        public override bool TryCreate(IConverterDependencies converterDependencies, Expression expression, ExpressionConverterBase<Expression, SqlExpression>[] converterStack, out ExpressionConverterBase<Expression, SqlExpression> converter)
        {
            if (expression is BinaryExpression binaryExpression &&
                StringCompareToConverter.TryRead(binaryExpression, out _, out _, out _))
            {
                var d = this.GetConverterDependencies(converterDependencies);
                converter = new StringCompareToConverter(d, binaryExpression, converterStack);
                return true;
            }
            converter = null;
            return false;
        }
    }

    public class StringCompareToConverter : LinqToNonSqlQueryConverterBase<BinaryExpression>
    {
        public StringCompareToConverter(LinqToSqlExpressionConverterDependencies dependencies, BinaryExpression expression, ExpressionConverterBase<Expression, SqlExpression>[] converters) : base(dependencies, expression, converters)
        {
        }

        /// <summary>
        ///     Reads <c>a.CompareTo(b) op c</c> or <c>string.Compare(a, b) op c</c>, with the constant <c>c</c> (-1, 0
        ///     or 1) on either side. The result is turned around so that the call is on the left: <c>0 &lt; a.CompareTo(b)</c>
        ///     is read as <c>a.CompareTo(b) &gt; 0</c>.
        /// </summary>
        internal static bool TryRead(BinaryExpression binary, out MethodCallExpression compareCall, out int constant, out ExpressionType operation)
        {
            compareCall = null;
            constant = 0;
            operation = binary.NodeType;
            if (!IsComparison(operation))
                return false;
            if (IsStringCompare(binary.Left) && TryReadSign(binary.Right, out constant))
            {
                compareCall = (MethodCallExpression)binary.Left;
                return true;
            }
            if (IsStringCompare(binary.Right) && TryReadSign(binary.Left, out constant))
            {
                compareCall = (MethodCallExpression)binary.Right;
                operation = Mirror(operation);
                return true;
            }
            return false;
        }

        private static bool IsComparison(ExpressionType nodeType)
            => nodeType == ExpressionType.GreaterThan || nodeType == ExpressionType.GreaterThanOrEqual ||
               nodeType == ExpressionType.LessThan || nodeType == ExpressionType.LessThanOrEqual ||
               nodeType == ExpressionType.Equal || nodeType == ExpressionType.NotEqual;

        private static bool IsStringCompare(Expression expression)
            => expression is MethodCallExpression call &&
               call.Method.DeclaringType == typeof(string) &&
               (call.Method.Name == nameof(string.CompareTo) || call.Method.Name == nameof(string.Compare));

        // string.Compare gives only the sign in SQL, so only -1, 0 and 1 can be compared with
        private static bool TryReadSign(Expression expression, out int value)
        {
            if (expression is ConstantExpression constantExpression && constantExpression.Value is int number && number >= -1 && number <= 1)
            {
                value = number;
                return true;
            }
            value = 0;
            return false;
        }

        // c op x  is  x op' c
        private static ExpressionType Mirror(ExpressionType operation)
        {
            switch (operation)
            {
                case ExpressionType.GreaterThan: return ExpressionType.LessThan;
                case ExpressionType.GreaterThanOrEqual: return ExpressionType.LessThanOrEqual;
                case ExpressionType.LessThan: return ExpressionType.GreaterThan;
                case ExpressionType.LessThanOrEqual: return ExpressionType.GreaterThanOrEqual;
                default: return operation;      // == and != read the same both ways
            }
        }

        /// <inheritdoc />
        public override bool TryCreateChildConverter(Expression childNode, ExpressionConverterBase<Expression, SqlExpression>[] converterStack, out ExpressionConverterBase<Expression, SqlExpression> childConverter)
        {
            if (TryRead(this.Expression, out var compareCall, out _, out _) && childNode == compareCall)
            {
                childConverter = new StringCompareMethodConverter(this.ConverterDependencies, compareCall, converterStack);
                return true;
            }
            return base.TryCreateChildConverter(childNode, converterStack, out childConverter);
        }

        /// <inheritdoc />
        public override SqlExpression Convert(SqlExpression[] convertedChildren)
        {
            if (!TryRead(this.Expression, out _, out var constant, out var operation))
                throw new InvalidOperationException($"'{this.Expression}' is not a string comparison with -1, 0 or 1.");

            var collection = convertedChildren.OfType<SqlCollectionExpression>().FirstOrDefault()
                                ?? throw new InvalidOperationException("String comparison was not correct, the compared strings were not converted.");
            if (!(collection.SqlExpressions?.Count() >= 2))
                throw new InvalidOperationException("Left-hand side must have at least two string expressions.");

            var str1 = collection.SqlExpressions.First();
            var str2 = collection.SqlExpressions.ElementAt(1);

            // string.Compare(str1, str2) gives -1, 0 or 1 here (the sign is all SQL can give). Find which of the
            // three the comparison accepts, then write the SQL comparison that accepts the same ones, e.g.
            //      Compare(a, b) == -1     accepts -1          a < b
            //      Compare(a, b) < 1       accepts -1, 0       a <= b
            //      Compare(a, b) != 0      accepts -1, 1       a <> b
            //      Compare(a, b) <= 1      accepts all         always true
            //      Compare(a, b) > 1       accepts none        always false
            var acceptsLess = Holds(-1, operation, constant);
            var acceptsEqual = Holds(0, operation, constant);
            var acceptsGreater = Holds(1, operation, constant);

            SqlExpressionType binaryNodeType;
            if (acceptsLess && acceptsEqual && acceptsGreater)
                return this.CreateConstantPredicate(true);
            else if (!acceptsLess && !acceptsEqual && !acceptsGreater)
                return this.CreateConstantPredicate(false);
            else if (acceptsLess && acceptsEqual)
                binaryNodeType = SqlExpressionType.LessThanOrEqual;
            else if (acceptsEqual && acceptsGreater)
                binaryNodeType = SqlExpressionType.GreaterThanOrEqual;
            else if (acceptsLess && acceptsGreater)
                binaryNodeType = SqlExpressionType.NotEqual;
            else if (acceptsLess)
                binaryNodeType = SqlExpressionType.LessThan;
            else if (acceptsEqual)
                binaryNodeType = SqlExpressionType.Equal;
            else
                binaryNodeType = SqlExpressionType.GreaterThan;

            return this.SqlFactory.CreateBinary(str1, str2, binaryNodeType);
        }

        private static bool Holds(int sign, ExpressionType operation, int constant)
        {
            switch (operation)
            {
                case ExpressionType.GreaterThan: return sign > constant;
                case ExpressionType.GreaterThanOrEqual: return sign >= constant;
                case ExpressionType.LessThan: return sign < constant;
                case ExpressionType.LessThanOrEqual: return sign <= constant;
                case ExpressionType.Equal: return sign == constant;
                case ExpressionType.NotEqual: return sign != constant;
                default: throw new InvalidOperationException($"Unsupported binary expression type: {operation}.");
            }
        }

        /// <summary>
        ///     <c>1 = 1</c> for a comparison that always holds, <c>1 = 0</c> for one that never does.
        /// </summary>
        private SqlExpression CreateConstantPredicate(bool value)
            => this.SqlFactory.CreateBinary(this.SqlFactory.CreateLiteral(1), this.SqlFactory.CreateLiteral(value ? 1 : 0), SqlExpressionType.Equal);

        private class StringCompareMethodConverter : LinqToNonSqlQueryConverterBase<MethodCallExpression>
        {
            public StringCompareMethodConverter(LinqToSqlExpressionConverterDependencies dependencies, MethodCallExpression expression, ExpressionConverterBase<Expression, SqlExpression>[] converters) 
                : base(dependencies, expression, converters)
            {
            }

            public override SqlExpression Convert(SqlExpression[] convertedChildren)
            {
                // stringField1.CompareTo(stringField2)
                // string.Compare(stringField1, stringField2)
                if (convertedChildren.Length < 2)
                    throw new InvalidOperationException("String.CompareTo / String.Compare requires at least 2 arguments.");

                return this.SqlFactory.CreateCollection(convertedChildren.Take(2));
            }
        }
    }
}
