using Atis.Orm;
using Atis.SqlExpressionEngine;
using System;
using System.Linq;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     <para>
    ///         A group used as a query inside the projection, e.g. <c>g.Where(x =&gt; ...).Count()</c>. The engine turns
    ///         the group into a sub query over the source rows, linked to the outer row by the group key. The clauses
    ///         written on the groups (a <c>Where</c> after <c>GroupBy</c> = HAVING, <c>OrderBy</c>, <c>Take</c>,
    ///         <c>Skip</c>) choose groups, not rows, so they must not be copied into that sub query. They used to be:
    ///         HAVING and ORDER BY made SQL Server refuse the query, and TOP / OFFSET silently cut the rows being counted.
    ///     </para>
    /// </summary>
    [TestClass]
    public class GroupAsQueryExecutionTests
    {
        private const string ServerConnectionString =
            "Server=.;Integrated Security=true;Encrypt=True;TrustServerCertificate=True";

        private const string Marker = "GroupAsQuery";

        [TestInitialize]
        public void EnsureDatabase() => new TestDatabaseSetup(ServerConnectionString).Setup();

        private static void Seed(OrmDbContext db, string firstName, decimal salary, int number)
        {
            var email = firstName.ToLower() + number + "@groupasquery.test";
            db.InsertEntity<TestEntities.Employee>()
              .Value(x => x.FirstName, () => firstName)
              .Value(x => x.LastName, () => Marker)
              .Value(x => x.Email, () => email)
              .Value(x => x.Salary, () => salary)
              .Execute();
        }

        // Ann: 100, 200, 300 / Bob: 50 / Cy: 10, 20. "Paid" = salary of 50 or more: Ann 3, Bob 1, Cy 0.
        private static void SeedAll(OrmDbContext db)
        {
            Seed(db, "Ann", 100m, 1);
            Seed(db, "Ann", 200m, 2);
            Seed(db, "Ann", 300m, 3);
            Seed(db, "Bob", 50m, 4);
            Seed(db, "Cy", 10m, 5);
            Seed(db, "Cy", 20m, 6);
        }

        private static IQueryable<IGrouping<string, TestEntities.Employee>> Groups(OrmDbContext db)
            => db.CreateQuery<TestEntities.Employee>()
                 .Where(e => e.LastName == Marker)
                 .GroupBy(e => e.FirstName);

        private static string[] PaidPerGroup(IQueryable<IGrouping<string, TestEntities.Employee>> groups, bool keepOrder = false)
        {
            var rows = groups.Select(g => new { Name = g.Key, Paid = g.Where(x => x.Salary >= 50m).Count() })
                             .ToList()
                             .Select(x => $"{x.Name}:{x.Paid}");
            return keepOrder ? rows.ToArray() : rows.OrderBy(x => x, StringComparer.Ordinal).ToArray();
        }

        [TestMethod]
        public void A_filtered_count_of_the_group_counts_the_group_rows()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                SeedAll(db);

                CollectionAssert.AreEqual(new[] { "Ann:3", "Bob:1", "Cy:0" }, PaidPerGroup(Groups(db)));
            });
        }

        [TestMethod]
        public void The_group_of_rows_with_a_null_key_counts_its_rows()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                SeedAll(db);
                // no seeded row has a department: they all form the one group whose key is null. In SQL
                // NULL = NULL is not true, so a plain key link used to count none of them.
                var rows = db.CreateQuery<TestEntities.Employee>()
                             .Where(e => e.LastName == Marker)
                             .GroupBy(e => e.DepartmentId)
                             .Select(g => new { g.Key, Paid = g.Where(x => x.Salary >= 50m).Count(), All = g.Count() })
                             .ToList();

                var group = rows.Single();
                Assert.IsNull(group.Key);
                Assert.AreEqual(6, group.All);
                Assert.AreEqual(4, group.Paid);
            });
        }

        [TestMethod]
        public void A_nullable_key_link_is_written_as_equal_or_both_null_on_sql_server()
        {
            var db = new OrmDbContext();

            var sql = db.TranslateToSql(db.CreateQuery<TestEntities.Employee>()
                                          .GroupBy(e => e.DepartmentId)
                                          .Select(g => new { g.Key, Paid = g.Where(x => x.Salary >= 50m).Count() }));

            StringAssert.Matches(sql, new System.Text.RegularExpressions.Regex(
                @"\(\(\w+\.\[DepartmentId\] = \w+\.\[DepartmentId\]\) OR \(\(\w+\.\[DepartmentId\] IS NULL\) AND \(\w+\.\[DepartmentId\] IS NULL\)\)\)"));
        }

        [TestMethod]
        public void A_key_that_cannot_be_null_keeps_the_plain_equal()
        {
            var db = new OrmDbContext();

            var sql = db.TranslateToSql(db.CreateQuery<TestEntities.Employee>()
                                          .GroupBy(e => e.EmployeeId)
                                          .Select(g => new { g.Key, Paid = g.Where(x => x.Salary >= 50m).Count() }));

            StringAssert.Matches(sql, new System.Text.RegularExpressions.Regex(@"\(\w+\.\[EmployeeId\] = \w+\.\[EmployeeId\]\)"));
            Assert.IsFalse(sql.Contains("IS NULL"), sql);
        }

        [TestMethod]
        public void A_composite_key_with_a_null_member_counts_its_rows()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                SeedAll(db);

                var rows = db.CreateQuery<TestEntities.Employee>()
                             .Where(e => e.LastName == Marker)
                             .GroupBy(e => new { e.DepartmentId, e.FirstName })
                             .Select(g => new { g.Key.FirstName, Paid = g.Where(x => x.Salary >= 50m).Count() })
                             .ToList()
                             .Select(x => $"{x.FirstName}:{x.Paid}")
                             .OrderBy(x => x, StringComparer.Ordinal)
                             .ToArray();

                CollectionAssert.AreEqual(new[] { "Ann:3", "Bob:1", "Cy:0" }, rows);
            });
        }

        [TestMethod]
        public void A_having_on_the_groups_does_not_reach_the_group_rows()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                SeedAll(db);

                CollectionAssert.AreEqual(new[] { "Ann:3", "Cy:0" }, PaidPerGroup(Groups(db).Where(g => g.Count() > 1)));
            });
        }

        [TestMethod]
        public void An_order_on_the_groups_does_not_reach_the_group_rows()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                SeedAll(db);

                CollectionAssert.AreEqual(new[] { "Ann:3", "Bob:1", "Cy:0" }, PaidPerGroup(Groups(db).OrderBy(g => g.Key), keepOrder: true));
            });
        }

        [TestMethod]
        public void Take_on_the_groups_does_not_cut_the_group_rows()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                SeedAll(db);

                // the first 2 groups; Ann still has all 3 of her rows counted
                CollectionAssert.AreEqual(new[] { "Ann:3", "Bob:1" }, PaidPerGroup(Groups(db).OrderBy(g => g.Key).Take(2), keepOrder: true));
            });
        }

        [TestMethod]
        public void Skip_and_take_on_the_groups_do_not_cut_the_group_rows()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                SeedAll(db);

                // the second group only; its own row is counted, not "the second row of the table"
                CollectionAssert.AreEqual(new[] { "Bob:1" }, PaidPerGroup(Groups(db).OrderBy(g => g.Key).Skip(1).Take(1), keepOrder: true));
            });
        }
    }
}
