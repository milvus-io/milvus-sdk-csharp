using Milvus.Client.V2.Types;
using Milvus.Client.V2.Utils;

namespace Milvus.Client.V2.Requests.Dql;

/// <summary>
/// Represents a request to fetch rows by primary key.
/// </summary>
public sealed class GetReq
{
    /// <summary>
    /// An optional database name to operate on. When empty, the client's currently selected database is used,
    /// matching the Java/C++ SDKs' request-level database override.
    /// </summary>
    public string? DatabaseName { get; set; }

    /// <summary>
    /// The name of the collection.
    /// </summary>
    public string CollectionName { get; set; } = "";

    /// <summary>
    /// The primary key values to fetch.
    /// </summary>
    public IReadOnlyList<object> Ids { get; set; } = Array.Empty<object>();

    /// <summary>
    /// An optional partition name to restrict the fetch to. When empty, all partitions are queried. For
    /// multiple partitions use <see cref="Partitions" />.
    /// </summary>
    public string? PartitionName { get; set; }

    /// <summary>
    /// An optional set of partition names to restrict the fetch to, matching the C++ SDK's <c>GetRequest</c>.
    /// When empty, all partitions are queried.
    /// </summary>
    public IReadOnlyList<string>? Partitions { get; set; }

    /// <summary>
    /// The consistency level for the fetch. When unset, <see cref="ConsistencyLevel.Session" /> is used,
    /// matching the C++ SDK's default for Get.
    /// </summary>
    public ConsistencyLevel? ConsistencyLevel { get; set; }

    /// <summary>
    /// The row-level security (RLS) principal for the operation. When set, Milvus applies the row policies of
    /// the collection to this fetch.
    /// </summary>
    public string? RlsPrincipal { get; set; }

    /// <summary>
    /// Whether the operation should skip row-level security (RLS) enforcement. When <c>null</c>, the server
    /// default applies.
    /// </summary>
    public bool? SkipRls { get; set; }

    /// <summary>
    /// The fields to return. Empty means all fields.
    /// </summary>
    public IReadOnlyList<string>? OutputFields { get; set; }

    /// <summary>
    /// Additional query parameters passed through to the underlying query request, such as
    /// <c>timezone</c>, <c>time_fields</c>, <c>offset</c>, <c>limit</c>, <c>ignore_growing</c> and
    /// <c>order_by_fields</c>. Mirrors the Java/C++ SDKs, which forward a query-params map (or
    /// <c>AddExtraParam</c>) on Get.
    /// </summary>
    public IDictionary<string, string> ExtraParameters { get; } = new Dictionary<string, string>();

    internal Grpc.QueryRequest ToGrpcQueryRequest(string primaryKeyField)
    {
        Verify.NotNullOrWhiteSpace(CollectionName);
        Verify.NotNullOrEmpty(Ids);

        // A null element would render as an empty string in `pk in [...]`; reject it up front. (Unlike
        // QueryReq/DeleteReq, GetReq intentionally supports mixing string and numeric primary keys -- see
        // Get_supports_mixed_id_types.)
        if (Ids.Any(id => id is null))
        {
            throw new ArgumentException("Ids cannot contain null elements.");
        }

        var request = new Grpc.QueryRequest
        {
            CollectionName = CollectionName,
            Expr = MilvusClientV2.BuildPrimaryKeyExpression(primaryKeyField, Ids)
        };

        // PartitionName and Partitions are alternatives; reject the combination so a partition listed in both
        // is not appended twice on the wire (mirroring DeleteReq/QueryReq mutual exclusion).
        if (PartitionName is not null && Partitions is { Count: > 0 })
        {
            throw new ArgumentException(
                "PartitionName and Partitions are mutually exclusive; specify only one.");
        }

        if (PartitionName is not null)
        {
            request.PartitionNames.Add(PartitionName);
        }

        if (Partitions is { Count: > 0 })
        {
            request.PartitionNames.AddRange(Partitions);
        }

        if (OutputFields is { Count: > 0 })
        {
            request.OutputFields.AddRange(OutputFields);
        }

        if (ConsistencyLevel is { } consistencyLevel)
        {
            request.ConsistencyLevel = (Grpc.ConsistencyLevel)(int)consistencyLevel;
        }

        foreach (KeyValuePair<string, string> parameter in ExtraParameters)
        {
            request.QueryParams.Add(new Grpc.KeyValuePair { Key = parameter.Key, Value = parameter.Value });
        }

        request.DbName = DatabaseName ?? "";

        if (!string.IsNullOrEmpty(RlsPrincipal))
        {
            request.RlsPrincipal = RlsPrincipal;
        }

        if (SkipRls is not null)
        {
            request.SkipRls = SkipRls.Value;
        }

        return request;
    }
}
