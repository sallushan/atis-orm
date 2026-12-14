using Atis.Orm.Filters;
using Atis.Orm.Metadata;
using Atis.SqlExpressionEngine.Services;
using System.Linq.Expressions;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>Step 2 of global filters: which filter applies to which entity, and which filters are refused.</summary>
    [TestClass]
    public class QueryFilterResolverTests
    {
        public interface ISoftDeletable { bool IsDeleted { get; } }
        public class Audited { public DateTime CreatedOn { get; set; } }
        public class Document : Audited, ISoftDeletable
        {
            public int TenantId { get; set; }
            public bool IsDeleted { get; set; }
        }
        public class Invoice : ISoftDeletable
        {
            public int TenantId { get; set; }
            public bool IsDeleted { get; set; }
        }
        public class Unrelated { public int Id { get; set; } }

        public class RequestInfo { public int TenantId => throw new NotSupportedException("marker only"); }
        public static class Current { public static int TenantId => throw new NotSupportedException("marker only"); }
        public static class Holder { public static readonly int Limit = 5; public static int Mutable = 5; }

        private static OrmModel NewModel() => new OrmModel(new EntityMetadataBuilder(new ReflectionService()));

        private static void Add<T>(OrmModel model, Expression<Func<T, bool>> predicate) where T : class
            => model.AddQueryFilter(new QueryFilterDefinition(typeof(T), predicate));

        [TestMethod]
        public void No_filters_means_nothing_applies()
        {
            var resolver = new QueryFilterResolver(NewModel());
            Assert.IsFalse(resolver.HasFilters);
            Assert.IsFalse(resolver.TryGetFilter(typeof(Document), out var filter));
            Assert.IsNull(filter);
        }

        [TestMethod]
        public void A_filter_for_the_entity_itself_is_returned_as_written()
        {
            var model = NewModel();
            Add<Document>(model, d => d.TenantId == 1);
            var resolver = new QueryFilterResolver(model);

            Assert.IsTrue(resolver.HasFilters);
            Assert.IsTrue(resolver.TryGetFilter(typeof(Document), out var filter));
            Assert.AreEqual(typeof(Func<Document, bool>), filter.Type);
            Assert.AreEqual("x => (x.TenantId == 1)", filter.ToString());
        }

        [TestMethod]
        public void An_unrelated_entity_gets_no_filter()
        {
            var model = NewModel();
            Add<Document>(model, d => d.TenantId == 1);
            var resolver = new QueryFilterResolver(model);
            Assert.IsFalse(resolver.TryGetFilter(typeof(Unrelated), out _));
        }

        [TestMethod]
        public void An_interface_filter_is_rebuilt_against_each_implementing_entity()
        {
            var model = NewModel();
            Add<ISoftDeletable>(model, x => !x.IsDeleted);
            var resolver = new QueryFilterResolver(model);

            Assert.IsTrue(resolver.TryGetFilter(typeof(Document), out var forDocument));
            Assert.IsTrue(resolver.TryGetFilter(typeof(Invoice), out var forInvoice));

            Assert.AreEqual(typeof(Func<Document, bool>), forDocument.Type);
            Assert.AreEqual(typeof(Func<Invoice, bool>), forInvoice.Type);
            // the member read is the entity's own property, not the interface's
            var member = (MemberExpression)((UnaryExpression)forDocument.Body).Operand;
            Assert.AreEqual(typeof(Document), member.Member.DeclaringType);
        }

        [TestMethod]
        public void A_base_class_filter_applies_to_derived_entities()
        {
            var model = NewModel();
            Add<Audited>(model, a => a.CreatedOn > new DateTime(2020, 1, 1));
            var resolver = new QueryFilterResolver(model);

            Assert.IsTrue(resolver.TryGetFilter(typeof(Document), out var filter));
            Assert.AreEqual(typeof(Func<Document, bool>), filter.Type);
            Assert.IsFalse(resolver.TryGetFilter(typeof(Invoice), out _));
        }

        [TestMethod]
        public void Several_filters_for_one_entity_are_joined_with_and_in_registration_order()
        {
            var model = NewModel();
            Add<Document>(model, d => d.TenantId == 1);
            Add<ISoftDeletable>(model, x => !x.IsDeleted);
            Add<Audited>(model, a => a.CreatedOn > new DateTime(2020, 1, 1));
            var resolver = new QueryFilterResolver(model);

            Assert.IsTrue(resolver.TryGetFilter(typeof(Document), out var filter));
            Assert.AreEqual(ExpressionType.AndAlso, filter.Body.NodeType);
            var text = filter.ToString();
            Assert.IsTrue(text.IndexOf("TenantId") < text.IndexOf("IsDeleted") && text.IndexOf("IsDeleted") < text.IndexOf("CreatedOn"), text);
            // one parameter for the whole condition
            Assert.AreEqual(1, filter.Parameters.Count);
        }

        [TestMethod]
        public void The_answer_is_worked_out_once_per_entity()
        {
            var model = NewModel();
            Add<ISoftDeletable>(model, x => !x.IsDeleted);
            var resolver = new QueryFilterResolver(model);

            resolver.TryGetFilter(typeof(Document), out var first);
            resolver.TryGetFilter(typeof(Document), out var second);
            Assert.AreSame(first, second);
        }

        // ---- values that would be frozen ----------------------------------------------------------------------

        [TestMethod]
        public void SqlContext_Get_is_allowed()
        {
            var model = NewModel();
            Add<Document>(model, d => d.TenantId == SqlContext.Get<int>("TenantId"));
            new QueryFilterResolver(model);
        }

        [TestMethod]
        public void A_contextual_static_member_is_allowed()
        {
            var model = NewModel();
            model.AddContextualValue(typeof(Current).GetProperty(nameof(Current.TenantId))!, "TenantId");
            Add<Document>(model, d => d.TenantId == Current.TenantId);
            new QueryFilterResolver(model);
        }

        [TestMethod]
        public void A_contextual_instance_member_is_allowed_even_through_a_captured_object()
        {
            var model = NewModel();
            model.AddContextualValue(typeof(RequestInfo).GetProperty(nameof(RequestInfo.TenantId))!, "TenantId");
            var request = new RequestInfo();
            Add<Document>(model, d => d.TenantId == request.TenantId);
            new QueryFilterResolver(model);
        }

        [TestMethod]
        public void The_same_captured_member_without_a_context_mark_is_refused()
        {
            var model = NewModel();
            var request = new RequestInfo();
            Add<Document>(model, d => d.TenantId == request.TenantId);
            var ex = Assert.ThrowsException<InvalidOperationException>(() => new QueryFilterResolver(model));
            StringAssert.Contains(ex.Message, "captured variable");
            StringAssert.Contains(ex.Message, "Document");
        }

        [TestMethod]
        public void A_captured_local_variable_is_refused()
        {
            var model = NewModel();
            var tenant = 7;
            Add<Document>(model, d => d.TenantId == tenant);
            Assert.ThrowsException<InvalidOperationException>(() => new QueryFilterResolver(model));
        }

        [TestMethod]
        public void A_static_value_that_can_change_is_refused()
        {
            var model = NewModel();
            Add<Audited>(model, a => a.CreatedOn < DateTime.UtcNow);
            var ex = Assert.ThrowsException<InvalidOperationException>(() => new QueryFilterResolver(model));
            StringAssert.Contains(ex.Message, "static value");
        }

        [TestMethod]
        public void A_mutable_static_field_is_refused_but_constants_and_static_readonly_are_fine()
        {
            var refused = NewModel();
            Add<Document>(refused, d => d.TenantId == Holder.Mutable);
            Assert.ThrowsException<InvalidOperationException>(() => new QueryFilterResolver(refused));

            var fine = NewModel();
            Add<Document>(fine, d => d.TenantId == Holder.Limit);
            Add<Document>(fine, d => d.TenantId < int.MaxValue);
            new QueryFilterResolver(fine);
        }
    }
}
