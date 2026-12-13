using Atis.Orm;
using Microsoft.Data.SqlClient;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     <c>Single</c> / <c>SingleOrDefault</c> on a real SQL Server. The SQL text is in
    ///     <see cref="SingleTranslationTests"/>; what only a run can show is the row-count rule: zero rows
    ///     throws for <c>Single</c> and gives <c>default</c> for <c>SingleOrDefault</c>, and two rows throw for
    ///     both. Each test rolls back what it inserted.
    /// </summary>
    [TestClass]
    public class SingleExecutionTests
    {
        private const string ServerConnectionString =
            "Server=.;Integrated Security=true;Encrypt=True;TrustServerCertificate=True";

        private const string Marker = "SingleExec";

        [TestInitialize]
        public void EnsureDatabase() => new TestDatabaseSetup(ServerConnectionString).Setup();

        private static int Seed(OrmDbContext db, string firstName, string lastName = Marker)
        {
            var rows = db.InsertEntity<TestEntities.Employee>()
                         .Value(x => x.FirstName, () => firstName)
                         .Value(x => x.LastName, () => lastName)
                         .Value(x => x.Email, () => firstName + "@" + lastName + ".test")
                         .Value(x => x.Salary, () => 1m)
                         .Output(x => x.EmployeeId)
                         .ExecuteDictionary();
            return (int)rows[0]["EmployeeId"];
        }

        private static void SeedSkill(OrmDbContext db, int employeeId, string skillName)
        {
            db.InsertEntity<TestEntities.EmployeeSkill>()
              .Value(x => x.EmployeeId, () => employeeId)
              .Value(x => x.SkillName, () => skillName)
              .Value(x => x.ProficiencyLevel, () => 3)
              .Execute();
        }

        private static IQueryable<TestEntities.Employee> Marked(OrmDbContext db) =>
            db.CreateQuery<TestEntities.Employee>().Where(x => x.LastName == Marker);

        // ---------- top level, synchronous ----------

        [TestMethod]
        public void Single_returns_the_only_row()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                Seed(db, "Ann");
                var ann = Marked(db).Single();
                Assert.AreEqual("Ann", ann.FirstName);
                Assert.AreEqual(ann.EmployeeId, Marked(db).Select(x => x.EmployeeId).Single());
            });
        }

        [TestMethod]
        public void Single_throws_when_there_are_no_rows()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                var ex = Assert.ThrowsException<InvalidOperationException>(() => Marked(db).Single());
                StringAssert.Contains(ex.Message, "no elements");
            });
        }

        [TestMethod]
        public void Single_throws_when_there_are_two_rows()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                Seed(db, "Ann");
                Seed(db, "Bob");
                var ex = Assert.ThrowsException<InvalidOperationException>(() => Marked(db).Single());
                StringAssert.Contains(ex.Message, "more than one");
            });
        }

        [TestMethod]
        public void SingleOrDefault_gives_the_row_default_or_throws()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                Assert.IsNull(Marked(db).SingleOrDefault());
                Assert.AreEqual(0, Marked(db).Select(x => x.EmployeeId).SingleOrDefault(), "default of a value type is 0");

                Seed(db, "Ann");
                Assert.AreEqual("Ann", Marked(db).SingleOrDefault().FirstName);

                Seed(db, "Bob");
                var ex = Assert.ThrowsException<InvalidOperationException>(() => Marked(db).SingleOrDefault());
                StringAssert.Contains(ex.Message, "more than one");
            });
        }

        [TestMethod]
        public void Single_with_a_predicate_uses_it_to_find_the_row()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                Seed(db, "Ann");
                Seed(db, "Bob");
                Assert.AreEqual("Bob", Marked(db).Single(x => x.FirstName == "Bob").FirstName);
                Assert.IsNull(Marked(db).SingleOrDefault(x => x.FirstName == "Nobody"));
            });
        }

        /// <summary>
        ///     The second run reuses the compiled query with a different captured value; it has to see the new
        ///     value and apply the row rule again, not remember the first run's answer.
        /// </summary>
        [TestMethod]
        public void A_captured_predicate_value_is_rebound_on_a_cache_hit()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                Seed(db, "Ann");
                Seed(db, "Bob");

                string Run(string name) => Marked(db).Single(x => x.FirstName == name).FirstName;

                Assert.AreEqual("Ann", Run("Ann"));
                Assert.AreEqual("Bob", Run("Bob"));
                Assert.ThrowsException<InvalidOperationException>(() => Run("Nobody"));
            });
        }

        [TestMethod]
        public void First_and_Single_over_the_same_query_do_not_share_a_cached_query()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                Seed(db, "Ann");
                Seed(db, "Bob");

                Assert.IsNotNull(Marked(db).First());
                Assert.ThrowsException<InvalidOperationException>(() => Marked(db).Single());
                Assert.IsNotNull(Marked(db).First(), "First still works after a Single ran");
                Assert.IsNotNull(Marked(db).FirstOrDefault());
                Assert.ThrowsException<InvalidOperationException>(() => Marked(db).SingleOrDefault());
            });
        }

        // ---------- top level, asynchronous ----------

        [TestMethod]
        public async Task SingleAsync_and_SingleOrDefaultAsync_follow_the_same_rules()
        {
            var db = new OrmDbContext();
            await db.TransactionWithRollbackAsync(async () =>
            {
                Assert.IsNull(await Marked(db).SingleOrDefaultAsync());
                await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => Marked(db).SingleAsync());

                Seed(db, "Ann");
                Assert.AreEqual("Ann", (await Marked(db).SingleAsync()).FirstName);
                Assert.AreEqual("Ann", (await Marked(db).SingleOrDefaultAsync()).FirstName);

                Seed(db, "Bob");
                await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => Marked(db).SingleAsync());
                await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => Marked(db).SingleOrDefaultAsync());
            });
        }

        // ---------- First, and string columns ----------

        /// <summary>
        ///     A string column is one value, not a sequence of characters: reading it used to ask the data
        ///     reader for a <c>char</c> and fail.
        /// </summary>
        [TestMethod]
        public void A_string_column_can_be_read_with_First_Single_and_their_OrDefault_forms()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                Seed(db, "Ann");
                var names = Marked(db).Select(x => x.FirstName);
                Assert.AreEqual("Ann", names.First());
                Assert.AreEqual("Ann", names.FirstOrDefault());
                Assert.AreEqual("Ann", names.Single());
                Assert.AreEqual("Ann", names.SingleOrDefault());
                Assert.IsNull(Marked(db).Where(x => x.FirstName == "Nobody").Select(x => x.FirstName).FirstOrDefault());
            });
        }

        [TestMethod]
        public async Task A_string_column_can_be_read_asynchronously()
        {
            var db = new OrmDbContext();
            await db.TransactionWithRollbackAsync(async () =>
            {
                Seed(db, "Ann");
                var names = Marked(db).Select(x => x.FirstName);
                Assert.AreEqual("Ann", await names.FirstAsync());
                Assert.AreEqual("Ann", await names.FirstOrDefaultAsync());
                Assert.AreEqual("Ann", await names.SingleAsync());
            });
        }

        [TestMethod]
        public void First_returns_the_first_row_and_throws_when_there_is_none()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                var ex = Assert.ThrowsException<InvalidOperationException>(() => Marked(db).First());
                StringAssert.Contains(ex.Message, "no elements");
                Assert.IsNull(Marked(db).FirstOrDefault(), "FirstOrDefault still gives default");

                Seed(db, "Ann");
                Seed(db, "Bob");
                Assert.AreEqual("Ann", Marked(db).OrderBy(x => x.FirstName).First().FirstName);
                Assert.AreEqual("Bob", Marked(db).First(x => x.FirstName == "Bob").FirstName);
            });
        }

        [TestMethod]
        public async Task FirstAsync_returns_the_first_row_and_throws_when_there_is_none()
        {
            var db = new OrmDbContext();
            await db.TransactionWithRollbackAsync(async () =>
            {
                await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => Marked(db).FirstAsync());

                Seed(db, "Ann");
                Seed(db, "Bob");
                Assert.AreEqual("Ann", (await Marked(db).OrderBy(x => x.FirstName).FirstAsync()).FirstName);
            });
        }

        // ---------- inside a sub query ----------

        private static IQueryable<TestEntities.Employee> Employees(OrmDbContext db) => db.CreateQuery<TestEntities.Employee>();

        private static string[] SkillOf(OrmDbContext db, bool orDefault)
        {
            var skills = db.CreateQuery<TestEntities.EmployeeSkill>();
            var rows = orDefault
                ? Marked(db).OrderBy(e => e.FirstName)
                      .Select(e => new { e.FirstName, Skill = skills.Where(s => s.EmployeeId == e.EmployeeId).Select(s => s.SkillName).SingleOrDefault() })
                      .ToList()
                : Marked(db).OrderBy(e => e.FirstName)
                      .Select(e => new { e.FirstName, Skill = skills.Where(s => s.EmployeeId == e.EmployeeId).Select(s => s.SkillName).Single() })
                      .ToList();
            return rows.Select(r => r.FirstName + ":" + (r.Skill ?? "null")).ToArray();
        }

        /// <summary>
        ///     One matching row gives its value; none gives NULL for both forms (the server cannot throw on
        ///     none, which differs from LINQ's <c>Single</c>).
        /// </summary>
        [TestMethod]
        public void Single_in_a_scalar_sub_query_gives_the_value_or_null()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                var ann = Seed(db, "Ann");
                Seed(db, "Bob");   // no skill
                SeedSkill(db, ann, "Sql");

                CollectionAssert.AreEqual(new[] { "Ann:Sql", "Bob:null" }, SkillOf(db, orDefault: false));
                CollectionAssert.AreEqual(new[] { "Ann:Sql", "Bob:null" }, SkillOf(db, orDefault: true));
            });
        }

        /// <summary>
        ///     Two matching rows must surface the server's own error. A <c>TOP 2</c> in the sub query would
        ///     have hidden it behind an arbitrary first row.
        /// </summary>
        [TestMethod]
        public void Single_in_a_scalar_sub_query_with_two_matches_surfaces_the_server_error()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                var ann = Seed(db, "Ann");
                SeedSkill(db, ann, "Sql");
                SeedSkill(db, ann, "Csharp");

                var ex = Assert.ThrowsException<SqlException>(() => SkillOf(db, orDefault: false));
                StringAssert.Contains(ex.Message, "more than 1 value");
            });
        }
    }
}
