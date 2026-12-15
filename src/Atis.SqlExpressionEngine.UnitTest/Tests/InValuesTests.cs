namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    [TestClass]
    public class InValuesTests : TestBase
    {

        [TestMethod]
        public void Direct_array_variable_Contains_should_be_translated_to_In_SQL_operator()
        {
            SqlAssert.Query(db =>
            {
                var values = new[] { "HR", "Finance" };
                var employees = db.CreateQuery<Employee>();
                var q = employees.Where(x => values.Contains(x.Department));
                return q;
            },
                @"
SELECT t1.RowId AS RowId, t1.EmployeeId AS EmployeeId, t1.Name AS Name, t1.Department AS Department, t1.ManagerId AS ManagerId
FROM Employee AS t1
WHERE t1.Department IN (@p0_1, @p0_2)");
        }

        [TestMethod]
        public void Inline_array_Contains_should_be_translated_to_In_SQL_operator()
        {
            SqlAssert.Query(db =>
            {
                var employees = db.CreateQuery<Employee>();
                var q = employees.Where(x => new[] { "HR", "Finance" }.Contains(x.Department));
                return q;
            },
                @"
SELECT t1.RowId AS RowId, t1.EmployeeId AS EmployeeId, t1.Name AS Name, t1.Department AS Department, t1.ManagerId AS ManagerId
FROM Employee AS t1
WHERE t1.Department IN (@p0, @p1)");
        }

        [TestMethod]
        public void Nested_object_member_Contains_should_be_translated_to_In_SQL_operator()
        {
            SqlAssert.Query(db =>
            {
                var obj = new { Departments = new[] { "HR", "Finance" } };
                var employees = db.CreateQuery<Employee>();
                var q = employees.Where(x => obj.Departments.Contains(x.Department));
                return q;
            },
                @"
SELECT t1.RowId AS RowId, t1.EmployeeId AS EmployeeId, t1.Name AS Name, t1.Department AS Department, t1.ManagerId AS ManagerId
FROM Employee AS t1
WHERE t1.Department IN (@p0_1, @p0_2)");
        }

        [TestMethod]
        public void Inline_array_Any_Y_Equals_X_should_be_translated_to_In_SQL_operator()
        {
            SqlAssert.Query(db =>
            {
                var employees = db.CreateQuery<Employee>();
                var q = employees.Where(x => new[] { "HR", "Finance" }.Any(y => y == x.Department));
                return q;
            },
                @"
SELECT t1.RowId AS RowId, t1.EmployeeId AS EmployeeId, t1.Name AS Name, t1.Department AS Department, t1.ManagerId AS ManagerId
FROM Employee AS t1
WHERE t1.Department IN (@p0, @p1)");
        }


        [TestMethod]
        public void Nested_object_member_Any_Y_Equals_X_should_be_translated_to_In_SQL_operator()
        {
            SqlAssert.Query(db =>
            {
                var obj = new { RowIds = new[] { new Guid("34878994-7241-4ebb-870f-186a9494f7c1"), new Guid("6a8844fa-66ba-4319-8b8a-d9b03787b512") } };
                var employees = db.CreateQuery<Employee>();
                var q = employees.Where(x => obj.RowIds.Any(y => y == x.RowId));
                return q;
            },
                @"
SELECT t1.RowId AS RowId, t1.EmployeeId AS EmployeeId, t1.Name AS Name, t1.Department AS Department, t1.ManagerId AS ManagerId
FROM Employee AS t1
WHERE t1.RowId IN (@p0_1, @p0_2)");
        }


        [TestMethod]
        public void Direct_array_variable_Any_Y_Equals_X_should_be_translated_to_In_SQL_operator()
        {
            SqlAssert.Query(db =>
            {
                var departments = new[] { "HR", "Finance" };
                var employees = db.CreateQuery<Employee>();
                var q = employees.Where(x => departments.Any(y => y == x.Department));
                return q;
            },
                @"
SELECT t1.RowId AS RowId, t1.EmployeeId AS EmployeeId, t1.Name AS Name, t1.Department AS Department, t1.ManagerId AS ManagerId
FROM Employee AS t1
WHERE t1.Department IN (@p0_1, @p0_2)");
        }


        [TestMethod]
        public void Nested_object_member_Any_X_Equals_Y_should_be_translated_to_In_SQL_operator()
        {
            SqlAssert.Query(db =>
            {
                var obj = new { Departments = new[] { "HR", "Finance" } };
                var employees = db.CreateQuery<Employee>();
                var q = employees.Where(x => obj.Departments.Any(y => x.Department == y));
                return q;
            },
                @"
SELECT t1.RowId AS RowId, t1.EmployeeId AS EmployeeId, t1.Name AS Name, t1.Department AS Department, t1.ManagerId AS ManagerId
FROM Employee AS t1
WHERE t1.Department IN (@p0_1, @p0_2)");
        }


        [TestMethod]
        public void Direct_array_variable_Any_X_Equals_Y_should_be_translated_to_In_SQL_operator()
        {
            SqlAssert.Query(db =>
            {
                var departments = new[] { "HR", "Finance" };
                var employees = db.CreateQuery<Employee>();
                var q = employees.Where(x => departments.Any(y => x.Department == y));
                return q;
            },
                @"
SELECT t1.RowId AS RowId, t1.EmployeeId AS EmployeeId, t1.Name AS Name, t1.Department AS Department, t1.ManagerId AS ManagerId
FROM Employee AS t1
WHERE t1.Department IN (@p0_1, @p0_2)");
        }
    }
}
