using Milvus.Client.V2.Types;
using Milvus.Client.V2.Utils;

namespace Milvus.Client.V2.Requests.Dql;

/// <summary>
/// Represents a request to perform a hybrid search, combining the results of multiple ANN searches with a
/// reranker.
/// </summary>
public sealed class HybridSearchReq
{
    /// <summary>
    /// The name of the collection to search in.
    /// </summary>
    public string CollectionName { get; set; } = "";

    /// <summary>
    /// An optional database name to operate on. When empty, the client's currently selected database is used,
    /// matching the Java/C++ SDKs' request-level database override.
    /// </summary>
    public string? DatabaseName { get; set; }

    /// <summary>
    /// The individual ANN search requests to combine.
    /// </summary>
    public IReadOnlyList<AnnSearchReq> SearchRequests { get; set; } = Array.Empty<AnnSearchReq>();

    /// <summary>
    /// The reranker used to combine the results of the individual searches.
    /// </summary>
    public IReranker Reranker { get; set; } = new RrfReranker();

    /// <summary>
    /// The total number of results to return after reranking.
    /// </summary>
    public int Limit { get; set; }

    /// <summary>
    /// The optional hybrid search parameters (partitions, output fields, consistency, etc.).
    /// </summary>
    public SearchParameters? Parameters { get; set; }

    /// <summary>
    /// The row-level security (RLS) principal for the operation. When set, it applies to every sub-search and
    /// takes precedence over any per-sub-request RLS principal.
    /// </summary>
    public string? RlsPrincipal { get; set; }

    /// <summary>
    /// Whether the operation should skip row-level security (RLS) enforcement. When <c>null</c>, the server
    /// default applies.
    /// </summary>
    public bool? SkipRls { get; set; }

    /// <summary>
    /// Optional top-level function chains applied after the sub-requests are fused (e.g. an L2 rerank plan),
    /// mirroring pymilvus's / the Java SDK's top-level <c>function_chains</c> and the proto
    /// <c>HybridSearchRequest.function_chains</c>. Per-leg chains are set on each
    /// <see cref="AnnSearchReq.FunctionChains" />.
    /// </summary>
    public IList<FunctionChain> FunctionChains { get; } = new List<FunctionChain>();

    internal void Validate()
    {
        Verify.NotNullOrWhiteSpace(CollectionName);
        Verify.NotNullOrEmpty(SearchRequests);
        Verify.NotNull(Reranker);

        // Lower-bound guards matching the Java/C++/Rust/Python SDKs (which all keep limit > 0 / offset >= 0
        // and only drop the upper topK cap and the offset+limit window check): reject a non-positive limit and
        // a negative offset up front. The server enforces the topK and offset+limit bounds itself (16,384 by
        // default, 1,000,000 for query_mode=large_topk collections).
        if (Limit < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(Limit), Limit, "Limit must be at least 1");
        }

        if (Parameters?.Offset is < 0)
        {
            throw new ArgumentOutOfRangeException(null, Parameters.Offset, "Offset must be non-negative.");
        }

        if (Reranker is WeightedReranker weightedReranker && weightedReranker.Weights.Count != SearchRequests.Count)
        {
            throw new ArgumentException(
                $"WeightedReranker must have the same number of weights ({weightedReranker.Weights.Count}) as search requests ({SearchRequests.Count})",
                nameof(Reranker));
        }
    }
}
