using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;

namespace Atis.SqlExpressionEngine.UnitTest.Services
{
    /// <summary>
    ///     Test logger: writes everything to the console, scopes shown as an indented path, so a failing
    ///     test's output still carries the translation trace.
    /// </summary>
    internal class Logger : ILogger
    {
        private readonly Stack<string> scopes = new Stack<string>();

        public IDisposable BeginScope<TState>(TState state)
        {
            this.scopes.Push(state?.ToString());
            return new Scope(this);
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
        {
            var indent = new string('\t', this.scopes.Count);
            Console.WriteLine(indent + formatter(state, exception));
        }

        private sealed class Scope : IDisposable
        {
            private readonly Logger owner;
            public Scope(Logger owner) { this.owner = owner; }
            public void Dispose() { if (this.owner.scopes.Count > 0) this.owner.scopes.Pop(); }
        }
    }
}