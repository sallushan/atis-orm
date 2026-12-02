using Atzonix.DependencyInjection;
using Atis.Orm.DataAccess;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System;

namespace Atis.Orm
{
    /// <summary>
    ///     <para>
    ///         Carries the logging a context was configured with: the consumer's <see cref="ILoggerFactory"/>
    ///         and the <see cref="OrmLoggingOptions"/>. Added with <see cref="OrmLoggingConfigurationExtensions.UseLogging"/>.
    ///     </para>
    ///     <para>
    ///         Everything that reads it is a <em>scoped</em> service (the logger factory, the logger, the
    ///         options), resolved from the context's own configuration, so it does not touch the
    ///         process-wide service provider cache: contexts with different logging share one provider, as
    ///         contexts with different connection strings do. It registers nothing itself, which also means
    ///         it can be added before or after the provider extension.
    ///     </para>
    /// </summary>
    public sealed class OrmLoggingExtension : IServiceContextExtension
    {
        /// <summary>Creates the extension.</summary>
        public OrmLoggingExtension(ILoggerFactory loggerFactory, OrmLoggingOptions options)
        {
            this.LoggerFactory = loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory));
            this.Options = options ?? new OrmLoggingOptions();
        }

        /// <summary>The consumer's factory; every ORM logger is created from it by category.</summary>
        public ILoggerFactory LoggerFactory { get; }

        /// <summary>The command logging options.</summary>
        public OrmLoggingOptions Options { get; }

        /// <inheritdoc />
        public void AddServices(IServiceCollection services)
        {
            // Deliberately empty -- see the class remarks. The core services read this extension from the
            // scope's configuration.
        }
    }

    /// <summary>Switches the ORM's logging on for a context.</summary>
    public static class OrmLoggingConfigurationExtensions
    {
        /// <summary>
        ///     <para>
        ///         Sends the ORM's logs to <paramref name="loggerFactory"/>. Nothing is logged until this is
        ///         called. See <see cref="OrmLogCategories"/> for what is written where.
        ///     </para>
        ///     <para>
        ///         <paramref name="configure"/> sets whether parameter values are written (off unless asked
        ///         for) and the slow command threshold.
        ///     </para>
        /// </summary>
        public static DataContextConfiguration UseLogging(
            this DataContextConfiguration config,
            ILoggerFactory loggerFactory,
            Action<OrmLoggingOptions> configure = null)
        {
            if (config is null)
                throw new ArgumentNullException(nameof(config));
            if (loggerFactory is null)
                throw new ArgumentNullException(nameof(loggerFactory));

            var options = new OrmLoggingOptions();
            configure?.Invoke(options);
            config.AddOrUpdateExtension(new OrmLoggingExtension(loggerFactory, options));
            return config;
        }
    }
}