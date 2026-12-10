# dispose-ownership-analyzer

A Roslyn analyzer that tracks who owns each `IDisposable` inside a method and across fields, and tells you
when a stream, `HttpResponseMessage` or `DbContext` is leaked, disposed twice, or disposed by someone who only borrowed it.

## Why

CA2000 and CA2213 work on a fixed set of heuristics. In real code they either miss leaks (an awaited
`HttpResponseMessage` that is never disposed) or raise noise (a stream handed to a `StreamReader` that already
owns it). This analyzer models ownership explicitly:

- an intra-procedural dataflow engine (`OwnershipFlowWalker`) runs over Roslyn's `ControlFlowGraph`,
  following every path, including branches, loops, `try/finally` and `using`;
- ownership transfer can be declared with three attributes: `[Owns]`, `[Borrows]`, `[TransfersOwnership]`;
- known BCL semantics (`StreamReader(stream, leaveOpen)`, `HttpClient(handler, disposeHandler)`,
  `await client.GetAsync(...)`, `File.OpenRead`, ignored `Task` results) live in a JSON catalog you can extend.

## Diagnostics

| ID | Meaning |
|----|---------|
| DOA001 | Disposable created and never disposed or transferred on some path |
| DOA002 | Disposable stored in a field of a type that is not `IDisposable`/`IAsyncDisposable` |
| DOA003 | `Dispose()` called on an instance that is already disposed on every path reaching the call |
| DOA004 | A parameter-supplied (borrowed) instance is disposed without `[Owns]` |

Code fixes: wrap the local in a `using` declaration (DOA001), add `[Owns]` to the parameter (DOA004),
implement `IDisposable` or `IAsyncDisposable` on the holder type (DOA002).

## Install

```bash
dotnet add package DisposeOwnershipAnalyzer
dotnet add package DisposeOwnership.Attributes   # only if you want the attributes
```

Building from source:

```bash
dotnet build
dotnet test
dotnet pack src/DisposeOwnership.CodeFixes -c Release
dotnet pack src/DisposeOwnership.Attributes -c Release
```

## Quick start

```csharp
using System.IO;
using System.Net.Http;
using DisposeOwnership;

class Downloader
{
    public async Task<int> Status(HttpClient client)
    {
        var response = await client.GetAsync("https://example.com/");   // DOA001: response never disposed
        return (int)response.StatusCode;
    }

    public string Read()
    {
        var stream = new MemoryStream();
        using var reader = new StreamReader(stream);   // fine: StreamReader owns the stream
        return reader.ReadToEnd();
    }

    public void Close(Stream input) => input.Dispose();          // DOA004: borrowed
    public void Consume([Owns] Stream input) => input.Dispose(); // fine
}

class Cache
{
    private readonly Stream _data = new MemoryStream();   // DOA002: Cache is not IDisposable
}
```

### Ownership rules

- `new T()` of a disposable type, a catalog factory, or a method marked `[return: Owns]` creates an owned instance.
- Results of other methods become owned once you store them in a local; methods marked `[Borrows]` return borrowed instances.
- Ownership leaves the method when the instance is returned, stored in a field/property/collection,
  captured by a lambda, or passed to a parameter marked `[Owns]` / `[TransfersOwnership]` or listed in the catalog.
- Parameters are borrowed unless marked `[Owns]`.
- Paths that end in `throw` are not checked for leaks; `x?.Dispose()` and `if (x != null)` are understood.

### Extending the catalog

Add a file whose name ends in `.ownership.json` as an `AdditionalFiles` item:

```xml
<ItemGroup>
  <AdditionalFiles Include="team.ownership.json" />
</ItemGroup>
```

```json
{
  "ignoredTypes": [ "MyCompany.NoopScope" ],
  "ownedFactories": [ { "type": "MyCompany.Storage", "method": "OpenBlob" } ],
  "asyncFactories": [ { "type": "MyCompany.Api", "method": "FetchAsync" } ],
  "borrowedReturns": [ { "type": "MyCompany.Pool", "method": "Rent" } ],
  "transfers": [
    { "type": "MyCompany.Archive", "method": ".ctor", "parameter": "stream", "flag": "leaveOpen", "transferWhen": false }
  ]
}
```

`transfers` entries say that the argument for `parameter` moves into the callee. With a `flag`, the transfer
happens only when the boolean argument equals `transferWhen`; overloads without the flag use `defaultTransfer` (default `true`).
The built-in catalog is `src/DisposeOwnership.Analyzers/OwnershipCatalog.json`.

## Layout

```
src/DisposeOwnership.Attributes   [Owns], [Borrows], [TransfersOwnership] (netstandard2.0)
src/DisposeOwnership.Analyzers    analyzer, dataflow engine, catalog
src/DisposeOwnership.CodeFixes    code fixes; packs the DisposeOwnershipAnalyzer NuGet package
tests/DisposeOwnership.Tests      xUnit + Microsoft.CodeAnalysis.Testing, in-memory sources only
```

## Roadmap

- v0.2: inter-procedural summaries for methods in the same compilation, analysis inside lambdas and local functions,
  diagnostics for malformed catalog files, `.editorconfig` severity/option knobs.
- Later: async-stream (`IAsyncEnumerable`) lifetimes, DI container lifetimes (scoped-vs-singleton captive
  dependency check), cross-assembly ownership metadata.

Out of scope for v0.1: inter-procedural analysis across assemblies, async-stream lifetimes and DI-container lifetimes.

## License

MIT - see [LICENSE](LICENSE).
