namespace Atis.Expressions.Tests
{
    public class ExpressionTreeConverterTests
    {
        [Fact]
        public void Constructor_DependencyProviderIsNull_ThrowsArgumentNullException()
        {
            var factory = new TestConverterFactory();

            var exception = Assert.Throws<ArgumentNullException>(
                () => new ExpressionTreeConverter<TestNode, string>(
                    null!,
                    new[] { factory }));

            Assert.Equal("converterDependencyProvider", exception.ParamName);
        }

        [Fact]
        public void Constructor_FactoriesAreNullOrEmpty_ThrowsArgumentNullException()
        {
            var dependencyProvider = new TestDependencyProvider();

            var nullException = Assert.Throws<ArgumentNullException>(
                () => new ExpressionTreeConverter<TestNode, string>(
                    dependencyProvider,
                    null!));
            var emptyException = Assert.Throws<ArgumentNullException>(
                () => new ExpressionTreeConverter<TestNode, string>(
                    dependencyProvider,
                    Array.Empty<IExpressionConverterFactory<TestNode, string>>()));

            Assert.Equal("converterFactories", nullException.ParamName);
            Assert.Equal("converterFactories", emptyException.ParamName);
        }

        [Fact]
        public void Constructor_FactoryDependency_IsProvidedDuringConverterCreation()
        {
            var service = new TestService();
            var dependencyProvider = new TestDependencyProvider();
            dependencyProvider.Add<ITestService>(service);
            var factory = new TestConverterFactory(typeof(ITestService));
            var treeConverter = new ExpressionTreeConverter<TestNode, string>(
                dependencyProvider,
                new[] { factory });

            treeConverter.OnBeforeVisit(new TestNode("node"));

            Assert.Same(service, factory.ReceivedDependencies!.GetRequired<ITestService>());
            Assert.Equal(1, dependencyProvider.GetRequestCount(typeof(ITestService)));
        }

        [Fact]
        public void Convert_ChildAndParent_RunsLifecycleAndTransformsChild()
        {
            var factory = new TestConverterFactory();
            var treeConverter = new ExpressionTreeConverter<TestNode, string>(
                new TestDependencyProvider(),
                new[] { factory });
            var parentNode = new TestNode("parent");
            var childNode = new TestNode("child");

            treeConverter.OnBeforeVisit(parentNode);
            treeConverter.OnBeforeVisit(childNode);
            var convertedChild = treeConverter.Convert(childNode, Array.Empty<string>());
            var convertedParent = treeConverter.Convert(parentNode, new[] { convertedChild });

            var parentConverter = factory.CreatedConverters[0];
            var childConverter = factory.CreatedConverters[1];
            Assert.Equal("[child]", convertedChild);
            Assert.Equal("parent([child])", convertedParent);
            Assert.Same(parentConverter, childConverter.ParentConverter);
            Assert.Equal(parentNode, childConverter.ParentExpression);
            Assert.Equal(new[] { childNode }, parentConverter.ChildrenBeforeVisit);
            Assert.Equal(1, parentConverter.BeforeVisitCallCount);
            Assert.Equal(1, parentConverter.AfterVisitCallCount);
            Assert.Equal(1, childConverter.BeforeVisitCallCount);
            Assert.Equal(1, childConverter.AfterVisitCallCount);
        }

        [Fact]
        public void Reset_AfterAConversionThatStoppedPartWay_EndsItsConvertersAndTheNextConversionHasNoParent()
        {
            var factory = new TestConverterFactory();
            var treeConverter = new ExpressionTreeConverter<TestNode, string>(
                new TestDependencyProvider(),
                new[] { factory });
            // a conversion that entered two nodes and then threw: nothing was popped
            treeConverter.OnBeforeVisit(new TestNode("parent"));
            treeConverter.OnBeforeVisit(new TestNode("child"));

            treeConverter.Reset();
            var next = new TestNode("next");
            treeConverter.OnBeforeVisit(next);
            var converted = treeConverter.Convert(next, Array.Empty<string>());

            Assert.Equal(1, factory.CreatedConverters[0].AfterVisitCallCount);
            Assert.Equal(1, factory.CreatedConverters[1].AfterVisitCallCount);
            var nextConverter = factory.CreatedConverters[2];
            Assert.Null(nextConverter.ParentConverter);
            // no leftover parent wrapped it as its child ("[next]")
            Assert.Equal("next", converted);
        }

        [Fact]
        public void Reset_NothingStarted_DoesNothing()
        {
            var factory = new TestConverterFactory();
            var treeConverter = new ExpressionTreeConverter<TestNode, string>(
                new TestDependencyProvider(),
                new[] { factory });

            treeConverter.Reset();

            Assert.Empty(factory.CreatedConverters);
        }

        [Fact]
        public void OnBeforeVisit_NoFactoryCanCreateConverter_ThrowsInvalidOperationException()
        {
            var factory = new TestConverterFactory
            {
                CanCreate = false
            };
            var treeConverter = new ExpressionTreeConverter<TestNode, string>(
                new TestDependencyProvider(),
                new[] { factory });

            var exception = Assert.Throws<InvalidOperationException>(
                () => treeConverter.OnBeforeVisit(new TestNode("node")));

            Assert.Contains("No Converter Factory has been defined", exception.Message);
        }

        private sealed record TestNode(string Value);

        private interface ITestService
        {
        }

        private sealed class TestService : ITestService
        {
        }

        private sealed class TestDependencyProvider : IExpressionConverterDependencyProvider
        {
            private readonly Dictionary<Type, object> dependencies = new();
            private readonly Dictionary<Type, int> requestCounts = new();

            public void Add<T>(T dependency) where T : class
                => dependencies.Add(typeof(T), dependency);

            public int GetRequestCount(Type type)
                => requestCounts.TryGetValue(type, out var count) ? count : 0;

            public object GetDependencyRequired(Type type)
            {
                requestCounts[type] = GetRequestCount(type) + 1;
                return dependencies[type];
            }

            public T GetDependencyRequired<T>()
                => (T)GetDependencyRequired(typeof(T));
        }

        private sealed class TestConverterFactory
            : IExpressionConverterFactory<TestNode, string>
        {
            private readonly IReadOnlyList<Type> dependencyTypes;

            public TestConverterFactory(params Type[] dependencyTypes)
            {
                this.dependencyTypes = dependencyTypes;
            }

            public bool CanCreate { get; init; } = true;

            public IConverterDependencies? ReceivedDependencies { get; private set; }

            public List<TestConverter> CreatedConverters { get; } = new();

            public IReadOnlyList<Type> GetConverterDependencyTypes()
                => dependencyTypes;

            public bool TryCreate(
                IConverterDependencies dependencyContainer,
                TestNode expression,
                ExpressionConverterBase<TestNode, string>[] convertersStack,
                out ExpressionConverterBase<TestNode, string> converter)
            {
                ReceivedDependencies = dependencyContainer;
                if (!CanCreate)
                {
                    converter = null!;
                    return false;
                }

                var testConverter = new TestConverter(expression, convertersStack);
                CreatedConverters.Add(testConverter);
                converter = testConverter;
                return true;
            }
        }

        private sealed class TestConverter : ExpressionConverterBase<TestNode, string>
        {
            public TestConverter(
                TestNode expression,
                IReadOnlyList<ExpressionConverterBase<TestNode, string>> converterStack)
                : base(expression, converterStack)
            {
            }

            public int BeforeVisitCallCount { get; private set; }

            public int AfterVisitCallCount { get; private set; }

            public List<TestNode> ChildrenBeforeVisit { get; } = new();

            public override void OnBeforeVisit()
                => BeforeVisitCallCount++;

            public override void OnAfterVisit()
                => AfterVisitCallCount++;

            public override void OnBeforeChildVisit(TestNode childNode)
                => ChildrenBeforeVisit.Add(childNode);

            public override string CreateFromChildren(string[] convertedChildren)
                => convertedChildren.Length == 0
                    ? Expression.Value
                    : $"{Expression.Value}({string.Join(",", convertedChildren)})";

            public override string TransformConvertedChild(
                ExpressionConverterBase<TestNode, string> childConverter,
                TestNode childNode,
                string convertedExpression)
                => $"[{convertedExpression}]";
        }
    }
}
