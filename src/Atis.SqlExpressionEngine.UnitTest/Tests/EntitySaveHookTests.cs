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
    ///     The hooks around saving one entity: <see cref="IEntitySaveInterceptor"/> (created per context). Run
    ///     against a real database, because what matters is what ends up in the table and what the entity
    ///     holds afterwards.
    /// </summary>
    [TestClass]
    public class EntitySaveHookTests
    {
        private const string ServerConnectionString =
            "Server=.;Integrated Security=true;Encrypt=True;TrustServerCertificate=True";

        [TestInitialize]
        public void EnsureDatabase()
        {
            new TestDatabaseSetup(ServerConnectionString).Setup();
            lock (Log) Log.Clear();
        }

        [DbTable("PricedItem", "dbo")]
        public class HookedItem : Record
        {
            [PrimaryKey]
            [DbIdentityColumn]
            public int Id { get; set; }

            public string Name { get; set; }

            [DbColumn("NetAmt")]
            public decimal? Net { get; set; }

            [DbReadOnlyColumn]
            [DbColumn("GrossAmt")]
            public decimal? Gross { get; set; }
        }

        private static readonly List<string> Log = new List<string>();

        private static void Note(string text)
        {
            lock (Log) Log.Add(text);
        }

        /// <summary>Normalises the name before it is written, and notes what it saw after.</summary>
        public class NormalisingInterceptor : EntitySaveInterceptor
        {
            public override void BeforeSave(EntitySaveContext context)
            {
                if (context.Entity is HookedItem item && context.State != RecordState.Deleted)
                {
                    Note($"before:{context.State}");
                    item.Name = item.Name.ToUpperInvariant();
                }
            }

            public override void AfterSave(EntitySaveContext context)
            {
                if (context.Entity is HookedItem item)
                    Note($"after:{context.State}:rows={context.RowsAffected}:id>0={item.Id > 0}:gross={item.Gross}");
            }
        }

        /// <summary>Refuses a save, to show it stops before anything is written.</summary>
        public class RefusingInterceptor : EntitySaveInterceptor
        {
            public override void BeforeSave(EntitySaveContext context)
            {
                if (context.Entity is HookedItem item && string.Equals(item.Name, "refuse-me", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Not allowed.");
            }
        }

        public class HookExtension : IServiceContextExtension
        {
            public void AddServices(IServiceCollection services)
            {
                new OrmServiceBuilder(services)
                    .AddEntitySaveInterceptor<NormalisingInterceptor>()
                    .AddEntitySaveInterceptor<RefusingInterceptor>();
            }
        }

        private sealed class HookedDbContext : OrmDbContext
        {
            protected override void OnConfiguring(DataContextConfiguration config)
            {
                base.OnConfiguring(config);
                config.AddOrUpdateExtension(new HookExtension());
            }
        }

        private static int CountRows(OrmDbContext db, string name)
        {
            var id = name;
            return db.CreateQuery<HookedItem>().Where(x => x.Name == id).Count();
        }

        [TestMethod]
        public void BeforeSave_can_change_the_entity_and_the_change_is_what_gets_written()
        {
            using var db = new HookedDbContext();
            db.TransactionWithRollback(() =>
            {
                var item = new HookedItem { Name = "lower case", Net = 5m, RecordState = RecordState.Added };
                db.SaveEntity(item);

                Assert.AreEqual("LOWER CASE", item.Name);
                // Read back by id, because a name comparison in SQL Server is case insensitive.
                var written = db.GetRequiredEntity<HookedItem>(item.Id).Name;
                Assert.AreEqual("LOWER CASE", written);
            });
        }

        [TestMethod]
        public void AfterSave_sees_the_values_the_database_generated()
        {
            using var db = new HookedDbContext();
            db.TransactionWithRollback(() =>
            {
                db.SaveEntity(new HookedItem { Name = "x", Net = 5m, RecordState = RecordState.Added });
            });

            CollectionAssert.AreEqual(
                new[] { "before:Added", "after:Added:rows=1:id>0=True:gross=10.00" },
                Log.ToArray());
        }

        [TestMethod]
        public void Hooks_run_for_update_and_delete_with_the_state_of_the_save()
        {
            using var db = new HookedDbContext();
            db.TransactionWithRollback(() =>
            {
                var item = new HookedItem { Name = "x", Net = 5m, RecordState = RecordState.Added };
                db.SaveEntity(item);
                lock (Log) Log.Clear();

                item.Net = 7m;
                item.RecordState = RecordState.Updated;
                db.SaveEntity(item);

                item.RecordState = RecordState.Deleted;
                db.SaveEntity(item);
            });

            CollectionAssert.AreEqual(
                new[] { "before:Updated", "after:Updated:rows=1:id>0=True:gross=14.00", "after:Deleted:rows=1:id>0=True:gross=14.00" },
                Log.ToArray());
        }

        [TestMethod]
        public void An_unchanged_record_is_not_handed_to_any_hook()
        {
            using var db = new HookedDbContext();
            db.SaveEntity(new HookedItem { Name = "x", RecordState = RecordState.Unchanged });
            Assert.AreEqual(0, Log.Count);
        }

        [TestMethod]
        public void A_hook_that_throws_stops_the_save_before_anything_is_written()
        {
            using var db = new HookedDbContext();
            db.TransactionWithRollback(() =>
            {
                var item = new HookedItem { Name = "refuse-me", RecordState = RecordState.Added };
                var ex = Assert.ThrowsException<InvalidOperationException>(() => db.SaveEntity(item));
                Assert.AreEqual("Not allowed.", ex.Message);
                Assert.AreEqual(0, CountRows(db, "REFUSE-ME"), "Nothing may have been written.");
            });
        }

        [TestMethod]
        public async Task The_asynchronous_save_runs_the_hooks_too()
        {
            using var db = new HookedDbContext();
            await db.TransactionWithRollbackAsync(async () =>
            {
                var item = new HookedItem { Name = "async item", Net = 1m, RecordState = RecordState.Added };
                await db.SaveEntityAsync(item);
                Assert.AreEqual("ASYNC ITEM", item.Name);
            });

            Assert.IsTrue(Log.Any(x => x.StartsWith("after:Added")));
        }

        /// <summary>
        ///     The shape of a parent keeping a child table in step: writing another row from inside a hook, through
        ///     the persister the context itself uses, so it runs in the same transaction.
        /// </summary>
        public class ChildWritingInterceptor : EntitySaveInterceptor
        {
            private readonly IEntityPersister persister;

            public ChildWritingInterceptor(IEntityPersister persister)
            {
                this.persister = persister;
            }

            public override void BeforeSave(EntitySaveContext context)
            {
                if (context.Entity is HookedItem item && item.Name == "parent")
                    this.persister.Insert(new HookedItem { Name = "child-of-parent", Net = 1m });
            }
        }

        public class ChildWritingExtension : IServiceContextExtension
        {
            public void AddServices(IServiceCollection services)
            {
                new OrmServiceBuilder(services).AddEntitySaveInterceptor<ChildWritingInterceptor>();
            }
        }

        private sealed class ChildWritingDbContext : OrmDbContext
        {
            protected override void OnConfiguring(DataContextConfiguration config)
            {
                base.OnConfiguring(config);
                config.AddOrUpdateExtension(new ChildWritingExtension());
            }
        }

        [TestMethod]
        public void A_hook_can_save_other_entities_in_the_same_transaction()
        {
            using var db = new ChildWritingDbContext();
            db.TransactionWithRollback(() =>
            {
                db.SaveEntity(new HookedItem { Name = "parent", Net = 1m, RecordState = RecordState.Added });

                Assert.AreEqual(1, CountRows(db, "parent"));
                Assert.AreEqual(1, CountRows(db, "child-of-parent"));
            });
        }

        [TestMethod]
        public void A_context_with_no_hooks_saves_as_before()
        {
            using var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                var item = new HookedItem { Name = "plain", Net = 2m, RecordState = RecordState.Added };
                db.SaveEntity(item);
                Assert.AreEqual("plain", item.Name);
            });
            Assert.AreEqual(0, Log.Count);
        }

        // ---- asynchronous hooks ------------------------------------------------------------------------

        /// <summary>Does its work after a real await, so a save that does not wait for it would miss the change.</summary>
        public class AsyncNormalisingInterceptor : AsyncEntitySaveInterceptor
        {
            public override async Task BeforeSaveAsync(EntitySaveContext context, System.Threading.CancellationToken cancellationToken)
            {
                if (context.Entity is HookedItem item && context.State != RecordState.Deleted)
                {
                    Note("async-before-start");
                    await Task.Delay(30, cancellationToken).ConfigureAwait(false);
                    item.Name = item.Name.ToUpperInvariant();
                    Note("async-before-done");
                }
            }

            public override async Task AfterSaveAsync(EntitySaveContext context, System.Threading.CancellationToken cancellationToken)
            {
                await Task.Delay(30, cancellationToken).ConfigureAwait(false);
                Note($"async-after:{context.RowsAffected}");
            }
        }

        public class SyncMarkerInterceptor : EntitySaveInterceptor
        {
            public override void BeforeSave(EntitySaveContext context) => Note("sync-before");
        }

        public class AsyncRefusingInterceptor : AsyncEntitySaveInterceptor
        {
            public override async Task BeforeSaveAsync(EntitySaveContext context, System.Threading.CancellationToken cancellationToken)
            {
                await Task.Yield();
                if (context.Entity is HookedItem item && string.Equals(item.Name, "refuse-async", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Not allowed, asynchronously.");
            }
        }

        public class AsyncHookExtension : IServiceContextExtension
        {
            public void AddServices(IServiceCollection services)
            {
                // Order matters: a synchronous hook in front of the asynchronous ones.
                new OrmServiceBuilder(services)
                    .AddEntitySaveInterceptor<SyncMarkerInterceptor>()
                    .AddEntitySaveInterceptor<AsyncNormalisingInterceptor>()
                    .AddEntitySaveInterceptor<AsyncRefusingInterceptor>();
            }
        }

        private sealed class AsyncHookedDbContext : OrmDbContext
        {
            protected override void OnConfiguring(DataContextConfiguration config)
            {
                base.OnConfiguring(config);
                config.AddOrUpdateExtension(new AsyncHookExtension());
            }
        }

        [TestMethod]
        public async Task An_asynchronous_hook_is_awaited_and_its_change_is_what_gets_written()
        {
            using var db = new AsyncHookedDbContext();
            await db.TransactionWithRollbackAsync(async () =>
            {
                var item = new HookedItem { Name = "slow hook", Net = 1m, RecordState = RecordState.Added };
                await db.SaveEntityAsync(item);

                Assert.AreEqual("SLOW HOOK", item.Name);
                var written = (await db.GetRequiredEntityAsync<HookedItem>(item.Id)).Name;
                Assert.AreEqual("SLOW HOOK", written, "The save must wait for the hook before it reads the values.");
            });

            // Registration order is kept across sync and async hooks, and after-save runs once the write is done.
            CollectionAssert.AreEqual(
                new[] { "sync-before", "async-before-start", "async-before-done", "async-after:1" },
                Log.ToArray());
        }

        [TestMethod]
        public async Task An_asynchronous_hook_that_throws_stops_an_asynchronous_save()
        {
            using var db = new AsyncHookedDbContext();
            await db.TransactionWithRollbackAsync(async () =>
            {
                var ex = await Assert.ThrowsExceptionAsync<InvalidOperationException>(
                    () => db.SaveEntityAsync(new HookedItem { Name = "refuse-async", Net = 1m, RecordState = RecordState.Added }));
                Assert.AreEqual("Not allowed, asynchronously.", ex.Message);
                Assert.AreEqual(0, CountRows(db, "REFUSE-ASYNC"), "Nothing may have been written.");
            });
        }

        [TestMethod]
        public void An_asynchronous_hook_also_works_in_a_synchronous_save()
        {
            using var db = new AsyncHookedDbContext();
            db.TransactionWithRollback(() =>
            {
                var item = new HookedItem { Name = "sync save", Net = 1m, RecordState = RecordState.Added };
                db.SaveEntity(item);

                Assert.AreEqual("SYNC SAVE", item.Name, "The synchronous form waits for the asynchronous work.");
            });
            Assert.IsTrue(Log.Contains("async-after:1"));
        }

        [TestMethod]
        public async Task A_synchronous_hook_keeps_working_in_an_asynchronous_save()
        {
            using var db = new HookedDbContext();   // only the synchronous interceptors
            await db.TransactionWithRollbackAsync(async () =>
            {
                var item = new HookedItem { Name = "still sync", Net = 1m, RecordState = RecordState.Added };
                await db.SaveEntityAsync(item);
                Assert.AreEqual("STILL SYNC", item.Name);
            });
        }
    }
}
