using Atis.Orm;
using Atis.SqlExpressionEngine;
using System;
using System.Linq;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     <para>
    ///         A string plus a number, <c>name + number</c>. C# makes the number a string first; SQL <c>+</c> does the
    ///         opposite and tries to make the string a number, so <c>'ann' + 1</c> fails with "Conversion failed".
    ///         The engine now casts the number to a string. These run on SQL Server because only the server can
    ///         say whether the SQL works.
    ///     </para>
    /// </summary>
    [TestClass]
    public class StringConcatenationExecutionTests
    {
        private const string ServerConnectionString =
            "Server=.;Integrated Security=true;Encrypt=True;TrustServerCertificate=True";

        private const string Marker = "StringConcat";

        [TestInitialize]
        public void EnsureDatabase() => new TestDatabaseSetup(ServerConnectionString).Setup();

        [TestMethod]
        public void An_insert_value_that_adds_a_number_to_a_string_is_saved_as_text()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                var firstName = "Ann";
                var number = 7;
                // Before the fix this failed: Conversion failed when converting the nvarchar value 'ann' to data type int.
                db.InsertEntity<TestEntities.Employee>()
                  .Value(x => x.FirstName, () => firstName)
                  .Value(x => x.LastName, () => Marker)
                  .Value(x => x.Email, () => firstName.ToLower() + number + "@stringconcat.test")
                  .Value(x => x.Salary, () => 1m)
                  .Execute();

                var email = db.CreateQuery<TestEntities.Employee>()
                              .Where(e => e.LastName == Marker)
                              .Select(e => e.Email)
                              .ToList()
                              .Single();

                Assert.AreEqual("ann7@stringconcat.test", email);
            });
        }

        [TestMethod]
        public void A_query_can_add_a_number_to_a_string_column()
        {
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                db.InsertEntity<TestEntities.Employee>()
                  .Value(x => x.FirstName, () => "Bob")
                  .Value(x => x.LastName, () => Marker)
                  .Value(x => x.Email, () => "bob@stringconcat.test")
                  .Value(x => x.Salary, () => 1m)
                  .Execute();

                var number = 42;
                var rows = db.CreateQuery<TestEntities.Employee>()
                             .Where(e => e.LastName == Marker && e.FirstName + number == "Bob42")
                             .Select(e => new { Label = e.FirstName + "-" + number })
                             .ToList();

                Assert.AreEqual("Bob-42", rows.Single().Label);
            });
        }

        [TestMethod]
        public void A_NULL_operand_counts_as_an_empty_string_like_in_CSharp()
        {
            // C# string '+' treats null as "": "Dee" + "-" + null + "-" + (int?)null is "Dee--".
            // SQL '+' gives NULL as soon as one operand is NULL, so it now writes CONCAT, which skips NULLs.
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                db.InsertEntity<TestEntities.Employee>()
                  .Value(x => x.FirstName, () => "Dee")
                  .Value(x => x.LastName, () => Marker)
                  .Value(x => x.Email, () => "dee@stringconcat.test")
                  .Value(x => x.Salary, () => 1m)
                  .Execute();

                string middle = null;
                var labels = db.CreateQuery<TestEntities.Employee>()
                               .Where(e => e.LastName == Marker)
                               .Select(e => e.FirstName + "-" + middle + "-" + e.ManagerId)
                               .ToList();

                Assert.AreEqual("Dee--", labels.Single());
            });
        }

        [TestMethod]
        public void ToString_of_a_number_column_runs_on_SQL_Server()
        {
            // ToString() casts to the engine's neutral string type; SQL Server used to get its neutral name
            // ("CAST(... AS NonUnicodeString(MAX))") and reject it.
            var db = new OrmDbContext();
            db.TransactionWithRollback(() =>
            {
                db.InsertEntity<TestEntities.Employee>()
                  .Value(x => x.FirstName, () => "Cid")
                  .Value(x => x.LastName, () => Marker)
                  .Value(x => x.Email, () => "cid@stringconcat.test")
                  .Value(x => x.Salary, () => 1m)
                  .Execute();

                var row = db.CreateQuery<TestEntities.Employee>()
                            .Where(e => e.LastName == Marker)
                            .Select(e => new { e.EmployeeId, Text = e.EmployeeId.ToString() })
                            .ToList()
                            .Single();

                Assert.AreEqual(row.EmployeeId.ToString(), row.Text);
            });
        }
    }
}
