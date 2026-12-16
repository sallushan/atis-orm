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
            [typeof(IModel)] = new TestModel(entity)
        });
        var factories = new LinqToSqlConverterFactoryProvider(
            reflection, evaluator, identityProvider ?? new VariableIdentityProvider(), []);
        var treeConverter = new LinqToSqlExpressionTreeConverter(services, factories);
        return new LinqToSqlConverter(treeConverter, postProcessorProvider: null).Convert(expression);
    }

    private sealed class ConverterServices(IReadOnlyDictionary<Type, object> services)
        : IExpressionConverterDependencyProvider
    {
        public object GetDependencyRequired(Type type) => services[type];

        public T GetDependencyRequired<T>() => (T)GetDependencyRequired(typeof(T));
    }

    private sealed class TestModel(EntityMetadata? entity) : IModel
    {
        public bool CanBeEntity(Type type) => entity?.ClrType == type;

        public EntityMetadata GetRequiredEntity(Type type)
            => entity?.ClrType == type
                ? entity
                : throw new InvalidOperationException($"No test entity mapping for {type}.");
    }
}
