using System;

namespace Atis.Orm
{
    /// <summary>
    ///     What the ORM's command logging may write and when it should shout. Handed to the context with
    ///     <c>UseLogging</c>.
    /// </summary>
    public sealed class OrmLoggingOptions
    {
        /// <summary>
        ///     Whether parameter <em>values</em> are written next to the SQL. Off by default: values can hold
        ///     personal or secret data, and logs tend to travel further than the database does. With it off
        ///     the log shows each parameter's name and type only. Same idea as EF Core's
        ///     <c>EnableSensitiveDataLogging</c>.
        /// </summary>
        public bool LogParameterValues { get; set; }

        /// <summary>
        ///     A command that takes at least this long is logged at <c>Warning</c> instead of
        ///     <c>Information</c>, and marked as slow. <c>null</c> (the default) turns that off.
        /// </summary>
        public TimeSpan? SlowCommandThreshold { get; set; }
    }
}