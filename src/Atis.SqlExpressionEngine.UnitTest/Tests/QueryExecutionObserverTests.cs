using Atis.Orm;
using Atis.Orm.Abstractions;
using Atis.Orm.Annotations;
using Atis.Orm.DataAccess;
using Atzonix.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     <see cref="IQueryExecutionObserver"/>: told about every finished query, with whether it came from the compiled-query
    ///     cache, so statistics can tell a cold run from a warm one.
    /// </summary>
    [TestClass]
    public class QueryExecutionObserverTests
    {
        private const string ServerConnectionString =
            "Server=.;Integrated Security=true;Encrypt=True;TrustServerCertificate=True";

        [DbTable("PricedItem", "dbo")]
        public class ObservedItem
        {
            [PrimaryKey]
            public int Id { get; set; }
            public string Name { get; set; }
        }

        /// <summary>A table the test database fills with rows.</summary>
        [DbTable("Department", "dbo")]
        public class ObservedDepartment
        {
            [PrimaryKey]
            [DbColumn("DepartmentId")]
            public int Id { get; set; }
            [DbColumn("DepartmentName")]
            public string Name { get; set; }
        }

        [DbTable("NoSuchTableForObserverTests", "dbo")]
        public class MissingTableItem
        {
            [PrimaryKey]
            public int Id { get; set; }
        }

        // Observers are created per context, so what they saw is kept in a static for the test to read.
        private static readonly List<QueryExecutionInfo> Seen = new List<QueryExecutionInfo>();

        private static List<QueryExecutionInfo> Snapshot()
        {
            lock (Seen) return Seen.ToList();
        }

        public class RecordingObserver : IQueryExecutionObserver
        {
            public void QueryExecuted(QueryExecutionInfo info)
            {
                lock (Seen) Seen.Add(info);
            }
        }

        public class ThrowingObserver : IQueryExecutionObserver
        {
            public void QueryExecuted(QueryExecutionInfo info) => throw new InvalidOperationException("statistics are broken");
        }

        public class RecordingExtension : IServiceContextExtension
        {
            public void AddServices(IServiceCollection services)
            {
                new OrmServiceBuilder(services).AddQueryExecutionObserver<RecordingObserver>();
            }
        }

        public class ThrowingThenRecordingExtension : IServiceContextExtension
        {
            public void AddServices(IServiceCollection services)
            {
                new OrmServiceBuilder(services)
                    .AddQueryExecutionObserver<ThrowingObserver>()
                    .AddQueryExecutionObserver<RecordingObserver>();
            }
        }

        private sealed class ObservedDbContext : OrmDbContext
        {
            protected override void OnConfiguring(DataContextConfiguration config)
            {
                base.OnConfiguring(config);
                config.AddOrUpdateExtension(new RecordingExtension());
            }
        }

        private sealed class BrokenObserverDbContext : OrmDbContext
        {
            protected override void OnConfiguring(DataContextConfiguration config)
            {
                base.OnConfiguring(config);
                config.AddOrUpdateExtension(new ThrowingThenRecordingExtension());
            }
        }

        private sealed class FluentObservedDbContext : OrmDbContext
        {
            protected override void OnConfiguring(DataContextConfiguration config)
            {
                base.OnConfiguring(config);
                config.OnQueryExecuted(info => { lock (Seen) Seen.Add(info); });
            }
        }

        /// <summary>Refuses everything, to show that a refused query is not reported as executed.</summary>
        public class RefusingInterceptor : IQueryExecutionInterceptor
        {
            public void QueryExecuting(IQueryExecutingContext context) => throw new InvalidOperationException("refused");
        }

        public class RefusingAndRecordingExtension : IServiceContextExtension
        {
            public void AddServices(IServiceCollection services)
            {
                new OrmServiceBuilder(services)
                    .AddQueryExecutionInterceptor<RefusingInterceptor>()
                    .AddQueryExecutionObserver<RecordingObserver>();
            }
        }

        private sealed class RefusingObservedDbContext : OrmDbContext
        {
            protected override void OnConfiguring(DataContextConfiguration config)
            {
                base.OnConfiguring(config);
                config.AddOrUpdateExtension(new RefusingAndRecordingExtension());
            }
        }

        [TestInitialize]
        public void Init()
        {
            new TestDatabaseSetup(ServerConnectionString).Setup();
            lock (Seen) Seen.Clear();
        }

        [TestMethod]
        public void First_run_is_a_cache_miss_that_compiled_and_the_second_is_a_hit_that_did_not()
        {
            using var db = new ObservedDbContext();

            // A shape no other test uses, so the first run really is the first.
            var id = 1;
            db.CreateQuery<ObservedItem>().Where(x => x.Id == id && x.Name != "miss-then-hit").ToList();
            id = 2;
            db.CreateQuery<ObservedItem>().Where(x => x.Id == id && x.Name != "miss-then-hit").ToList();

            var seen = Snapshot();
            Assert.AreEqual(2, seen.Count);
            var first = seen[0];
            var second = seen[1];

            Assert.IsFalse(first.CacheHit);
            Assert.IsTrue(first.CompileTime > TimeSpan.Zero, "A miss has to show what compiling cost.");
            Assert.IsTrue(second.CacheHit);
            Assert.AreEqual(TimeSpan.Zero, second.CompileTime);

            Assert.IsFalse(string.IsNullOrEmpty(first.QueryId));
            Assert.AreEqual(32, first.QueryId.Length);
            Assert.AreEqual(first.QueryId, second.QueryId, "The same query shape is the same compiled query, whatever the values.");

            foreach (var info in seen)
            {
                Assert.IsNull(info.Exception);
                Assert.AreEqual(QueryOperation.Select, info.Operation);
                Assert.AreEqual(QueryExecutionStyle.Sequence, info.Style, "A list is read as a sequence.");
                StringAssert.Contains(info.Sql, "PricedItem");
                Assert.IsTrue(info.DatabaseTime > TimeSpan.Zero);
                Assert.IsTrue(info.TotalTime >= info.DatabaseTime, "Total covers the database time and then some.");
                Assert.IsNotNull(info.Expression);
                Assert.IsNull(info.RowsAffected);
                Assert.AreEqual(0, info.ChildQueryCount);
            }
            Assert.IsTrue(first.TotalTime >= first.CompileTime + first.DatabaseTime);
        }

        [TestMethod]
        public void Different_shapes_are_different_queries()
        {
            using var db = new ObservedDbContext();

            var id = 1;
            db.CreateQuery<ObservedItem>().Where(x => x.Id > id && x.Name != "shape-a").ToList();
            db.CreateQuery<ObservedItem>().Where(x => x.Id < id && x.Name != "shape-b").ToList();

            var seen = Snapshot();
            Assert.AreEqual(2, seen.Count);
            Assert.AreNotEqual(seen[0].QueryId, seen[1].QueryId);
        }

        [TestMethod]
        public async Task The_asynchronous_path_is_reported_too()
        {
            using var db = new ObservedDbContext();

            var id = 1;
            await db.CreateQuery<ObservedItem>().Where(x => x.Id == id && x.Name != "async-path").ToListAsync();
            await db.CreateQuery<ObservedItem>().Where(x => x.Id == id && x.Name != "async-path").ToListAsync();

            var seen = Snapshot();
            Assert.AreEqual(2, seen.Count);
            Assert.IsFalse(seen[0].CacheHit);
            Assert.IsTrue(seen[1].CacheHit);
            Assert.AreEqual(QueryExecutionStyle.Sequence, seen[1].Style);
            Assert.IsTrue(seen[1].DatabaseTime > TimeSpan.Zero);
        }

        [TestMethod]
        public void A_scalar_query_is_reported_as_a_single_result()
        {
            using var db = new ObservedDbContext();

            var count = db.CreateQuery<ObservedDepartment>().Count(x => x.Name != "scalar-count");

            Assert.IsTrue(count > 0);
            var info = Snapshot().Single();
            Assert.AreEqual(QueryExecutionStyle.Single, info.Style);
            Assert.IsTrue(info.DatabaseTime > TimeSpan.Zero, "A scalar ran before it was reported, so it has a time.");
        }

        [TestMethod]
        public void A_list_is_reported_when_it_is_enumerated_not_when_it_is_made()
        {
            using var db = new ObservedDbContext();

            var query = db.CreateQuery<ObservedDepartment>().Where(x => x.Name != "lazy-list");
            Assert.AreEqual(0, Snapshot().Count, "Building the query runs nothing.");

            var rows = query.ToList();

            Assert.IsTrue(rows.Count > 0);
            Assert.AreEqual(1, Snapshot().Count);
        }

        [TestMethod]
        public async Task A_streamed_query_is_reported_once_the_sequence_ends()
        {
            using var db = new ObservedDbContext();

            var id = 0;
            var rows = 0;
            await foreach (var item in (IAsyncEnumerable<ObservedDepartment>)db.CreateQuery<ObservedDepartment>().Where(x => x.Id > id && x.Name != "streamed"))
            {
                rows++;
                Assert.AreEqual(0, Snapshot().Count, "Nothing is reported while rows are still coming.");
            }

            var seen = Snapshot();
            Assert.IsTrue(rows > 0, "The test data must have rows for this to mean anything.");
            Assert.AreEqual(1, seen.Count);
            Assert.AreEqual(QueryExecutionStyle.Sequence, seen[0].Style);
            Assert.IsNull(seen[0].Exception);
        }

        [TestMethod]
        public async Task A_streamed_query_stopped_early_is_reported_once()
        {
            using var db = new ObservedDbContext();

            var id = 0;
            await foreach (var item in (IAsyncEnumerable<ObservedDepartment>)db.CreateQuery<ObservedDepartment>().Where(x => x.Id > id && x.Name != "stopped-early"))
                break;

            Assert.AreEqual(1, Snapshot().Count);
        }

        [TestMethod]
        public void A_write_reports_what_it_is_and_how_many_rows_it_touched()
        {
            using var db = new ObservedDbContext();
            db.TransactionWithRollback(() =>
            {
                var affected = db.CreateQuery<ObservedItem>().Delete(x => x.Id == -1);
                Assert.AreEqual(0, affected);

                var info = Snapshot().Single();
                Assert.AreEqual(QueryOperation.Delete, info.Operation);
                Assert.AreEqual(typeof(ObservedItem), info.EntityType);
                Assert.AreEqual(0, info.RowsAffected);
                StringAssert.Contains(info.Sql, "DELETE", StringComparison.OrdinalIgnoreCase);
            });
        }

        [TestMethod]
        public void A_query_that_fails_in_the_database_is_reported_with_its_exception_and_still_throws()
        {
            using var db = new ObservedDbContext();

            Assert.ThrowsException<Microsoft.Data.SqlClient.SqlException>(
                () => db.CreateQuery<MissingTableItem>().ToList());

            var info = Snapshot().Single();
            Assert.IsNotNull(info.Exception);
            Assert.IsNotNull(info.Sql, "It was built before it failed.");
            Assert.IsFalse(info.CacheHit);
        }

        [TestMethod]
        public void An_observer_that_throws_does_not_break_the_query_or_the_observers_after_it()
        {
            using var db = new BrokenObserverDbContext();

            var id = 1;
            var result = db.CreateQuery<ObservedItem>().Where(x => x.Id == id && x.Name != "broken-observer").ToList();

            Assert.IsNotNull(result);
            Assert.AreEqual(1, Snapshot().Count, "The observer after the broken one still ran.");
        }

        [TestMethod]
        public void A_query_an_interceptor_refused_never_ran_so_it_is_not_reported()
        {
            using var db = new RefusingObservedDbContext();

            Assert.ThrowsException<InvalidOperationException>(() => db.CreateQuery<ObservedItem>().ToList());

            Assert.AreEqual(0, Snapshot().Count);
        }

        [TestMethod]
        public void The_fluent_hook_reports_like_a_registered_observer()
        {
            using var db = new FluentObservedDbContext();

            var id = 1;
            db.CreateQuery<ObservedItem>().Where(x => x.Id == id && x.Name != "fluent").ToList();

            var info = Snapshot().Single();
            Assert.AreEqual(QueryOperation.Select, info.Operation);
            Assert.IsTrue(info.DatabaseTime > TimeSpan.Zero);
        }

        [TestMethod]
        public void A_list_reports_how_long_the_first_row_took_within_the_database_time()
        {
            using var db = new ObservedDbContext();

            var id = 0;
            // Department has rows, PricedItem has none.
            var rows = db.CreateQuery<ObservedDepartment>().Where(x => x.Id > id && x.Name != "first-row").ToList();
            var none = db.CreateQuery<ObservedItem>().Where(x => x.Id > id && x.Name != "first-row-none").ToList();
            var one = db.CreateQuery<ObservedDepartment>().Where(x => x.Id > id && x.Name != "first-row-single").First();

            Assert.IsTrue(rows.Count > 0);
            Assert.AreEqual(0, none.Count);
            var seen = Snapshot();
            Assert.AreEqual(3, seen.Count);

            Assert.IsNotNull(seen[0].FirstRowTime);
            Assert.IsTrue(seen[0].FirstRowTime.Value > TimeSpan.Zero);
            Assert.IsTrue(seen[0].FirstRowTime.Value <= seen[0].DatabaseTime);

            Assert.AreEqual(seen[1].DatabaseTime, seen[1].FirstRowTime, "With no rows, all of the time was waiting for the answer.");

            Assert.AreEqual(QueryExecutionStyle.Single, seen[2].Style);
            Assert.IsNull(seen[2].FirstRowTime);
        }

        [TestMethod]
        public void The_same_query_has_the_same_id_on_two_servers()
        {
            // Two context types are configured differently, so each has its own compiled-query cache, like two servers
            // that each started with an empty one. Both really compile the query (both are misses).
            var id = 1;
            using (var serverA = new ObservedDbContext())
                serverA.CreateQuery<ObservedItem>().Where(x => x.Id == id && x.Name != "two-servers").ToList();
            using (var serverB = new FluentObservedDbContext())
                serverB.CreateQuery<ObservedItem>().Where(x => x.Id == id && x.Name != "two-servers").ToList();

            var seen = Snapshot();
            Assert.AreEqual(2, seen.Count);
            Assert.IsFalse(seen[0].CacheHit);
            Assert.IsFalse(seen[1].CacheHit);
            Assert.AreEqual(seen[0].QueryId, seen[1].QueryId, "A counter would number these by when they were made; the id has to come from the query.");
        }

        [TestMethod]
        public void A_list_of_any_length_is_the_same_query()
        {
            // An IN list renders different SQL for different lengths, but it is one query, and one id.
            using var db = new ObservedDbContext();

            IEnumerable<int> ids = new List<int> { 1, 2 };
            db.CreateQuery<ObservedItem>().Where(x => ids.Contains(x.Id) && x.Name != "list-length").ToList();
            ids = new List<int> { 1, 2, 3, 4, 5 };
            db.CreateQuery<ObservedItem>().Where(x => ids.Contains(x.Id) && x.Name != "list-length").ToList();

            var seen = Snapshot();
            Assert.AreEqual(2, seen.Count);
            Assert.AreNotEqual(seen[0].Sql, seen[1].Sql);
            Assert.AreEqual(seen[0].QueryId, seen[1].QueryId);
        }

        [TestMethod]
        public void A_context_without_observers_reports_nothing()
        {
            using var db = new OrmDbContext();
            db.CreateQuery<ObservedItem>().ToList();
            Assert.AreEqual(0, Snapshot().Count);
        }
    }
}
