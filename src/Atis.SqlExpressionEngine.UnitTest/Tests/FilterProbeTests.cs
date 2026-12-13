using Atis.Expressions;
using Atis.Orm.Preprocessing;
using Atis.SqlExpressionEngine.ExpressionExtensions;
using Atis.SqlExpressionEngine.Services;
using Atis.SqlExpressionEngine.UnitTest.Services;
using System.Linq.Expressions;
using Model = Atis.SqlExpressionEngine.UnitTest.Services.Model;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     TEMPORARY probe for global filters (Step 0). Not a real feature test: a stand-in preprocessor wraps every
    ///     <see cref="QueryRootExpression"/> of a chosen type in <c>Where(filter)</c>, then we only look at the SQL.
    /// </summary>
    [TestClass]
    public class FilterProbeTests : TestBase
    {
        private sealed class ProbeFilterPreprocessor : ExpressionVisitor, IExpressionPreprocessor
        {
            private readonly Dictionary<Type, LambdaExpression> filters;
            private readonly HashSet<QueryRootExpression> done = new(ReferenceEqualityComparer.Instance);

            public ProbeFilterPreprocessor(Dictionary<Type, LambdaExpression> filters) => this.filters = filters;
            public void Initialize() { }
            public Expression Preprocess(Expression expression) => this.Visit(expression);

            protected override Expression VisitExtension(Expression node)
            {
                if (node is QueryRootExpression root && !done.Contains(root) && filters.TryGetValue(root.EntityType, out var f))
                {
                    done.Add(root);
                    return Expression.Call(typeof(System.Linq.Queryable), "Where", new[] { root.EntityType }, root, Expression.Quote(f));
                }
                return base.VisitExtension(node);
            }
        }

        private static LambdaExpression F<T>(Expression<Func<T, bool>> e) => e;

        private Expression Filtered(Expression expression)
        {
            var filters = new Dictionary<Type, LambdaExpression>
            {
                [typeof(Student)] = F<Student>(s => s.Age > 18),
                [typeof(StudentGrade)] = F<StudentGrade>(g => g.Grade != "X"),
                [typeof(StudentGradeDetail)] = F<StudentGradeDetail>(d => d.TotalMarks > 10),
                [typeof(Asset)] = F<Asset>(a => a.Description != "gone"),
                [typeof(ItemBase)] = F<ItemBase>(i => i.ItemDescription != "gone"),
                [typeof(ItemExtension)] = F<ItemExtension>(i => i.UnitPrice > 0),
            };
            var model = new Model(new ReflectionService());
            var provider = new OrmExpressionPreprocessorProvider(model, new ReflectionService(), new ExpressionEvaluator(),
                new IExpressionPreprocessor[] { new ProbeFilterPreprocessor(filters) });
            return provider.Preprocess(expression);
        }

        private void Probe(string heading, Expression e, string? expected = null) => this.Test(heading, this.Filtered(e), expected);

        [TestMethod]
        public void P01_plain_root() =>
            Probe("plain root", queryProvider.DataSet<Student>().Where(s => s.Name != "z").Expression);

        [TestMethod]
        public void P02_left_join() =>
            Probe("left join", queryProvider.DataSet<Student>()
                .LeftJoin(queryProvider.DataSet<StudentGrade>(), (s, g) => new { s, g }, j => j.s.StudentId == j.g.StudentId).Expression);

        [TestMethod]
        public void P03_inner_join() =>
            Probe("inner join", queryProvider.DataSet<Student>()
                .InnerJoin(queryProvider.DataSet<StudentGrade>(), (s, g) => new { s, g }, j => j.s.StudentId == j.g.StudentId).Expression);

        [TestMethod]
        public void P04_right_join() =>
            Probe("right join", queryProvider.DataSet<Student>()
                .RightJoin(queryProvider.DataSet<StudentGrade>(), (s, g) => new { s, g }, j => j.s.StudentId == j.g.StudentId).Expression);

        [TestMethod]
        public void P05_full_join() =>
            Probe("full join", queryProvider.DataSet<Student>()
                .FullOuterJoin(queryProvider.DataSet<StudentGrade>(), (s, g) => new { s, g }, j => j.s.StudentId == j.g.StudentId).Expression);

        [TestMethod]
        public void P06_subquery_any() =>
            Probe("any subquery", queryProvider.DataSet<Student>()
                .Where(s => queryProvider.DataSet<StudentGrade>().Any(g => g.StudentId == s.StudentId)).Expression);

        [TestMethod]
        public void P07_navigation_to_children_any() =>
            Probe("nav children any", new Queryable<StudentGrade>(new QueryProvider())
                .Where(x => x.NavStudentGradeDetails.Any(y => y.MarksGained > 50)).Expression);

        [TestMethod]
        public void P08_navigation_to_parent() =>
            Probe("nav to parent", new Queryable<StudentGrade>(new QueryProvider())
                .Select(x => new { x.RowId, x.NavParentStudent.Name }).Expression);

        [TestMethod]
        public void P09_navigation_join_on_left_join()
        {
            Probe("nav item", new Queryable<Equipment>(new QueryProvider())
                .Where(x => x.NavItem().UnitPrice > 500)
                .Select(x => new { x.NavItem().ItemId, x.EquipId }).Expression);
        }

        [TestMethod]
        public void P10_delete()
        {
            var assets = new Queryable<Asset>(this.queryProvider);
            Expression<Func<int>> expr = () => assets.Delete(x => x.SerialNumber == "123");
            Probe("delete", expr.Body);
        }

        [TestMethod]
        public void P11_update()
        {
            var assets = new Queryable<Asset>(this.queryProvider);
            Expression<Func<int>> expr = () => assets.Update(x => new Asset { SerialNumber = "ABC" }, x => x.SerialNumber == "123");
            Probe("update", expr.Body);
        }

        [TestMethod]
        public void P13_update_through_navigation()
        {
            var assets = new Queryable<Asset>(this.queryProvider);
            Expression<Func<int>> expr = () => assets.Update(
                asset => asset.NavItem(),
                asset => new ItemBase { ItemDescription = asset.NavItem().ItemDescription + asset.SerialNumber },
                asset => asset.SerialNumber == "123");
            Probe("update nav", expr.Body, @"
update NavItem_2
	set ItemDescription = (NavItem_2.ItemDescription + a_1.SerialNumber)
from Asset as a_1
	inner join ItemBase as NavItem_2 on ((NavItem_2.ItemId = a_1.ItemId) and (NavItem_2.ItemDescription <> 'gone'))
where (a_1.Description <> 'gone')
	and (a_1.SerialNumber = '123')
");
        }

        [TestMethod]
        public void P12_delete_through_navigation()
        {
            var assets = new Queryable<Asset>(this.queryProvider);
            Expression<Func<int>> expr = () => assets.Delete(asset => asset.NavItem(), asset => asset.SerialNumber == "123");
            Probe("delete nav", expr.Body, @"
delete NavItem_2
from Asset as a_1
	inner join ItemBase as NavItem_2 on ((NavItem_2.ItemId = a_1.ItemId) and (NavItem_2.ItemDescription <> 'gone'))
where (a_1.Description <> 'gone')
	and (a_1.SerialNumber = '123')
");
        }
    }
}
