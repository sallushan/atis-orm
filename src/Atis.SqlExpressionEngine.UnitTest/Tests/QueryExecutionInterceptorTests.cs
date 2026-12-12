using Atis.Orm;
using Atis.Orm.Abstractions;
using Atis.Orm.Annotations;
using Atis.Orm.DataAccess;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using Atzonix.DependencyInjection;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     The consumer-side validation hook: <see cref="IQueryExecutionInterceptor"/> sees the LINQ
    ///     expression of every execution, cache hit or miss, before anything is compiled or sent.
    /// </summary>
    [TestClass]
    public class QueryExecutionInterceptorTests
    {
        private const string ServerConnectionString =
            "Server=.;Integrated Security=true;Encrypt=True;TrustServerCertificate=True";

        [DbTable("PricedItem", "dbo")]
        public class InterceptedItem
        {
            [PrimaryKey]
            public int Id { get; set; }
            public string Name { get; set; }
        }

        // Interceptors are created per context, so what they saw is kept in statics for the test to read.
        private static readonly List<string> Seen = new List<string>();

        /// <summary>A realistic validator: refuse a query that has no Where at all.</summary>
        public class RequireWhereInterceptor : IQueryExecutionInterceptor
        {
            public void QueryExecuting(IQueryExecutingContext context)
            {
                lock (Seen) Seen.Add("where-check");
                var finder = new WhereFinder();
                finder.Visit(context.Expression);
                if (!finder.Found)
                    throw new InvalidOperationException("Every query must be filtered.");
            }

            private sealed class WhereFinder : ExpressionVisitor
            {
                public bool Found;
                protected override Expression VisitMethodCall(MethodCallExpression node)
                {
                    // Delete and Update carry their own predicate.
                    if (node.Method.Name == "Where" || node.Method.Name == "Delete" || node.Method.Name == "Update")
                        this.Found = true;
                    return base.VisitMethodCall(node);
                }
            }
        }

        public class SecondInterceptor : IQueryExecutionInterceptor
        {
            public void QueryExecuting(IQueryExecutingContext context)
            {
                lock (Seen) Seen.Add("second");
            }
        }

        public class InterceptorExtension : IServiceContextExtension
        {
            public void AddServices(IServiceCollection services)
            {
                new OrmServiceBuilder(services)
                    .AddQueryExecutionInterceptor<RequireWhereInterceptor>()
                    .AddQueryExecutionInterceptor<SecondInterceptor>();
            }
        }

        private sealed class InterceptedDbContext : OrmDbContext
        {
            protected override void OnConfiguring(DataContextConfiguration config)
            {
                base.OnConfiguring(config);
                config.AddOrUpdateExtension(new InterceptorExtension());
            }
        }

        [TestInitialize]
        public void Init()
        {
            new TestDatabaseSetup(ServerConnectionString).Setup();
            lock (Seen) Seen.Clear();
        }

        [TestMethod]
        public void Interceptor_runs_on_every_execution_including_cache_hits()
        {
            using var db = new InterceptedDbContext();

            // Same shape twice with different captured values: the second one is a cache hit.
            var id1 = 1;
            var id2 = 2;
            db.CreateQuery<InterceptedItem>().Where(x => x.Id == id1).ToList();
            db.CreateQuery<InterceptedItem>().Where(x => x.Id == id2).ToList();

            Assert.AreEqual(2, Seen.Count(x => x == "where-check"), "It must run again on the cache hit.");
        }

        [TestMethod]
        public void Interceptor_that_throws_stops_the_query_and_the_context_stays_usable()
        {
            using var db = new InterceptedDbContext();

            var ex = Assert.ThrowsException<InvalidOperationException>(
                () => db.CreateQuery<InterceptedItem>().ToList());
            Assert.AreEqual("Every query must be filtered.", ex.Message);

            // The refusal is per query, not a poisoned context.
            var id = 1;
            db.CreateQuery<InterceptedItem>().Where(x => x.Id == id).ToList();
        }

        [TestMethod]
        public void A_refused_query_is_refused_every_time_not_just_the_first()
        {
            using var db = new InterceptedDbContext();

            for (var i = 0; i < 3; i++)
            {
                Assert.ThrowsException<InvalidOperationException>(
                    () => db.CreateQuery<InterceptedItem>().ToList());
            }
        }

        [TestMethod]
        public async Task Interceptor_runs_on_the_asynchronous_path_too()
        {
            using var db = new InterceptedDbContext();

            var id = 1;
            await db.CreateQuery<InterceptedItem>().Where(x => x.Id == id).ToListAsync();
            Assert.AreEqual(1, Seen.Count(x => x == "where-check"));

            await Assert.ThrowsExceptionAsync<InvalidOperationException>(
                () => db.CreateQuery<InterceptedItem>().ToListAsync());
        }

        [TestMethod]
        public void Interceptors_run_in_registration_order_and_the_first_throw_stops_the_rest()
        {
            using var db = new InterceptedDbContext();

            var id = 1;
            db.CreateQuery<InterceptedItem>().Where(x => x.Id == id).ToList();
            CollectionAssert.AreEqual(new[] { "where-check", "second" }, Seen.ToArray());

            lock (Seen) Seen.Clear();
            Assert.ThrowsException<InvalidOperationException>(() => db.CreateQuery<InterceptedItem>().ToList());
            CollectionAssert.AreEqual(new[] { "where-check" }, Seen.ToArray(), "The second must not run once the first refused.");
        }

        [TestMethod]
        public void Context_without_interceptors_is_unaffected()
        {
            using var db = new OrmDbContext();
            db.CreateQuery<InterceptedItem>().ToList();
            Assert.AreEqual(0, Seen.Count);
        }

        [TestMethod]
        public void Linq_based_delete_also_passes_through_the_interceptor()
        {
            using var db = new InterceptedDbContext();
            db.TransactionWithRollback(() =>
            {
                var affected = db.CreateQuery<InterceptedItem>().Delete(x => x.Id == -1);

                Assert.AreEqual(0, affected);
                Assert.AreEqual(1, Seen.Count(x => x == "where-check"), "A non-query execution is an execution too.");
            });
        }

        // ---- guards on bulk operations ------------------------------------------------------------------

        private static readonly List<string> Operations = new List<string>();
        private static readonly List<string> BoundMembers = new List<string>();

        /// <summary>Notes what kind of operation each query is, and which members an update sets.</summary>
        public class RecordingInterceptor : IQueryExecutionInterceptor
        {
            public void QueryExecuting(IQueryExecutingContext context)
            {
                lock (Operations)
                    Operations.Add($"{context.Operation}:{context.EntityType?.Name}");
                if (context.Operation == QueryOperation.Update)
                {
                    lock (BoundMembers)
                        BoundMembers.AddRange(context.GetUpdateBindings().Select(x => x.Member.Name));
                }
            }
        }

        /// <summary>
        ///     The motivating case: an update or delete must fail if any row it would touch is frozen. The check
        ///     is a query over the rows the operation is about to affect, run before the operation is.
        /// </summary>
        public class FrozenRowGuard : IQueryExecutionInterceptor
        {
            public void QueryExecuting(IQueryExecutingContext context)
            {
                if (context.Operation != QueryOperation.Update && context.Operation != QueryOperation.Delete)
                    return;
                if (context.EntityType != typeof(InterceptedItem))
                    return;

                // Count rather than Any: a bare Any() at the top of a query is not translated yet.
                var frozen = context.AffectedRows<InterceptedItem>().Where(x => x.Name.StartsWith("frozen")).Count();
                if (frozen > 0)
                    throw new InvalidOperationException("A frozen item cannot be changed.");
            }
        }

        public class GuardExtension : IServiceContextExtension
        {
            public void AddServices(IServiceCollection services)
            {
                new OrmServiceBuilder(services)
                    .AddQueryExecutionInterceptor<RecordingInterceptor>()
                    .AddQueryExecutionInterceptor<FrozenRowGuard>();
            }
        }

        private sealed class GuardedDbContext : OrmDbContext
        {
            protected override void OnConfiguring(DataContextConfiguration config)
            {
                base.OnConfiguring(config);
                config.AddOrUpdateExtension(new GuardExtension());
            }
        }

        private static void ClearGuardRecords()
        {
            lock (Operations) Operations.Clear();
            lock (BoundMembers) BoundMembers.Clear();
        }

        [TestMethod]
        public void The_context_tells_the_interceptor_what_kind_of_operation_it_is_and_which_entity_it_writes()
        {
            ClearGuardRecords();
            using var db = new GuardedDbContext();
            db.TransactionWithRollback(() =>
            {
                db.CreateQuery<InterceptedItem>().Insert(() => new InterceptedItem { Name = "plain-1" });
                db.CreateQuery<InterceptedItem>().Update(x => new InterceptedItem { Name = "plain-2" }, x => x.Name == "plain-1");
                db.CreateQuery<InterceptedItem>().Where(x => x.Name == "plain-2").ToList();
                db.CreateQuery<InterceptedItem>().Delete(x => x.Name == "plain-2");
            });

            // The guard's own check queries are not intercepted, so the only select seen is the ToList above.
            Assert.AreEqual(1, Operations.Count(x => x.StartsWith("Select")));
            var writes = Operations.Where(x => !x.StartsWith("Select")).ToArray();
            CollectionAssert.AreEqual(
                new[] { "Insert:InterceptedItem", "Update:InterceptedItem", "Delete:InterceptedItem" },
                writes);
            Assert.IsTrue(Operations.Contains("Select:"), "A select carries no target entity.");
        }

        [TestMethod]
        public void The_interceptor_can_read_which_members_an_update_sets()
        {
            ClearGuardRecords();
            using var db = new GuardedDbContext();
            db.TransactionWithRollback(() =>
            {
                db.CreateQuery<InterceptedItem>().Update(x => new InterceptedItem { Name = "renamed" }, x => x.Name == "nobody");
            });

            CollectionAssert.AreEqual(new[] { nameof(InterceptedItem.Name) }, BoundMembers.ToArray());
        }

        [TestMethod]
        public void A_bulk_update_that_would_touch_a_frozen_row_is_refused_before_it_runs()
        {
            ClearGuardRecords();
            using var db = new GuardedDbContext();
            db.TransactionWithRollback(() =>
            {
                db.CreateQuery<InterceptedItem>().Insert(() => new InterceptedItem { Name = "frozen-1" });
                db.CreateQuery<InterceptedItem>().Insert(() => new InterceptedItem { Name = "open-1" });

                // Touches only the open row: allowed.
                var changed = db.CreateQuery<InterceptedItem>().Update(x => new InterceptedItem { Name = "open-2" }, x => x.Name == "open-1");
                Assert.AreEqual(1, changed);

                // Touches both: refused as a whole, so nothing changes, not even the open row.
                var ex = Assert.ThrowsException<InvalidOperationException>(
                    () => db.CreateQuery<InterceptedItem>().Update(x => new InterceptedItem { Name = "everything" }, x => x.Name.EndsWith("-1") || x.Name == "open-2"));
                Assert.AreEqual("A frozen item cannot be changed.", ex.Message);
                Assert.AreEqual(1, db.CreateQuery<InterceptedItem>().Where(x => x.Name == "open-2").Count(), "The refused update must not have run at all.");
            });
        }

        [TestMethod]
        public void A_bulk_delete_that_would_touch_a_frozen_row_is_refused_and_one_that_does_not_runs()
        {
            ClearGuardRecords();
            using var db = new GuardedDbContext();
            db.TransactionWithRollback(() =>
            {
                db.CreateQuery<InterceptedItem>().Insert(() => new InterceptedItem { Name = "frozen-9" });
                db.CreateQuery<InterceptedItem>().Insert(() => new InterceptedItem { Name = "open-9" });

                Assert.ThrowsException<InvalidOperationException>(
                    () => db.CreateQuery<InterceptedItem>().Delete(x => x.Name.EndsWith("-9")));

                Assert.AreEqual(1, db.CreateQuery<InterceptedItem>().Delete(x => x.Name == "open-9"));
            });
        }

        private static readonly List<string> Probed = new List<string>();

        /// <summary>Asks a select's context for what only a write has, and for a query over another table.</summary>
        public class ProbingInterceptor : IQueryExecutionInterceptor
        {
            public void QueryExecuting(IQueryExecutingContext context)
            {
                if (context.Operation != QueryOperation.Select)
                    return;
                lock (Probed)
                {
                    Probed.Add(Throws(() => context.AffectedRows<InterceptedItem>()) ? "rows:refused" : "rows:allowed");
                    Probed.Add(Throws(() => context.GetUpdateBindings()) ? "bindings:refused" : "bindings:allowed");
                }
            }

            private static bool Throws(Action action)
            {
                try { action(); return false; }
                catch (InvalidOperationException) { return true; }
            }
        }

        private sealed class ProbedDbContext : OrmDbContext
        {
            protected override void OnConfiguring(DataContextConfiguration config)
            {
                base.OnConfiguring(config);
                config.AddOrUpdateExtension(new ProbeExtension());
            }
        }

        public class ProbeExtension : IServiceContextExtension
        {
            public void AddServices(IServiceCollection services)
            {
                new OrmServiceBuilder(services).AddQueryExecutionInterceptor<ProbingInterceptor>();
            }
        }

        [TestMethod]
        public void Affected_rows_are_only_available_for_an_update_or_a_delete()
        {
            lock (Probed) Probed.Clear();
            using var db = new ProbedDbContext();
            db.TransactionWithRollback(() => db.CreateQuery<InterceptedItem>().Where(x => x.Name == "none").ToList());

            CollectionAssert.AreEqual(new[] { "rows:refused", "bindings:refused" }, Probed.ToArray());
        }

        [TestMethod]
        public void The_queries_an_interceptor_makes_of_its_own_are_not_intercepted()
        {
            ClearGuardRecords();
            using var db = new GuardedDbContext();
            db.TransactionWithRollback(() =>
            {
                db.CreateQuery<InterceptedItem>().Insert(() => new InterceptedItem { Name = "open-5" });
                // The guard runs a check query for this update; only the update itself is seen by the interceptors.
                db.CreateQuery<InterceptedItem>().Update(x => new InterceptedItem { Name = "open-6" }, x => x.Name == "open-5");
            });

            CollectionAssert.AreEqual(new[] { "Insert:InterceptedItem", "Update:InterceptedItem" }, Operations.ToArray());
        }

        // ---- asynchronous interceptors ------------------------------------------------------------------

        private static readonly List<string> AsyncLog = new List<string>();

        private static void NoteAsync(string text)
        {
            lock (AsyncLog) AsyncLog.Add(text);
        }

        public class SyncFirstInterceptor : IQueryExecutionInterceptor
        {
            public void QueryExecuting(IQueryExecutingContext context) => NoteAsync("sync");
        }

        /// <summary>Works after a real await, so an execution that did not wait for it would run first.</summary>
        public class SlowAsyncInterceptor : AsyncQueryExecutionInterceptor
        {
            public override async Task QueryExecutingAsync(IQueryExecutingContext context, System.Threading.CancellationToken cancellationToken)
            {
                NoteAsync("async-start");
                await Task.Delay(30, cancellationToken).ConfigureAwait(false);
                NoteAsync("async-end");
            }
        }

        /// <summary>The frozen-row guard, written so it never blocks a thread.</summary>
        public class AsyncFrozenRowGuard : AsyncQueryExecutionInterceptor
        {
            public override async Task QueryExecutingAsync(IQueryExecutingContext context, System.Threading.CancellationToken cancellationToken)
            {
                if (context.Operation != QueryOperation.Update && context.Operation != QueryOperation.Delete)
                    return;
                if (context.EntityType != typeof(InterceptedItem))
                    return;

                var frozen = await context.AffectedRows<InterceptedItem>()
                                          .Where(x => x.Name.StartsWith("frozen"))
                                          .AnyAsync(cancellationToken).ConfigureAwait(false);
                if (frozen)
                    throw new InvalidOperationException("A frozen item cannot be changed.");
            }
        }

        public class OrderingExtension : IServiceContextExtension
        {
            public void AddServices(IServiceCollection services)
            {
                new OrmServiceBuilder(services)
                    .AddQueryExecutionInterceptor<SyncFirstInterceptor>()
                    .AddQueryExecutionInterceptor<SlowAsyncInterceptor>();
            }
        }

        public class AsyncGuardExtension : IServiceContextExtension
        {
            public void AddServices(IServiceCollection services)
            {
                new OrmServiceBuilder(services).AddQueryExecutionInterceptor<AsyncFrozenRowGuard>();
            }
        }

        private sealed class OrderingDbContext : OrmDbContext
        {
            protected override void OnConfiguring(DataContextConfiguration config)
            {
                base.OnConfiguring(config);
                config.AddOrUpdateExtension(new OrderingExtension());
            }
        }

        private sealed class AsyncGuardDbContext : OrmDbContext
        {
            protected override void OnConfiguring(DataContextConfiguration config)
            {
                base.OnConfiguring(config);
                config.AddOrUpdateExtension(new AsyncGuardExtension());
            }
        }

        /// <summary>Implements both methods and says which one it was called through.</summary>
        public class BothFormsInterceptor : IAsyncQueryExecutionInterceptor
        {
            public void QueryExecuting(IQueryExecutingContext context) => NoteAsync("sync-form");

            public Task QueryExecutingAsync(IQueryExecutingContext context, System.Threading.CancellationToken cancellationToken)
            {
                NoteAsync("async-form");
                return Task.CompletedTask;
            }
        }

        private sealed class BothFormsDbContext : OrmDbContext
        {
            protected override void OnConfiguring(DataContextConfiguration config)
            {
                base.OnConfiguring(config);
                config.AddOrUpdateExtension(new BothFormsExtension());
            }
        }

        public class BothFormsExtension : IServiceContextExtension
        {
            public void AddServices(IServiceCollection services)
            {
                new OrmServiceBuilder(services).AddQueryExecutionInterceptor<BothFormsInterceptor>();
            }
        }

        [TestMethod]
        public async Task A_synchronous_execution_calls_the_synchronous_method_and_an_asynchronous_one_the_asynchronous_method()
        {
            using var db = new BothFormsDbContext();
            var id = -1;

            lock (AsyncLog) AsyncLog.Clear();
            db.CreateQuery<InterceptedItem>().Where(x => x.Id == id).ToList();
            CollectionAssert.AreEqual(new[] { "sync-form" }, AsyncLog.ToArray());

            lock (AsyncLog) AsyncLog.Clear();
            await db.CreateQuery<InterceptedItem>().Where(x => x.Id == id).ToListAsync();
            CollectionAssert.AreEqual(new[] { "async-form" }, AsyncLog.ToArray());
        }

        private static string[] ExpectedOrder =>new[] { "sync", "async-start", "async-end" };

        [TestMethod]
        public async Task An_asynchronous_interceptor_is_awaited_before_a_list_runs_and_order_is_kept()
        {
            lock (AsyncLog) AsyncLog.Clear();
            using var db = new OrderingDbContext();
            var id = -1;
            var rows = await db.CreateQuery<InterceptedItem>().Where(x => x.Id == id).ToListAsync();

            Assert.AreEqual(0, rows.Count);
            CollectionAssert.AreEqual(ExpectedOrder, AsyncLog.ToArray());
        }

        [TestMethod]
        public async Task An_asynchronous_interceptor_is_awaited_for_a_scalar_result()
        {
            lock (AsyncLog) AsyncLog.Clear();
            using var db = new OrderingDbContext();
            var id = -1;
            var item = await db.CreateQuery<InterceptedItem>().Where(x => x.Id == id).FirstOrDefaultAsync();

            Assert.IsNull(item);
            CollectionAssert.AreEqual(ExpectedOrder, AsyncLog.ToArray());
        }

        [TestMethod]
        public async Task An_asynchronous_interceptor_is_awaited_when_a_sequence_is_enumerated()
        {
            lock (AsyncLog) AsyncLog.Clear();
            using var db = new OrderingDbContext();
            var id = -1;
            var sequence = (IAsyncEnumerable<InterceptedItem>)db.CreateQuery<InterceptedItem>().Where(x => x.Id == id);

            Assert.AreEqual(0, AsyncLog.Count, "Nothing runs until the sequence is enumerated.");
            await foreach (var _ in sequence) { }
            CollectionAssert.AreEqual(ExpectedOrder, AsyncLog.ToArray());
        }

        [TestMethod]
        public async Task An_asynchronous_interceptor_is_awaited_for_a_write_and_runs_every_time()
        {
            lock (AsyncLog) AsyncLog.Clear();
            using var db = new OrderingDbContext();
            await db.TransactionWithRollbackAsync(async () =>
            {
                var affected = await db.CreateQuery<InterceptedItem>().DeleteAsync(x => x.Id == -1);
                Assert.AreEqual(0, affected);
                await db.CreateQuery<InterceptedItem>().DeleteAsync(x => x.Id == -1);
            });

            CollectionAssert.AreEqual(ExpectedOrder.Concat(ExpectedOrder).ToArray(), AsyncLog.ToArray());
        }

        [TestMethod]
        public void An_asynchronous_interceptor_also_runs_in_a_synchronous_execution()
        {
            lock (AsyncLog) AsyncLog.Clear();
            using var db = new OrderingDbContext();
            var id = -1;
            db.CreateQuery<InterceptedItem>().Where(x => x.Id == id).ToList();

            CollectionAssert.AreEqual(ExpectedOrder, AsyncLog.ToArray());
        }

        [TestMethod]
        public async Task An_asynchronous_guard_refuses_a_bulk_update_without_blocking_and_the_refusal_surfaces_on_await()
        {
            using var db = new AsyncGuardDbContext();
            await db.TransactionWithRollbackAsync(async () =>
            {
                await db.CreateQuery<InterceptedItem>().InsertAsync(() => new InterceptedItem { Name = "frozen-a1" });
                await db.CreateQuery<InterceptedItem>().InsertAsync(() => new InterceptedItem { Name = "open-a1" });

                var changed = await db.CreateQuery<InterceptedItem>().UpdateAsync(x => new InterceptedItem { Name = "open-a2" }, x => x.Name == "open-a1");
                Assert.AreEqual(1, changed);

                var pending = db.CreateQuery<InterceptedItem>().UpdateAsync(x => new InterceptedItem { Name = "everything" }, x => x.Name.EndsWith("-a1") || x.Name == "open-a2");
                var ex = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => pending);
                Assert.AreEqual("A frozen item cannot be changed.", ex.Message);

                var stillThere = await db.CreateQuery<InterceptedItem>().Where(x => x.Name == "open-a2").ToListAsync();
                Assert.AreEqual(1, stillThere.Count, "The refused update must not have run at all.");
            });
        }

        [TestMethod]
        public void An_asynchronous_guard_refuses_in_a_synchronous_execution_too()
        {
            using var db = new AsyncGuardDbContext();
            db.TransactionWithRollback(() =>
            {
                db.CreateQuery<InterceptedItem>().Insert(() => new InterceptedItem { Name = "frozen-s1" });
                Assert.ThrowsException<InvalidOperationException>(
                    () => db.CreateQuery<InterceptedItem>().Delete(x => x.Name == "frozen-s1"));
            });
        }
    }
}
