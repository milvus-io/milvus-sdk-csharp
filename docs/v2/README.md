# Milvus C# SDK (V2) — `Milvus.Client.V2`

The second-generation .NET SDK for [Milvus](https://milvus.io), the open-source vector database.
It implements the request/response DTO API (mirroring the Java/C++/Rust V2 SDKs) over gRPC and
targets `net8.0`, `netstandard2.0` and `net462`.

## Install

```bash
dotnet add package Milvus.Client.V2
```

## Quickstart

```csharp
using Milvus.Client.V2;
using Milvus.Client.V2.Requests.Collection;
using Milvus.Client.V2.Requests.Dml;
using Milvus.Client.V2.Requests.Dql;
using Milvus.Client.V2.Requests.Index;
using Milvus.Client.V2.Responses.Dql;
using Milvus.Client.V2.Types;

// Connect (see below for a token when authentication is enabled).
using var client = new MilvusClientV2(new ConnectConfig { Uri = "localhost:19530" });

// Build the collection schema with its fields.
var schema = new CollectionSchema { Name = "book" };
schema.Fields.Add(new FieldSchema("id", DataType.Int64, isPrimaryKey: true, autoId: true));
schema.Fields.Add(FieldSchema.CreateVarchar("title", maxLength: 256));
schema.Fields.Add(FieldSchema.CreateFloatVector("embedding", dimension: 128));

// Create the collection.
await client.CreateCollectionAsync(new CreateCollectionReq
{
    CollectionName = "book",
    Schema = schema
});

// Insert rows (row-based or column-based; here row-based).
await client.InsertAsync(new InsertReq
{
    CollectionName = "book",
    RowsData =
    [
        new Dictionary<string, object?>
        {
            ["title"] = "The Time Machine",
            ["embedding"] = Enumerable.Repeat(0.1f, 128).ToArray()
        }
    ]
});

// Build an index and load before searching.
await client.CreateIndexAsync(new CreateIndexReq
{
    CollectionName = "book",
    Indexes = [new IndexParam("embedding", indexType: IndexType.AutoIndex, metricType: MetricType.Cosine)]
});
await client.LoadCollectionAsync(new LoadCollectionReq { CollectionName = "book" });

// Search.
SearchResp results = await client.SearchAsync(new SearchReq
{
    CollectionName = "book",
    VectorFieldName = "embedding",
    Vectors = [Enumerable.Repeat(0.1f, 128).ToArray()],
    MetricType = MetricType.Cosine,
    Limit = 10
});
```

See `docs/design/v2_design.md` for the full design and the request/response DTO conventions, and the
`examples/v2/` project for runnable, per-feature sample programs (each one is a small console app that
connects to a server, exercises one feature area, and cleans up after itself).

For an independently buildable application that covers collection creation, insertion, loading,
search, result handling, and cleanup, follow [Tutorial 1: Quick start](../tutorial/1_quickstart/).
A full beginner-to-advanced sequence lives in the [`tutorial`](../tutorial/README.md) directory:
each tutorial is a standalone console project that depends on the published `Milvus.Client.V2`
package, with its own run command, expected output, and troubleshooting guidance.

## Connection

```csharp
// Default port 19530, plaintext.
using var client = new MilvusClientV2(new ConnectConfig { Uri = "localhost:19530" });

// With authentication (username/password) and TLS (https:// scheme).
using var client = new MilvusClientV2(new ConnectConfig
{
    Uri = "https://host:19530",
    Username = "root",
    Password = "Milvus"
});

// With an API key instead.
using var client = new MilvusClientV2(new ConnectConfig { Uri = "https://host:19530", ApiKey = "..." });

// Connect to a specific database.
using var client = new MilvusClientV2(new ConnectConfig { Uri = "localhost:19530", Database = "my_db" });
```

The examples honor the `MILVUS_URI` and `MILVUS_TOKEN` environment variables
(default `localhost:19530` / none).

By default a single gRPC call can send and receive messages of up to ~2 GB, mirroring the Java and C++ SDKs. If
your deployment needs a smaller cap (for example to fail fast on oversized responses and bound client memory),
supply a custom `ChannelOptions` in the `ConnectConfig` with `MaxSendMessageSize` / `MaxReceiveMessageSize` set to
the desired limit. Note that a supplied `ChannelOptions` is used as-is, so it also replaces the default keepalive
pings and logger factory — re-add those settings if you need them.

## Observability (OpenTelemetry)

The SDK emits consumer-facing OpenTelemetry signals for every unary gRPC call it makes — no SDK configuration
is required. Register a collector/listener in the host application and the calls show up automatically:

```csharp
// An OpenTelemetry collector (for example the Aspire dashboard) picks up the spans and metrics:
using OpenTelemetry.Trace;
using OpenTelemetry.Metrics;

app.Services.AddOpenTelemetry()
    .WithTracing(t => t.AddSource(MilvusClientV2.ActivitySourceName))
    .WithMetrics(m => m.AddMeter(MilvusClientV2.ActivitySourceName));
```

- **Tracing** — each unary call is recorded as an `Activity` (kind `Client`) on the source `Milvus.Client.V2`,
  tagged with the standard RPC/DB semantic conventions (`rpc.system=grpc`, `rpc.service`, `rpc.method`,
  `db.system=milvus`),   `milvus.operation` (the SDK operation — every span uses a logical short name without the `Async` suffix: the
  DML/DQL operations use the logical telemetry name such as `Search`, everything else the facade method name
  minus `Async` such as `CreateCollection`),
  `db.collection.name` when the operation targets a collection, and the outcome (`rpc.status_code` — the
  canonical gRPC status code name such as `OK`/`UNAVAILABLE`, `milvus.error_code` on errors). Failures are marked
  as error spans; a caller cancellation is marked `CANCELLED` rather than an error. Multi-RPC operations
  (`CreateCollectionAsync`, `OptimizeAsync`, the `Sync=true` load/flush/index paths, iterators, …) also emit an
  API-level parent span (tagged `milvus.api=true`) so their internal RPC spans nest under one parent; iterators
  wrap the whole `await foreach` in a single span. Parent spans are not themselves marked Error/CANCELLED — the
  nested per-call child spans carry the outcome, so filters/alerts should key off the child spans. Note `GetAsync`
  is implemented as a `Query` RPC, so its per-call span and metrics carry `milvus.operation=Query` (only the
  `Get` parent span identifies it as a Get); `DescribeRoleAsync` similarly decomposes into `SelectGrant` +
  `SelectRole`.
- **Trace propagation** — the W3C `traceparent` / `tracestate` are injected into the gRPC metadata of every
  call (unary, `ConnectAsync`, the `DumpMessages` stream and `GetReplicateInfoAsync`), so client-side spans link
  up with the server-side Milvus spans into one distributed trace. Note `ConnectAsync`, streaming calls and
  `GetReplicateInfoAsync` carry the trace context but do not themselves emit an Activity or metric — only the
  status-bearing unary calls through the RPC chokepoint are traced/measured.
- **Metrics** — each unary call is counted by the `milvus.client.rpc.calls` counter and its duration (seconds)
  recorded by the `milvus.client.rpc.duration` histogram, tagged with the same operation/collection/status
  attributes. The `status` tag is the SDK's coarse outcome (`ok`/`error`/`cancelled`) — deliberately distinct from
  the span's `rpc.status_code` (canonical gRPC code name, e.g. `UNAVAILABLE`): a server-reported Milvus error is
  `error` with no gRPC code, and a caller cancellation is `cancelled`. The duration covers a single RPC chokepoint
  invocation including transport-retry backoff; a schema-mismatch retry re-enters the chokepoint and records
  separate spans/measurements (one `error` attempt followed by an `ok` retry). The metrics carry
  `db.collection.name` as an attribute dimension (unbounded user input), so many collections inflate metric
  cardinality — collectors can drop the dimension with an OTel metric View (e.g. `AddView` excluding
  `db.collection.name`).

With no listener registered the recording cost is negligible. See `examples/v2/OtelExample.cs` for a
runnable demo that prints the emitted spans to the console.

## Documentation layout

| Path | Contents |
|---|---|
| `docs/v2/` | V2 API reference and docs (this readme is packed into the NuGet package). |
| `docs/v1/` | Legacy first-generation SDK (`Milvus.Client`) docs. |
| `docs/design/v2_design.md` | V2 design document. |
| `examples/v2/` | Runnable V2 example programs. |
| `tutorial/` | Standalone V2 tutorial projects consuming the published package. |
