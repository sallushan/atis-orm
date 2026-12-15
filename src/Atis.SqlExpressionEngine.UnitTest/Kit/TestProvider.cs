using System.Data.Common;
using Atis.Orm;
using Atis.Orm.DataAccess;
using Atis.Orm.SqlServer;
using Microsoft.Data.SqlClient;

namespace Atis.SqlExpressionEngine.UnitTest
{
    /// <summary>
    ///     <para>
    ///         Which real database the database tests run on. Chosen by the environment, not by the test, so the
    ///         same tests run on every provider and CI just runs the assembly once per provider:
    ///     </para>
    ///     <list type="bullet">
    ///         <item><c>ATIS_TEST_PROVIDER</c>: <c>SqlServer</c> (the default). <c>PostgreSql</c> is reserved.</item>
    ///         <item><c>ATIS_TEST_CONNECTION</c>: the server connection string, without a database. Defaults to the
    ///         local SQL Server with Windows login that the suite has always used.</item>
    ///     </list>
    /// </summary>
    internal abstract class TestProvider
    {
        public static TestProvider Current { get; } = Create(Environment.GetEnvironmentVariable("ATIS_TEST_PROVIDER"));

        private static TestProvider Create(string name) => (name ?? "SqlServer").Trim().ToLowerInvariant() switch
        {
            "sqlserver" => new SqlServerTestProvider(),
            "postgresql" => throw new NotSupportedException("The PostgreSql test provider is not written yet. Add a TestProvider for it."),
            _ => throw new NotSupportedException($"Unknown ATIS_TEST_PROVIDER '{name}'. Use SqlServer."),
        };

        /// <summary>Creates the database, tables and seed rows if they are not there yet. Runs once per process.</summary>
        public abstract void EnsureDatabase();

        /// <summary>Opens a connection to the test database.</summary>
        public abstract DbConnection OpenConnection();

        /// <summary>A context that runs on <paramref name="connection"/>.</summary>
        public abstract DataContext CreateContext(DbConnection connection);
    }

    internal sealed class SqlServerTestProvider : TestProvider
    {
        private static readonly object Gate = new object();
        private static bool ensured;

        private static string ServerConnectionString =>
            Environment.GetEnvironmentVariable("ATIS_TEST_CONNECTION")
            ?? "Server=.;Integrated Security=true;Encrypt=True;TrustServerCertificate=True";

        public override void EnsureDatabase()
        {
            lock (Gate)
            {
                if (ensured)
                    return;
                new TestDatabaseSetup(ServerConnectionString).Setup();
                ensured = true;
            }
        }

        public override DbConnection OpenConnection()
        {
            var connection = new SqlConnection(new TestDatabaseSetup(ServerConnectionString).ConnectionString);
            connection.Open();
            return connection;
        }

        public override DataContext CreateContext(DbConnection connection)
        {
            var config = new DataContextConfiguration();
            config.UseSqlServer(connection);
            return new PrototypeDbContext(config);
        }

        private sealed class PrototypeDbContext : DataContext
        {
            public PrototypeDbContext(DataContextConfiguration config) : base(config) { }
        }
    }
}
