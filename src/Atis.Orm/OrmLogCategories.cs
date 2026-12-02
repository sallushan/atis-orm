namespace Atis.Orm
{
    /// <summary>
    ///     The logger categories the ORM writes under, so a consumer can filter them with the usual
    ///     <c>Logging:LogLevel</c> settings, the way EF Core's categories are filtered.
    /// </summary>
    public static class OrmLogCategories
    {
        /// <summary>
        ///     The step-by-step trace of translating a query: the expression before and after preprocessing,
        ///     and each converter entered and left. <c>Trace</c> level, and only written when a query is
        ///     translated for the first time (a compiled-query cache miss).
        /// </summary>
        public const string Translation = "Atis.Orm.Translation";

        /// <summary>
        ///     The SQL commands that run: the text, how long each took, and (only if switched on) the
        ///     parameter values.
        /// </summary>
        public const string Command = "Atis.Orm.Database.Command";
    }
}