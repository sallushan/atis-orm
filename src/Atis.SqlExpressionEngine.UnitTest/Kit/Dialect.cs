using Atis.Orm;
using Atis.Orm.Abstractions;
using Atis.Orm.DataAccess;
using Atis.Orm.Translation;
using System.Reflection;
using Atis.Orm.SqlServer;
using Atzonix.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;

namespace Atis.SqlExpressionEngine.UnitTest
{
    /// <summary>
    ///     The SQL dialects a translation test runs against. <see cref="Base"/> is the ORM's own translator with
    ///     no provider; every provider adds one entry here when it ships.
    /// </summary>
    public enum Dialect
    {
        Base,
        SqlServer,
    }

    /// <summary>Builds a context that can translate queries to SQL text for a dialect, with no database behind it.</summary>
    internal static class DialectContexts
    {
        public static DataContext Create(Dialect dialect)
        {
            var config = new DataContextConfiguration();
            switch (dialect)
            {
                case Dialect.Base:
                    config.AddOrUpdateExtension(new BaseDialectExtension());
                    break;
                case Dialect.SqlServer:
                    // The connection string is never opened: translation only reads the SQL text.
                    config.UseSqlServer("Server=.;Database=PrototypeNeverOpened;Integrated Security=true;TrustServerCertificate=True");
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(dialect));
            }
            return new PrototypeContext(config);
        }

        private sealed class PrototypeContext : DataContext, ITranslatingContext
        {
            public PrototypeContext(DataContextConfiguration config) : base(config) { }

            /// <summary>Translates any query expression, including a terminal call such as <c>Single()</c> that is not itself a query.</summary>
            /// <summary>The main query followed by each child collection query, each as its own SQL text.</summary>
            public IReadOnlyList<string> TranslateAll(System.Linq.Expressions.Expression expression)
            {
                var translator = this.ServiceProvider.GetRequiredService<IQueryTranslator>();
                var renderer = this.ServiceProvider.GetRequiredService<ICommandRenderer>();
                var result = translator.Translate(expression);
                var sql = new List<string> { renderer.Render(result.SqlTranslation.Fragments, p => p.InitialValue).Sql };
                foreach (var child in result.Children)
                    sql.Add(renderer.Render(child.Translation.Fragments, p => p.InitialValue).Sql);
                return sql;
            }

            public string TranslateExpression(System.Linq.Expressions.Expression expression)
            {
                var translator = this.ServiceProvider.GetRequiredService<IQueryTranslator>();
                var renderer = this.ServiceProvider.GetRequiredService<ICommandRenderer>();
                var result = translator.Translate(expression);
                return renderer.Render(result.SqlTranslation.Fragments, p => p.InitialValue).Sql;
            }
        }
    }

    /// <summary>
    ///     What the base translator needs from a provider and does not supply itself: parameter naming and a way to
    ///     build parameters. Nothing here touches a database.
    /// </summary>
    internal sealed class BaseDialectExtension : IServiceContextExtension
    {
        public void AddServices(IServiceCollection services)
        {
            var builder = new OrmServiceBuilder(services);
            builder.TryAdd<IDbParameterNameGenerator, SqlDbParameterNameGenerator>();
            builder.TryAdd<IDbParameterFactory>(sp => new SqlDbParameterFactory(sp.GetRequiredService<IDbParameterNameGenerator>()));
            // Translation never reaches the database. If a test does, it fails loudly instead of hanging on a connection.
            builder.TryAdd<IDbCommunication>(sp => NoDatabase.Create());
            builder.AddCoreServices();
        }
    }
}

namespace Atis.SqlExpressionEngine.UnitTest
{
    /// <summary>An <see cref="IDbCommunication"/> that throws on every call: the base dialect has no database.</summary>
    internal class NoDatabase : DispatchProxy
    {
        public static IDbCommunication Create() => DispatchProxy.Create<IDbCommunication, NoDatabase>();

        protected override object Invoke(MethodInfo targetMethod, object[] args)
        {
            if (targetMethod.Name == nameof(IDisposable.Dispose))
                return null;
            throw new NotSupportedException(
                $"'{targetMethod.Name}' needs a database. A translation test has none; move this test to the database tests.");
        }
    }
}

namespace Atis.SqlExpressionEngine.UnitTest
{
    internal interface ITranslatingContext
    {
        string TranslateExpression(System.Linq.Expressions.Expression expression);
        IReadOnlyList<string> TranslateAll(System.Linq.Expressions.Expression expression);
    }
}
