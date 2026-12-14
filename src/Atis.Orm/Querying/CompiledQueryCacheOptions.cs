using System;
using System.Threading;

namespace Atis.Orm.Querying
{
    /// <summary>
    ///     Limits for <see cref="CompiledQueryCacheProvider"/>. Without them the cache only ever grows.
    ///     An entry that is removed is simply compiled again the next time its query runs.
    /// </summary>
    public sealed class CompiledQueryCacheOptions
    {
        /// <summary>
        ///     A query that has not been run for this long is dropped. The default is 24 hours.
        ///     Use <see cref="Timeout.InfiniteTimeSpan"/> to turn this off.
        /// </summary>
        public TimeSpan IdleLifetime { get; set; } = TimeSpan.FromHours(24);

        /// <summary>
        ///     The most entries the cache keeps. When it is passed, the entries that ran longest ago are dropped
        ///     until the cache is at 90 % of this number. The default is 10,000. Zero or less turns this off.
        /// </summary>
        public int MaxEntries { get; set; } = 10000;
    }
}
