using Atis.Orm;
using Microsoft.Extensions.Logging;
using System;

namespace Atis.SqlExpressionEngine.UnitTest
{
    /// <summary>
    ///     Writes the ORM's command log (the SQL of every executed command, with timing) to the console, which
    ///     the test runner captures as the test's output. Only the command category is written; the
    ///     translation trace stays off because it is very noisy.
    /// </summary>
    internal sealed class ConsoleCommandLoggerFactory : ILoggerFactory
    {
        /// <summary>One shared instance, so every context gets the same logging extension.</summary>
        public static readonly ConsoleCommandLoggerFactory Instance = new ConsoleCommandLoggerFactory();

        public void AddProvider(ILoggerProvider provider) { }
        public void Dispose() { }

        public ILogger CreateLogger(string categoryName)
            => categoryName == OrmLogCategories.Command ? new ConsoleLogger() : NullLogger.Instance;

        private sealed class ConsoleLogger : ILogger
        {
            public IDisposable BeginScope<TState>(TState state) => NullScope.Instance;
            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
            {
                if (!this.IsEnabled(logLevel))
                    return;
                Console.WriteLine($"[SQL {logLevel}] {formatter(state, exception)}");
                if (exception != null)
                    Console.WriteLine(exception.Message);
            }
        }

        private sealed class NullLogger : ILogger
        {
            public static readonly NullLogger Instance = new NullLogger();
            public IDisposable BeginScope<TState>(TState state) => NullScope.Instance;
            public bool IsEnabled(LogLevel logLevel) => false;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter) { }
        }

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new NullScope();
            public void Dispose() { }
        }
    }
}
