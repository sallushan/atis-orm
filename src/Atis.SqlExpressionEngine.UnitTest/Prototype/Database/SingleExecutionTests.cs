namespace Atis.SqlExpressionEngine.UnitTest.Prototype
{
    using Employee = Atis.SqlExpressionEngine.UnitTest.TestEntities.Employee;

    /// <summary>
    ///     Layer 3 prototype: the same behaviours as the old <c>SingleExecutionTests</c>, with no connection
    ///     string, no setup call and no <c>TransactionWithRollback</c> wrapper. The base class does all three.
    /// </summary>
    [TestClass]
    public class SingleExecutionTests : DbTestBase
    {
        private const string Marker = "SingleExecProto";

        private int Seed(string firstName)
        {
            var rows = Db.InsertEntity<Employee>()
                         .Value(x => x.FirstName, () => firstName)
                         .Value(x => x.LastName, () => Marker)
                         .Value(x => x.Email, () => firstName + "@" + Marker + ".test")
                         .Value(x => x.Salary, () => 1m)
                         .Output(x => x.EmployeeId)
                         .ExecuteDictionary();
            return (int)rows[0]["EmployeeId"];
        }

        private IQueryable<Employee> Marked() => Db.CreateQuery<Employee>().Where(x => x.LastName == Marker);

        [TestMethod]
        public void Single_returns_the_only_row()
        {
            Seed("Ann");
            Assert.AreEqual("Ann", Marked().Single().FirstName);
        }

        [TestMethod]
        public void Single_throws_when_there_are_no_rows()
        {
            var ex = Assert.Throws<InvalidOperationException>(() => Marked().Single());
            StringAssert.Contains(ex.Message, "no elements");
        }

        [TestMethod]
        public void Single_throws_when_there_are_two_rows()
        {
            Seed("Ann");
            Seed("Bob");
            var ex = Assert.Throws<InvalidOperationException>(() => Marked().Single());
            StringAssert.Contains(ex.Message, "more than one");
        }

        [TestMethod]
        public void SingleOrDefault_gives_the_row_default_or_throws()
        {
            Assert.IsNull(Marked().SingleOrDefault());
            Seed("Ann");
            Assert.AreEqual("Ann", Marked().SingleOrDefault().FirstName);
            Seed("Bob");
            Assert.Throws<InvalidOperationException>(() => Marked().SingleOrDefault());
        }

        /// <summary>
        ///     Runs after every test in the class, on a fresh connection that sees only committed data: if any test
        ///     had committed a row (or the base class failed to roll back), it would be counted here.
        /// </summary>
        [ClassCleanup]
        public static void Nothing_was_committed()
        {
            using var connection = TestProvider.Current.OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = $"select count(*) from Employee where LastName = '{Marker}'";
            Assert.AreEqual(0, Convert.ToInt32(command.ExecuteScalar()), "A test left a row behind: the rollback did not happen.");
        }
    }
}
