namespace Atis.Expressions.Tests
{
    public class ExpressionConverterBaseTests
    {
        [Fact]
        public void Constructor_InitializesExpressionAndParentContext()
        {
            var parent = new TestConverter("parent", Array.Empty<TestConverter>());
            var child = new TestConverter("child", new[] { parent });

            Assert.Equal("child", child.Expression);
            Assert.Same(parent, child.ParentConverter);
            Assert.Equal("parent", child.ParentExpression);
            Assert.Same(parent, Assert.Single(child.ConverterStack));
        }

        [Fact]
        public void DefaultExtensionMethods_DoNotOverrideConversion()
        {
            var converter = new TestConverter("node", Array.Empty<TestConverter>());
            var convertedExpression = "converted";

            var conversionOverridden = converter.TryOverrideChildConversion(
                "child",
                out var overriddenExpression);
            var converterCreated = converter.TryCreateChildConverter(
                "child",
                Array.Empty<ExpressionConverterBase<string, string>>(),
                out var childConverter);
            var transformedExpression = converter.TransformConvertedChild(
                null!,
                "child",
                convertedExpression);

            Assert.False(conversionOverridden);
            Assert.Null(overriddenExpression);
            Assert.False(converterCreated);
            Assert.Null(childConverter);
            Assert.Same(convertedExpression, transformedExpression);
        }

        private sealed class TestConverter : ExpressionConverterBase<string, string>
        {
            public TestConverter(string expression, IReadOnlyList<TestConverter> converterStack)
                : base(expression, converterStack)
            {
            }

            public override string CreateFromChildren(string[] convertedChildren)
                => Expression;
        }
    }
}
