using System.Linq.Expressions;

namespace Atis.Expressions.Tests
{
    public class ExpressionReplacementVisitorTests
    {
        [Fact]
        public void Replace_MatchingNestedExpression_ReplacesIt()
        {
            Expression<Func<int, int>> expression = x => x + 1;
            var original = ((BinaryExpression)expression.Body).Right;
            var replacement = Expression.Constant(10);

            var result = (Expression<Func<int, int>>)
                ExpressionReplacementVisitor.Replace(original, replacement, expression);

            var resultBody = Assert.IsAssignableFrom<BinaryExpression>(result.Body);
            Assert.Same(replacement, resultBody.Right);
            Assert.Equal(12, result.Compile()(2));
            Assert.Equal(3, expression.Compile()(2));
        }

        [Fact]
        public void Replace_EquivalentButDifferentInstance_DoesNotReplaceIt()
        {
            Expression<Func<int, int>> expression = x => x + 1;
            var original = ((BinaryExpression)expression.Body).Right;
            var equivalentExpression = Expression.Constant(1);

            var result = (Expression<Func<int, int>>)
                ExpressionReplacementVisitor.Replace(
                    equivalentExpression,
                    Expression.Constant(10),
                    expression);

            var resultBody = Assert.IsAssignableFrom<BinaryExpression>(result.Body);
            Assert.Same(original, resultBody.Right);
            Assert.Equal(3, result.Compile()(2));
        }

        [Fact]
        public void Replace_MultipleMatchingExpressions_ReplacesEachOne()
        {
            Expression<Func<int, int>> expression = x => (x + 1) * 2;
            var multiply = (BinaryExpression)expression.Body;
            var add = (BinaryExpression)multiply.Left;
            var firstReplacement = Expression.Constant(10);
            var secondReplacement = Expression.Constant(20);

            var result = (Expression<Func<int, int>>)
                ExpressionReplacementVisitor.Replace(
                    new[] { add.Right, multiply.Right },
                    new[] { firstReplacement, secondReplacement },
                    expression);

            var resultMultiply = Assert.IsAssignableFrom<BinaryExpression>(result.Body);
            var resultAdd = Assert.IsAssignableFrom<BinaryExpression>(resultMultiply.Left);
            Assert.Same(firstReplacement, resultAdd.Right);
            Assert.Same(secondReplacement, resultMultiply.Right);
            Assert.Equal(220, result.Compile()(1));
        }

        [Fact]
        public void Constructor_MismatchedListCounts_ThrowsArgumentException()
        {
            var originals = new[] { Expression.Constant(1) };
            var replacements = Array.Empty<Expression>();

            Assert.Throws<ArgumentException>(
                () => new ExpressionReplacementVisitor(originals, replacements));
        }
    }
}
