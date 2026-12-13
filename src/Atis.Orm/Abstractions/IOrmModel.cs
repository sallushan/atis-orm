using Atis.SqlExpressionEngine;
using Atis.SqlExpressionEngine.Abstractions;
using System;
using System.Collections.Generic;
using System.Text;

using Atis.Orm.Metadata;
using Atis.Orm.Functions;

namespace Atis.Orm.Abstractions
{
    /// <summary>
    ///     <para>
    ///         The model, holding both sides of every entity's mapping: the query side
    ///         (<see cref="EntityMetadata"/>, which is all the expression engine sees) and the
    ///         persistence side (<see cref="EntityCrudMetadata"/>, which only entity level CRUD uses).
    ///     </para>
    ///     <para>
    ///         The two are stored separately and keyed by the same CLR type. Splitting them is what
    ///         keeps persistence concepts such as identity and concurrency columns out of the
    ///         expression engine.
    ///     </para>
    /// </summary>
    public interface IOrmModel : IModel, IContextualMemberProvider, ISqlFunctionMetadataProvider, Atis.Orm.Filters.IQueryFilterProvider
    {
        void Add(EntityMetadata metadata);

        /// <summary>
        ///     Stores the persistence side of an entity's mapping, replacing any existing entry.
        /// </summary>
        void AddCrud(EntityCrudMetadata crudMetadata);

        /// <summary>
        ///     Marks <paramref name="member"/> as a context value under <paramref name="key"/>, replacing any
        ///     earlier mark. Wins over an annotation on the same member.
        /// </summary>
        void AddContextualValue(System.Reflection.MemberInfo member, string key);

        /// <summary>Adds or replaces the SQL-function metadata for its CLR method.</summary>
        void AddSqlFunction(SqlFunctionMetadata metadata);

        /// <summary>
        ///     Adds a global query filter. Several filters for the same type are allowed; they all apply.
        /// </summary>
        void AddQueryFilter(Atis.Orm.Filters.QueryFilterDefinition filter);

        /// <summary>
        ///     Every registered query filter, in registration order. Empty when there are none, which is the
        ///     common case, so callers can skip all filter work with one check.
        /// </summary>
        System.Collections.Generic.IReadOnlyList<Atis.Orm.Filters.QueryFilterDefinition> QueryFilters { get; }

        /// <summary>
        ///     <para>
        ///         Returns the persistence side of an entity's mapping, building it with
        ///         <paramref name="factory"/> when the entity was never configured in
        ///         <c>OnModelCreating</c>.
        ///     </para>
        /// </summary>
        EntityCrudMetadata GetOrAddCrud(Type type, Func<Type, EntityCrudMetadata> factory);
    }
}
