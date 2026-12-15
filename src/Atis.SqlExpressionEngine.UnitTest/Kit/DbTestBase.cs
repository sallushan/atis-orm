using System.Data.Common;
using Atis.Orm;

namespace Atis.SqlExpressionEngine.UnitTest
{
    /// <summary>
    ///     <para>
    ///         The one base class for tests that need a real database. Inherit it and use <see cref="Db"/>:
    ///     </para>
    ///     <code>
    ///     [TestClass]
    ///     public class MyTests : DbTestBase
    ///     {
    ///         [TestMethod]
    ///         public void It_works() => Assert.AreEqual(25, Db.CreateQuery&lt;Employee&gt;().Count());
    ///     }
    ///     </code>
    ///     <para>
    ///         Each test runs inside a transaction that is rolled back afterwards, so a test can write freely and
    ///         never changes the shared seed data. Which provider and server it uses is decided by the environment
    ///         (see <see cref="TestProvider"/>), never by the test.
    ///     </para>
    ///     <para>
    ///         Not for tests whose subject is committing: those own their transaction and should not inherit this.
    ///     </para>
    /// </summary>
    public abstract class DbTestBase
    {
        private DbConnection connection;
        private DbTransaction transaction;

        /// <summary>The context for this test, already inside the transaction.</summary>
        protected DataContext Db { get; private set; }

        [TestInitialize]
        public void OpenDatabaseAndBeginTransaction()
        {
            var provider = TestProvider.Current;
            provider.EnsureDatabase();
            this.connection = provider.OpenConnection();
            this.transaction = this.connection.BeginTransaction();
            this.Db = provider.CreateContext(this.connection);
            this.Db.UseTransaction(this.transaction);
        }

        [TestCleanup]
        public void RollBackAndClose()
        {
            this.Db?.Dispose();
            this.transaction?.Rollback();
            this.transaction?.Dispose();
            this.connection?.Dispose();
        }
    }
}
