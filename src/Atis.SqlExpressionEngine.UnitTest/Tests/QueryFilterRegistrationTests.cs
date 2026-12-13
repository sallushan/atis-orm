using Atis.Orm;
using Atis.Orm.DataAccess;
using Atis.Orm.Filters;
using Atis.Orm.Metadata;
using Atis.Orm.SqlServer;
using System.Linq.Expressions;

// The test namespace has its own DataContext; this is the ORM's.
using OrmDataContext = Atis.Orm.DataContext;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     Step 1 of global filters: registering a filter in OnModelCreating and reading it back from the model.
    ///     Each context has its own configuration type, because models are cached by configuration type; sharing one
    ///     would let whichever test ran first decide what the others see (and leak filters into unrelated tests).
    /// </summary>
    [TestClass]
    public class QueryFilterRegistrationTests
    {
        private const string ConnectionString =
            "Server=.;Database=FilterRegistrationDb;Integrated Security=true;Encrypt=True;TrustServerCertificate=True";

        public interface ISoftDeletable
        {
            bool IsDeleted { get; }
        }

        private sealed class FilteredConfig : DataContextConfiguration { }
        private sealed class UnfilteredConfig : DataContextConfiguration { }

        private sealed class FilteredContext : OrmDataContext
        {
            public FilteredContext() : base(new FilteredConfig()) { }

            protected override void OnConfiguring(DataContextConfiguration config) => config.UseSqlServer(ConnectionString);

            protected override void OnModelCreating(ModelBuilder mb)
            {
                mb.QueryFilter<TestEntities.Employee>(e => e.EmployeeId > 0);
                mb.QueryFilter<TestEntities.Employee>(e => e.EmployeeId < 1000);
                mb.QueryFilter<ISoftDeletable>(x => !x.IsDeleted);
            }

            public IReadOnlyList<QueryFilterDefinition> Filters => this.Model.QueryFilters;
        }

        private sealed class UnfilteredContext : OrmDataContext
        {
            public UnfilteredContext() : base(new UnfilteredConfig()) { }

            protected override void OnConfiguring(DataContextConfiguration config) => config.UseSqlServer(ConnectionString);

            public IReadOnlyList<QueryFilterDefinition> Filters => this.Model.QueryFilters;
        }

        [TestMethod]
        public void Registered_filters_are_kept_in_registration_order()
        {
            using var dbc = new FilteredContext();
            var filters = dbc.Filters;

            Assert.AreEqual(3, filters.Count);
            Assert.AreEqual(typeof(TestEntities.Employee), filters[0].TargetType);
            Assert.AreEqual(typeof(TestEntities.Employee), filters[1].TargetType);
            Assert.AreEqual(typeof(ISoftDeletable), filters[2].TargetType);
            Assert.AreEqual(typeof(Func<TestEntities.Employee, bool>), filters[0].Predicate.Type);
        }

        [TestMethod]
        public void A_context_that_registers_nothing_has_no_filters()
        {
            using var dbc = new UnfilteredContext();
            Assert.AreEqual(0, dbc.Filters.Count);
        }

        [TestMethod]
        public void A_null_predicate_is_refused()
        {
            Assert.ThrowsException<ArgumentNullException>(() => new QueryFilterDefinition(typeof(TestEntities.Employee), null!));
        }

        [TestMethod]
        public void A_value_type_target_is_refused()
        {
            Expression<Func<int, bool>> predicate = x => x > 0;
            Assert.ThrowsException<ArgumentException>(() => new QueryFilterDefinition(typeof(int), predicate));
        }

        [TestMethod]
        public void A_lambda_that_does_not_match_the_target_is_refused()
        {
            Expression<Func<TestEntities.Employee, int>> notBool = e => e.EmployeeId;
            Expression<Func<TestEntities.Employee, TestEntities.Employee, bool>> twoParameters = (a, b) => a.EmployeeId == b.EmployeeId;
            Expression<Func<ISoftDeletable, bool>> wrongParameter = x => x.IsDeleted;

            Assert.ThrowsException<ArgumentException>(() => new QueryFilterDefinition(typeof(TestEntities.Employee), notBool));
            Assert.ThrowsException<ArgumentException>(() => new QueryFilterDefinition(typeof(TestEntities.Employee), twoParameters));
            Assert.ThrowsException<ArgumentException>(() => new QueryFilterDefinition(typeof(TestEntities.Employee), wrongParameter));
        }
    }
}
