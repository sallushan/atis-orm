namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    [TestClass]
    public class SpecificationTests : TestBase
    {

        [TestMethod]
        public void Specification_instance_created_before_query()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<Student>();
                var specification = new StudentIsAdultSpecification();
                var q = students.Where(x => specification.IsSatisfiedBy(x));
                return q;
            },
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship
FROM Student AS t1
WHERE (t1.Age >= @p0)");
        }

        [TestMethod]
        public void Specification_instance_created_within_query()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<Student>();
                var q = students.Where(x => new StudentIsAdultSpecification().IsSatisfiedBy(x));
                return q;
            },
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship
FROM Student AS t1
WHERE (t1.Age >= @p0)");
        }

        [TestMethod]
        public void Specification_with_parameter_outer_query_LambdaParameter_with_column_passed_in_specification_constructor_should_replace_Specification_expression_property_with_outer_query_column()
        {
            SqlAssert.Query(db =>
            {
                var invoices = db.CreateQuery<Invoice>();

                var q = invoices.Where(x => new InvoiceIsDueOnGivenDateSpecification(x.InvoiceDate).IsSatisfiedBy(x))
                .Where(x => !new CustomerIsInvalidSpecification().IsSatisfiedBy(x.NavCustomer()));
                return q;
            },
                @"
SELECT t1.RowId AS RowId, t1.InvoiceId AS InvoiceId, t1.InvoiceDate AS InvoiceDate, t1.Description AS Description, t1.CustomerId AS CustomerId, t1.DueDate AS DueDate
FROM Invoice AS t1
INNER JOIN Customer AS NavCustomer2 ON (NavCustomer2.RowId = t1.CustomerId)
WHERE (t1.DueDate >= t1.InvoiceDate) AND NOT ((NavCustomer2.Status = @p0) OR (NavCustomer2.Status = @p1))");
        }

    }
}
