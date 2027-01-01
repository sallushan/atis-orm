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
    /// <summary>
    /// 
    /// </summary>
    public class DateSubtractConverterFactory : LinqToSqlExpressionConverterFactoryBase<MemberExpression>
    {
        private static readonly HashSet<string> supportedMembers = new HashSet<string>(
            new[] {
                nameof(TimeSpan.Days),
                nameof(TimeSpan.Hours),
                nameof(TimeSpan.Minutes),
                nameof(TimeSpan.Seconds),
                nameof(TimeSpan.Milliseconds),
                nameof(TimeSpan.Ticks),
            });

        public DateSubtractConverterFactory() : base()
        {
        }

        /// <inheritdoc/>
        public override bool TryCreate(IConverterDependencies converterDependencies, Expression expression, ExpressionConverterBase<Expression, SqlExpression>[] converterStack, out ExpressionConverterBase<Expression, SqlExpression> converter)
        {
            if (expression is MemberExpression memberExpression &&
                supportedMembers.Contains(memberExpression.Member.Name) &&
                memberExpression.Expression is MethodCallExpression methodCallExpression &&
                methodCallExpression.Method.DeclaringType == typeof(DateTime) &&
                methodCallExpression.Method.Name == nameof(DateTime.Subtract))
            {
                var linqConverterDependencies = this.GetConverterDependencies(converterDependencies);
                converter = new DateSubtractConverter(linqConverterDependencies, memberExpression, converterStack);
                return true;
            }
            converter = null;
            return false;
        }
    }

    public class DateSubtractConverter : LinqToNonSqlQueryConverterBase<MemberExpression>
    {
        public DateSubtractConverter(LinqToSqlExpressionConverterDependencies converterDependencies, MemberExpression expression, ExpressionConverterBase<Expression, SqlExpression>[] converters) : base(converterDependencies, expression, converters)
        {
        }

        /// <inheritdoc/>
        public override bool TryCreateChildConverter(Expression childNode, ExpressionConverterBase<Expression, SqlExpression>[] converterStack, out ExpressionConverterBase<Expression, SqlExpression> childConverter)
        {
            if (childNode == this.Expression.Expression && childNode is MethodCallExpression methodCallExpression)
            {
                childConverter = new DateSubtractMethodCallConverter(this.ConverterDependencies, methodCallExpression, converterStack);
                return true;
            }
            return base.TryCreateChildConverter(childNode, converterStack, out childConverter);
        }

        /// <inheritdoc/>
        public override SqlExpression Convert(SqlExpression[] convertedChildren)
        {
            if (convertedChildren.Length == 0)
                throw new InvalidOperationException($"No children were converted, expected at-least 1.");
            var collection = convertedChildren[0] as SqlCollectionExpression
                            ??
                            throw new InvalidOperationException($"Expected a collection, but got {convertedChildren[0].GetType()}.");

            if (collection.SqlExpressions.Count() != 2)
                throw new ArgumentException($"Expected 2 children, but got {collection.SqlExpressions.Count()}.");

            // later.Subtract(earlier).Days  =  later - earlier
            // The receiver is the END of the interval and the argument is the START,
            // so DATEDIFF(part, start, end) gives the same sign as C#.
            var dateEnd = collection.SqlExpressions.ElementAt(0);
            var dateStart = collection.SqlExpressions.ElementAt(1);
            SqlDatePart datePart;
            switch(this.Expression.Member.Name)
            {
                // Days and Ticks are totals in C# (days is the largest unit of a TimeSpan),
                // so a DATEDIFF on that part matches them.
                case nameof(TimeSpan.Days):
                    datePart = SqlDatePart.Day;
                    break;
                case nameof(TimeSpan.Ticks):
                    datePart = SqlDatePart.Tick;
                    break;
                // Hours, Minutes, Seconds and Milliseconds are only one part of a TimeSpan
                // (Hours is 0-23), while DATEDIFF gives the total, so refuse them.
                case nameof(TimeSpan.Hours):
                case nameof(TimeSpan.Minutes):
                case nameof(TimeSpan.Seconds):
                case nameof(TimeSpan.Milliseconds):
                    throw new NotSupportedException(
                        $"'DateTime.Subtract(..).{this.Expression.Member.Name}' cannot be translated to SQL. " +
                        $"TimeSpan.{this.Expression.Member.Name} is only one part of the interval " +
                        $"(for example Hours is 0-23), while SQL can only give the total. " +
                        $"Only '.{nameof(TimeSpan.Days)}' and '.{nameof(TimeSpan.Ticks)}' are supported after Subtract.");
                default:
                    throw new NotSupportedException($"Unsupported member: {this.Expression.Member.Name}");
            }
            return this.SqlFactory.CreateDateSubtract(datePart, dateStart, dateEnd);
        }

        private class DateSubtractMethodCallConverter : LinqToNonSqlQueryConverterBase<MethodCallExpression>
        {
            public DateSubtractMethodCallConverter(LinqToSqlExpressionConverterDependencies converterDependencies, MethodCallExpression expression, ExpressionConverterBase<Expression, SqlExpression>[] converters) : base(converterDependencies, expression, converters)
            {
            }

            /// <inheritdoc/>
            public override SqlExpression Convert(SqlExpression[] convertedChildren)
            {
                // dateField.Subtract(otherField)
                return this.SqlFactory.CreateCollection(convertedChildren);
            }
        }
    }
}
