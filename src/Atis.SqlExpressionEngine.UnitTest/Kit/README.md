# How to write a test (prototype)

There are two kinds of test. Pick by one question: **does it need a real database?**

## 1. Translation test (no database)

Say what query you wrote and what SQL you expect.

```csharp
[TestClass]
public class OrderingTests
{
    [TestMethod]
    public void OrderBy_sorts_ascending()
    {
        SqlAssert.Query(db => db.CreateQuery<Employee>().OrderBy(x => x.EmployeeId).Select(x => x.EmployeeId),
            "SELECT t1.EmployeeId AS Col1 FROM Employee AS t1 ORDER BY t1.EmployeeId ASC");
    }
}
```

- The query runs against **every dialect** (base, SQL Server, and later PostgreSQL). You write one string.
- If a dialect really produces different SQL, give that dialect its own string:
  `SqlAssert.Query(query, "base sql", sqlServer: "sql server sql")`.
  A dialect with no string of its own must produce the base string exactly. That is a check, not a skip.
- Whitespace and identifier quoting (`[Employee]` vs `Employee`) are ignored. Quoting is tested in each provider's own tests.
- Constants become parameters, so write `@p0`, not the number.
- A terminal call works too: `db => db.CreateQuery<Employee>().Single()`.
- Do not put provider-specific functions here (`ToUpper` is `ToUpper(...)` in the base dialect). Those belong in the provider's tests.

## 2. Database test

Inherit `DbTestBase` and use `Db`.

```csharp
[TestClass]
public class MyTests : DbTestBase
{
    [TestMethod]
    public void Counts_the_seed_rows() => Assert.AreEqual(25, Db.CreateQuery<Employee>().Count());
}
```

- No connection string, no setup call, no rollback wrapper. Each test runs in a transaction that is rolled back.
- Which database it runs on comes from the environment: `ATIS_TEST_PROVIDER` (default `SqlServer`) and
  `ATIS_TEST_CONNECTION` (the server connection string). The test never names a provider.
- Tests whose subject is committing do not inherit this base class.

## Which dialect-specific tests go where

| Question | Goes in |
|---|---|
| Same SQL (or a small known difference) on every dialect | Translation test, `SqlAssert.Query` |
| Only one provider renders it (functions, quoting, special syntax) | That provider's own test project |
| Needs rows, transactions, materialization | Database test, `DbTestBase` |
