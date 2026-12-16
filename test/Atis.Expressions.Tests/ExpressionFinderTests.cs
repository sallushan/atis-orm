using System.Linq.Expressions;

namespace Atis.Expressions.Tests
{
    public class ExpressionFinderTests
    {
        [Fact]
        public void FindIn_TargetIsNested_ReturnsTrue()
        {
            Expression<Func<int, int>> expression = x => x + 1;
            var target = expression.Body;

            var found = new ExpressionFinder(target).FindIn(expression);

            Assert.True(found);
        }

        [Fact]
        public void FindIn_EquivalentButDifferentInstance_ReturnsFalse()
        {
            Expression<Func<int, int>> expression = x => x + 1;
            var target = Expression.Constant(1);

            var found = new ExpressionFinder(target).FindIn(expression);

            Assert.False(found);
        }

        [Fact]
        public void Constructor_TargetIsNull_ThrowsArgumentNullException()
        {
            var exception = Assert.Throws<ArgumentNullException>(
                () => new ExpressionFinder(null!));

            Assert.Equal("target", exception.ParamName);
        }

        [Fact]
        public void FindIn_ExpressionIsNull_ThrowsArgumentNullException()
        {
            var finder = new ExpressionFinder(Expression.Constant(1));

            var exception = Assert.Throws<ArgumentNullException>(
                () => finder.FindIn(null!));

            Assert.Equal("node", exception.ParamName);
        }

        [Fact]
        public void FindIn_WhenReused_ResetsFoundState()
        {
            Expression<Func<int, int>> expression = x => x + 1;
            var finder = new ExpressionFinder(expression.Body);

            Assert.True(finder.FindIn(expression));

            Expression<Func<int, int>> otherExpression = x => x * 2;

            Assert.False(finder.FindIn(otherExpression));
            Assert.False(finder.Found);
        }
    }
}
