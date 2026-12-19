using System.Linq.Expressions;
using Atis.Expressions;
using Atis.SqlExpressionEngine.Abstractions;
using Atis.SqlExpressionEngine.ExpressionConverters;
using Atis.SqlExpressionEngine.Services;
using Atis.SqlExpressionEngine.SqlExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Atis.SqlExpressionEngine.Tests;

internal static class LinqToSqlTestConverter
{
    public static SqlExpression Convert(
        Expression expression, EntityMetadata? entity = null, IVariableIdentityProvider? identityProvider = null)
        => ConvertWithMappings(expression, entity is null ? [] : [entity], identityProvider);

    public static SqlExpression ConvertWithMappings(
        Expression expression, IReadOnlyList<EntityMetadata> entities, IVariableIdentityProvider? identityProvider = null)
    {
        var reflection = new ReflectionService();
        var evaluator = new ExpressionEvaluator();
        var services = new ConverterServices(new Dictionary<Type, object>
        {
            [typeof(IReflectionService)] = reflection,
            [typeof(IExpressionEvaluator)] = evaluator,
            [typeof(ISqlExpressionFactory)] = new SqlExpressionFactory(),
            [typeof(ISqlDataTypeFactory)] = new SqlDataTypeFactory(),
            [typeof(ILambdaParameterToDataSourceMapper)] = new LambdaParameterToDataSourceMapper(),
            [typeof(ILogger)] = NullLogger.Instance,
            [typeof(IModel)] = new TestModel(entities.ToDictionary(entity => entity.ClrType))
        });
        var factories = new LinqToSqlConverterFactoryProvider(
            reflection, evaluator, identityProvider ?? new VariableIdentityProvider(), []);
        var treeConverter = new LinqToSqlExpressionTreeConverter(services, factories);
        return new LinqToSqlConverter(treeConverter, postProcessorProvider: null).Convert(expression);
    }

    /// <summary>
    ///     Runs the engine's own navigation preprocessors (no ORM layer) until the tree stops changing, the way the
    ///     ORM's provider loops its list. Only the navigation ones are listed: the tests that use this write queries
    ///     with query roots already in place and plain navigation properties.
    /// </summary>
    public static Expression PreprocessNavigations(Expression expression, IReadOnlyList<EntityMetadata> entities)
    {
        var model = new TestModel(entities.ToDictionary(entity => entity.ClrType));
        IExpressionPreprocessor[] preprocessors =
        [
            new Atis.SqlExpressionEngine.Preprocessors.NavigateToManyPreprocessor(model),
            new Atis.SqlExpressionEngine.Preprocessors.NavigateToOnePreprocessor(model)
        ];
        for (var iteration = 0; iteration < 50; iteration++)
        {
            var changed = false;
            foreach (var preprocessor in preprocessors)
            {
                preprocessor.Initialize();
                var result = preprocessor.Preprocess(expression);
                if (result != expression)
                {
                    expression = result;
                    changed = true;
                }
            }
            if (!changed)
                return expression;
        }
        throw new InvalidOperationException("The navigation preprocessors did not settle.");
    }

    private sealed class ConverterServices(IReadOnlyDictionary<Type, object> services)
        : IExpressionConverterDependencyProvider
    {
        public object GetDependencyRequired(Type type) => services[type];

        public T GetDependencyRequired<T>() => (T)GetDependencyRequired(typeof(T));
    }

    private sealed class TestModel(IReadOnlyDictionary<Type, EntityMetadata> entities) : IModel
    {
        public bool CanBeEntity(Type type) => entities.ContainsKey(type);

        public EntityMetadata GetRequiredEntity(Type type)
            => entities.TryGetValue(type, out var entity)
                ? entity
                : throw new InvalidOperationException($"No test entity mapping for {type}.");
    }
}
