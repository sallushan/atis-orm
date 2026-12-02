using Atis.Orm;
using Atis.Orm.Annotations;
using Atis.Orm.DataAccess;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     The ORM's logging: the SQL of every command with its timing, parameter values only when the consumer
    ///     opts in, and the translation trace under its own category at Trace level. All of it comes in through
    ///     the standard <see cref="ILoggerFactory"/>, so these tests plug in one that remembers what it was given.
    /// </summary>
    [TestClass]
    public class CommandLoggingTests
    {
        private const string ServerConnectionString =
            "Server=.;Integrated Security=true;Encrypt=True;TrustServerCertificate=True";

        [DbTable("PricedItem", "dbo")]
        public class LoggedItem
        {
            [PrimaryKey]
            public int Id { get; set; }
            public string Name { get; set; }
        }

        private sealed class Entry
        {
            public string Category;
            public LogLevel Level;
            public EventId EventId;
            public string Message;
            public Exception Exception;
        }

        private sealed class CapturingLoggerFactory : ILoggerFactory
        {
            public readonly List<Entry> Entries = new List<Entry>();
            public LogLevel MinimumLevel = LogLevel.Trace;

            public void AddProvider(ILoggerProvider provider) { }
            public ILogger CreateLogger(string categoryName) => new CapturingLogger(this, categoryName);
            public void Dispose() { }

            private sealed class CapturingLogger : ILogger
            {
                private readonly CapturingLoggerFactory owner;
                private readonly string category;
                public CapturingLogger(CapturingLoggerFactory owner, string category) { this.owner = owner; this.category = category; }

                public IDisposable BeginScope<TState>(TState state) => new NoScope();
                public bool IsEnabled(LogLevel logLevel) => logLevel >= this.owner.MinimumLevel;

                public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
                {
                    if (!this.IsEnabled(logLevel))
                        return;
                    lock (this.owner.Entries)
                        this.owner.Entries.Add(new Entry { Category = this.category, Level = logLevel, EventId = eventId, Message = formatter(state, exception), Exception = exception });
                }

                private sealed class NoScope : IDisposable { public void Dispose() { } }
            }

            public void Clear()
            {
                lock (this.Entries)
                    this.Entries.Clear();
            }

            public List<Entry> For(string category)
            {
                lock (this.Entries)
                    return this.Entries.Where(x => x.Category == category).ToList();
            }
        }

        private sealed class LoggedDbContext : OrmDbContext
        {
            private readonly CapturingLoggerFactory factory;
            private readonly Action<OrmLoggingOptions> configure;

            public LoggedDbContext(CapturingLoggerFactory factory, Action<OrmLoggingOptions> configure = null)
            {
                this.factory = factory;
                this.configure = configure;
            }

            protected override void OnConfiguring(DataContextConfiguration config)
            {
                base.OnConfiguring(config);
                // After UseSqlServer on purpose: the order must not matter.
                config.UseLogging(this.factory, this.configure);
            }
        }

        private static string InsertProbeRow(LoggedDbContext db)
        {
            var name = "any-" + Guid.NewGuid().ToString("N").Substring(0, 12);
            db.GetDbCommunication().ExecuteNonQueryCommand(
                "insert into dbo.PricedItem (Name) values ('" + name + "')", null, System.Data.CommandType.Text);
            return name;
        }

        private static void DeleteProbeRow(LoggedDbContext db, string name)
        {
            db.GetDbCommunication().ExecuteNonQueryCommand(
                "delete from dbo.PricedItem where Name = '" + name + "'", null, System.Data.CommandType.Text);
        }

        [TestMethod]
        public void A_top_level_Any_runs_answers_and_is_logged()
        {
            var factory = new CapturingLoggerFactory();
            using var db = new LoggedDbContext(factory);
            var present = InsertProbeRow(db);
            try
            {
                var absent = "absent-" + Guid.NewGuid().ToString("N");
                factory.Clear();

                Assert.IsTrue(db.CreateQuery<LoggedItem>().Any(x => x.Name == present));
                Assert.IsFalse(db.CreateQuery<LoggedItem>().Any(x => x.Name == absent));
                Assert.IsTrue(db.CreateQuery<LoggedItem>().Where(x => x.Name == present).Any());
                Assert.IsFalse(db.CreateQuery<LoggedItem>().Where(x => x.Name == absent).Any());
                // Without a predicate the answer is about the whole table, which now holds at least our row.
                Assert.IsTrue(db.CreateQuery<LoggedItem>().Any());

                var entries = factory.For(OrmLogCategories.Command);
                Assert.AreEqual(5, entries.Count, "Each Any() is one command, and each is logged.");
                StringAssert.Contains(entries[0].Message, "EXISTS");
            }
            finally
            {
                DeleteProbeRow(db, present);
            }
        }

        [TestMethod]
        public async Task A_top_level_AnyAsync_runs_answers_and_is_logged()
        {
            var factory = new CapturingLoggerFactory();
            using var db = new LoggedDbContext(factory);
            var present = InsertProbeRow(db);
            try
            {
                var absent = "absent-" + Guid.NewGuid().ToString("N");
                factory.Clear();

                Assert.IsTrue(await db.CreateQuery<LoggedItem>().AnyAsync(x => x.Name == present));
                Assert.IsFalse(await db.CreateQuery<LoggedItem>().AnyAsync(x => x.Name == absent));
                Assert.IsTrue(await db.CreateQuery<LoggedItem>().Where(x => x.Name == present).AnyAsync());
                Assert.IsTrue(await db.CreateQuery<LoggedItem>().AnyAsync());

                Assert.AreEqual(4, factory.For(OrmLogCategories.Command).Count);
            }
            finally
            {
                DeleteProbeRow(db, present);
            }
        }

        [TestInitialize]
        public void Init()
        {
            new TestDatabaseSetup(ServerConnectionString).Setup();
        }

        [TestMethod]
        public void A_query_is_logged_with_its_sql_and_timing_but_not_its_parameter_values()
        {
            var factory = new CapturingLoggerFactory();
            using var db = new LoggedDbContext(factory);

            var name = "secret-parameter-value";
            db.CreateQuery<LoggedItem>().Where(x => x.Name == name).ToList();

            var entries = factory.For(OrmLogCategories.Command);
            Assert.AreEqual(1, entries.Count);
            var entry = entries[0];
            Assert.AreEqual(LogLevel.Information, entry.Level);
            Assert.AreEqual(OrmLogEvents.CommandExecuted, entry.EventId);
            StringAssert.Contains(entry.Message, "PricedItem");
            StringAssert.Contains(entry.Message, "ms)");
            StringAssert.Contains(entry.Message, "@p0='?'");
            Assert.IsFalse(entry.Message.Contains("secret-parameter-value"), "Values stay out of the log unless asked for.");
        }

        [TestMethod]
        public void Parameter_values_are_written_when_the_consumer_opts_in()
        {
            var factory = new CapturingLoggerFactory();
            using var db = new LoggedDbContext(factory, o => o.LogParameterValues = true);

            var name = "visible-parameter-value";
            db.CreateQuery<LoggedItem>().Where(x => x.Name == name).ToList();

            var entry = factory.For(OrmLogCategories.Command).Single();
            StringAssert.Contains(entry.Message, "'visible-parameter-value'");
        }

        [TestMethod]
        public async Task The_asynchronous_path_is_logged_too()
        {
            var factory = new CapturingLoggerFactory();
            using var db = new LoggedDbContext(factory);

            var id = 1;
            await db.CreateQuery<LoggedItem>().Where(x => x.Id == id).ToListAsync();

            Assert.AreEqual(1, factory.For(OrmLogCategories.Command).Count);
        }

        [TestMethod]
        public void A_command_that_fails_is_logged_as_an_error_with_the_exception_and_still_throws()
        {
            var factory = new CapturingLoggerFactory();
            using var db = new LoggedDbContext(factory);

            // The test project runs on net8.0, where the default client is Microsoft.Data.SqlClient.
            var thrown = Assert.ThrowsException<Microsoft.Data.SqlClient.SqlException>(
                () => db.ExecuteNonQuery("select * from NoSuchTable_xyz"));
            Assert.IsInstanceOfType(thrown, typeof(System.Data.Common.DbException));

            var entry = factory.For(OrmLogCategories.Command).Single();
            Assert.AreEqual(LogLevel.Error, entry.Level);
            Assert.AreEqual(OrmLogEvents.CommandFailed, entry.EventId);
            Assert.IsNotNull(entry.Exception);
            StringAssert.Contains(entry.Message, "NoSuchTable_xyz");
        }

        [TestMethod]
        public void A_command_over_the_slow_threshold_is_logged_as_a_warning()
        {
            var factory = new CapturingLoggerFactory();
            using var db = new LoggedDbContext(factory, o => o.SlowCommandThreshold = TimeSpan.Zero);

            var id = 1;
            db.CreateQuery<LoggedItem>().Where(x => x.Id == id).ToList();

            var entry = factory.For(OrmLogCategories.Command).Single();
            Assert.AreEqual(LogLevel.Warning, entry.Level);
            StringAssert.StartsWith(entry.Message, "Slow command.");
        }

        [TestMethod]
        public void Command_logging_follows_the_log_level_the_consumer_sets()
        {
            var factory = new CapturingLoggerFactory { MinimumLevel = LogLevel.Warning };
            using var db = new LoggedDbContext(factory);

            var id = 1;
            db.CreateQuery<LoggedItem>().Where(x => x.Id == id).ToList();

            Assert.AreEqual(0, factory.For(OrmLogCategories.Command).Count, "Information is below the minimum, so nothing is written.");
        }

        [TestMethod]
        public void The_translation_trace_is_written_at_trace_level_under_its_own_category_on_a_cache_miss_only()
        {
            var factory = new CapturingLoggerFactory();
            using var db = new LoggedDbContext(factory);

            // A shape no other test uses, so the first run is certainly a compiled-query cache miss.
            var id = 7;
            db.CreateQuery<LoggedItem>().Where(x => x.Id == id && x.Name != "trace-shape").Select(x => new { x.Id }).ToList();

            var trace = factory.For(OrmLogCategories.Translation);
            Assert.IsTrue(trace.Count > 0, "The first execution translates, so it traces.");
            Assert.IsTrue(trace.All(x => x.Level == LogLevel.Trace));
            Assert.IsTrue(trace.Any(x => x.Message.StartsWith("Entering Converter")));
            Assert.IsTrue(trace.Any(x => x.Message.StartsWith("Before preprocessing")));

            var before = trace.Count;
            id = 8;
            db.CreateQuery<LoggedItem>().Where(x => x.Id == id && x.Name != "trace-shape").Select(x => new { x.Id }).ToList();
            Assert.AreEqual(before, factory.For(OrmLogCategories.Translation).Count, "A cache hit translates nothing, so it traces nothing.");
        }

        [TestMethod]
        public void With_trace_off_nothing_is_written_to_the_translation_category()
        {
            var factory = new CapturingLoggerFactory { MinimumLevel = LogLevel.Debug };
            using var db = new LoggedDbContext(factory);

            var id = 9;
            db.CreateQuery<LoggedItem>().Where(x => x.Id == id && x.Name != "no-trace-shape").ToList();

            Assert.AreEqual(0, factory.For(OrmLogCategories.Translation).Count);
        }

        [TestMethod]
        public void A_context_with_no_logging_configured_runs_and_logs_nothing()
        {
            using var db = new OrmDbContext();
            var id = 1;
            db.CreateQuery<LoggedItem>().Where(x => x.Id == id).ToList();
        }
    }
}
