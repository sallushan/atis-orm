using Atis.Orm;
using Atis.Orm.DataAccess;
using Atis.Orm.Metadata;
using Atis.Orm.SqlServer;
using Atis.Orm.Abstractions;
using Atis.Orm.Translation;
using Microsoft.Extensions.DependencyInjection;
using Atis.SqlExpressionEngine.Abstractions;

// The test namespace has its own DataContext; this is the ORM's.
using OrmDataContext = Atis.Orm.DataContext;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     Global filters through a real <see cref="OrmDataContext"/> and the real service registrations: registered in
    ///     <c>OnModelCreating</c>, applied by the preprocessing step the context builds for itself. No database is used;
    ///     the SQL text is read from the translator.
    /// </summary>
    [TestClass]
    public class QueryFilterWiringTests
    {
        private const string ConnectionString =
            "Server=.;Database=FilterWiringDb;Integrated Security=true;Encrypt=True;TrustServerCertificate=True";

        private sealed class FilteredConfig : DataContextConfiguration { }
        private sealed class FrozenConfig : DataContextConfiguration { }
        private sealed class QuietConfig : DataContextConfiguration { }

        private sealed class FilteredContext : OrmDataContext
        {
            public FilteredContext() : base(new FilteredConfig()) { }
            protected override void OnConfiguring(DataContextConfiguration config) => config.UseSqlServer(ConnectionString);
            protected override void OnModelCreating(ModelBuilder mb)
            {
                mb.QueryFilter<TestEntities.Employee>(e => e.EmployeeId > SqlContext.Get<int>("MinEmployee"));
            }
            public string Sql(IQueryable query) => QueryFilterWiringTests.TranslateToSql(this.ServiceProvider.GetRequiredService<IQueryTranslator>(), query);
            public IQueryable<T> Query<T>() where T : class => this.CreateQuery<T>();
        }

        private sealed class FrozenContext : OrmDataContext
        {
            public FrozenContext() : base(new FrozenConfig()) { }
            protected override void OnConfiguring(DataContextConfiguration config) => config.UseSqlServer(ConnectionString);
            protected override void OnModelCreating(ModelBuilder mb)
            {
                var tenant = 5;
                mb.QueryFilter<TestEntities.Employee>(e => e.EmployeeId == tenant);
            }
            public IOrmModelTouch Touch() => new IOrmModelTouch(this.Model.HasFilters);
        }

        private sealed class QuietContext : OrmDataContext
        {
            public QuietContext() : base(new QuietConfig()) { }
            protected override void OnConfiguring(DataContextConfiguration config) => config.UseSqlServer(ConnectionString);
            public string Sql(IQueryable query) => QueryFilterWiringTests.TranslateToSql(this.ServiceProvider.GetRequiredService<IQueryTranslator>(), query);
            public IQueryable<T> Query<T>() where T : class => this.CreateQuery<T>();
        }

        private readonly record struct IOrmModelTouch(bool HasFilters);

        private static string TranslateToSql(IQueryTranslator translator, IQueryable query)
        {
            var result = translator.Translate(query.Expression);
            return string.Concat(result.SqlTranslation.Fragments.OfType<TextCommandFragment>().Select(x => x.Text));
        }

        [TestMethod]
        public void A_registered_filter_is_added_to_a_query_run_through_the_real_pipeline()
        {
            using var db = new FilteredContext();
            var sql = db.Sql(db.Query<TestEntities.Employee>().Where(x => x.FirstName != "a"));
            Console.WriteLine(sql);

            // the filter's condition and the query's own condition are both there
            StringAssert.Contains(sql, "WHERE (t1.[EmployeeId] > ) AND ((t1.[FirstName] <> ) OR (t1.[FirstName] IS NULL))");
            
        }

        [TestMethod]
        public void A_context_without_filters_writes_the_query_as_before()
        {
            using var db = new QuietContext();
            var sql = db.Sql(db.Query<TestEntities.Employee>().Where(x => x.FirstName != "a"));
            Console.WriteLine(sql);

            StringAssert.Contains(sql, "WHERE ((t1.[FirstName] <> ) OR (t1.[FirstName] IS NULL))");
            Assert.IsFalse(sql.Contains("[EmployeeId] >"), sql);
        }

        [TestMethod]
        public void A_filter_that_would_freeze_a_value_stops_the_context_when_the_model_is_built()
        {
            using var db = new FrozenContext();
            var ex = Assert.Throws<InvalidOperationException>(() => db.Touch());
            StringAssert.Contains(ex.ToString(), "captured variable");
        }
    }
}
