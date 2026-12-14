# Choosing the ADO.NET SQL Server client

`Atis.Orm.SqlServer` works with **both** SQL Server clients:

- `System.Data.SqlClient` — the legacy, deprecated provider
- `Microsoft.Data.SqlClient` — the actively maintained one

Nothing in the assembly binds either type directly. Connections, commands and parameters are all
created through `System.Data.Common.DbProviderFactory`, so the client is a configuration choice
rather than a compile-time fact.

---

## The default

`Atis.Orm` and `Atis.Orm.SqlServer` multi-target `netstandard2.0` and `net10.0`, and each leg carries a
working default so `UseSqlServer(connectionString)` needs no extra setup:

```csharp
protected override void OnConfiguring(DataContextConfiguration config)
    => config.UseSqlServer(connectionString);   // whichever client this TFM defaults to
```

| Leg | Default client |
|---|---|
| `net10.0` | Microsoft.Data.SqlClient 8.0.0 |
| `netstandard2.0` | System.Data.SqlClient 4.9.0 (legacy, deprecated) |

The legs differ because **only the `net10.0` and `net462` builds of Microsoft.Data.SqlClient 8.x contain a
client.** The package also lists a `netstandard2.0` file, but it is a 92 KB compile-time stub, not an
implementation: referenced from a `netstandard2.0` library and run on .NET 8 (the case that was tried),
`SqlClientFactory.Instance` is `null`, so a zero-config default built on it would fail at run time. This
was checked by running the `netstandard2.0` build on .NET 8 against SQL Server. The `netstandard2.0` leg
therefore keeps `System.Data.SqlClient`, which that same run showed working; see [Overriding it](#overriding-it) to
pin the maintained client. (The 6.x line had no `netstandard2.0` asset at all; 5.2.x was the last line
that shipped a working one.)

`net10.0` also pins `Microsoft.Bcl.Cryptography` 10.0.16: SqlClient 8.0.0 depends on 10.0.15, which has a
known high severity advisory (GHSA-jhxf-6qff-p2jg). The pin is a floor and can go once SqlClient raises
its own minimum.

---

## Which leg does my project get?

NuGet gives a project the closest build it can use:

| Your target framework | Leg resolved | Default client | Async connection close |
|---|---|---|---|
| `net10.0` and later | `lib/net10.0` | Microsoft.Data.SqlClient 8.0.0 | real `CloseAsync`/`DisposeAsync` |
| `net8.0`, `net9.0`, `net6.0`, `net7.0`, `netcoreapp3.1` | `lib/netstandard2.0` | System.Data.SqlClient 4.9.0 | falls back to sync `Close()` |
| `net472`, `net48` (.NET Framework) | `lib/netstandard2.0` | System.Data.SqlClient 4.9.0 | falls back to sync `Close()` |
| `net461` – `net471` | `lib/netstandard2.0` | System.Data.SqlClient 4.9.0 | falls back to sync `Close()` |
| `netstandard2.0` libraries | `lib/netstandard2.0` | System.Data.SqlClient 4.9.0 | falls back to sync `Close()` |

The table follows from the package contents. It was last checked by restoring real consumer projects
when the library still had a `net8.0` leg; it has not been re-run for `net10.0`.

**`net9.0` and everything older get the conservative leg.** NuGet will not hand a `net10.0` asset to a
`net9.0` or lower project, so these runtimes fall back to `netstandard2.0` even though they could
support more. In practice that means `CloseConnectionAsync` completes synchronously, and the default
client is the deprecated one. The client is easy to fix — see [Overriding it](#overriding-it) — the
async fallback is not. This was judged acceptable because these runtimes are past end of support
(netcoreapp3.1 Dec 2022, net7.0 May 2024, net6.0 Nov 2024, net8.0 and net9.0 Nov 2026) and `net10.0` is
the only current LTS. A separate `net8.0` leg was dropped on purpose: no test would run it, and it
would serve only runtimes that are out of support.

> ### Why not a `netstandard2.1` leg?
>
> `netstandard2.1` is compatible with everything from `netcoreapp3.0` through `net10.0`, so it looks like
> a way to light up the async paths for the older runtimes too. It was rejected when the client was on
> 6.x, because MDS 6.x could not be referenced from a `netstandard2.1` project: NuGet silently fell back
> to the *.NET Framework* asset and the build broke (`NU1701`, then `CS0234`), capping such a leg at MDS
> 5.2.2.
>
> MDS 8.x does not change that: its `netstandard2.0` file is the same kind of compile-time stub, so a
> `netstandard2.1` leg still has no working zero-config client above 5.2.2, and it would only help
> runtimes that are out of support. It is not worth a third build and pack leg.

**`net472` is the practical .NET Framework floor.** `net461` restores, and this is exactly the reach the
library has always had, but consuming a `netstandard2.0` package from .NET Framework below 4.7.2 is
well known for needing binding redirects and `NETStandard.Library` shims. On 4.7.2+ that friction
largely disappears. .NET Framework is supported but not tested.

---

## Overriding it

Pass a `DbProviderFactory` to pin the client explicitly. This works on either leg — a
`netstandard2.0` consumer can opt into `Microsoft.Data.SqlClient`, and a `net10.0` consumer can stay on
the legacy provider — as long as the corresponding package is referenced by the application.

```csharp
config.UseSqlServer(connectionString, Microsoft.Data.SqlClient.SqlClientFactory.Instance);
config.UseSqlServer(connectionString, System.Data.SqlClient.SqlClientFactory.Instance);
```

This is the escape hatch for the older runtimes in the table above. A `net6.0` project that does not
want the deprecated client references `Microsoft.Data.SqlClient` itself: 5.2.x (the last line with a working client for
`net6.0`, `netstandard2.1` and `netstandard2.0`). It then pins it:

```csharp
// net6.0 project, with its own PackageReference to Microsoft.Data.SqlClient 5.2.2
config.UseSqlServer(connectionString, Microsoft.Data.SqlClient.SqlClientFactory.Instance);
```

Nothing in `Atis.Orm.SqlServer` binds a client type, so pinning one it was not built against is
supported — it only ever calls `DbProviderFactory.CreateConnection/CreateCommand/CreateParameter`.

## Supplying your own connection

When you hand the context a connection you own, the client is inferred from it, so commands and
parameters are built by the same provider. The context opens the connection when it needs to, and
never disposes it.

```csharp
var connection = new Microsoft.Data.SqlClient.SqlConnection(connectionString);
config.UseSqlServer(connection);                       // client inferred
config.UseSqlServer(connection, providerFactory: f);   // or state it outright
```

Inference tries `DbProviderFactories.GetFactory(connection)` first (available from `net8.0`), then
falls back to the convention every SQL Server client follows — a `SqlClientFactory.Instance` sitting
in the same namespace and assembly as the `SqlConnection`. If neither works it throws and tells you to
pass the factory.

---

## Why the client is not just another per-context option

The connection string is read **per scope** from `IDataContextServices`, so two contexts on different
databases happily share one cached service provider. The client cannot work that way.

`IDbParameterFactory` is a **singleton**, and compiled queries in the process-wide
`ICompiledQueryCacheProvider` capture it. Since a `Microsoft.Data.SqlClient.SqlCommand` refuses a
`System.Data.SqlClient.SqlParameter`, a shared provider handing out parameters from the wrong client
would fail at execution time.

So `SqlServerExtension` implements `IServiceProviderCacheKeyContributor` and contributes its
`DbProviderFactory` to the provider cache key: **configurations on different clients get different
root providers**, each with its own singletons and compiled-query cache. Configurations on the same
client still share one, because `SqlClientFactory.Instance` is itself a singleton. See
[ServiceProviderCachingAndModelLifetime.md](ServiceProviderCachingAndModelLifetime.md).

---

## Mixing clients in one process

Supported, with one caveat worth knowing: each distinct client means another cached root provider,
and therefore another `IOrmModel` whose `OnModelCreating` runs separately. That is usually what you
want when the two halves of an application genuinely talk to different databases; it is wasteful if
you only meant to use one client and configured the other by accident.
