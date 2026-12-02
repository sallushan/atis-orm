using Microsoft.Extensions.Logging;

namespace Atis.Orm
{
    /// <summary>Event ids of what the ORM logs, so a consumer can filter or alert on one kind of entry.</summary>
    public static class OrmLogEvents
    {
        /// <summary>A command ran to completion (<c>Information</c>, or <c>Warning</c> when slow).</summary>
        public static readonly EventId CommandExecuted = new EventId(1001, nameof(CommandExecuted));

        /// <summary>A command threw (<c>Error</c>).</summary>
        public static readonly EventId CommandFailed = new EventId(1002, nameof(CommandFailed));
    }
}