using Atis.Orm;
using Atis.Orm.Abstractions;
using Atis.Orm.DataAccess;
using Atzonix.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     The two ways to register a hook: a class (typed with <see cref="EntitySaveInterceptor{TEntity}"/>) and the
    ///     one-method forms on the context configuration (<c>OnBeforeEntitySave</c>, <c>OnAfterEntitySave</c>,
    ///     <c>OnQueryExecuting</c>). Run against a real database, like the other hook tests.
    /// </summary>
    [TestClass]
    public class HookRegistrationTests
    {
        private const string ServerConnectionString =
            "Server=.;Integrated Security=true;Encrypt=True;TrustServerCertificate=True";

        [TestInitialize]
        public void EnsureDatabase()
        {
            new TestDatabaseSetup(ServerConnectionString).Setup();
        }

        public class OtherKindOfEntity { }

        private sealed class ConfiguredDbContext : OrmDbContext
        {
            private readonly Action<DataContextConfiguration> configure;

            public ConfiguredDbContext(Action<DataContextConfiguration> configure)
            {
                this.configure = configure;
            }

            protected override void OnConfiguring(DataContextConfiguration config)
            {
                base.OnConfiguring(config);
                this.configure(config);
            }
        }

        private static EntitySaveHookTests.HookedItem NewItem(string name)
            => new EntitySaveHookTests.HookedItem { Name = name, Net = 1m, RecordState = RecordState.Added };

        // ---- the typed class ----------------------------------------------------------------------------

        private static readonly List<string> ClassLog = new List<string>();

        public class HookedItemClassHooks : EntitySaveInterceptor<EntitySaveHookTests.HookedItem>
        {
            protected override void BeforeSave(EntitySaveHookTests.HookedItem entity, EntitySaveContext context)
            {
                lock (ClassLog) ClassLog.Add($"typed-before:{entity.Name}");
                entity.Name = entity.Name.ToUpperInvariant();
            }

            protected override async Task AfterSaveAsync(EntitySaveHookTests.HookedItem entity, EntitySaveContext context, CancellationToken cancellationToken)
            {
                await Task.Delay(20, cancellationToken).ConfigureAwait(false);
                lock (ClassLog) ClassLog.Add($"typed-after:{entity.Id > 0}");
            }
        }

        public class OtherKindClassHooks : EntitySaveInterceptor<OtherKindOfEntity>
        {
            protected override void BeforeSave(OtherKindOfEntity entity, EntitySaveContext context)
            {
                lock (ClassLog) ClassLog.Add("other-before");
            }
        }

        public class ClassHooksExtension : IServiceContextExtension
        {
            public void AddServices(IServiceCollection services)
            {
                new OrmServiceBuilder(services)
                    .AddEntitySaveInterceptor<HookedItemClassHooks>()
                    .AddEntitySaveInterceptor<OtherKindClassHooks>();
            }
        }

        [TestMethod]
        public void A_typed_hook_class_is_called_only_for_its_entity_and_gets_it_typed()
        {
            lock (ClassLog) ClassLog.Clear();
            using var db = new ConfiguredDbContext(config => config.AddOrUpdateExtension(new ClassHooksExtension()));
            db.TransactionWithRollback(() =>
            {
                var item = NewItem("typed");
                db.SaveEntity(item);
                Assert.AreEqual("TYPED", item.Name);
            });

            // The synchronous save waits for the asynchronous override.
            CollectionAssert.AreEqual(new[] { "typed-before:typed", "typed-after:True" }, ClassLog.ToArray());
        }

        [TestMethod]
        public async Task A_typed_hook_class_works_in_an_asynchronous_save_too()
        {
            lock (ClassLog) ClassLog.Clear();
            using var db = new ConfiguredDbContext(config => config.AddOrUpdateExtension(new ClassHooksExtension()));
            await db.TransactionWithRollbackAsync(async () =>
            {
                var item = NewItem("typed async");
                await db.SaveEntityAsync(item);
                Assert.AreEqual("TYPED ASYNC", item.Name);
            });

            CollectionAssert.AreEqual(new[] { "typed-before:typed async", "typed-after:True" }, ClassLog.ToArray());
        }

        // ---- the one-method forms -----------------------------------------------------------------------

        [TestMethod]
        public void A_method_on_the_configuration_hooks_before_and_after_a_save()
        {
            var seen = new List<string>();
            using var db = new ConfiguredDbContext(config => config
                .OnBeforeEntitySave<EntitySaveHookTests.HookedItem>((item, context) =>
                {
                    seen.Add($"before:{context.State}");
                    item.Name = item.Name.ToUpperInvariant();
                })
                .OnAfterEntitySave<EntitySaveHookTests.HookedItem>((item, context) =>
                    seen.Add($"after:{context.State}:rows={context.RowsAffected}:id>0={item.Id > 0}:gross={item.Gross}")));

            db.TransactionWithRollback(() =>
            {
                var item = NewItem("fluent");
                db.SaveEntity(item);
                Assert.AreEqual("FLUENT", item.Name, "What the before-hook changed is what was written.");
            });

            CollectionAssert.AreEqual(new[] { "before:Added", "after:Added:rows=1:id>0=True:gross=2.00" }, seen.ToArray());
        }

        [TestMethod]
        public void A_method_for_one_entity_is_not_called_for_another()
        {
            var seen = new List<string>();
            using var db = new ConfiguredDbContext(config => config
                .OnBeforeEntitySave<OtherKindOfEntity>((entity, context) => seen.Add("wrong")));

            db.TransactionWithRollback(() => db.SaveEntity(NewItem("not for it")));

            Assert.AreEqual(0, seen.Count);
        }

        [TestMethod]
        public async Task An_asynchronous_method_on_the_configuration_is_awaited()
        {
            var seen = new List<string>();
            using var db = new ConfiguredDbContext(config => config
                .OnBeforeEntitySave<EntitySaveHookTests.HookedItem>(async (item, context, cancellationToken) =>
                {
                    seen.Add("start");
                    await Task.Delay(30, cancellationToken);
                    item.Name = "AWAITED";
                    seen.Add("end");
                })
                .OnAfterEntitySave<EntitySaveHookTests.HookedItem>(async (item, context, cancellationToken) =>
                {
                    await Task.Delay(30, cancellationToken);
                    seen.Add("after");
                }));

            await db.TransactionWithRollbackAsync(async () =>
            {
                var item = NewItem("x");
                await db.SaveEntityAsync(item);
                var written = (await db.GetRequiredEntityAsync<EntitySaveHookTests.HookedItem>(item.Id)).Name;
                Assert.AreEqual("AWAITED", written);
            });

            CollectionAssert.AreEqual(new[] { "start", "end", "after" }, seen.ToArray());
        }

        [TestMethod]
        public void A_method_that_throws_stops_the_save()
        {
            using var db = new ConfiguredDbContext(config => config
                .OnBeforeEntitySave<EntitySaveHookTests.HookedItem>((item, context) =>
                {
                    if (item.Name == "forbidden")
                        throw new InvalidOperationException("No.");
                }));

            db.TransactionWithRollback(() =>
            {
                Assert.ThrowsException<InvalidOperationException>(() => db.SaveEntity(NewItem("forbidden")));
                var id = "forbidden";
                Assert.AreEqual(0, db.CreateQuery<EntitySaveHookTests.HookedItem>().Where(x => x.Name == id).Count());
            });
        }

        [TestMethod]
        public void Methods_run_in_the_order_they_were_added()
        {
            var seen = new List<string>();
            using var db = new ConfiguredDbContext(config => config
                .OnBeforeEntitySave<EntitySaveHookTests.HookedItem>((item, context) => seen.Add("one"))
                .OnBeforeEntitySave<EntitySaveHookTests.HookedItem>((item, context) => seen.Add("two"))
                .OnBeforeEntitySave<EntitySaveHookTests.HookedItem>((item, context) => seen.Add("three")));

            db.TransactionWithRollback(() => db.SaveEntity(NewItem("order")));

            CollectionAssert.AreEqual(new[] { "one", "two", "three" }, seen.ToArray());
        }

        /// <summary>
        ///     The service provider is shared between contexts; the methods must not be. Each context has to run
        ///     exactly its own, and one given none runs none.
        /// </summary>
        [TestMethod]
        public void Contexts_that_share_a_provider_keep_their_own_methods()
        {
            var first = new List<string>();
            var second = new List<string>();
            using var dbFirst = new ConfiguredDbContext(config => config
                .OnAfterEntitySave<EntitySaveHookTests.HookedItem>((item, context) => first.Add(item.Name)));
            using var dbSecond = new ConfiguredDbContext(config => config
                .OnAfterEntitySave<EntitySaveHookTests.HookedItem>((item, context) => second.Add(item.Name)));
            using var dbNone = new ConfiguredDbContext(config => { });

            dbFirst.TransactionWithRollback(() => dbFirst.SaveEntity(NewItem("for-first")));
            dbSecond.TransactionWithRollback(() => dbSecond.SaveEntity(NewItem("for-second")));
            dbNone.TransactionWithRollback(() => dbNone.SaveEntity(NewItem("for-none")));

            CollectionAssert.AreEqual(new[] { "for-first" }, first.ToArray());
            CollectionAssert.AreEqual(new[] { "for-second" }, second.ToArray());
        }

        [TestMethod]
        public void A_class_and_a_method_can_be_used_together()
        {
            lock (ClassLog) ClassLog.Clear();
            var seen = new List<string>();
            using var db = new ConfiguredDbContext(config =>
            {
                config.AddOrUpdateExtension(new ClassHooksExtension());
                config.OnBeforeEntitySave<EntitySaveHookTests.HookedItem>((item, context) => seen.Add("method"));
            });

            db.TransactionWithRollback(() => db.SaveEntity(NewItem("both")));

            CollectionAssert.AreEqual(new[] { "method" }, seen.ToArray());
            Assert.IsTrue(ClassLog.Contains("typed-before:both"), "The class hook must run as well.");
        }

        // ---- queries ------------------------------------------------------------------------------------

        [TestMethod]
        public void A_method_on_the_configuration_sees_every_query_and_can_refuse_one()
        {
            var operations = new List<string>();
            using var db = new ConfiguredDbContext(config => config
                .OnQueryExecuting(context =>
                {
                    operations.Add(context.Operation.ToString());
                    if (context.Operation == QueryOperation.Delete)
                        throw new InvalidOperationException("No deleting.");
                }));

            db.TransactionWithRollback(() =>
            {
                var id = -1;
                db.CreateQuery<QueryExecutionInterceptorTests.InterceptedItem>().Where(x => x.Id == id).ToList();
                Assert.ThrowsException<InvalidOperationException>(
                    () => db.CreateQuery<QueryExecutionInterceptorTests.InterceptedItem>().Delete(x => x.Id == -1));
            });

            CollectionAssert.AreEqual(new[] { "Select", "Delete" }, operations.ToArray());
        }

        [TestMethod]
        public async Task An_asynchronous_query_method_is_awaited_and_a_plain_one_beside_it_still_runs_in_order()
        {
            var seen = new List<string>();
            using var db = new ConfiguredDbContext(config => config
                .OnQueryExecuting(context => seen.Add("plain"))
                .OnQueryExecuting(async (context, cancellationToken) =>
                {
                    seen.Add("start");
                    await Task.Delay(30, cancellationToken);
                    seen.Add("end");
                }));

            var id = -1;
            await db.CreateQuery<QueryExecutionInterceptorTests.InterceptedItem>().Where(x => x.Id == id).ToListAsync();

            CollectionAssert.AreEqual(new[] { "plain", "start", "end" }, seen.ToArray());
        }

        [TestMethod]
        public async Task Query_methods_of_different_contexts_do_not_mix()
        {
            var first = 0;
            var second = 0;
            using var dbFirst = new ConfiguredDbContext(config => config.OnQueryExecuting(context => first++));
            using var dbSecond = new ConfiguredDbContext(config => config.OnQueryExecuting(async (context, cancellationToken) =>
            {
                await Task.Yield();
                second++;
            }));

            var id = -1;
            dbFirst.CreateQuery<QueryExecutionInterceptorTests.InterceptedItem>().Where(x => x.Id == id).ToList();
            await dbSecond.CreateQuery<QueryExecutionInterceptorTests.InterceptedItem>().Where(x => x.Id == id).ToListAsync();
            await dbSecond.CreateQuery<QueryExecutionInterceptorTests.InterceptedItem>().Where(x => x.Id == id).ToListAsync();

            Assert.AreEqual(1, first);
            Assert.AreEqual(2, second);
        }
    }
}
