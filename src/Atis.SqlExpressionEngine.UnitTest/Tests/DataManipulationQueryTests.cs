using System.Linq.Expressions;
using Atis.Orm;
using Atis.Orm.Abstractions;
using Atis.Orm.Services;
using Atis.SqlExpressionEngine.SqlExpressions;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    [TestClass]
    public class DataManipulationQueryTests : TestBase
    {
        [TestMethod]
        public void Insert_query_single_row_uses_mapped_columns()
        {
            SqlAssert.Call(db => db.CreateQuery<Person>().Insert(
                () => new Person { Age = 42, FirstName = "John", LastName = "Smith" }),
                @"
INSERT INTO dbo.Person (AGE, FRST_NM, LAST_NM)
VALUES (@p0, @p1, @p2)");
        }

        [TestMethod]
        public void Insert_query_with_output_returns_inserted_columns()
        {
            SqlAssert.Call(db => db.CreateQuery<Person>().Insert(
                    () => new Person { Age = 42, FirstName = "John" },
                    x => new object[] { x.Id, x.FirstName }),
                @"
INSERT INTO dbo.Person (AGE, FRST_NM) OUTPUT inserted.ID AS Id, inserted.FRST_NM AS FirstName VALUES (@p0, @p1)");
        }

        [TestMethod]
        public void Insert_query_rejects_a_composed_destination()
        {
            var people = new Queryable<Person>(this.queryProvider).Where(x => x.Age > 18);
            Expression<Func<int>> expr = () => people.Insert(() => new Person { FirstName = "John" });

            var thrown = Assert.Throws<InvalidOperationException>(
                () => ConvertExpressionToSqlExpression(expr.Body, out _));

            StringAssert.Contains(thrown.Message, nameof(QueryExtensions.BulkInsert));
        }

        [TestMethod]
        public void Visiting_an_insert_rewrites_values_and_outputs()
        {
            var insert = new SqlInsertExpression(
                new SqlTable("Person", "dbo", null, null),
                new[] { "FRST_NM" },
                new SqlExpression[] { new SqlLiteralExpression("before") },
                new[]
                {
                    new SelectColumn(
                        new SqlOutputColumnExpression(SqlOutputSource.Inserted, "ID"),
                        "Id",
                        scalarColumn: false),
                });

            var rewritten = (SqlInsertExpression)new InsertRewritingVisitor().Visit(insert);

            Assert.AreEqual("after", ((SqlLiteralExpression)rewritten.Values[0]).LiteralValue);
            Assert.AreEqual("ID_visited",
                ((SqlOutputColumnExpression)rewritten.Outputs[0].ColumnExpression).ColumnName);
            Assert.AreEqual("Id", rewritten.Outputs[0].Alias);
        }

        [TestMethod]
        public void Sql_insert_enforces_its_collection_invariants()
        {
            var table = new SqlTable("Person");
            Assert.Throws<ArgumentException>(() =>
                new SqlInsertExpression(table, Array.Empty<string>(), Array.Empty<SqlExpression>(), null));
            Assert.Throws<ArgumentException>(() =>
                new SqlInsertExpression(
                    table,
                    new[] { "FirstName" },
                    Array.Empty<SqlExpression>(),
                    null));

            var insert = new SqlInsertExpression(
                table,
                new[] { "FirstName" },
                new SqlExpression[] { new SqlLiteralExpression("John") },
                null);
            Assert.IsNotNull(insert.Outputs);
            Assert.AreEqual(0, insert.Outputs.Count);
        }

        private sealed class InsertRewritingVisitor : Atis.SqlExpressionEngine.Visitors.SqlExpressionVisitor
        {
            protected internal override SqlExpression VisitSqlLiteral(SqlLiteralExpression node)
                => Equals(node.LiteralValue, "before") ? new SqlLiteralExpression("after") : node;

            protected internal override SqlExpression VisitSqlOutputColumn(SqlOutputColumnExpression node)
                => new SqlOutputColumnExpression(node.Source, node.ColumnName + "_visited");
        }

        [TestMethod]
        public void Update_query_single_table()
        {
            SqlAssert.Call(db => db.CreateQuery<Asset>().Update(x => new Asset { SerialNumber = "ABC", Description = "Check" }, x => x.SerialNumber == "123"),
                @"
UPDATE t1
SET SerialNumber = @p0,
	Description = @p1
FROM Asset AS t1
WHERE (t1.SerialNumber = @p2)");
        }

        [TestMethod]
        public void Update_query_with_output_is_an_unexecuted_method_call_expression()
        {
            Expression<Func<Atis.Orm.DataContext, IReadOnlyList<IReadOnlyDictionary<string, object>>>> expr = db =>
                db.CreateQuery<Asset>().Update(
                    x => new Asset { Description = "Check" },
                    x => x.ItemId == "123",
                    x => new object[] { x.SerialNumber, x.RowId });

            var updateCall = expr.Body as MethodCallExpression;
            Assert.IsNotNull(updateCall, "The output update must use the standard LINQ method-call AST shape.");
            Assert.AreEqual(nameof(QueryExtensions.Update), updateCall.Method.Name);
            Assert.AreEqual(typeof(QueryExtensions), updateCall.Method.DeclaringType);

            SqlAssert.Call(expr, @"
UPDATE t1 SET Description = @p0 OUTPUT inserted.SerialNumber AS SerialNumber, inserted.RowId AS RowId
FROM Asset AS t1
WHERE (t1.ItemId = @p1)");
        }

        [TestMethod]
        public void Update_query_navigation_selected_to_update()
        {
            SqlAssert.Call(db => db.CreateQuery<Asset>().Update(
                                                        asset => asset.NavItem(),
                                                        asset => new ItemBase { ItemDescription = asset.NavItem().ItemDescription + asset.SerialNumber },
                                                        asset => asset.SerialNumber == "123"),
                @"
UPDATE t1
SET ItemDescription = (t1.ItemDescription + t2.SerialNumber)
FROM Asset AS t2
INNER JOIN ItemBase AS t1 ON (t1.ItemId = t2.ItemId)
WHERE (t2.SerialNumber = @p0)");
        }

        [TestMethod]
        public void Update_query_navigation_selected_to_update_with_output()
        {
            SqlAssert.Call(db => db.CreateQuery<Asset>().Update(
                asset => asset.NavItem(),
                asset => new ItemBase { ItemDescription = asset.NavItem().ItemDescription + asset.SerialNumber },
                asset => asset.SerialNumber == "123",
                asset => new object[] { asset.NavItem().ItemId, asset.NavItem().ItemDescription }),
                @"
UPDATE t1
SET ItemDescription = (t1.ItemDescription + t2.SerialNumber)
OUTPUT inserted.ItemId AS ItemId, inserted.ItemDescription AS ItemDescription
FROM Asset AS t2
INNER JOIN ItemBase AS t1 ON (t1.ItemId = t2.ItemId)
WHERE (t2.SerialNumber = @p0)");
        }


        [TestMethod]
        public void Update_query_with_query_syntax_multiple_tables_joined_with_one_table_selected_to_update()
        {
            SqlAssert.Call(db => (
                                                from asset in db.CreateQuery<Asset>()
                                                join item in db.CreateQuery<ItemBase>() on asset.ItemId equals item.ItemId
                                                select new { asset, item }                  
                                               )
                                               .Update(                                     
                                                    ms => ms.item,                          
                                                    ms => new ItemBase                      
                                                    {
                                                        ItemDescription = ms.item.ItemDescription + ms.asset.SerialNumber
                                                    },
                                                    ms => ms.asset.SerialNumber == "123"    
                                                ),
                @"
UPDATE t1
SET ItemDescription = (t1.ItemDescription + t2.SerialNumber)
FROM Asset AS t2
INNER JOIN ItemBase AS t1 ON (t2.ItemId = t1.ItemId)
WHERE (t2.SerialNumber = @p0)");
        }

        [TestMethod]
        public void Update_query_using_From_query_extension_method_then_finally_navigation_property_selected_to_update()
        {
            SqlAssert.Call(db => db.Source().From(() => new { asset = QueryExtensions.Table<Asset>(), item = QueryExtensions.Table<ItemBase>() })
                                                    .InnerJoin(x => x.item, x => x.asset.ItemId == x.item.ItemId)
                                                    .Select(x => x.item)
                                                    .Update(ms => ms.NavItemMoreInfo(), ms => new ItemMoreInfo { TrackingType = "TT" }, ms => ms.ItemDescription.Contains("123")),
                @"
UPDATE t1
SET TrackingType = @p0
FROM (
SELECT t2.ItemId AS ItemId, t2.ItemDescription AS ItemDescription
FROM Asset AS t3
INNER JOIN ItemBase AS t2 ON (t3.ItemId = t2.ItemId)
) AS t4
LEFT JOIN ItemMoreInfo AS t1 ON (t4.ItemId = t1.ItemId)
WHERE (t4.ItemDescription LIKE '%' + @p1 + '%')");
        }

        [TestMethod]
        public void Update_query_using_dynamic_joins_to_add_multiple_data_sources_with_multiple_data_source_selected_in_projection_then_updating_one_data_source_from_that_projection()
        {
            SqlAssert.Call(db => db.CreateQuery<Asset>()
                                                    .InnerJoin(db.CreateQuery<ItemBase>(), (assets, joinedTable) => new { a = assets, j1 = joinedTable }, newShape => newShape.a.ItemId == newShape.j1.ItemId)
                                                    .InnerJoin(db.CreateQuery<ItemMoreInfo>(), (oldShape, joinedTable) => new { os1 = oldShape, j2 = joinedTable }, newShape => newShape.j2.ItemId == newShape.os1.j1.ItemId)
                                                    .Update(ms => ms.os1.j1, ms => new ItemBase { ItemDescription = ms.os1.a.SerialNumber + ms.os1.j1.ItemId }, ms => ms.os1.j1.ItemDescription.Contains("123")),
                @"
UPDATE t1 SET ItemDescription = (t2.SerialNumber + t1.ItemId)
FROM Asset AS t2
INNER JOIN ItemBase AS t1 ON (t2.ItemId = t1.ItemId)
INNER JOIN ItemMoreInfo AS t3 ON (t3.ItemId = t1.ItemId)
WHERE (t1.ItemDescription LIKE '%' + @p0 + '%')");
        }

        [TestMethod]
        public void Delete_query_single_table()
        {
            SqlAssert.Call(db => db.CreateQuery<Asset>().Delete(x => x.SerialNumber == "123"),
                @"
DELETE t1
FROM Asset AS t1
WHERE (t1.SerialNumber = @p0)");
        }

        [TestMethod]
        public void Delete_query_with_navigation_selected_to_delete()
        {
            SqlAssert.Call(db => db.CreateQuery<Asset>().Delete(asset => asset.NavItem(),
                                                                asset => asset.SerialNumber == "123"),
                @"
DELETE t1
FROM Asset AS t2
INNER JOIN ItemBase AS t1 ON (t1.ItemId = t2.ItemId)
WHERE (t2.SerialNumber = @p0)");
        }


        [TestMethod]
        public void Bulk_insert()
        {
            SqlAssert.Call(db => db.CreateQuery<SiteExtension>().Where(x => x.AttributeType == "T1" && x.AttributeValue == "V1")
                                                .Select(x => new SiteAuthorizationSetting { RowId = Guid.NewGuid(), ModuleName = "Module1", SiteId = x.SiteId, AuthorizationUserId = "User1" })
                                                .BulkInsert(),
                @"
INSERT INTO SiteAuthorizationSetting(RowId, ModuleName, SiteId, AuthorizationUserId)
(
SELECT NEWID() AS RowId, @p0 AS ModuleName, t1.SiteId AS SiteId, @p1 AS AuthorizationUserId
FROM SiteExtension AS t1
WHERE ((t1.AttributeType = @p2) AND (t1.AttributeValue = @p3))
)");
        }

        /// <summary>
        ///     The INSERT ... SELECT destination is written by the same rule as a FROM source, so an
        ///     entity mapped to a schema keeps it here. It used to be emitted as the bare table name.
        /// </summary>
        [TestMethod]
        public void Bulk_insert_qualifies_the_destination_table()
        {
            SqlAssert.Call(db => db.CreateQuery<Person>().Where(x => x.Age > 18)
                                                     .Select(x => new Person { Age = x.Age, FirstName = x.FirstName })
                                                     .BulkInsert(),
                @"
INSERT INTO dbo.Person(AGE, FRST_NM)
(
SELECT t1.AGE AS Age, t1.FRST_NM AS FirstName
FROM dbo.Person AS t1
WHERE (t1.AGE > @p0)
)");
        }

        /// <summary>
        ///     <para>
        ///         The ORM fluent update without an <c>Output</c> clause. Its terminal method must
        ///         submit the same <c>QueryExtensions.Update</c> method-call AST as the engine API.
        ///     </para>
        /// </summary>
        [TestMethod]
        public void Update_fluent_api_without_output()
        {
            var provider = new ExpressionCapturingQueryProvider();

            provider.UpdateEntity<Asset>()
                    .Set(x => x.SerialNumber, () => "ABC")
                    .Set(x => x.Description, () => "Check")
                    .Key(x => x.ItemId, () => "123")
                    .Execute();

            var updateCall = provider.CapturedExpression as MethodCallExpression;
            Assert.IsNotNull(updateCall, "The ORM facade must submit a standard method-call expression.");
            Assert.AreEqual(nameof(QueryExtensions.Update), updateCall.Method.Name);
            Assert.AreEqual(typeof(QueryExtensions), updateCall.Method.DeclaringType);

            SqlAssert.Captured(provider.CapturedExpression,
                @"
UPDATE t1
SET SerialNumber = @p0,
	Description = @p1
FROM Asset AS t1
WHERE (t1.ItemId = @p2)");
        }

        /// <summary>
        ///     The field selector has an entity parameter, but the value selector passed to Set is a
        ///     parameterless lambda. Building the standard Update setter must not leave the field
        ///     selector's original parameter unbound in the generated member-init expression.
        /// </summary>
        [TestMethod]
        public void Update_fluent_api_setter_lambda_has_no_unbound_parameters()
        {
            var provider = new ExpressionCapturingQueryProvider();
            var description = "Captured value";

            provider.UpdateEntity<Asset>()
                    .Set(x => x.Description, () => description)
                    .Key(x => x.ItemId, () => "123")
                    .Execute();

            var updateCall = (MethodCallExpression)provider.CapturedExpression;
            var setter = (Expression<Func<Asset, Asset>>)((UnaryExpression)updateCall.Arguments[1]).Operand;

            Assert.AreEqual(1, setter.Parameters.Count,
                "The standard Update setter must have exactly its required entity parameter.");

            var updated = setter.Compile()(new Asset());
            Assert.AreEqual(description, updated.Description,
                "A captured Set value must remain valid after the setter lambda is rebuilt.");
        }

        /// <summary>
        ///     <para>
        ///         An <c>Execute()</c> update reports <see cref="int"/> — the affected-row count it
        ///         returns. It used to report <c>null</c>, which breaks the
        ///         <see cref="Expression"/> contract: every consumer is entitled to read
        ///         <see cref="Expression.Type"/>, and the ones that build on top of it (here,
        ///         <see cref="Expression.Lambda(Expression, ParameterExpression[])"/>) throw.
        ///     </para>
        /// </summary>
        [TestMethod]
        public void Update_fluent_api_without_output_reports_int_as_its_type()
        {
            var provider = new ExpressionCapturingQueryProvider();

            provider.UpdateEntity<Asset>()
                    .Set(x => x.Description, () => "Check")
                    .Key(x => x.ItemId, () => "123")
                    .Execute();

            Assert.AreEqual(typeof(int), provider.CapturedExpression.Type,
                "An update without an output clause returns the affected-row count.");

            var lambda = Expression.Lambda(provider.CapturedExpression);
            Assert.AreEqual(typeof(int), lambda.ReturnType,
                "The node must be usable anywhere the LINQ contract requires a Type.");
        }

        /// <summary>
        ///     <para>
        ///         Running the same fluent update twice must produce the same compiled-query cache
        ///         key, or the query is recompiled on every execution and the cache grows an entry
        ///         per call.
        ///     </para>
        /// </summary>
        [TestMethod]
        public void Update_fluent_api_produces_a_stable_cache_key()
        {
            var keyProvider = new ExpressionCacheKeyProvider();

            Assert.AreEqual(
                keyProvider.GetCacheKey(BuildUpdate()),
                keyProvider.GetCacheKey(BuildUpdate()),
                "Two identical fluent updates must share a cache key.");

            Expression BuildUpdate()
            {
                var provider = new ExpressionCapturingQueryProvider();
                provider.UpdateEntity<Asset>()
                        .Set(x => x.Description, () => "Check")
                        .Key(x => x.ItemId, () => "123")
                        .Execute();
                return provider.CapturedExpression;
            }
        }

        /// <summary>
        ///     The control for <c>Update_fluent_api_produces_a_stable_cache_key</c>: the same key
        ///     provider is stable for an ordinary LINQ query, so a difference is about how extension
        ///     nodes are hashed and not about the mechanism as a whole.
        /// </summary>
        [TestMethod]
        public void Ordinary_query_produces_a_stable_cache_key()
        {
            var keyProvider = new ExpressionCacheKeyProvider();

            Assert.AreEqual(
                keyProvider.GetCacheKey(BuildQuery()),
                keyProvider.GetCacheKey(BuildQuery()),
                "Two identical LINQ queries must share a cache key.");

            Expression BuildQuery()
                => new Queryable<Asset>(new QueryProvider())
                        .Where(x => x.ItemId == "123")
                        .Expression;
        }

        /// <summary>
        ///     <para>
        ///         Two chained <c>Output</c> calls, the second one naming a value-type column. The
        ///         second call binds to a different overload than the first, and that overload used
        ///         to take <c>Expression&lt;Func&lt;T, object&gt;&gt;</c> — which boxes a value type
        ///         behind a <c>Convert</c> node and defeated the converter's alias extraction.
        ///     </para>
        ///     <para>
        ///         Asserts the node as well as the SQL: the aliases are what the fix is about, and
        ///         reading them off <see cref="SqlUpdateExpression.Outputs"/> says so directly.
        ///     </para>
        /// </summary>
        [TestMethod]
        public void Update_fluent_api_with_multiple_outputs_including_value_type()
        {
            var provider = new ExpressionCapturingQueryProvider();

            provider.UpdateEntity<Asset>()
                    .Set(x => x.Description, () => "Check")
                    .Key(x => x.ItemId, () => "123")
                    .Output(x => x.SerialNumber)       // string  — first Output overload
                    .Output(x => x.RowId)              // Guid    — chained Output overload
                    .ExecuteDictionary();

            var sqlExpression = ConvertExpressionToSqlExpression(provider.CapturedExpression, out _);

            var update = sqlExpression as SqlUpdateExpression;
            Assert.IsNotNull(update, "The fluent update must convert to a SqlUpdateExpression.");
            Assert.AreEqual(2, update.Outputs.Count, "Both selected output columns must survive conversion.");

            Assert.AreEqual("SerialNumber", update.Outputs[0].Alias);
            Assert.AreEqual("RowId", update.Outputs[1].Alias,
                "The value-type column selected by the chained Output overload must keep its member name as the alias.");

            var rowIdColumn = update.Outputs[1].ColumnExpression as SqlOutputColumnExpression;
            Assert.IsNotNull(rowIdColumn, "An output column carries its row image, not a data-source alias.");
            Assert.AreEqual("RowId", rowIdColumn.ColumnName);
            Assert.AreEqual(SqlOutputSource.Inserted, rowIdColumn.Source,
                "An update reports the row as it now stands.");

            SqlAssert.Captured(provider.CapturedExpression,
                @"
UPDATE t1
SET Description = @p0
OUTPUT inserted.SerialNumber AS SerialNumber, inserted.RowId AS RowId
FROM Asset AS t1
WHERE (t1.ItemId = @p1)");
        }

        /// <summary>
        ///     <para>
        ///         An UPDATE's output columns are part of the statement, so a visitor has to reach them
        ///         and its rewrites have to be carried into the new node. <c>VisitSqlUpdate</c> used to
        ///         visit only the source and the SET values, leaving the OUTPUT clause pointing at
        ///         whatever the visitor had just replaced everywhere else.
        ///     </para>
        /// </summary>
        [TestMethod]
        public void Visiting_an_update_reaches_and_rewrites_its_output_columns()
        {
            var provider = new ExpressionCapturingQueryProvider();
            provider.UpdateEntity<Asset>()
                    .Set(x => x.Description, () => "Check")
                    .Key(x => x.ItemId, () => "123")
                    .Output(x => x.SerialNumber)
                    .Output(x => x.RowId)
                    .ExecuteDictionary();

            var update = (SqlUpdateExpression)ConvertExpressionToSqlExpression(provider.CapturedExpression, out _);
            Assert.AreEqual(2, update.Outputs.Count, "Guard: two output columns to visit.");

            var rewritten = (SqlUpdateExpression)new OutputColumnSuffixingVisitor().Visit(update);

            CollectionAssert.AreEqual(
                new[] { "SerialNumber_visited", "RowId_visited" },
                rewritten.Outputs.Select(x => ((SqlOutputColumnExpression)x.ColumnExpression).ColumnName).ToArray(),
                "Every output column must be visited, and the replacement carried into the new statement.");
            CollectionAssert.AreEqual(
                new[] { "SerialNumber", "RowId" },
                rewritten.Outputs.Select(x => x.Alias).ToArray(),
                "Rewriting the column must not disturb its alias.");
        }

        private sealed class OutputColumnSuffixingVisitor : Atis.SqlExpressionEngine.Visitors.SqlExpressionVisitor
        {
            protected internal override SqlExpression VisitSqlOutputColumn(SqlOutputColumnExpression node)
                => new SqlOutputColumnExpression(node.Source, node.ColumnName + "_visited");
        }

        /// <summary>
        ///     <para>
        ///         Two outputs with the same name cannot both survive into a dictionary row. The element
        ///         factory used to let the second silently overwrite the first, while
        ///         <c>ExecuteDictionary</c> on the same shape of data threw — the two now share one rule,
        ///         and this one catches it at plan time rather than on every row.
        ///     </para>
        /// </summary>
        [TestMethod]
        public void An_update_with_duplicate_output_names_is_rejected()
        {
            var provider = new ExpressionCapturingQueryProvider();
            provider.UpdateEntity<Asset>()
                    .Set(x => x.Description, () => "Check")
                    .Key(x => x.ItemId, () => "123")
                    .Output(x => x.SerialNumber)
                    .Output(x => x.SerialNumber)
                    .ExecuteDictionary();

            var update = (SqlUpdateExpression)ConvertExpressionToSqlExpression(provider.CapturedExpression, out _);

            var thrown = Assert.Throws<InvalidOperationException>(
                () => new Atis.Orm.Services.ElementFactoryBuilder().CreateElementFactory(provider.CapturedExpression, update));

            StringAssert.Contains(thrown.Message, nameof(Asset.SerialNumber),
                "The error must name the duplicated column.");
        }

        /// <summary>
        ///     "No OUTPUT clause" is spelled as null by callers, but must not reach consumers that way —
        ///     <c>Columns</c> and <c>Values</c> reject null, and <c>Outputs</c> should not be the one
        ///     member everybody has to null-check.
        /// </summary>
        [TestMethod]
        public void An_update_without_outputs_exposes_an_empty_list_not_null()
        {
            var provider = new ExpressionCapturingQueryProvider();
            provider.UpdateEntity<Asset>()
                    .Set(x => x.Description, () => "Check")
                    .Key(x => x.ItemId, () => "123")
                    .Execute();

            var update = (SqlUpdateExpression)ConvertExpressionToSqlExpression(provider.CapturedExpression, out _);

            Assert.IsNotNull(update.Outputs);
            Assert.AreEqual(0, update.Outputs.Count);
        }

        /// <summary>
        ///     <para>
        ///         An update with output is terminal. Its expression exposes the read-only list
        ///         returned to the caller, so it cannot be composed with another query operator.
        ///     </para>
        /// </summary>
        [TestMethod]
        public void Update_fluent_api_with_output_reports_a_read_only_list_type()
        {
            var provider = new ExpressionCapturingQueryProvider();

            provider.UpdateEntity<Asset>()
                    .Set(x => x.Description, () => "Check")
                    .Key(x => x.ItemId, () => "123")
                    .Output(x => x.SerialNumber)
                    .ExecuteDictionary();

            Assert.AreEqual(
                typeof(IReadOnlyList<IReadOnlyDictionary<string, object>>),
                provider.CapturedExpression.Type);
            Assert.IsFalse(typeof(IQueryable).IsAssignableFrom(provider.CapturedExpression.Type),
                "A terminal update result must not allow further query composition.");
            Assert.AreEqual(typeof(Dictionary<string, object>), provider.CreatedQueryElementType,
                "Update output rows must be materialized through CreateQuery<Dictionary<string, object>>.");
        }

        /// <summary>
        ///     <para>
        ///         A calculated property is not a stored column, so it cannot be assigned. This one maps
        ///         to a single column (<c>CalcFullName</c> is <c>e =&gt; e.Name</c>), which is the
        ///         dangerous shape: the SET list used to be encoded as an equality and the column name
        ///         read back off the converted expression, so it converted happily into
        ///         <c>set Name = 'X'</c> — updating a column the caller never named, with no error at any
        ///         point.
        ///     </para>
        ///     <para>
        ///         Now rejected while the expression is being built, before conversion, and the message
        ///         names the member.
        ///     </para>
        /// </summary>
        [TestMethod]
        public void Update_fluent_api_rejects_a_calculated_property_that_maps_to_one_column()
        {
            var provider = new ExpressionCapturingQueryProvider();

            var thrown = Assert.Throws<InvalidOperationException>(() =>
                provider.UpdateEntity<Employee>()
                        .Set(x => x.CalcFullName, () => "X")
                        .Key(x => x.EmployeeId, () => "1")
                        .Execute());

            StringAssert.Contains(thrown.Message, nameof(Employee.CalcFullName),
                "The error must name the member the caller wrote, not an internal expression type.");
        }

        /// <summary>
        ///     The same rule for a calculated property whose expression is not a column reference at all.
        ///     Building the update used to succeed; the failure came later, at conversion, as
        ///     <c>InvalidCastException: Unable to cast SqlExpression 'SqlConditionalExpression' to
        ///     'SqlDataSourceColumnExpression'</c> — naming neither the property nor the reason.
        /// </summary>
        [TestMethod]
        public void Update_fluent_api_rejects_a_calculated_property_with_a_compound_expression()
        {
            var provider = new ExpressionCapturingQueryProvider();

            var thrown = Assert.Throws<InvalidOperationException>(() =>
                provider.UpdateEntity<Marksheet>()
                        .Set(x => x.CalcPercentage, () => 50m)
                        .Key(x => x.RowId, () => Guid.Empty)
                        .Execute());

            StringAssert.Contains(thrown.Message, nameof(Marksheet.CalcPercentage),
                "The error must name the member the caller wrote.");
        }

        /// <summary>
        ///     <para>
        ///         A boxed selector names a stored column that <c>Set</c> simply cannot be given an
        ///         <c>object</c>. It is reachable because the field selector's <c>Convert</c> node is
        ///         stripped to find the member, so <c>FT</c> can be wider than the member it names.
        ///     </para>
        ///     <para>
        ///         The check used to be a <c>catch (ArgumentException)</c> around
        ///         <c>Expression.Bind</c>, which reports a type mismatch and a missing setter the same
        ///         way — so this case was diagnosed as a read-only column.
        ///     </para>
        /// </summary>
        [TestMethod]
        public void Update_fluent_api_rejects_a_value_that_does_not_fit_the_column()
        {
            var provider = new ExpressionCapturingQueryProvider();

            var thrown = Assert.Throws<InvalidOperationException>(() =>
                provider.UpdateEntity<Asset>()
                        .Set(x => (object)x.RowId, () => (object)Guid.Empty)
                        .Key(x => x.ItemId, () => "123")
                        .Execute());

            StringAssert.Contains(thrown.Message, nameof(Asset.RowId),
                "The error must name the member the caller wrote.");
            StringAssert.Contains(thrown.Message, "cannot be assigned to a member of type",
                "A type mismatch must not be reported as a read-only column.");
        }

        // ---------- async terminals ----------

        /// <summary>
        ///     <para>
        ///         The point of the async terminals: the same update, awaited instead of blocked on,
        ///         must reach the provider as the same expression — otherwise the two spellings compile
        ///         to two cache entries and the second one recompiles the same SQL.
        ///     </para>
        ///     <para>
        ///         Compared by cache key rather than by reference, because each call rebuilds the tree
        ///         from scratch; equal keys is exactly the property the compiled-query cache relies on.
        ///     </para>
        /// </summary>
        [TestMethod]
        public void Update_fluent_api_execute_async_submits_the_same_expression_as_execute()
        {
            var keyProvider = new ExpressionCacheKeyProvider();

            var sync = new ExpressionCapturingQueryProvider();
            sync.UpdateEntity<Asset>()
                .Set(x => x.Description, () => "Check")
                .Key(x => x.ItemId, () => "123")
                .Execute();

            var async = new AsyncExpressionCapturingQueryProvider();
            async.UpdateEntity<Asset>()
                 .Set(x => x.Description, () => "Check")
                 .Key(x => x.ItemId, () => "123")
                 .ExecuteAsync();

            Assert.AreEqual(
                keyProvider.GetCacheKey(sync.CapturedExpression),
                keyProvider.GetCacheKey(async.CapturedExpression),
                "Awaiting an update must not change the expression it submits.");
        }

        /// <summary>The same, for the output-returning terminal.</summary>
        [TestMethod]
        public void Update_fluent_api_execute_dictionary_async_submits_the_same_expression_as_execute_dictionary()
        {
            var keyProvider = new ExpressionCacheKeyProvider();

            var sync = new ExpressionCapturingQueryProvider();
            sync.UpdateEntity<Asset>()
                .Set(x => x.Description, () => "Check")
                .Key(x => x.ItemId, () => "123")
                .Output(x => x.SerialNumber)
                .ExecuteDictionary();

            var async = new AsyncExpressionCapturingQueryProvider();
            async.UpdateEntity<Asset>()
                 .Set(x => x.Description, () => "Check")
                 .Key(x => x.ItemId, () => "123")
                 .Output(x => x.SerialNumber)
                 .ExecuteDictionaryAsync();

            Assert.AreEqual(
                keyProvider.GetCacheKey(sync.CapturedExpression),
                keyProvider.GetCacheKey(async.CapturedExpression),
                "Awaiting an update with output must not change the expression it submits.");
        }

        /// <summary>
        ///     An update without output is a non-query, so its async terminal asks the provider for the
        ///     affected-row count as a <c>Task&lt;int&gt;</c> — the shape <c>QueryExecutor</c> routes to
        ///     <c>ExecuteNonQueryAsync</c>.
        /// </summary>
        [TestMethod]
        public async Task Update_fluent_api_execute_async_asks_for_the_affected_row_count()
        {
            var provider = new AsyncExpressionCapturingQueryProvider { AffectedRows = 3 };

            var affected = await provider.UpdateEntity<Asset>()
                                         .Set(x => x.Description, () => "Check")
                                         .Key(x => x.ItemId, () => "123")
                                         .ExecuteAsync();

            Assert.AreEqual(3, affected);
            Assert.AreEqual(typeof(Task<int>), provider.RequestedResultType,
                "An update with no output must be requested as a non-query.");
        }

        /// <summary>
        ///     An update with output produces rows, so its async terminal asks for an async sequence and
        ///     drains it — the counterpart of enumerating the queryable in the synchronous path.
        /// </summary>
        [TestMethod]
        public async Task Update_fluent_api_execute_dictionary_async_drains_every_output_row()
        {
            var provider = new AsyncExpressionCapturingQueryProvider
            {
                OutputRows =
                {
                    new Dictionary<string, object> { ["SerialNumber"] = "A" },
                    new Dictionary<string, object> { ["SerialNumber"] = "B" },
                }
            };

            var rows = await provider.UpdateEntity<Asset>()
                                     .Set(x => x.Description, () => "Check")
                                     .Key(x => x.ItemId, () => "123")
                                     .Output(x => x.SerialNumber)
                                     .ExecuteDictionaryAsync();

            CollectionAssert.AreEqual(
                new[] { "A", "B" },
                rows.Select(x => x["SerialNumber"]).ToArray(),
                "Every row the provider yields must reach the caller, in order.");
            Assert.AreEqual(typeof(IAsyncEnumerable<Dictionary<string, object>>), provider.RequestedResultType,
                "Output rows must be requested as an async sequence.");
            Assert.IsTrue(provider.EnumeratorWasDisposed,
                "The sequence holds a reader and a connection, so it must be disposed even on the happy path.");
        }

        /// <summary>The token has to reach the provider, or nothing downstream can honour it.</summary>
        [TestMethod]
        public async Task Update_fluent_api_async_terminals_pass_the_cancellation_token()
        {
            using var cts = new CancellationTokenSource();

            var affectedRowsProvider = new AsyncExpressionCapturingQueryProvider();
            await affectedRowsProvider.UpdateEntity<Asset>()
                                      .Set(x => x.Description, () => "Check")
                                      .Key(x => x.ItemId, () => "123")
                                      .ExecuteAsync(cts.Token);
            Assert.AreEqual(cts.Token, affectedRowsProvider.CapturedCancellationToken);

            var outputProvider = new AsyncExpressionCapturingQueryProvider();
            await outputProvider.UpdateEntity<Asset>()
                                .Set(x => x.Description, () => "Check")
                                .Key(x => x.ItemId, () => "123")
                                .Output(x => x.SerialNumber)
                                .ExecuteDictionaryAsync(cts.Token);
            Assert.AreEqual(cts.Token, outputProvider.CapturedCancellationToken);
        }

        /// <summary>
        ///     A provider that cannot run anything asynchronously must say so. The demand is made at the
        ///     terminal and not when <c>UpdateEntity</c> is called, so a synchronous provider still
        ///     supports the synchronous terminals — which the tests above rely on.
        /// </summary>
        [TestMethod]
        public async Task Update_fluent_api_async_terminals_reject_a_synchronous_provider()
        {
            var provider = new ExpressionCapturingQueryProvider();

            var fromExecute = await Assert.ThrowsAsync<InvalidOperationException>(
                () => provider.UpdateEntity<Asset>()
                              .Set(x => x.Description, () => "Check")
                              .Key(x => x.ItemId, () => "123")
                              .ExecuteAsync());
            StringAssert.Contains(fromExecute.Message, "does not support asynchronous");

            var fromOutput = await Assert.ThrowsAsync<InvalidOperationException>(
                () => provider.UpdateEntity<Asset>()
                              .Set(x => x.Description, () => "Check")
                              .Key(x => x.ItemId, () => "123")
                              .Output(x => x.SerialNumber)
                              .ExecuteDictionaryAsync());
            StringAssert.Contains(fromOutput.Message, "does not support asynchronous");
        }

        [TestMethod]
        public void Insert_fluent_api_without_output_emits_the_standard_insert_call()
        {
            var provider = new ExpressionCapturingQueryProvider();

            provider.InsertEntity<Person>()
                    .Value(x => x.Age, () => 42)
                    .Value(x => x.FirstName, () => "John")
                    .Execute();

            var insertCall = provider.CapturedExpression as MethodCallExpression;
            Assert.IsNotNull(insertCall);
            Assert.AreEqual(nameof(QueryExtensions.Insert), insertCall.Method.Name);
            Assert.AreEqual(typeof(int), insertCall.Type);

            SqlAssert.Captured(provider.CapturedExpression,
                @"
INSERT INTO dbo.Person (AGE, FRST_NM)
VALUES (@p0, @p1)");
        }

        [TestMethod]
        public void Insert_fluent_api_with_multiple_outputs_preserves_aliases_and_row_image()
        {
            var provider = new ExpressionCapturingQueryProvider();

            provider.InsertEntity<Person>()
                    .Value(x => x.Age, () => 42)
                    .Value(x => x.FirstName, () => "John")
                    .Output(x => x.Id)
                    .Output(x => x.FirstName)
                    .ExecuteDictionary();

            var insert = (SqlInsertExpression)ConvertExpressionToSqlExpression(provider.CapturedExpression, out _);
            CollectionAssert.AreEqual(new[] { "Id", "FirstName" }, insert.Outputs.Select(x => x.Alias).ToArray());
            Assert.IsTrue(insert.Outputs.All(x =>
                ((SqlOutputColumnExpression)x.ColumnExpression).Source == SqlOutputSource.Inserted));
            Assert.AreEqual(typeof(Dictionary<string, object>), provider.CreatedQueryElementType);

            SqlAssert.Captured(provider.CapturedExpression,
                @"
INSERT INTO dbo.Person (AGE, FRST_NM)
OUTPUT inserted.ID AS Id, inserted.FRST_NM AS FirstName
VALUES (@p0, @p1)");
        }

        [TestMethod]
        public void Insert_fluent_api_produces_a_stable_cache_key()
        {
            var keyProvider = new ExpressionCacheKeyProvider();

            Assert.AreEqual(keyProvider.GetCacheKey(BuildInsert()), keyProvider.GetCacheKey(BuildInsert()));

            Expression BuildInsert()
            {
                var provider = new ExpressionCapturingQueryProvider();
                provider.InsertEntity<Person>()
                        .Value(x => x.Age, () => 42)
                        .Value(x => x.FirstName, () => "John")
                        .Execute();
                return provider.CapturedExpression;
            }
        }

        [TestMethod]
        public async Task Insert_fluent_api_async_terminals_use_the_expected_execution_shapes()
        {
            using var cts = new CancellationTokenSource();
            var affectedProvider = new AsyncExpressionCapturingQueryProvider { AffectedRows = 1 };

            var affected = await affectedProvider.InsertEntity<Person>()
                                                 .Value(x => x.FirstName, () => "John")
                                                 .ExecuteAsync(cts.Token);

            Assert.AreEqual(1, affected);
            Assert.AreEqual(typeof(Task<int>), affectedProvider.RequestedResultType);
            Assert.AreEqual(cts.Token, affectedProvider.CapturedCancellationToken);

            var outputProvider = new AsyncExpressionCapturingQueryProvider();
            outputProvider.OutputRows.Add(new Dictionary<string, object> { ["Id"] = 7 });
            var rows = await outputProvider.InsertEntity<Person>()
                                           .Value(x => x.FirstName, () => "John")
                                           .Output(x => x.Id)
                                           .ExecuteDictionaryAsync(cts.Token);

            Assert.AreEqual(7, rows[0]["Id"]);
            Assert.AreEqual(typeof(IAsyncEnumerable<Dictionary<string, object>>), outputProvider.RequestedResultType);
            Assert.AreEqual(cts.Token, outputProvider.CapturedCancellationToken);
            Assert.IsTrue(outputProvider.EnumeratorWasDisposed);
        }

        [TestMethod]
        public async Task InsertAsync_query_api_submits_the_same_insert_expression_shapes()
        {
            var affectedProvider = new AsyncExpressionCapturingQueryProvider { AffectedRows = 1 };
            var affectedQuery = new Queryable<Person>(affectedProvider);
            var affected = await affectedQuery.InsertAsync(() => new Person { FirstName = "John" });

            Assert.AreEqual(1, affected);
            Assert.AreEqual(nameof(QueryExtensions.Insert), ((MethodCallExpression)affectedProvider.CapturedExpression).Method.Name);

            var outputProvider = new AsyncExpressionCapturingQueryProvider();
            outputProvider.OutputRows.Add(new Dictionary<string, object> { ["Id"] = 8 });
            var outputQuery = new Queryable<Person>(outputProvider);
            var rows = await outputQuery.InsertAsync(
                () => new Person { FirstName = "John" },
                x => new object[] { x.Id });

            Assert.AreEqual(8, rows[0]["Id"]);
            Assert.AreEqual(nameof(QueryExtensions.Insert), ((MethodCallExpression)outputProvider.CapturedExpression).Method.Name);
        }

        /// <summary>
        ///     <para>
        ///         The ORM fluent delete. Its terminal must submit the same
        ///         <c>QueryExtensions.Delete</c> method-call AST as the engine's query-based API, so the
        ///         expected SQL here is the one <c>Delete_query_single_table</c> already asserts.
        ///     </para>
        /// </summary>
        [TestMethod]
        public void Delete_fluent_api_emits_the_standard_delete_call()
        {
            var provider = new ExpressionCapturingQueryProvider();

            provider.DeleteEntity<Asset>()
                    .Key(x => x.ItemId, () => "123")
                    .Execute();

            var deleteCall = provider.CapturedExpression as MethodCallExpression;
            Assert.IsNotNull(deleteCall, "The ORM facade must submit a standard method-call expression.");
            Assert.AreEqual(nameof(QueryExtensions.Delete), deleteCall.Method.Name);
            Assert.AreEqual(typeof(QueryExtensions), deleteCall.Method.DeclaringType);

            SqlAssert.Captured(provider.CapturedExpression,
                @"
DELETE t1
FROM Asset AS t1
WHERE (t1.ItemId = @p0)");
        }

        /// <summary>
        ///     A delete reports <see cref="int"/> — the affected-row count it returns. Every consumer is
        ///     entitled to read <see cref="Expression.Type"/>, and the ones that build on top of it
        ///     (here, <see cref="Expression.Lambda(Expression, ParameterExpression[])"/>) throw when it
        ///     is missing.
        /// </summary>
        [TestMethod]
        public void Delete_fluent_api_reports_int_as_its_type()
        {
            var provider = new ExpressionCapturingQueryProvider();

            provider.DeleteEntity<Asset>()
                    .Key(x => x.ItemId, () => "123")
                    .Execute();

            Assert.AreEqual(typeof(int), provider.CapturedExpression.Type,
                "A delete returns the affected-row count.");

            var lambda = Expression.Lambda(provider.CapturedExpression);
            Assert.AreEqual(typeof(int), lambda.ReturnType,
                "The node must be usable anywhere the LINQ contract requires a Type.");
        }

        /// <summary>
        ///     Each key selector is written against its own parameter, so building the predicate has to
        ///     rebind them onto one — and chaining keys has to narrow the delete, not widen it.
        /// </summary>
        [TestMethod]
        public void Delete_fluent_api_combines_multiple_keys_with_and()
        {
            var provider = new ExpressionCapturingQueryProvider();

            provider.DeleteEntity<Asset>()
                    .Key(x => x.ItemId, () => "123")
                    .Key(x => x.SerialNumber, () => "SN-1")
                    .Execute();

            var deleteCall = (MethodCallExpression)provider.CapturedExpression;
            var predicate = (Expression<Func<Asset, bool>>)((UnaryExpression)deleteCall.Arguments[1]).Operand;

            Assert.AreEqual(1, predicate.Parameters.Count,
                "The standard Delete predicate must have exactly its required entity parameter.");
            Assert.AreEqual(ExpressionType.AndAlso, predicate.Body.NodeType,
                "Multiple keys must narrow the delete.");
            Assert.IsTrue(predicate.Compile()(new Asset { ItemId = "123", SerialNumber = "SN-1" }));
            Assert.IsFalse(predicate.Compile()(new Asset { ItemId = "123", SerialNumber = "SN-2" }));

            SqlAssert.Captured(provider.CapturedExpression,
                @"
DELETE t1
FROM Asset AS t1
WHERE ((t1.ItemId = @p0) AND (t1.SerialNumber = @p1))");
        }

        /// <summary>
        ///     Running the same fluent delete twice must produce the same compiled-query cache key, or
        ///     the query is recompiled on every execution and the cache grows an entry per call.
        /// </summary>
        [TestMethod]
        public void Delete_fluent_api_produces_a_stable_cache_key()
        {
            var keyProvider = new ExpressionCacheKeyProvider();

            Assert.AreEqual(
                keyProvider.GetCacheKey(BuildDelete()),
                keyProvider.GetCacheKey(BuildDelete()),
                "Two identical fluent deletes must share a cache key.");

            Expression BuildDelete()
            {
                var provider = new ExpressionCapturingQueryProvider();
                provider.DeleteEntity<Asset>()
                        .Key(x => x.ItemId, () => "123")
                        .Execute();
                return provider.CapturedExpression;
            }
        }

        /// <summary>
        ///     A delete is always a non-query, so its async terminal asks the provider for the
        ///     affected-row count as a <c>Task&lt;int&gt;</c> — and submits the same expression the
        ///     synchronous terminal does, or the two spellings compile to two cache entries.
        /// </summary>
        [TestMethod]
        public async Task Delete_fluent_api_execute_async_asks_for_the_affected_row_count()
        {
            using var cts = new CancellationTokenSource();
            var keyProvider = new ExpressionCacheKeyProvider();

            var sync = new ExpressionCapturingQueryProvider();
            sync.DeleteEntity<Asset>()
                .Key(x => x.ItemId, () => "123")
                .Execute();

            var async = new AsyncExpressionCapturingQueryProvider { AffectedRows = 3 };
            var affected = await async.DeleteEntity<Asset>()
                                      .Key(x => x.ItemId, () => "123")
                                      .ExecuteAsync(cts.Token);

            Assert.AreEqual(3, affected);
            Assert.AreEqual(typeof(Task<int>), async.RequestedResultType,
                "A delete must be requested as a non-query.");
            Assert.AreEqual(cts.Token, async.CapturedCancellationToken);
            Assert.AreEqual(
                keyProvider.GetCacheKey(sync.CapturedExpression),
                keyProvider.GetCacheKey(async.CapturedExpression),
                "Awaiting a delete must not change the expression it submits.");
        }

        /// <summary>
        ///     The async demand is made at the terminal and not when <c>DeleteEntity</c> is called, so a
        ///     synchronous provider still supports <c>Execute</c> — which the tests above rely on.
        /// </summary>
        [TestMethod]
        public async Task Delete_fluent_api_async_terminal_rejects_a_synchronous_provider()
        {
            var provider = new ExpressionCapturingQueryProvider();

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => provider.DeleteEntity<Asset>()
                              .Key(x => x.ItemId, () => "123")
                              .ExecuteAsync());
            StringAssert.Contains(exception.Message, "does not support asynchronous");
        }

        /// <summary>
        ///     Stands in for a real provider so the expression the fluent builder produces can be
        ///     translated without a database. The unit-test <see cref="QueryProvider"/> throws from
        ///     <c>Execute</c>, which would hide the expression under test.
        /// </summary>
        private sealed class ExpressionCapturingQueryProvider : IQueryProvider
        {
            public Expression CapturedExpression { get; private set; }

            public Type CreatedQueryElementType { get; private set; }

            public IQueryable CreateQuery(Expression expression)
            {
                this.CapturedExpression = expression;
                return new Queryable(this, expression);
            }

            public IQueryable<TElement> CreateQuery<TElement>(Expression expression)
            {
                this.CapturedExpression = expression;
                this.CreatedQueryElementType = typeof(TElement);
                return Enumerable.Empty<TElement>().AsQueryable();
            }

            public object Execute(Expression expression)
            {
                this.CapturedExpression = expression;
                return null;
            }

            public TResult Execute<TResult>(Expression expression)
            {
                this.CapturedExpression = expression;
                return default;
            }
        }

        /// <summary>
        ///     The asynchronous counterpart, standing in for <c>OrmQueryProvider</c>. Records what the
        ///     terminal asked for and serves canned results, so the async path can be asserted without a
        ///     database. Note <c>ExecuteAsync</c> returns <c>TResult</c> itself, not a task wrapping it
        ///     — <c>TResult</c> <em>is</em> the <c>Task</c> or the <c>IAsyncEnumerable</c>.
        /// </summary>
        private sealed class AsyncExpressionCapturingQueryProvider : IAsyncQueryProvider
        {
            public Expression CapturedExpression { get; private set; }

            public Type RequestedResultType { get; private set; }

            public CancellationToken CapturedCancellationToken { get; private set; }

            public bool EnumeratorWasDisposed { get; private set; }

            public int AffectedRows { get; set; }

            public List<Dictionary<string, object>> OutputRows { get; } = new List<Dictionary<string, object>>();

            public TResult ExecuteAsync<TResult>(Expression expression, CancellationToken cancellationToken = default)
            {
                this.CapturedExpression = expression;
                this.RequestedResultType = typeof(TResult);
                this.CapturedCancellationToken = cancellationToken;

                if (typeof(TResult) == typeof(Task<int>))
                    return (TResult)(object)Task.FromResult(this.AffectedRows);

                if (typeof(TResult) == typeof(IAsyncEnumerable<Dictionary<string, object>>))
                    return (TResult)(object)this.YieldOutputRows();

                throw new InvalidOperationException(
                    $"The update terminal asked for '{typeof(TResult)}', which no execution path serves.");
            }

            private async IAsyncEnumerable<Dictionary<string, object>> YieldOutputRows()
            {
                try
                {
                    foreach (var row in this.OutputRows)
                    {
                        await Task.Yield();
                        yield return row;
                    }
                }
                finally
                {
                    this.EnumeratorWasDisposed = true;
                }
            }

            public IQueryable CreateQuery(Expression expression) => throw new NotSupportedException();

            public IQueryable<TElement> CreateQuery<TElement>(Expression expression) => throw new NotSupportedException();

            public object Execute(Expression expression) => throw new NotSupportedException();

            public TResult Execute<TResult>(Expression expression) => throw new NotSupportedException();
        }
    }
}
