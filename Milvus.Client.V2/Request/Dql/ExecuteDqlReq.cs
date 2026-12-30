namespace Milvus.Client.V2.Requests.Dql;

/// <summary>
/// Represents a request to execute an ordered batch of independent read-only DQL operations in a single RPC,
/// mirroring pymilvus's <c>execute_dql</c> and the proto <c>ExecuteDQLRequest</c>.
/// </summary>
public sealed class ExecuteDqlReq
{
    /// <summary>
    /// The non-empty ordered list of search requests to execute. Results are returned in the same order; each
    /// item may target a different database (via <see cref="SearchReq.DatabaseName" />) and collection.
    /// </summary>
    public IReadOnlyList<SearchReq> Requests { get; set; } = Array.Empty<SearchReq>();

    /// <summary>
    /// The maximum number of sub-requests executed concurrently on the server. <c>0</c> uses the server default.
    /// </summary>
    public uint MaxConcurrency { get; set; }

    /// <summary>
    /// An optional server-side shared execution budget in milliseconds, measured from batch receipt. When
    /// <c>null</c>, no budget is set. This budget is NOT applied as a gRPC transport deadline, so completed items
    /// and per-item timeout statuses can still be delivered when it expires.
    /// </summary>
    public long? TimeoutMs { get; set; }
}
