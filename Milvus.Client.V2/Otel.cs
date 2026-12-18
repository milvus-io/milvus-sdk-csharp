using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Milvus.Client.V2;

/// <summary>
/// The SDK's consumer-facing OpenTelemetry signals. Every status-bearing unary gRPC call the client makes is
/// recorded as an <see cref="Activity" /> on <see cref="ActivitySource" /> (distributed tracing) and as a
/// counter/histogram on <see cref="Meter" /> (metrics), and the W3C trace context is propagated to the server
/// over gRPC metadata on every call (including <c>ConnectAsync</c>, the <c>DumpMessages</c> stream and
/// <c>GetReplicateInfoAsync</c>, which carry the context but do not themselves emit an Activity or metric).
///
/// The signals are emitted whenever the host application registers an <see cref="ActivityListener" /> /
/// <c>MeterListener</c> (for example an OpenTelemetry collector via
/// <c>AddSource(MilvusClientV2.ActivitySourceName)</c> / <c>AddMeter(MilvusClientV2.ActivitySourceName)</c>) —
/// no SDK configuration is required, and with no listeners the recording cost is negligible.
/// </summary>
internal static class Otel
{
    /// <summary>
    /// The tag key carrying the SDK operation. For the logical DML/DQL operations
    /// (Insert/Delete/Upsert/Search/HybridSearch/Query/RunAnalyzer) the value is the logical telemetry name
    /// (e.g. <c>Search</c>); every other call carries the public facade method name (e.g.
    /// <c>CreateCollectionAsync</c>).
    /// </summary>
    internal const string OperationTag = "milvus.operation";

    /// <summary>
    /// The tag key carrying the target collection name, when the operation targets a collection.
    /// </summary>
    internal const string CollectionTag = "db.collection.name";

    /// <summary>
    /// The tag key carrying the outcome of the call (<c>ok</c> or <c>error</c>).
    /// </summary>
    internal const string StatusTag = "status";

    /// <summary>
    /// The name of the gRPC-call counter instrument.
    /// </summary>
    internal const string RpcCallsMetricName = "milvus.client.rpc.calls";

    /// <summary>
    /// The name of the gRPC-call duration histogram instrument.
    /// </summary>
    internal const string RpcDurationMetricName = "milvus.client.rpc.duration";

    /// <summary>
    /// The <see cref="ActivitySource" /> every Milvus gRPC call is recorded against.
    /// </summary>
    internal static readonly ActivitySource ActivitySource = new(MilvusClientV2.ActivitySourceName, SdkVersion);

    /// <summary>
    /// The <see cref="Meter" /> every Milvus gRPC call is recorded against.
    /// </summary>
    internal static readonly Meter Meter = new(MilvusClientV2.ActivitySourceName, SdkVersion);

    /// <summary>
    /// Counts completed gRPC calls.
    /// </summary>
    internal static readonly Counter<long> RpcCalls = Meter.CreateCounter<long>(
        RpcCallsMetricName,
        unit: "calls",
        description: "The number of gRPC calls completed by the Milvus client.");

    /// <summary>
    /// Measures the duration of completed gRPC calls, in seconds.
    /// </summary>
    internal static readonly Histogram<double> RpcDuration = Meter.CreateHistogram<double>(
        RpcDurationMetricName,
        unit: "s",
        description: "The duration of gRPC calls completed by the Milvus client, in seconds.");

    /// <summary>
    /// Builds the W3C <c>traceparent</c> header value for an activity
    /// (<c>version-traceid-spanid-flags</c>).
    /// </summary>
    internal static string GetW3CTraceParent(Activity activity)
    {
        string flags = activity.ActivityTraceFlags == ActivityTraceFlags.Recorded ? "01" : "00";
        return $"00-{activity.TraceId.ToHexString()}-{activity.SpanId.ToHexString()}-{flags}";
    }

    /// <summary>
    /// The SDK assembly version, used as the <see cref="ActivitySource" />/<see cref="Meter" /> version.
    /// </summary>
    private static string SdkVersion
        => typeof(MilvusClientV2).Assembly.GetName().Version?.ToString() ?? "unknown";
}
