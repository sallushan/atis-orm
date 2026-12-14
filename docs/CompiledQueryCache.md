# Compiled-query cache

The first time a query runs, the ORM turns the LINQ expression into SQL and a compiled query. That is
the slow part. The result is stored in a cache, so the next run of the same query only has to read
the new values and run the SQL.

The cache is shared by every context of the same configuration type. It lives as long as the process.

## The cache key

The key is **text that describes the whole expression tree**. Two trees get the same text only if
they must share one compiled query. Different queries can never get the same key, and the cache
compares the full text, not a short number.

What goes into the key:

| In the tree | In the key |
|---|---|
| A literal, such as `x.Status == 3` | Its **type and value**. `== 3` and `== 4` are two entries, because the value is frozen into the compiled query. |
| A captured variable, such as `x.Status == status` | Its **identity only**: the closure type, the name and the member type. The value is left out, because it is read again on every run. |
| A named parameter (`SqlParam.Create`) | Its name. The value is left out. |
| Anything else (method calls, members, operators, lambdas) | Every part of its shape. |

Types and members are written as small numbers from a table that lives in the process. The same
member gets the same number for as long as the process runs, which is all an in-process cache needs.
The text is not meant to be read by people.

### Variables that look the same but are not

Each method gets its own closure class from the C# compiler, so two methods that capture a variable
with the same name still get two keys:

```csharp
Table1 Method1() { var spec1 = new Spec(true);  return db.Table1.Where(x => spec1.IsSatisfiedBy(x)).First(); }
Table1 Method2() { var spec1 = new Spec(false); return db.Table1.Where(x => spec1.IsSatisfiedBy(x)).First(); }
```

These are two entries, each with its own SQL.

### Constants that are not plain values

Numbers, strings, enums, dates, `Guid`, `Type` and `byte[]` can be written as text. A query
source (an `IQueryable` or its provider) adds no shape of its own.

Any other object placed directly in a tree, for example `Expression.Constant(new MyRules())` in a
hand-built tree, cannot be written as text. Such a query still **runs, but it is not cached**. It is
compiled again on every run. Use a captured variable instead.

## The rule for specifications

A captured variable is identified by where it is, not by what is inside it. So this is a **contract**:

> A specification's `ToExpression()` must give the same shape for every instance that reaches the
> same call site.

This breaks it:

```csharp
Table1 Method(bool ignore)
{
    var spec1 = new Specification(ignoreSomething: ignore);
    return db.Table1.Where(x => spec1.IsSatisfiedBy(x)).FirstOrDefault();
}

Method(true);    // compiled and cached with ignoreSomething = true
Method(false);   // same closure class, same variable, same key: it runs the first SQL
```

Nothing checks this at run time. A value that changes the **shape** of the SQL must not hide in a
captured object. Values that only change a **parameter** are fine, because the engine reads them again on
every run. Write `x.Field == ignoreFlag` in the query, or build two different specifications.

## Limits

An entry that is removed is simply compiled again the next time its query runs.

| Option | Default | Meaning |
|---|---|---|
| `IdleLifetime` | 24 hours | A query not run for this long is dropped. `Timeout.InfiniteTimeSpan` turns it off. |
| `MaxEntries` | 10,000 | When the cache grows past this, the queries run longest ago are dropped until it is at 90 %. Zero or less turns it off. |

Every entry remembers when it last ran. Nothing runs on a timer. The check happens only when a
query is added (a cache miss), by one thread at a time. A cache hit reads one timestamp and writes it
back at most once every 10 ms.

To change the limits, register your own `CompiledQueryCacheOptions` from a context extension before
the core services are added (the core registration only fills in what is missing).

## Cost

Measured on one mid-sized query (`Where` with `&&`/`||`, `OrderBy`, `Select` with two columns, `Take`):

| | Time per execution |
|---|---|
| Old key (32-bit hash) | about 0.8 µs |
| New key (text, 465 characters) | about 1.3 µs to build, plus about 0.1 µs for the dictionary lookup (hash and full compare of the text) |

The extra 0.6 µs or so is paid on every execution, hits included. The database round trip next to it is
about 150-250 µs.
