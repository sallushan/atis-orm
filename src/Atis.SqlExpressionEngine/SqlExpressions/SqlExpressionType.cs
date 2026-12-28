namespace Atis.SqlExpressionEngine.SqlExpressions
{
    public enum SqlExpressionType
    {
        Custom,
        Table,
        DerivedTable,
        StandaloneSelect,
        DataSourceColumn,
        Add,
        Subtract,
        Multiply,
        Divide,
        Modulus,
        AndAlso,
        OrElse,
        LessThan,
        LessThanOrEqual,
        GreaterThan,
        GreaterThanOrEqual,
        Equal,
        NotEqual,
        Coalesce,
        Select,
        CteReference,
        CteDataSource,
        JoinDataSource,
        Literal,
        Parameter,
        Alias,
        StringFunction,
        FunctionCall,
        DefaultIfEmpty,
        SelectColumnCollection,
        FromDataSource,
        WhereClause,
        HavingClause,
        OrderByClause,
        Union,
        Conditional,
        Exists,
        Like,
        LikeStartsWith,
        LikeEndsWith,
        // A LIKE whose pattern is used verbatim - the caller supplies the wildcards.
        LikePattern,
        /// <summary>
        ///     One LIKE per element of a collection, OR-ed together. The decoration lives in a property
        ///     here, because the node type is spent saying "this repeats".
        /// </summary>
        LikeAny,
        Collection,
        UnwrappableDerivedTable,
        DateAdd,
        DateSubtract,
        Cast,
        DatePart,
        InValues,
        /// <summary>
        ///     A value list written as one delimited string. Occupies a value-list position and is read as
        ///     many values by the renderer; it has no SQL of its own.
        /// </summary>
        DelimitedValues,
        OptionalPredicate,
        Negate,
        Not,
        Update,
        DataManipulationDerivedTable,
        Delete,
        Queryable,
        Fragment,
        DataSourceQueryShape,
        MemberInit,
        QueryShapeMember,
        Insert,
        InsertInto,
        NewGuid,
        OutputColumn,
        /// <summary>A date-time built from year, month, day and optionally time parts.</summary>
        NewDateTime,
        ProjectedSubQuery,
        /// <summary>
        ///     Equal, where two NULLs also count as equal (C#'s <c>==</c> on nullable values). Each provider picks its
        ///     spelling: <c>IS NOT DISTINCT FROM</c>, <c>&lt;=&gt;</c>, or <c>(a = b OR (a IS NULL AND b IS NULL))</c>.
        /// </summary>
        NullSafeEqual,
        /// <summary>
        ///     Not equal, where a NULL and a value differ and two NULLs do not (C#'s <c>!=</c> on nullable values). Each
        ///     provider picks its spelling: <c>IS DISTINCT FROM</c>, <c>NOT (a &lt;=&gt; b)</c>, or the long form with
        ///     <c>IS NULL</c> tests. It is not <c>NOT</c> of <see cref="NullSafeEqual"/>'s long form, which is NULL
        ///     itself when only one side is NULL.
        /// </summary>
        NullSafeNotEqual,
    }
}
