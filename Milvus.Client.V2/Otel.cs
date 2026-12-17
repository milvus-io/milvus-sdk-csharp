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
    /// The tag key carrying the SDK operation. Every span uses a logical short name without the <c>Async</c>
    /// suffix: the DML/DQL operations use the logical telemetry name (e.g. <c>Search</c>), and every other call
    /// uses the facade method name minus <c>Async</c> (e.g. <c>CreateCollection</c>).
    /// </summary>
    internal const string OperationTag = "milvus.operation";

    /// <summary>
    /// The tag key carrying the target collection name, when the operation targets a collection. It is applied to
    /// both spans and metrics; because collection names are unbounded user input, metrics carry it as an attribute
    /// dimension, so a deployment with many collections inflates metric cardinality. Collectors that aggregate
    /// these instruments can drop the dimension via an OTel metric View (e.g. <c>AddView</c> excluding
    /// <c>db.collection.name</c>).
    /// </summary>
    internal const string CollectionTag = "db.collection.name";

    /// <summary>
    /// The tag key carrying the outcome of the call on the metric instruments: <c>ok</c>, <c>error</c> or
    /// <c>cancelled</c>. This is the SDK's coarse outcome dimension — deliberately distinct from the span's
    /// <c>rpc.status_code</c>, which carries the canonical gRPC status code name (e.g. <c>OK</c>,
    /// <c>UNAVAILABLE</c>): a server-reported Milvus error has no gRPC status code but is still
    /// <c>error</c>, and a caller cancellation is <c>cancelled</c> rather than <c>CANCELLED</c>.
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
    /// Measures the duration of a completed SDK RPC call, in seconds, per RPC chokepoint invocation. The
    /// stopwatch wraps the whole chokepoint call including transport-retry backoff; a facade-level
    /// schema-mismatch retry re-enters the chokepoint and records separate spans/measurements, so this is not
    /// the whole user operation.
    /// </summary>
    internal static readonly Histogram<double> RpcDuration = Meter.CreateHistogram<double>(
        RpcDurationMetricName,
        unit: "s",
        description: "The duration of a Milvus SDK RPC call (including transport-retry backoff), in seconds.");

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
    /// Wraps an <see cref="IAsyncEnumerable{T}" /> (e.g. iterator paging) in a single <see cref="Activity" />
    /// that spans the whole enumeration, so every page's RPC span nests under one parent. The activity starts on
    /// the first <c>MoveNextAsync</c>, is set as <see cref="Activity.Current" /> for every page (a plain
    /// <c>yield</c>-based iterator cannot do this — the consumer-driven resume would run with a null current
    /// activity), and stops when the enumeration completes or is disposed. Page-level errors are carried by the
    /// nested page spans; the parent is not itself marked Error. Must never break the caller.
    /// </summary>
    internal static IAsyncEnumerable<T> WithApiSpan<T>(
        this IAsyncEnumerable<T> source, string spanName, CancellationToken cancellationToken)
        => new ApiSpanEnumerable<T>(source, spanName, cancellationToken);

    private sealed class ApiSpanEnumerable<T> : IAsyncEnumerable<T>
    {
        private readonly IAsyncEnumerable<T> _source;
        private readonly string _spanName;
        private readonly CancellationToken _cancellationToken;

        internal ApiSpanEnumerable(IAsyncEnumerable<T> source, string spanName, CancellationToken cancellationToken)
        {
            _source = source;
            _spanName = spanName;
            _cancellationToken = cancellationToken;
        }

        public IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = default)
            => new ApiSpanEnumerator<T>(_source.GetAsyncEnumerator(_cancellationToken), _spanName);
    }

    private sealed class ApiSpanEnumerator<T> : IAsyncEnumerator<T>
    {
        private readonly IAsyncEnumerator<T> _inner;
        private readonly string _spanName;
        private Activity? _activity;

        internal ApiSpanEnumerator(IAsyncEnumerator<T> inner, string spanName)
        {
            _inner = inner;
            _spanName = spanName;
        }

        public T Current => _inner.Current;

        public async ValueTask<bool> MoveNextAsync()
        {
            _activity ??= Start();

            // Only make the parent span current when it actually exists. With no SDK listener Start() returns
            // null, and overwriting Activity.Current would erase the host's ambient activity, silently stopping
            // trace propagation for iterator paging (every other path preserves it).
            bool makeCurrent = _activity is not null;
            Activity? previous = Activity.Current;
            if (makeCurrent)
            {
                Activity.Current = _activity;
            }

            try
            {
                bool more = await _inner.MoveNextAsync().ConfigureAwait(false);
                if (!more)
                {
                    Stop();
                }

                return more;
            }
            catch (Exception ex)
            {
                MarkError(ex);
                Stop();
                throw;
            }
            finally
            {
                if (makeCurrent)
                {
                    Activity.Current = previous;
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            Stop();
            await _inner.DisposeAsync().ConfigureAwait(false);
        }

        private Activity? Start()
        {
#pragma warning disable CA1031 // Telemetry must never throw into the caller; the RPC result is authoritative.
            try
            {
                Activity? activity = ActivitySource.StartActivity(_spanName, ActivityKind.Client);
                activity?.SetTag("milvus.api", "true");
                return activity;
            }
            catch (Exception)
            {
                return null;
            }
#pragma warning restore CA1031
        }

        private void Stop()
        {
#pragma warning disable CA1031 // Telemetry must never throw into the caller; the RPC result is authoritative.
            try
            {
                _activity?.Dispose();
            }
            catch (Exception)
            {
            }
#pragma warning restore CA1031
            _activity = null;
        }

        private void MarkError(Exception ex)
        {
#pragma warning disable CA1031 // Telemetry must never throw into the caller; the RPC result is authoritative.
            try
            {
                if (_activity is not null && ex is not OperationCanceledException)
                {
                    _activity.SetStatus(ActivityStatusCode.Error, ex.Message);
                }
            }
            catch (Exception)
            {
            }
#pragma warning restore CA1031
        }
    }

    /// <summary>
    /// The SDK assembly version, used as the <see cref="ActivitySource" />/<see cref="Meter" /> version.
    /// </summary>
    private static string SdkVersion
        => typeof(MilvusClientV2).Assembly.GetName().Version?.ToString() ?? "unknown";
}
