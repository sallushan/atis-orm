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
                (binaryExpression.NodeType == ExpressionType.GreaterThan ||
                binaryExpression.NodeType == ExpressionType.GreaterThanOrEqual ||
                binaryExpression.NodeType == ExpressionType.LessThan ||
                binaryExpression.NodeType == ExpressionType.LessThanOrEqual ||
                binaryExpression.NodeType == ExpressionType.Equal ||
                binaryExpression.NodeType == ExpressionType.NotEqual) &&
                binaryExpression.Left is MethodCallExpression methodCallExpression &&
                (methodCallExpression.Method.Name == nameof(string.CompareTo) ||
                methodCallExpression.Method.Name == nameof(string.Compare))
                &&
                methodCallExpression.Method.DeclaringType == typeof(string) &&
                binaryExpression.Right is ConstantExpression constantExpression &&
                (constantExpression.Value?.Equals(0) == true || constantExpression.Value?.Equals(1) == true))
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

        /// <inheritdoc />
        public override bool TryCreateChildConverter(Expression childNode, ExpressionConverterBase<Expression, SqlExpression>[] converterStack, out ExpressionConverterBase<Expression, SqlExpression> childConverter)
        {
            if (childNode == this.Expression.Left && childNode is MethodCallExpression stringCompareMethodCall)
            {
                childConverter = new StringCompareMethodConverter(this.ConverterDependencies, stringCompareMethodCall, converterStack);
                return true;
            }
            return base.TryCreateChildConverter(childNode, converterStack, out childConverter);
        }

        /// <inheritdoc />
        public override SqlExpression Convert(SqlExpression[] convertedChildren)
        {
            // left > right
            // left = method call expression
            // right = constant expression
            if (convertedChildren.Length < 2)
                throw new InvalidOperationException("String comparison was not correct, should have at-least 2 conversions.");

            var collection = convertedChildren[0].CastTo<SqlCollectionExpression>("String comparison was not correct, left hand side should be a collection of expressions.");
            if (!(collection.SqlExpressions?.Count() >= 2))
                throw new InvalidOperationException("Left-hand side must have at least two string expressions.");

            var str1 = collection.SqlExpressions.First();
            var str2 = collection.SqlExpressions.ElementAt(1);
            var constantValue = (convertedChildren[1] as SqlLiteralExpression).LiteralValue as int?
                                ??
                                throw new InvalidOperationException("String comparison was not correct, right hand side should be a literal int value.");

            if (constantValue < 0 || constantValue > 1)
                throw new InvalidOperationException("String comparison was not correct, right hand side should be a literal int value of 0 or 1.");

            SqlExpressionType binaryNodeType;
            switch (this.Expression.NodeType)
            {
                // string.Compare returns -1, 0 or 1 here (the sign is all SQL can give), so a comparison with 1 that
                // always or never holds becomes a predicate that is always true or always false
                case ExpressionType.GreaterThan:
                    // string.Compare(str1, str2) > 1           (never)
                    // string.Compare(str1, str2) > 0           (str1 > str2)
                    if (constantValue == 1)
                        return this.CreateConstantPredicate(false);
                    binaryNodeType = SqlExpressionType.GreaterThan;
                    break;
                case ExpressionType.GreaterThanOrEqual:
                    // string.Compare(str1, str2) >= 1          (str1 > str1)
                    // string.Compare(str1, str2) >= 0          (str1 >= str1)
                    if (constantValue == 1)
                        binaryNodeType = SqlExpressionType.GreaterThan;
                    else // else constantValue = 0
                        binaryNodeType = SqlExpressionType.GreaterThanOrEqual;
                    break;
                case ExpressionType.LessThan:
                    // string.Compare(str1, str2) < 1           (str1 <= str2)
                    // string.Compare(str1, str2) < 0           (str1 < str2)
                    if (constantValue == 1)
                        binaryNodeType = SqlExpressionType.LessThanOrEqual;
                    else // else constantValue = 0
                        binaryNodeType = SqlExpressionType.LessThan;
                    break;
                case ExpressionType.LessThanOrEqual:
                    // string.Compare(str1, str2) <= 1          (always)
                    // string.Compare(str1, str2) <= 0          (str1 <= str2)
                    if (constantValue == 1)
                        return this.CreateConstantPredicate(true);
                    binaryNodeType = SqlExpressionType.LessThanOrEqual;
                    break;
                case ExpressionType.Equal:
                    // string.Compare(str1, str2) == 1          (str1 > str1)
                    // string.Compare(str1, str2) == 0          (str1 == str2)
                    if (constantValue == 1)
                        binaryNodeType = SqlExpressionType.GreaterThan;
                    else // else constantValue = 0
                        binaryNodeType = SqlExpressionType.Equal;
                    break;
                case ExpressionType.NotEqual:
                    // string.Compare(str1, str2) != 1          (str1 <= str1)
                    // string.Compare(str1, str2) != 0          (str1 != str2)
                    if (constantValue == 1)
                        binaryNodeType = SqlExpressionType.LessThanOrEqual;
                    else // else constantValue = 0
                        binaryNodeType = SqlExpressionType.NotEqual;
                    break;
                default:
                    throw new InvalidOperationException($"Unsupported binary expression type: {this.Expression.NodeType}.");
            }

            return this.SqlFactory.CreateBinary(str1, str2, binaryNodeType);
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
