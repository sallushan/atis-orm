using Atis.Orm.Abstractions;
using Atis.Orm.Filters;
using Atis.Orm.Functions;
using Atis.Orm.Metadata;
using Atis.SqlExpressionEngine.Abstractions;
using System.Linq.Expressions;
using System.Reflection;

namespace Atis.SqlExpressionEngine.UnitTest.Services
{
    /// <summary>
    ///     <para>
    ///         Lets the preprocessing tests keep using the lightweight test <see cref="Model"/> now that the preprocessor
    ///         provider asks for an <see cref="IOrmModel"/>. Entity lookup goes to the model it wraps; nothing is a
    ///         context value; and there are no query filters, unless a model holding some is handed in.
    ///     </para>
    ///     <para>
    ///         A real <see cref="OrmModel"/> is not used here because it refuses a type that has no table mapping, and
    ///         many test entities have none.
    ///     </para>
    /// </summary>
    internal sealed class TestOrmModel : IOrmModel
    {
        private readonly IModel model;
        private readonly IOrmModel filterSource;

        /// <param name="model">Answers every question about entities.</param>
        /// <param name="filterSource">Answers every question about query filters; <c>null</c> for none.</param>
        public TestOrmModel(IModel model, IOrmModel? filterSource = null)
        {
            this.model = model;
            this.filterSource = filterSource;
        }

        public EntityMetadata GetRequiredEntity(Type type) => this.model.GetRequiredEntity(type);
        public bool CanBeEntity(Type type) => this.model.CanBeEntity(type);

        public bool TryGetContextualKey(MemberInfo member, out string key)
        {
            key = null!;
            return false;
        }

        public bool TryGetSqlFunction(MethodInfo method, out SqlFunctionMetadata metadata)
            => (this.model as ISqlFunctionMetadataProvider)?.TryGetSqlFunction(method, out metadata!) ?? ReturnNone(out metadata);

        private static bool ReturnNone(out SqlFunctionMetadata metadata)
        {
            metadata = null!;
            return false;
        }

        public bool HasFilters => this.filterSource?.HasFilters ?? false;
        public IReadOnlyList<QueryFilterDefinition> QueryFilters => this.filterSource?.QueryFilters ?? Array.Empty<QueryFilterDefinition>();

        public bool TryGetFilter(Type entityType, out LambdaExpression filter)
        {
            if (this.filterSource == null)
            {
                filter = null!;
                return false;
            }
            return this.filterSource.TryGetFilter(entityType, out filter);
        }

        // Nothing here writes to the model.
        public void Add(EntityMetadata metadata) => throw new NotSupportedException();
        public void AddCrud(EntityCrudMetadata crudMetadata) => throw new NotSupportedException();
        public void AddContextualValue(MemberInfo member, string key) => throw new NotSupportedException();
        public void AddSqlFunction(SqlFunctionMetadata metadata) => throw new NotSupportedException();
        public void AddQueryFilter(QueryFilterDefinition filter) => throw new NotSupportedException();
        public EntityCrudMetadata GetOrAddCrud(Type type, Func<Type, EntityCrudMetadata> factory) => throw new NotSupportedException();
    }
}
