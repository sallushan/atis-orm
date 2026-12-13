using Atis.Orm;
using Atis.Orm.Abstractions;
using Atis.Orm.DataAccess;
using Atis.Orm.Metadata;
using Atis.Orm.Querying;
using Atis.Orm.SqlServer;
using System.Data;
using System.Data.Common;
using Microsoft.Extensions.DependencyInjection;

// The test namespace has its own DataContext; this is the ORM's.
using OrmDataContext = Atis.Orm.DataContext;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     <para>
    ///         Global query filters against a real SQL Server: what the filter hides from a query, what it keeps a save,
    ///         update or delete from touching, and what it must not get in the way of.
    ///     </para>
    ///     <para>
    ///         Every test writes inside <c>TransactionWithRollback</c> and inserts rows of its own, so the shared seed is left
    ///         as it was. Each context has its own configuration type because models are cached by configuration type.
    ///     </para>
    /// </summary>
    [TestClass]
    public class QueryFilterExecutionTests
    {
        private const string ServerConnectionString =
            "Server=.;Integrated Security=true;Encrypt=True;TrustServerCertificate=True";

        private static readonly string DatabaseConnectionString =
            $"Server=.;Database={TestDatabaseSetup.DatabaseName};Integrated Security=true;Encrypt=True;TrustServerCertificate=True";

        [TestInitialize]
        public void EnsureDatabase() => new TestDatabaseSetup(ServerConnectionString).Setup();

        /// <summary>The Employee table again, as a record whose state tells SaveEntity what to do.</summary>
        public class FilterEmployee : Record
        {
            [Atis.Orm.Annotations.PrimaryKey]
            [Atis.Orm.Annotations.DbIdentityColumn]
            public int EmployeeId { get; set; }
            public string FirstName { get; set; }
            public string LastName { get; set; }
            public string Email { get; set; }
            public decimal Salary { get; set; }
            public bool IsActive { get; set; }
            public DateTime CreatedDate { get; set; }
        }

        private sealed class ActiveOnlyConfig : DataContextConfiguration { }
        private sealed class ActiveDepartmentsConfig : DataContextConfiguration { }
        private sealed class MinimumIdConfig : DataContextConfiguration { }

        /// <summary>A soft-delete style filter: only active employees are visible.</summary>
        private sealed class ActiveOnlyContext : OrmDataContext
        {
            public ActiveOnlyContext() : base(new ActiveOnlyConfig()) { }

            protected override void OnConfiguring(DataContextConfiguration config)
            {
                config.UseSqlServer(DatabaseConnectionString);
                config.UseUnitTestCustomization();
            }

            protected override void OnModelCreating(ModelBuilder mb)
            {
                mb.Entity<FilterEmployee>(e => e.ToTable("Employee"));
                mb.QueryFilter<TestEntities.Employee>(e => e.IsActive);
                mb.QueryFilter<FilterEmployee>(e => e.IsActive);
            }

            /// <summary>Reads the table with plain SQL, past every filter.</summary>
            public bool RowExists(int employeeId)
                => (int)this.DbCommunication.ExecuteDictionary(
                        $"select count(*) as C from Employee where EmployeeId = {employeeId}", Array.Empty<DbParameter>(), CommandType.Text)[0]["C"] == 1;

            public string RawFirstName(int employeeId)
                => (string)this.DbCommunication.ExecuteDictionary(
                        $"select FirstName from Employee where EmployeeId = {employeeId}", Array.Empty<DbParameter>(), CommandType.Text)[0]["FirstName"];
        }

        /// <summary>Filters the table on the right of a join, not the one on the left.</summary>
        private sealed class ActiveDepartmentsContext : OrmDataContext
        {
            public ActiveDepartmentsContext() : base(new ActiveDepartmentsConfig()) { }

            protected override void OnConfiguring(DataContextConfiguration config)
            {
                config.UseSqlServer(DatabaseConnectionString);
                config.UseUnitTestCustomization();
            }

            protected override void OnModelCreating(ModelBuilder mb)
            {
                mb.Entity<TestEntities.Department>(d => { d.ToTable("Department"); d.HasKey(x => x.DepartmentId); });
                mb.QueryFilter<TestEntities.Department>(d => d.IsActive);
            }
        }

        /// <summary>A filter that reads a value the context supplies, as a tenant filter would.</summary>
        private sealed class MinimumIdContext : OrmDataContext
        {
            public MinimumIdContext() : base(new MinimumIdConfig()) { }

            protected override void OnConfiguring(DataContextConfiguration config)
            {
                config.UseSqlServer(DatabaseConnectionString);
                config.UseUnitTestCustomization();
            }

            protected override void OnModelCreating(ModelBuilder mb)
                => mb.QueryFilter<TestEntities.Employee>(e => e.EmployeeId >= SqlContext.Get<int>("MinEmployeeId"));

            public QueryContext Context => (QueryContext)this.ServiceProvider.GetRequiredService<IQueryContext>();
        }

        private static int InsertEmployee(OrmDataContext db, string tag, bool active, int? departmentId = null)
        {
            var rows = db.InsertEntity<TestEntities.Employee>()
                         .Value(x => x.FirstName, () => tag)
                         .Value(x => x.LastName, () => "Filter")
                         .Value(x => x.Email, () => tag + "@example.test")
                         .Value(x => x.Salary, () => 1m)
                         .Value(x => x.IsActive, () => active)
                         .Value(x => x.DepartmentId, () => departmentId)
                         .Output(x => x.EmployeeId)
                         .ExecuteDictionary();
            return (int)rows[0]["EmployeeId"];
        }

        // ---- reading ------------------------------------------------------------------------------------------

        [TestMethod]
        public void A_query_does_not_see_rows_the_filter_hides()
        {
            using var db = new ActiveOnlyContext();
            db.TransactionWithRollback(() =>
            {
                var visible = InsertEmployee(db, "FilterVisible", active: true);
                var hidden = InsertEmployee(db, "FilterHidden", active: false);

                var ids = db.CreateQuery<TestEntities.Employee>().Select(x => x.EmployeeId).ToList();

                CollectionAssert.Contains(ids, visible);
                CollectionAssert.DoesNotContain(ids, hidden);
                Assert.IsTrue(db.RowExists(hidden), "Guard: the hidden row really is in the table.");
            });
        }

        [TestMethod]
        public void A_left_join_keeps_the_rows_whose_partner_the_filter_hides()
        {
            using var db = new ActiveDepartmentsContext();
            db.TransactionWithRollback(() =>
            {
                // department 10 ('Operations') is inactive in the seed
                var inHiddenDepartment = InsertEmployee(db, "FilterJoinHidden", active: true, departmentId: 10);
                var inVisibleDepartment = InsertEmployee(db, "FilterJoinVisible", active: true, departmentId: 1);

                var employees = db.CreateQuery<TestEntities.Employee>();
                var departments = db.CreateQuery<TestEntities.Department>();
                var rows = employees
                    .LeftJoin(departments, (e, d) => new { e, d }, j => j.e.DepartmentId == j.d.DepartmentId)
                    .Select(j => new { j.e.EmployeeId, DepartmentName = j.d.DepartmentName })
                    .ToList();

                var hiddenRow = rows.Single(r => r.EmployeeId == inHiddenDepartment);
                Assert.IsNull(hiddenRow.DepartmentName, "The employee stays; only the hidden department's data is missing.");
                Assert.AreEqual("Engineering", rows.Single(r => r.EmployeeId == inVisibleDepartment).DepartmentName);
                Assert.AreEqual(employees.Count(), rows.Count, "A left join must not lose any left row.");
            });
        }

        // ---- changing -----------------------------------------------------------------------------------------

        [TestMethod]
        public void A_query_update_cannot_change_a_row_the_filter_hides()
        {
            using var db = new ActiveOnlyContext();
            db.TransactionWithRollback(() =>
            {
                var visible = InsertEmployee(db, "FilterUpdVisible", active: true);
                var hidden = InsertEmployee(db, "FilterUpdHidden", active: false);

                var affected = db.CreateQuery<TestEntities.Employee>().Update(
                    x => new TestEntities.Employee { FirstName = "Changed" },
                    x => x.EmployeeId == visible || x.EmployeeId == hidden);

                Assert.AreEqual(1, affected);
                Assert.AreEqual("Changed", db.RawFirstName(visible));
                Assert.AreEqual("FilterUpdHidden", db.RawFirstName(hidden));
            });
        }

        [TestMethod]
        public void A_query_delete_cannot_remove_a_row_the_filter_hides()
        {
            using var db = new ActiveOnlyContext();
            db.TransactionWithRollback(() =>
            {
                var visible = InsertEmployee(db, "FilterDelVisible", active: true);
                var hidden = InsertEmployee(db, "FilterDelHidden", active: false);

                var affected = db.CreateQuery<TestEntities.Employee>().Delete(x => x.EmployeeId == visible || x.EmployeeId == hidden);

                Assert.AreEqual(1, affected);
                Assert.IsFalse(db.RowExists(visible));
                Assert.IsTrue(db.RowExists(hidden));
            });
        }

        [TestMethod]
        public void The_fluent_update_and_delete_cannot_reach_a_hidden_row()
        {
            using var db = new ActiveOnlyContext();
            db.TransactionWithRollback(() =>
            {
                var hidden = InsertEmployee(db, "FilterFluentHidden", active: false);

                var updated = db.UpdateEntity<TestEntities.Employee>()
                                .Set(x => x.FirstName, () => "Changed")
                                .Key(x => x.EmployeeId, () => hidden)
                                .Execute();
                var deleted = db.DeleteEntity<TestEntities.Employee>()
                                .Key(x => x.EmployeeId, () => hidden)
                                .Execute();

                Assert.AreEqual(0, updated);
                Assert.AreEqual(0, deleted);
                Assert.AreEqual("FilterFluentHidden", db.RawFirstName(hidden));
            });
        }

        [TestMethod]
        public void SaveEntity_can_insert_a_row_the_filter_would_hide_and_gets_its_key_back()
        {
            using var db = new ActiveOnlyContext();
            db.TransactionWithRollback(() =>
            {
                var employee = new FilterEmployee
                {
                    FirstName = "FilterSaveNew", LastName = "Filter", Email = "filtersavenew@example.test",
                    Salary = 1m, IsActive = false, CreatedDate = DateTime.Now, RecordState = RecordState.Added
                };

                var affected = db.SaveEntity(employee);

                Assert.AreEqual(1, affected);
                Assert.IsTrue(employee.EmployeeId > 0, "The generated key must come back even though the row is now hidden.");
                Assert.IsTrue(db.RowExists(employee.EmployeeId));
            });
        }

        [TestMethod]
        public void SaveEntity_can_change_a_visible_row_into_one_the_filter_hides()
        {
            using var db = new ActiveOnlyContext();
            db.TransactionWithRollback(() =>
            {
                var id = InsertEmployee(db, "FilterSaveSoftDelete", active: true);
                var employee = db.CreateQuery<FilterEmployee>().Single(x => x.EmployeeId == id);

                employee.IsActive = false;   // a soft delete
                employee.RecordState = RecordState.Updated;
                var affected = db.SaveEntity(employee);

                Assert.AreEqual(1, affected);
                Assert.IsFalse(db.CreateQuery<FilterEmployee>().Any(x => x.EmployeeId == id), "It is hidden from queries now.");
                Assert.IsTrue(db.RowExists(id));
            });
        }

        [TestMethod]
        public void SaveEntity_cannot_update_or_delete_a_hidden_row()
        {
            using var db = new ActiveOnlyContext();
            db.TransactionWithRollback(() =>
            {
                var hidden = InsertEmployee(db, "FilterSaveHidden", active: false);
                var stale = new FilterEmployee
                {
                    EmployeeId = hidden, FirstName = "Changed", LastName = "Filter", Email = "x@example.test",
                    Salary = 1m, IsActive = false, CreatedDate = DateTime.Now, RecordState = RecordState.Updated
                };

                // the row looks removed to the save, which is what the ORM reports for a row that is not there
                Assert.ThrowsException<ConcurrencyViolationException>(() => db.SaveEntity(stale));
                stale.RecordState = RecordState.Deleted;
                // the row looks removed to the save, which is what the ORM reports for a row that is not there
                Assert.ThrowsException<ConcurrencyViolationException>(() => db.SaveEntity(stale));

                Assert.IsTrue(db.RowExists(hidden));
                Assert.AreEqual("FilterSaveHidden", db.RawFirstName(hidden));
            });
        }

        // ---- values the context supplies ----------------------------------------------------------------------

        [TestMethod]
        public void A_filter_that_reads_a_context_value_follows_the_value_across_cache_hits()
        {
            using var plain = new OrmDbContext();
            var allIds = plain.CreateQuery<TestEntities.Employee>().Select(x => x.EmployeeId).ToList();

            using var db = new MinimumIdContext();
            var minimums = new[] { 1, allIds.Max(), 3, allIds.Max() + 1, 1 };
            foreach (var minimum in minimums)
            {
                db.Context.Set("MinEmployeeId", minimum);
                var ids = db.CreateQuery<TestEntities.Employee>().Select(x => x.EmployeeId).ToList();
                Assert.AreEqual(allIds.Count(id => id >= minimum), ids.Count, $"minimum {minimum}");
            }
        }
    }
}
