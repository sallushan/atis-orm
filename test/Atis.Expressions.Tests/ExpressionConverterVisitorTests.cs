namespace Atis.Expressions.Tests
{
    public class ExpressionConverterVisitorTests
    {
        [Fact]
        public void Constructor_TreeConverterIsNull_ThrowsArgumentNullException()
        {
            var exception = Assert.Throws<ArgumentNullException>(
                () => new ExpressionConverterVisitor<TestNode, string>(null!));

            Assert.Equal("treeConverter", exception.ParamName);
        }

        [Fact]
        public void Visit_BaseVisitIsNull_ThrowsArgumentNullException()
        {
            var visitor = new ExpressionConverterVisitor<TestNode, string>(
                new RecordingTreeConverter());

            var exception = Assert.Throws<ArgumentNullException>(
                () => visitor.Visit(new TestNode("node"), null!));

            Assert.Equal("baseVisit", exception.ParamName);
        }

        [Fact]
        public void Visit_Tree_ConvertsChildrenInTraversalOrder()
        {
            var left = new TestNode("left");
            var right = new TestNode("right");
            var root = new TestNode("root", left, right);
            var treeConverter = new RecordingTreeConverter();
            var visitor = new ExpressionConverterVisitor<TestNode, string>(treeConverter);

            TestNode Visit(TestNode node) => visitor.Visit(
                node,
                visitedNode =>
                {
                    foreach (var child in visitedNode.Children)
                    {
                        Visit(child);
                    }

                    return visitedNode;
                });

            var visitedExpression = Visit(root);
            var convertedExpression = visitor.GetConvertedExpression();

            Assert.Same(root, visitedExpression);
            Assert.Equal(new[] { "root", "left", "right" }, treeConverter.BeforeVisitOrder);
            Assert.Equal(new[] { "left", "right", "root" }, treeConverter.ConversionOrder);
            Assert.Equal("root(left,right)", convertedExpression);
        }

        [Fact]
        public void Visit_ConversionIsOverridden_SkipsTraversalAndRegularConversion()
        {
            var node = new TestNode("node");
            var treeConverter = new RecordingTreeConverter
            {
                OverrideNode = node,
                OverrideValue = "overridden"
            };
            var visitor = new ExpressionConverterVisitor<TestNode, string>(treeConverter);
            var baseVisitCalled = false;

            var visitedExpression = visitor.Visit(
                node,
                visitedNode =>
                {
                    baseVisitCalled = true;
                    return visitedNode;
                });

            Assert.Same(node, visitedExpression);
            Assert.False(baseVisitCalled);
            Assert.Empty(treeConverter.BeforeVisitOrder);
            Assert.Empty(treeConverter.ConversionOrder);
            Assert.Equal("overridden", visitor.GetConvertedExpression());
        }

        private sealed class TestNode
        {
            public TestNode(string value, params TestNode[] children)
            {
                Value = value;
                Children = children;
            }

            public string Value { get; }

            public IReadOnlyList<TestNode> Children { get; }
        }

        private sealed class RecordingTreeConverter : IExpressionTreeConverter<TestNode, string>
        {
            public List<string> BeforeVisitOrder { get; } = new();

            public List<string> ConversionOrder { get; } = new();

            public TestNode? OverrideNode { get; init; }

            public string? OverrideValue { get; init; }

            public string Convert(TestNode sourceExpression, string[] convertedChildren)
            {
                ConversionOrder.Add(sourceExpression.Value);
                return convertedChildren.Length == 0
                    ? sourceExpression.Value
                    : $"{sourceExpression.Value}({string.Join(",", convertedChildren)})";
            }

            public void OnBeforeVisit(TestNode sourceExpression)
                => BeforeVisitOrder.Add(sourceExpression.Value);

            public void Reset()
            {
            }

            public bool TryOverrideChildConversion(
                TestNode node,
                out string convertedExpression)
            {
                if (ReferenceEquals(node, OverrideNode))
                {
                    convertedExpression = OverrideValue!;
                    return true;
                }

                convertedExpression = null!;
                return false;
            }
        }
    }
}
