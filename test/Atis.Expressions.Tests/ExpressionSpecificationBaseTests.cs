using System.Linq.Expressions;

namespace Atis.Expressions.Tests
{
    public class ExpressionSpecificationBaseTests
    {
        [Theory]
        [InlineData(2, true)]
        [InlineData(3, false)]
        public void IsSatisfiedBy_EvaluatesSpecification(int value, bool expected)
        {
            var specification = new EvenNumberSpecification();

            var result = specification.IsSatisfiedBy(value);

            Assert.Equal(expected, result);
        }

        [Fact]
        public void IsSatisfiedBy_CalledMultipleTimes_CompilesExpressionOnce()
        {
            var specification = new EvenNumberSpecification();

            specification.IsSatisfiedBy(2);
            specification.IsSatisfiedBy(4);

            Assert.Equal(1, specification.ToExpressionCallCount);
        }

        [Fact]
        public void IExpressionSpecification_DelegatesToTypedSpecification()
        {
            IExpressionSpecification specification = new EvenNumberSpecification();

            var expression = specification.ToExpression();

            Assert.IsAssignableFrom<Expression<Func<int, bool>>>(expression);
            Assert.True(specification.IsSatisfiedBy(2));
            Assert.False(specification.IsSatisfiedBy(3));
        }

        private sealed class EvenNumberSpecification : ExpressionSpecificationBase<int>
        {
            public int ToExpressionCallCount { get; private set; }

            public override Expression<Func<int, bool>> ToExpression()
            {
                ToExpressionCallCount++;
                return value => value % 2 == 0;
            }
        }
    }
}
