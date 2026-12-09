# Changelog

## milvus-sdk-csharp 3.0.3 (2026-12-09)

### Feature

- `SearchIteratorV2` forwards the server-provided search-iterator cursor (`search_iter_cursor`) across
  pages, resuming multi-page iteration from the exact server-side position and dropping the cursor once
  the server stops returning one

## milvus-sdk-csharp 3.0.2 (2026-12-02)

### Breaking Change

- Rename the V2 function creation type `FunctionSchema` to `Function`, aligning with the
  Java/C++/Rust SDKs' naming (the wire type stays `Grpc.FunctionSchema`), and remove the
  BM25-specific `CreateBm25` factory. Consumers must recompile and use `new Function(...)`; the
  generic constructor plus the now-open `Params` cover the same configuration, and
  `InputFieldIds` / `OutputFieldIds` are exposed (populated by `describe_collection`, never sent on
  create).
- Demote `CollectionTsCache` from public to internal (it is an implementation detail, mirroring the
  C++/Rust SDKs). Consumers calling `CollectionTsCache.Instance.*` must switch to the public
  `CacheConfig.SetCapacity` entry point for capacity tuning.

### Feature

- Text embedding functions: `Function.Params` is now settable, so embedding functions can carry
  `provider` / `model_deployment_id` / `dimension` and related settings
- Large TopK support in search and query (`query_mode=large_topk`)
- `GetReq.ExtraParameters`: forward extra query parameters (timezone, time_fields, offset, limit,
  ignore_growing, order_by_fields, ...) to the underlying query request, matching Query/Search and
  the Java/C++/pymilvus SDKs
- `ExternalField` mapping on struct fields
- Opt-in zstd compression for gRPC messages (`ConnectConfig.EnableZstdCompression`, disabled by
  default)
- `CacheConfig`: bound `CollectionTsCache` capacity (default 4096) and expose runtime capacity
  tuning for both the schema and timestamp caches

### Fix

- Raise the single-call gRPC message size cap to 2 GB

### Improvement

- Strong-name sign both SDK assemblies (PublicKeyToken `935508312d658e9a`) so consumers with
  signing / code-analysis rules no longer get CS8002 when referencing the packages

## milvus-sdk-csharp 3.0.1 (2026-11-18)

### Feature

- Client telemetry: `GetClientTelemetryAsync` and `ClientTelemetryManager`
  (`MilvusClientV2.GetTelemetry()`), with `TelemetryConfig` on `ConnectConfig`, per-operation metrics,
  window snapshots, bounded recent-error tracking, and built-in command handling
- `MilvusClientV2Session` (`Session(clusterId)`): route DQL operations to a target cluster,
  aligning with the Java SDK session API
- Global-cluster topology discovery, refresh and primary failover for Zilliz Cloud global endpoints
  (`GlobalTopology` / `ClusterInfo` / `ClusterCapability`)
- `ListRunningRequestsAsync` / `CancelRequestsAsync`: list and cancel running Search/HybridSearch/
  Query requests in a cluster
- Struct-field schema enhancements: element-level null, nested Array sub-fields, and struct
  sub-field add/drop via bracketed paths (e.g. `clips[note]`)
- MilvusClientV2 parity fixes: `ExternalField` vector field, typed `OrderBy` / `GroupBy`, iterator
  cursor, and element-filter support

### Fix

- Handle empty result output field placeholders in search responses
- Write search params and all remaining V2 JSON with a reflection-free writer, fixing
  `InvalidOperationException` in apps published with `PublishTrimmed` / `PublishAot` (including
  analyzer params, insert/upsert JSON columns, and reranker params)

## milvus-sdk-csharp 3.0.0 (2026-10-23)

### Feature

- Snapshot management: `CreateSnapshotAsync` / `DropSnapshotAsync` / `ListSnapshotsAsync` /
  `DescribeSnapshotAsync` / `RestoreSnapshotAsync` / `GetRestoreSnapshotStateAsync` /
  `ListRestoreSnapshotJobsAsync` / `PinSnapshotDataAsync` / `UnpinSnapshotDataAsync`
- Row-level security (RLS): row policies (create/update/drop/list) and principal tags
  (set/get/list/delete)
- External file resource management APIs: `AddFileResourceAsync` / `RemoveFileResourceAsync` /
  `ListFileResourcesAsync`
- External collections: create/describe with `external_source` / `external_spec`, refresh, and
  refresh progress/jobs
- Schema enhancement: `AddCollectionStructFieldAsync` / `DropCollectionFieldAsync` /
  `AddFunctionFieldAsync` / `DropFunctionFieldAsync`, with `AddCollectionFunctionAsync` /
  `DropCollectionFunctionAsync` marked `[Obsolete]`
- `ListCompactionTasksAsync`: list retained compaction tasks per collection; `GetCompactionPlansAsync`
  now exposes the full per-task metadata (`CompactionMergeInfo` plan/trigger/collection/partition ids,
  channel, compaction type, task state, failure reason, targets)
- Function chains (`FunctionChain` / `FunctionChainOp` / `FunctionChainExpr` / `FunctionChainArg` /
  `FunctionParamValue`) on search and hybrid search (top-level and per-leg), plus the
  `FunctionChainExample`
- Search aggregation (`SearchAggregation` input and `AggregationBucket` output) on search
- Typed index search parameters (`ef`, `nprobe`, `drop_ratio_search`, `analyzer_name`, `hints`,
  `json_path`, `json_type`, `page_retain_order`) on `SearchParameters`, with client-side validation
- `mmap_enabled` → `mmap.enabled` normalization on field/struct type params

### Improvement

- `describe_collection` exposes `schema_version` and the collection's `external_source` / `external_spec`
- Align `FunctionChain` behavior with Java/PyMilvus: required names and stage, exactly-one argument,
  recursive `FunctionParamValue.From`, and culture-invariant wire serialization
- Validate `round_decimal` ([-1, 6]), `drop_ratio_search` ([0, 1)), and `json_type`, and reject
  parameters supplied through both a typed property and `ExtraParameters`
- Align `agg_buckets` parsing with the C++ SDK (negative or mismatched topk counts fail loudly)

## milvus-sdk-csharp 2.6.1 (2026-10-20)

### Breaking Change

- Rename the V2 `SimilarityMetricType` enum to `MetricType`, aligning the public surface with the
  Java/C++/Rust V2 SDKs; the legacy enum is removed entirely. Consumers must recompile and use
  `MetricType` (the wire strings are unchanged).

### Feature

- Add embedding-list (Array-of-Struct vector sub-field, e.g. `clips[vector]`) search to
  `SearchIterator`
- Add `SearchIteratorReq.ExternalFilterFunc`, a client-side per-page row filter that returns the
  0-based row indices to keep (mirroring Java `externalFilterFunc` / C++ `SetExternalFilterFunc` /
  PyMilvus `external_filter_func`); filtered results are accumulated and yielded in full batches
- Expose per-collection shard counts (`ShardsNums`) on `ListCollectionsResp`, matching the Java
  per-collection `shardNum`

### Improvement

- `InsertAsync`/`UpsertAsync`/`GetAsync` short-circuit empty data/ids to an empty result without
  issuing any RPC, matching the Java SDK
- Add a `tutorial/` directory of standalone console projects that consume the published
  `Milvus.Client.V2` package, align the README with the other Milvus SDKs, and add `DEVELOPMENT.md`
- Align the mergify automation so the `ci-passed` label is dropped as soon as CI checks re-run

## milvus-sdk-csharp 2.6.0 (2026-10-16)

### Feature

- Introduce `MilvusClientV2`, a DTO request/response-style API aligned with Milvus 2.6 (per-operation
  `*Req` request + `*Resp` response, `ConnectAsync`), alongside the legacy `Milvus.Client` API in
  maintenance mode
- Connection: explicit `ConnectAsync`, database selection, connect timeout and RPC deadlines,
  gRPC keepalive, retry policy (rate-limit aware), and TLS via `ConnectConfig.ChannelOptions`
- Collection and schema: full and simple creation, index and schema creation, description,
  listing, statistics, replicas, rename, truncate, properties, add/alter/drop field, and
  collection functions
- Loading: load, refresh-load, release, load-state, synchronous waiting, and bounded operation
  timeouts
- Partition and alias: complete partition lifecycle and alias creation, retargeting, description,
  listing, and removal
- Database: selection and complete database lifecycle, description, and property management
- Index: creation with synchronous waiting, description, listing, removal, and property management
  for scalar and vector indexes
- DML: row- and column-based insert/upsert, partial upsert with per-field update operations
  (`FieldPartialUpdateOp`, incl. array append/remove), delete, nullable/default values,
  dynamic fields, and advanced field types
- DQL: get, query, search, hybrid search, primary-key ID queries/searches, grouping, full-text
  (BM25) and text match, reranking (weighted/RRF/function-score), highlighting, analyzer
  execution, and row-based result access (`GetRow` → field dictionaries)
- Iterators: query and search iterators as `IAsyncEnumerable` (lazy, paged)
- Utility: health and server-version inspection, metrics, flush/flush-all, segment listing,
  compaction, optimization, compaction state/plans
- CDC and replication: replication configuration, replication information, WAL message streaming
  (`DumpMessages`), checkpoints, and salvage positions
- Resource groups: lifecycle, configuration, description, listing, node transfer, and replica
  transfer operations
- RBAC: users, roles, role membership, privileges (v1 and v2 forms), privilege groups, password
  updates, and user/role alteration
- Support nullable and default-valued fields, dynamic fields, struct arrays, geometry, timestamps
  with time zones, arrays, JSON, and dense, binary, half-precision (fp16/bf16), sparse, and Int8
  vector types
- Add the Milvus 2.6 bulk-import REST interfaces as a `BulkImport` client built from
  `BulkImportConfig`: `BulkImportAsync`, `GetImportProgressAsync`, and `ListImportJobsAsync`

### Improvement

- Align schema-cache and session-timestamp-cache behavior with the Milvus C++ and Java SDKs,
  including alias normalization, collection rename handling, lifecycle invalidation, per-client
  in-flight loads, and cancellation safety
- Add typed V2 validation, conversion, server, timeout, cancellation, malformed-response, and
  retry-exhaustion errors (a uniform `MilvusException` with `MilvusErrorCode`)
- Expand V2 examples (per-feature runnable demos), docs, Trusted Publishing release automation,
  and Unit/Integration/System test coverage
- Harden the release workflow by validating tag ancestry and successful post-merge checks before
  publishing to nuget.org via Trusted Publishing (OIDC), then creating the GitHub release

## milvus-sdk-csharp 2.3.0-preview.1 (2024-03-20)

- Last preview release of the legacy `Milvus.Client` (V1) SDK.

## Legacy Milvus.Client (V1) history

- 2023-06-25 **2.2.1-beta.9**
  - Support Json field (grpc client only) (#19).
  - Support PartitionKey (grpc client only) (#19).
  - Support IsDynamic (grpc client only) (#19).
  - Support RBAC API (grpc client only) (#19).
  - Support Database (grpc client only) (#19).
  - Fix extraparam null issue (#19).
  - Fix autoid issue (#19).
- 2023-06-05 **2.2.1-alpha.8**
  - Fix float vector field dim split error
  - Add isdynamic and ispartitionkey to fieldType
- 2023-06-05 **2.2.1-alpha.7**
  - Add `WaitForLoadingProgressCollectionAsync` and `WaitForLoadingProgressCollectionValueAsync` methods.
- 2023-06-04 **2.2.1-alpha.6**
  - Fix field json convert error when query.
- 2023-06-04 **2.2.1-alpha.5**
  - Support restful client and grpc client.
  - Fix load partition error
  - Fix #14 about json format error when use restful client.
