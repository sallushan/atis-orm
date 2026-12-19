using System.Linq.Expressions;
using Atis.SqlExpressionEngine.ExpressionExtensions;
using Atis.SqlExpressionEngine.SqlExpressions;

namespace Atis.SqlExpressionEngine.Tests;

public class LinqToSqlBulkInsertConversionTests
{
    private static readonly EntityMetadata StagedPersonMapping = new(
        typeof(StagedPerson),
        new SqlTable("incoming_people", schema: "staging", database: null, server: null),
        [
            new TableColumn("incoming_age", nameof(StagedPerson.Age)),
            new TableColumn("incoming_name", nameof(StagedPerson.Name))
        ],
        new Dictionary<string, NavigationInfo>(),
        new Dictionary<string, LambdaExpression>());

    private static readonly EntityMetadata PersonMapping = new(
        typeof(Person),
        new SqlTable("people", schema: "hr", database: null, server: null),
        [
            new TableColumn("person_id", nameof(Person.Id)),
            new TableColumn("first_name", nameof(Person.FirstName)),
            new TableColumn("age_years", nameof(Person.Age))
        ],
        new Dictionary<string, NavigationInfo>(),
        new Dictionary<string, LambdaExpression>());

    [Fact]
    public void Convert_BulkInsert_KeepsDestinationMappingAndFilteredSourceProjection()
    {
        var people = new EnumerableQuery<StagedPerson>(new QueryRootExpression(typeof(StagedPerson)));
        var source = people.Where(person => person.Age > 18)
            .Select(person => new Person { Age = person.Age, Id = Guid.NewGuid(), FirstName = person.Name });
        var command = Expression.Call(typeof(QueryExtensions), nameof(QueryExtensions.BulkInsert),
            [typeof(Person)], source.Expression);

        var insert = Assert.IsType<SqlInsertIntoExpression>(
            LinqToSqlTestConverter.ConvertWithMappings(command, [StagedPersonMapping, PersonMapping]));

        Assert.Equal("hr", insert.SqlTable.Schema);
        Assert.Equal("people", insert.SqlTable.TableName);
        var destinationColumns = insert.TableColumns.ToDictionary(column => column.ModelPropertyName);
        Assert.Equal(3, destinationColumns.Count);
        Assert.Equal("age_years", destinationColumns[nameof(Person.Age)].DatabaseColumnName);
        Assert.Equal("person_id", destinationColumns[nameof(Person.Id)].DatabaseColumnName);
        Assert.Equal("first_name", destinationColumns[nameof(Person.FirstName)].DatabaseColumnName);

        var select = insert.SelectQuery;
        var from = select.FromSource;
        var sourceTable = Assert.IsType<SqlTableExpression>(from.QuerySource).SqlTable;
        Assert.Equal("staging", sourceTable.Schema);
        Assert.Equal("incoming_people", sourceTable.TableName);

        var where = Assert.IsType<SqlFilterClauseExpression>(select.WhereClause);
        var predicate = Assert.IsType<SqlBinaryExpression>(Assert.Single(where.FilterConditions).Predicate);
        Assert.Equal(SqlExpressionType.GreaterThan, predicate.NodeType);
        AssertColumn(predicate.Left, from.Alias, "incoming_age");
        Assert.Equal(18, Assert.IsType<SqlLiteralExpression>(predicate.Right).LiteralValue);

        Assert.Collection(select.SelectColumnCollection.SelectColumns,
            column =>
            {
                Assert.Equal(nameof(Person.Age), column.Alias);
                AssertColumn(column.ColumnExpression, from.Alias, "incoming_age");
            },
            column =>
            {
                Assert.Equal(nameof(Person.Id), column.Alias);
                Assert.IsType<SqlNewGuidExpression>(column.ColumnExpression);
            },
            column =>
            {
                Assert.Equal(nameof(Person.FirstName), column.Alias);
                AssertColumn(column.ColumnExpression, from.Alias, "incoming_name");
            });
    }

    private static void AssertColumn(SqlExpression expression, Guid alias, string columnName)
    {
        var column = Assert.IsType<SqlDataSourceColumnExpression>(expression);
        Assert.Equal(alias, column.DataSourceAlias);
        Assert.Equal(columnName, column.ColumnName);
    }

    private sealed record StagedPerson(int Age, string Name);

    private sealed class Person
    {
        public Guid Id { get; set; }
        public string FirstName { get; set; } = "";
        public int Age { get; set; }
    }
}
