# Global query filters

A global query filter is a condition that is added to **every** query on an entity, without the
caller writing it. The usual uses are soft delete (`IsDeleted = 0`) and tenant isolation
(`TenantId = current tenant`).

These filters are **permanent**. There is no way to switch one off for a single query.
(A switchable filter was considered and left out on purpose. See "Not built".)

## Registering a filter

Register it in `OnModelCreating`, on the model builder:

```csharp
protected override void OnModelCreating(ModelBuilder mb)
{
    mb.QueryFilter<Employee>(e => e.IsActive);
    mb.QueryFilter<ITenantOwned>(e => e.TenantId == SqlContext.Get<int>("TenantId"));
}
```

A filter on a base class or an interface applies to every entity that inherits or implements it.
Several filters on one entity are joined with AND.

### Why the model, and not the configuration

The compiled-query cache is shared by every context of the same configuration type. Its key is
made from the expression the caller wrote. If two contexts had different filters, one could get
the other's SQL from the cache. The model is built once per configuration type, so a filter on
the model is the same for everyone who shares that cache.

## Where filters apply

Everywhere an entity table is read or changed through a query:

| Place | Result |
|---|---|
| `CreateQuery<T>()` and any query built on it | filtered |
| Joins, `Any`, `Count`, subqueries | filtered |
| `LeftJoin` / `RightJoin` / `FullOuterJoin` | the filter goes inside the joined table, so a LEFT JOIN still keeps the left rows |
| Navigation properties and child collections | filtered |
| LINQ `Update` and `Delete` | filtered. A hidden row is never changed |
| `UpdateEntity` / `DeleteEntity` (fluent) | filtered |
| `SaveEntity` update or delete of a hidden row | changes nothing, so it throws `ConcurrencyViolationException` (the ORM's normal "0 rows" error) |
| `SaveEntity` insert, `InsertEntity` | **not filtered.** You may insert a row the filter would hide |
| The read-back after a save | **not filtered.** It must find the row that was just written, even if that row is now hidden |

## Values that change per request

A filter is translated once and its SQL is cached. So a value in a filter must be something that is
read again on every execution. These are allowed:

- columns of the row,
- `SqlContext.Get<T>("key")`,
- contextual members (`ModelBuilder.ContextualValue`, `[ContextualValue]`), even through a captured object,
- `const` and `static readonly` fields.

These are refused when the model is built, with a message that names the filter:

- captured local variables,
- captured members with no contextual mark,
- mutable statics,
- `DateTime.UtcNow` and similar.

Refusing them is the point. A frozen value would be baked into the cached SQL and then used for
every later caller, which is how a tenant filter leaks.

## How it works

`QueryFilterPreprocessor` is the last entry in `OrmExpressionPreprocessorProvider`. It runs after
all the others, so tables created by navigations are already visible. It wraps each unfiltered
`QueryRootExpression` as `Where(root.AsFiltered(), filter)`. The `IsFiltered` mark stops the next
pass from adding the filter again. Preprocessing runs only on a cache miss, and its result is cached
with the query.

Model-level checks happen once, when the model is built (`ValidateQueryFilters`). A bad filter stops
the context from starting.

## Known limits

- Two filters that navigate into each other's tables loop until the 50-pass preprocessing limit and
  throw `PreprocessingThresholdExceededException`. The message does not say which filters.
- A filter cannot be switched off. Use plain SQL, or a different context type, for code that
  must see hidden rows.

## Cost

Measured on this machine (SQL Server local, one `Where` + `LEFT JOIN`, two filters, numbers noisy
by about 30 %):

| | no filters | 2 filters |
|---|---|---|
| Cache miss (preprocess + translate) | about 170-320 µs | about 220-400 µs (roughly +50 to +100 µs) |
| Cache hit, client side only | about 11-12 µs | about 17-19 µs (about +6 µs) |

With no filters registered, `QueryFilterPreprocessor` returns at once, so the cost is zero.
The extra cost on a cache hit is the longer parameter list and the derived tables the engine writes.
It is small next to the database round trip (about 150-250 µs in the same runs).

## Not built

- Switchable filters (`IgnoreFilter("name")`), scope-level disable, nesting counts. A switch would
  have to become part of the cache key, or a cache hit would return SQL with the wrong filters. This
  was left for a centralized filtering point in `CreateQuery<T>` that the owner plans separately.
