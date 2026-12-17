using System.Diagnostics;
using System.Diagnostics.Metrics;
using Grpc.Core;
using Xunit;

using Milvus.Client.V2;
using Milvus.Client.V2.Requests.Collection;
using Milvus.Client.V2.Requests.Dml;
using Milvus.Client.V2.Requests.Dql;
using Milvus.Client.V2.Requests.Partition;
using Milvus.Client.V2.Requests.Utility;
using Milvus.Client.V2.Responses.Utility;
using Milvus.Client.V2.Types;
using Milvus.Client.V2.Utils;
using MilvusMetricType = Milvus.Client.V2.Types.MetricType;

namespace Milvus.Client.V2.Tests.Integration;

[Trait("Category", "Integration")]
public class OtelTests
{
    // Captures the Activities the SDK records against its ActivitySource, mirroring how an OpenTelemetry
    // collector (AddSource(MilvusClientV2.ActivitySourceName)) consumes them.
    private sealed class ActivityCapture : IDisposable
    {
        private readonly ActivityListener _listener;

        public ActivityCapture()
        {
            _listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == MilvusClientV2.ActivitySourceName,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity => Activities.Add(activity)
            };
            ActivitySource.AddActivityListener(_listener);
        }

        public List<Activity> Activities { get; } = new();

        public void Dispose() => _listener.Dispose();
    }

    // Captures the measurements the SDK records against its Meter, mirroring how an OpenTelemetry collector
    // (AddMeter(MilvusClientV2.ActivitySourceName)) consumes them.
    private sealed class MeterCapture : IDisposable
    {
        private readonly MeterListener _listener;

        public MeterCapture()
        {
            _listener = new MeterListener();
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == MilvusClientV2.ActivitySourceName)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
            {
                if (instrument.Name == Otel.RpcCallsMetricName)
                {
                    CallCount += value;
                    foreach (KeyValuePair<string, object?> tag in tags)
                    {
                        if (tag.Key == Otel.StatusTag)
                        {
                            LastStatus = (string?)tag.Value;
                        }
                    }
                }
            });
            _listener.SetMeasurementEventCallback<double>((instrument, value, _, _) =>
            {
                if (instrument.Name == Otel.RpcDurationMetricName)
                {
                    DurationRecordCount++;
                    LastDurationSeconds = value;
                }
            });
            _listener.Start();
        }

        public long CallCount { get; private set; }

        public int DurationRecordCount { get; private set; }

        public double? LastDurationSeconds { get; private set; }

        public string? LastStatus { get; private set; }

        public void Dispose() => _listener.Dispose();
    }

    private static async Task<(MockMilvusServer Server, MilvusClientV2 Client)> CreateAsync()
    {
        var server = new MockMilvusServer();
        var client = server.CreateClient();
        await client.ConnectAsync(TestContext.Current.CancellationToken);
        return (server, client);
    }

    [Fact]
    public async Task Rpc_emits_activity_and_propagates_w3c_trace_context()
    {
        (MockMilvusServer server, MilvusClientV2 client) = await CreateAsync();
        using (server)
        using (client)
        using (var capture = new ActivityCapture())
        {
            // The listener is registered after ConnectAsync, so the Connect call carries no span; the
            // GetVersion RPC below is the first call recorded against the SDK's ActivitySource.
            await client.GetServerVersionAsync(new GetServerVersionReq(), TestContext.Current.CancellationToken);

            Activity activity = Assert.Single(capture.Activities);
            Assert.Equal("GetServerVersion", activity.OperationName);
            Assert.Equal(ActivityKind.Client, activity.Kind);
            Assert.Equal("grpc", activity.GetTagItem("rpc.system"));
            Assert.Equal("MilvusService", activity.GetTagItem("rpc.service"));
            Assert.Equal("GetVersion", activity.GetTagItem("rpc.method"));
            Assert.Equal("milvus", activity.GetTagItem("db.system"));
            Assert.Equal("GetServerVersion", activity.GetTagItem(Otel.OperationTag));
            // rpc.status_code follows the OTel RPC semantic convention (canonical gRPC status code name).
            Assert.Equal("OK", activity.GetTagItem("rpc.status_code"));

            // The W3C trace context was propagated to the server over gRPC metadata.
            Assert.Equal($"00-{activity.TraceId}-{activity.SpanId}-01", server.Service.LastRequestTraceParent);
        }
    }

    [Fact]
    public async Task Rpc_failure_sets_activity_error_status()
    {
        (MockMilvusServer server, MilvusClientV2 client) = await CreateAsync();
        using (server)
        using (client)
        using (var capture = new ActivityCapture())
        {
            server.Service.FailureStatus = new Milvus.Client.Grpc.Status
            {
                Code = (int)MilvusErrorCode.UnexpectedError,
                Reason = "boom"
            };

            await Assert.ThrowsAsync<MilvusException>(
                () => client.GetServerVersionAsync(new GetServerVersionReq(), TestContext.Current.CancellationToken));

            Activity activity = Assert.Single(capture.Activities);
            Assert.Equal(ActivityStatusCode.Error, activity.Status);
            Assert.Contains("boom", activity.StatusDescription);
            Assert.Equal((int)MilvusErrorCode.UnexpectedError, activity.GetTagItem("milvus.error_code"));
            // A server-reported Milvus error travels over a gRPC-OK transport, so rpc.status_code is omitted
            // (tagging it OK would misattribute the failure in dashboards grouped by status).
            Assert.Null(activity.GetTagItem("rpc.status_code"));
        }
    }

    [Fact]
    public async Task Rpc_records_call_counter_and_duration_histogram()
    {
        (MockMilvusServer server, MilvusClientV2 client) = await CreateAsync();
        using (server)
        using (client)
        using (var capture = new MeterCapture())
        {
            await client.GetServerVersionAsync(new GetServerVersionReq(), TestContext.Current.CancellationToken);

            Assert.Equal(1, capture.CallCount);
            Assert.Equal(1, capture.DurationRecordCount);
            Assert.NotNull(capture.LastDurationSeconds);
            Assert.True(capture.LastDurationSeconds > 0);
        }
    }

    [Fact]
    public async Task Rpc_targeting_collection_emits_collection_tag_and_logical_name()
    {
        (MockMilvusServer server, MilvusClientV2 client) = await CreateAsync();
        using (server)
        using (client)
        using (var capture = new ActivityCapture())
        {
            // SearchAsync runs at LogicalOperationDepth 0 (only Insert/Upsert are wrapped in
            // RecordLogicalOperationAsync); the depth>0 path is exercised by Rpc_insert_at_logical_depth...
            await client.SearchAsync(new SearchReq
            {
                CollectionName = "otel_coll",
                VectorFieldName = "vector",
                Vectors = [new ReadOnlyMemory<float>(new[] { 0.1f, 0.2f, 0.3f, 0.4f })],
                MetricType = MilvusMetricType.L2,
                Limit = 1
            }, TestContext.Current.CancellationToken);

            // The facade may also emit internal RPCs (DescribeCollection etc.); find the Search span.
            Activity search = capture.Activities.Single(a => a.OperationName == "Search");
            Assert.Equal("Search", search.GetTagItem(Otel.OperationTag));
            Assert.Equal("otel_coll", search.GetTagItem(Otel.CollectionTag));
            Assert.Equal("OK", search.GetTagItem("rpc.status_code"));

            // The W3C trace context was propagated; the SDK's span carries no tracestate, so no header is sent.
            Assert.Equal($"00-{search.TraceId}-{search.SpanId}-01", server.Service.LastRequestTraceParent);
            Assert.Null(server.Service.LastRequestTraceState);
        }
    }

    [Fact]
    public async Task Rpc_insert_at_logical_depth_emits_logical_name_and_collection_tag()
    {
        (MockMilvusServer server, MilvusClientV2 client) = await CreateAsync();
        using (server)
        using (client)
        using (var capture = new ActivityCapture())
        {
            SchemaCache.Instance.Clear();
            CollectionTsCache.Instance.Clear();

            // InsertAsync is wrapped in RecordLogicalOperationAsync (LogicalOperationDepth > 0); its InvokeAsync
            // call must still carry the logical operation name and db.collection.name tag (the depth-independent
            // derivation).
            await client.InsertAsync(new InsertReq
            {
                CollectionName = "ins_coll",
                ColumnsData =
                [
                    FieldData.Create("id", new long[] { 1, 2, 3 }),
                    FieldData.CreateVarChar("name", new[] { "a", "b", "c" })
                ]
            }, TestContext.Current.CancellationToken);

            Activity insert = capture.Activities.Single(a => a.OperationName == "Insert" && a.Parent is not null);
            Assert.Equal("Insert", insert.GetTagItem(Otel.OperationTag));
            Assert.Equal("ins_coll", insert.GetTagItem(Otel.CollectionTag));
            Assert.Equal("OK", insert.GetTagItem("rpc.status_code"));

            // InsertAsync is multi-RPC (schema load + insert), so a parent span (named after the API) wraps the
            // whole operation.
            Activity insertParent = capture.Activities.Single(a => a.OperationName == "Insert" && a.Parent is null);
            Assert.Equal("true", insertParent.GetTagItem("milvus.api"));

            // The cold-schema path loads the schema via DescribeCollectionCore (schema cache miss); its span must
            // carry the public facade name, never the internal helper name.
            Assert.Contains(capture.Activities, a => a.OperationName == "DescribeCollection");
            Assert.DoesNotContain(capture.Activities, a => a.OperationName == "DescribeCollectionCore");
        }
    }

    [Fact]
    public async Task Rpc_without_ambient_activity_sends_no_trace_headers()
    {
        (MockMilvusServer server, MilvusClientV2 client) = await CreateAsync();
        using (server)
        using (client)
        {
            // No ActivityListener is registered here, so Activity.Current stays null during the call and the
            // trace-header injection is a no-op (negative branch of AddTraceHeaders).
            await client.GetServerVersionAsync(new GetServerVersionReq(), TestContext.Current.CancellationToken);

            Assert.Null(server.Service.LastRequestTraceParent);
        }
    }

    [Fact]
    public async Task Ambient_tracestate_is_propagated()
    {
        (MockMilvusServer server, MilvusClientV2 client) = await CreateAsync();
        using (server)
        using (client)
        {
            // An ambient activity with a W3C tracestate must be propagated to the server (the positive branch of
            // the tracestate injection that the other tests only exercise as null).
            Activity ambient = new("ambient");
            ambient.TraceStateString = "rojo=00f067aa0ba902b7";
            ambient.Start();
            try
            {
                await client.GetServerVersionAsync(new GetServerVersionReq(), TestContext.Current.CancellationToken);
            }
            finally
            {
                ambient.Stop();
            }

            Assert.NotNull(server.Service.LastRequestTraceParent);
            Assert.Equal("rojo=00f067aa0ba902b7", server.Service.LastRequestTraceState);
        }
    }

    [Fact]
    public async Task GetAsync_emits_parent_Get_and_child_Query()
    {
        (MockMilvusServer server, MilvusClientV2 client) = await CreateAsync();
        using (server)
        using (client)
        using (var capture = new ActivityCapture())
        {
            SchemaCache.Instance.Clear();
            CollectionTsCache.Instance.Clear();
            server.Service.DescribeSchema = new CollectionSchema
            {
                Name = "g_coll",
                Fields = { new FieldSchema("id", DataType.Int64, isPrimaryKey: true) }
            };

            await client.GetAsync(new GetReq { CollectionName = "g_coll", Ids = [1L] }, TestContext.Current.CancellationToken);

            // Get is implemented as a Query RPC: the parent span is "Get" (milvus.api=true) and the per-call child
            // span/metrics carry milvus.operation=Query / rpc.method=Query.
            Activity parent = capture.Activities.Single(a => a.OperationName == "Get" && a.Parent is null);
            Assert.Equal("true", parent.GetTagItem("milvus.api"));
            Activity child = capture.Activities.Single(a => a.OperationName == "Query" && a.Parent == parent);
            Assert.Equal("Query", child.GetTagItem(Otel.OperationTag));
            Assert.Equal("Query", child.GetTagItem("rpc.method"));
        }
    }

    [Fact]
    public async Task GetReplicateInfo_propagates_w3c_trace_context()
    {
        (MockMilvusServer server, MilvusClientV2 client) = await CreateAsync();
        using (server)
        using (client)
        using (var capture = new ActivityCapture())
        {
            // GetReplicateInfoAsync is a propagation-only call (it emits no Activity itself), so drive it under
            // an ambient SDK activity and assert the server received that activity's trace context.
            using (Activity ambient = Otel.ActivitySource.StartActivity("ambient", ActivityKind.Client)!)
            {
                await client.GetReplicateInfoAsync(
                    new GetReplicateInfoReq { SourceClusterId = "src", TargetPchannel = "by-dev-rootcoord-dml_0" },
                    TestContext.Current.CancellationToken);
            }

            Activity a = capture.Activities.Single(x => x.OperationName == "ambient");
            Assert.Equal($"00-{a.TraceId}-{a.SpanId}-01", server.Service.LastRequestTraceParent);
        }
    }

    [Fact]
    public async Task Iterator_paging_wraps_pages_in_one_parent_span()
    {
        (MockMilvusServer server, MilvusClientV2 client) = await CreateAsync();
        using (server)
        using (client)
        using (var capture = new ActivityCapture())
        {
            SchemaCache.Instance.Clear();
            CollectionTsCache.Instance.Clear();
            server.Service.DescribeSchema = new CollectionSchema
            {
                Name = "iter_coll",
                Fields = { new FieldSchema("id", DataType.Int64, isPrimaryKey: true) }
            };
            server.Service.QueryIteratorTotalRows = 5;

            int rows = 0;
            await foreach (IReadOnlyList<FieldData> page in client.QueryIteratorAsync(new QueryIteratorReq
            {
                CollectionName = "iter_coll",
                Expression = "id >= 0",
                BatchSize = 2
            }))
            {
                rows += page.Count;
            }

            Assert.True(rows > 0);

            // Exactly one parent span wraps the whole enumeration, with one Query child span per page.
            Activity parent = capture.Activities.Single(a => a.OperationName == "QueryIterator" && a.Parent is null);
            Assert.Equal("true", parent.GetTagItem("milvus.api"));
            List<Activity> pageSpans = capture.Activities.Where(a => a.OperationName == "Query" && a.Parent == parent).ToList();
            // 5 rows at batch size 2: three non-empty pages plus a final empty page that ends the iteration.
            Assert.True(pageSpans.Count >= 4);
        }
    }

    [Fact]
    public async Task Iterator_pages_propagate_ambient_trace_without_listener()
    {
        (MockMilvusServer server, MilvusClientV2 client) = await CreateAsync();
        using (server)
        using (client)
        {
            SchemaCache.Instance.Clear();
            CollectionTsCache.Instance.Clear();
            server.Service.DescribeSchema = new CollectionSchema
            {
                Name = "iter_coll",
                Fields = { new FieldSchema("id", DataType.Int64, isPrimaryKey: true) }
            };
            server.Service.QueryIteratorTotalRows = 5;

            // No SDK ActivityListener is registered here (this test does not use ActivityCapture), so the
            // iterator's parent span is null; the page RPCs must still propagate the ambient activity's W3C
            // trace context (a regression where iterator paging silently stopped propagating).
            Activity ambient = new("ambient");
            ambient.Start();
            try
            {
                await foreach (IReadOnlyList<FieldData> _ in client.QueryIteratorAsync(new QueryIteratorReq
                {
                    CollectionName = "iter_coll",
                    Expression = "id >= 0",
                    BatchSize = 2
                }))
                {
                }
            }
            finally
            {
                ambient.Stop();
            }

            Assert.NotNull(server.Service.LastRequestTraceParent);
            Assert.StartsWith($"00-{ambient.TraceId}-", server.Service.LastRequestTraceParent!);
        }
    }

    [Fact]
    public async Task Rpc_ddl_emits_collection_tag()
    {
        (MockMilvusServer server, MilvusClientV2 client) = await CreateAsync();
        using (server)
        using (client)
        using (var capture = new ActivityCapture())
        {
            // DDL operations carry the collection in the request and must be attributed to it via db.collection.name.
            // Indexes are supplied so CreateCollectionAsync runs its full chain (index + load) as a multi-RPC operation.
            await client.CreateCollectionAsync(new CreateCollectionReq
            {
                CollectionName = "ddl_coll",
                Schema = new CollectionSchema
                {
                    Fields =
                    {
                        new FieldSchema("id", DataType.Int64, isPrimaryKey: true),
                        FieldSchema.CreateFloatVector("vector", dimension: 4)
                    }
                },
                Indexes = [new IndexParam("vector", null, IndexType.Flat, MilvusMetricType.L2)]
            }, TestContext.Current.CancellationToken);

            // The CreateCollection RPC span is the child (Parent != null) and carries the collection tag.
            Activity create = capture.Activities.Single(a => a.OperationName == "CreateCollection" && a.Parent is not null);
            Assert.Equal("CreateCollection", create.GetTagItem(Otel.OperationTag));
            Assert.Equal("ddl_coll", create.GetTagItem(Otel.CollectionTag));
            Assert.Equal("OK", create.GetTagItem("rpc.status_code"));

            // CreateCollectionAsync is a multi-RPC operation: it chains CreateIndexAsync + LoadCollectionAsync.
            Activity parent = capture.Activities.Single(a => a.OperationName == "CreateCollection" && a.Parent is null);
            Assert.Equal("true", parent.GetTagItem("milvus.api"));
            Assert.Contains(capture.Activities, a => a.OperationName == "CreateIndex" && a.Parent == parent);
            Assert.Contains(capture.Activities, a => a.OperationName == "LoadCollection" && a.Parent == parent);

            // Partition operations also carry the collection and must be attributed to it.
            await client.CreatePartitionAsync(new CreatePartitionReq
            {
                CollectionName = "ddl_coll",
                PartitionName = "p0"
            }, TestContext.Current.CancellationToken);

            Activity partition = capture.Activities.Single(a => a.OperationName == "CreatePartition");
            Assert.Equal("ddl_coll", partition.GetTagItem(Otel.CollectionTag));
        }
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "xUnit1051",
        Justification = "The call must be cancellable on demand mid-flight, so it needs its own CancellationTokenSource.")]
    public async Task Rpc_cancelled_is_not_recorded_as_error()
    {
        (MockMilvusServer server, MilvusClientV2 client) = await CreateAsync();
        using (server)
        using (client)
        using (var capture = new ActivityCapture())
        using (var metrics = new MeterCapture())
        {
            // Every attempt fails with a retryable transport error (Unavailable), so the call keeps retrying
            // (10ms backoff) until the caller's token is cancelled mid-flight; the retry machinery then surfaces
            // an OperationCanceledException (either from the backoff sleep or from the gRPC call itself).
            server.Service.RpcFailure = new RpcException(new Status(StatusCode.Unavailable, "unavailable"));
            server.Service.FailNextCalls = 10;
            using var cts = new CancellationTokenSource();
            Task<Milvus.Client.V2.Responses.Utility.GetServerVersionResp> call =
                client.GetServerVersionAsync(new GetServerVersionReq(), cts.Token);

            await Task.Delay(50);
            cts.Cancel();

            // The retry backoff surfaces TaskCanceledException (an OperationCanceledException subclass) here.
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);

            Activity activity = Assert.Single(capture.Activities);
            Assert.Equal("CANCELLED", activity.GetTagItem("rpc.status_code"));
            Assert.Equal(ActivityStatusCode.Unset, activity.Status);

            // A cancellation is not a failure: it is recorded with status="cancelled", not "error" (and not
            // dropped, so it stays distinguishable from "no calls").
            Assert.Equal(1, metrics.CallCount);
            Assert.Equal("cancelled", metrics.LastStatus);
        }
    }

    [Fact]
    public async Task Throwing_sample_listener_does_not_break_rpc()
    {
        (MockMilvusServer server, MilvusClientV2 client) = await CreateAsync();
        using (server)
        using (client)
        using (var throwingListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == MilvusClientV2.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => throw new InvalidOperationException("boom")
        })
        {
            // The runtime invokes the Sample callback without a guard; the SDK must swallow a throwing listener
            // so the RPC call still succeeds (no Activity is produced, which is fine).
            ActivitySource.AddActivityListener(throwingListener);

            GetServerVersionResp resp = await client.GetServerVersionAsync(
                new GetServerVersionReq(), TestContext.Current.CancellationToken);
            Assert.False(string.IsNullOrEmpty(resp.Version));
        }
    }

    [Fact]
    public async Task Throwing_activity_stopped_listener_does_not_break_rpc()
    {
        (MockMilvusServer server, MilvusClientV2 client) = await CreateAsync();
        using (server)
        using (client)
        using (var throwingListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == MilvusClientV2.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = _ => throw new InvalidOperationException("boom")
        })
        {
            // The Activity is created and stopped normally, but a throwing ActivityStopped callback must not
            // replace the RPC result with an exception.
            ActivitySource.AddActivityListener(throwingListener);

            GetServerVersionResp resp = await client.GetServerVersionAsync(
                new GetServerVersionReq(), TestContext.Current.CancellationToken);
            Assert.False(string.IsNullOrEmpty(resp.Version));
        }
    }
}
