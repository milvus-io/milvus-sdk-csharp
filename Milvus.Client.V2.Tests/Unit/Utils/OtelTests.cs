using System.Diagnostics;
using Xunit;

using Milvus.Client.V2;

namespace Milvus.Client.V2.Tests.Unit.Utils;

[Trait("Category", "Unit")]
public class OtelTests
{
    [Fact]
    public void Activity_source_and_meter_are_publicly_documented()
    {
        // The source/meter name is the contract consumers configure their OpenTelemetry collector with.
        Assert.Equal("Milvus.Client.V2", MilvusClientV2.ActivitySourceName);
        Assert.Equal(MilvusClientV2.ActivitySourceName, Otel.ActivitySource.Name);
        Assert.Equal(MilvusClientV2.ActivitySourceName, Otel.Meter.Name);
    }

    [Fact]
    public void W3C_trace_parent_uses_version_traceid_spanid_flags()
    {
        using var listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);

        using Activity activity = Otel.ActivitySource.StartActivity("test", ActivityKind.Client)!;

        Assert.Equal(
            $"00-{activity.TraceId}-{activity.SpanId}-01",
            Otel.GetW3CTraceParent(activity));
    }

    [Fact]
    public void W3C_trace_parent_uses_00_flags_when_not_recorded()
    {
        // AllData samples the activity but does not set the Recorded flag, so the traceparent flags are "00".
        using var listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData
        };
        ActivitySource.AddActivityListener(listener);

        using Activity activity = Otel.ActivitySource.StartActivity("test", ActivityKind.Client)!;

        Assert.Equal(
            $"00-{activity.TraceId}-{activity.SpanId}-00",
            Otel.GetW3CTraceParent(activity));
    }
}
