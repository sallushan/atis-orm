using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Linq.Expressions;
using System.Text;
using System.Threading;

using Atis.Orm.Abstractions;
namespace Atis.Orm.Querying
{
    /// <summary>
    ///     <para>
    ///         Holds the compiled queries, one per cache key. The key is the object from
    ///         <see cref="IExpressionCacheKeyProvider"/>. The dictionary compares keys with their own Equals and
    ///         GetHashCode, so any non-null key works (the default provider returns a string, which is compared
    ///         in full, so a query can only ever find its own entry).
    ///     </para>
    ///     <para>
    ///         Each entry remembers when it last ran. Entries that sit idle too long, or that push the cache past
    ///         <see cref="CompiledQueryCacheOptions.MaxEntries"/>, are dropped. This is checked only when a query
    ///         is added (a cache miss), by one thread at a time, so there is no timer and a cache hit pays for
    ///         one timestamp read.
    ///     </para>
    /// </summary>
    public sealed class CompiledQueryCacheProvider : ICompiledQueryCacheProvider
    {
        private sealed class Entry
        {
            public readonly ICompiledQuery Query;
            public long LastUsed;

            public Entry(ICompiledQuery query, long now)
            {
                this.Query = query;
                this.LastUsed = now;
            }
        }

        private readonly IExpressionCacheKeyProvider _cacheKeyProvider;
        private readonly ConcurrentDictionary<object, Entry> _cache = new ConcurrentDictionary<object, Entry>();
        private readonly long _idleTicks;
        private readonly int _maxEntries;
        private readonly long _sweepIntervalTicks;
        private readonly long _touchIntervalTicks;
        private readonly Func<long> _clock;
        private long _lastSweep;
        private int _sweeping;

        public CompiledQueryCacheProvider(IExpressionCacheKeyProvider cacheKeyProvider)
            : this(cacheKeyProvider, new CompiledQueryCacheOptions())
        {
        }

        public CompiledQueryCacheProvider(IExpressionCacheKeyProvider cacheKeyProvider, CompiledQueryCacheOptions options)
            : this(cacheKeyProvider, options, Stopwatch.GetTimestamp, Stopwatch.Frequency)
        {
        }

        /// <summary>
        ///     Takes the clock as well, so a test can move time itself. <paramref name="clock"/> returns a
        ///     tick count that only ever goes up; <paramref name="ticksPerSecond"/> says how long a tick is.
        /// </summary>
        public CompiledQueryCacheProvider(IExpressionCacheKeyProvider cacheKeyProvider, CompiledQueryCacheOptions options, Func<long> clock, long ticksPerSecond)
        {
            _cacheKeyProvider = cacheKeyProvider
                ?? throw new ArgumentNullException(nameof(cacheKeyProvider));
            if (options is null)
                throw new ArgumentNullException(nameof(options));
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));

            if (ticksPerSecond <= 0)
                throw new ArgumentOutOfRangeException(nameof(ticksPerSecond));

            _maxEntries = options.MaxEntries;
            _idleTicks = options.IdleLifetime == Timeout.InfiniteTimeSpan || options.IdleLifetime <= TimeSpan.Zero
                ? long.MaxValue
                : (long)(options.IdleLifetime.TotalSeconds * ticksPerSecond);
            // Look for idle entries a few times per lifetime, but never more often than once a minute.
            _sweepIntervalTicks = _idleTicks == long.MaxValue
                ? long.MaxValue
                : Math.Max(_idleTicks / 24, 60L * ticksPerSecond);
            // Re-stamping an entry on every hit would make every thread write the same memory. Once per 10 ms is enough.
            _touchIntervalTicks = Math.Max(1, ticksPerSecond / 100);
            _lastSweep = clock();
        }

        /// <summary>How many compiled queries are cached right now.</summary>
        public int Count => _cache.Count;

        public void Add(Expression expression, ICompiledQuery compiledQuery)
        {
            if (expression is null)
                throw new ArgumentNullException(nameof(expression));

            if (compiledQuery is null)
                throw new ArgumentNullException(nameof(compiledQuery));

            var key = _cacheKeyProvider.GetCacheKey(expression);
            if (key is null)
                return;

            var now = _clock();
            _cache[key] = new Entry(compiledQuery, now);
            this.SweepIfDue(now);
        }

        public bool TryGet(Expression expression, out ICompiledQuery compiledQuery)
        {
            if (expression is null)
                throw new ArgumentNullException(nameof(expression));

            var key = _cacheKeyProvider.GetCacheKey(expression);
            if (key != null && _cache.TryGetValue(key, out var entry))
            {
                var now = _clock();
                if (now - Volatile.Read(ref entry.LastUsed) >= _touchIntervalTicks)
                    Volatile.Write(ref entry.LastUsed, now);
                compiledQuery = entry.Query;
                return true;
            }

            compiledQuery = null;
            return false;
        }

        private void SweepIfDue(long now)
        {
            var overLimit = _maxEntries > 0 && _cache.Count > _maxEntries;
            var idleCheckDue = _idleTicks != long.MaxValue && now - Volatile.Read(ref _lastSweep) >= _sweepIntervalTicks;
            if (!overLimit && !idleCheckDue)
                return;

            // One thread sweeps; the others carry on.
            if (Interlocked.CompareExchange(ref _sweeping, 1, 0) != 0)
                return;
            try
            {
                this.Sweep(now);
            }
            finally
            {
                Volatile.Write(ref _lastSweep, now);
                Volatile.Write(ref _sweeping, 0);
            }
        }

        private void Sweep(long now)
        {
            if (_idleTicks != long.MaxValue)
            {
                foreach (var pair in _cache)
                {
                    if (now - Volatile.Read(ref pair.Value.LastUsed) >= _idleTicks)
                        ((ICollection<KeyValuePair<object, Entry>>)_cache).Remove(pair);
                }
            }

            if (_maxEntries > 0 && _cache.Count > _maxEntries)
            {
                // Down to 90 %, so the next miss does not sweep again.
                var keep = _maxEntries - _maxEntries / 10;
                var oldest = _cache.OrderBy(p => Volatile.Read(ref p.Value.LastUsed))
                                   .Take(Math.Max(0, _cache.Count - keep))
                                   .ToList();
                foreach (var pair in oldest)
                    ((ICollection<KeyValuePair<object, Entry>>)_cache).Remove(pair);
            }
        }
    }
}
