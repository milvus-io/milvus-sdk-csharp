using Milvus.Client.V2.Types;
using Milvus.Client.V2.Utils;

namespace Milvus.Client.V2.Requests.Dql;

/// <summary>
/// Represents a request to query rows from a collection by expression.
/// </summary>
public sealed class QueryReq
{
    /// <summary>
    /// An optional database name to operate on. When empty, the client's currently selected database is used,
    /// matching the Java/C++ SDKs' request-level database override.
    /// </summary>
    public string? DatabaseName { get; set; }

    /// <summary>
    /// The name of the collection to query.
    /// </summary>
    public string CollectionName { get; set; } = "";

    /// <summary>
    /// The boolean expression identifying the rows to return (e.g. <c>"id in [1, 2, 3]"</c>).
    /// </summary>
    /// <remarks>
    /// Mutually exclusive with <see cref="QueryParameters.Ids" />; setting both throws
    /// <see cref="ArgumentException" /> at request time. When neither an expression nor ids is set, the query
    /// fetches all rows (empty filter), matching the C++/Java SDKs. For parameterized expressions, placeholders
    /// such as <c>"age &gt; {minAge}"</c> can be filled with <see cref="QueryParameters.FilterTemplates" />.
    /// </remarks>
    public string Expression { get; set; } = "";

    /// <summary>
    /// The row-level security (RLS) principal for the operation. When set, Milvus applies the row policies of
    /// the collection to this query.
    /// </summary>
    public string? RlsPrincipal { get; set; }

    /// <summary>
    /// Whether the operation should skip row-level security (RLS) enforcement. When <c>null</c>, the server
    /// default applies.
    /// </summary>
    public bool? SkipRls { get; set; }

    /// <summary>
    /// The optional query parameters.
    /// </summary>
    public QueryParameters? Parameters { get; set; }

    /// <summary>
    /// Optional function chains applied to this query (e.g. a QueryScan grep chain), mirroring pymilvus's / the
    /// Java SDK's <c>function_chains</c> and the proto <c>QueryRequest.function_chains</c>. At most one
    /// QUERY_SCAN chain is supported; requires server support, older servers may ignore it. Exported
    /// <c>output_columns</c> are returned alongside ordinary output fields.
    /// </summary>
    public IList<FunctionChain> FunctionChains { get; } = new List<FunctionChain>();

    internal Grpc.QueryRequest ToGrpcQueryRequest(string? primaryKeyField = null)
    {
        Verify.NotNullOrWhiteSpace(CollectionName);

        bool hasIds = Parameters?.Ids is { Count: > 0 };
        bool hasExpression = !string.IsNullOrWhiteSpace(Expression);
        if (hasIds && hasExpression)
        {
            throw new ArgumentException("Expression and Ids cannot be set at the same time.");
        }

        // An explicitly empty Ids list would otherwise be treated as "not set" and, with no expression, fetch
        // every row; reject it like GetReq/DeleteReq so a filtered-down-to-zero id set cannot silently read the
        // whole collection. When an expression is present the empty Ids list is inert, so only guard the
        // no-expression case.
        if (!hasExpression && Parameters?.Ids is { Count: 0 })
        {
            throw new ArgumentException("Ids must not be an empty list.");
        }

        // Neither an expression nor ids means fetch-all (empty filter), matching the C++/Java SDKs; the proxy
        // treats an empty expr as "all rows".
        if (hasIds && primaryKeyField is null)
        {
            throw new ArgumentException("Ids requires a primary key field to build the query expression.");
        }
        if (hasIds)
        {
            if (Parameters!.Ids!.Any(id => id is null))
            {
                throw new ArgumentException("Ids cannot contain null elements.");
            }

            // Reject mixed numeric/string primary keys up front (the search-by-ids path does the same), so a
            // malformed `pk in [1, "abc"]` fails fast instead of only failing server-side.
            bool hasString = Parameters!.Ids!.Any(id => id is string);
            bool hasNumeric = Parameters!.Ids!.Any(id => id is not string);
            if (hasString && hasNumeric)
            {
                throw new ArgumentException(
                    "Ids cannot mix string and numeric primary key values.");
            }
        }

        // Lower-bound guards matching the Java/C++/Rust/Python SDKs (which all keep limit > 0 / offset >= 0
        // and only drop the upper topK cap and the offset+limit window check): reject a non-positive limit and
        // a negative offset up front. An offset with no limit is not rejected (Java forwards it too) and the
        // server simply does not parse it. The server enforces the limit and offset+limit bounds itself
        // (16,384 by default, 1,000,000 for query_mode=large_topk collections).
        if (Parameters is not null)
        {
            if (Parameters.Limit is < 1)
            {
                throw new ArgumentOutOfRangeException(null, Parameters.Limit,
                    "Limit must be at least 1 (the server rejects a 0/negative limit).");
            }

            if (Parameters.Offset is < 0)
            {
                throw new ArgumentOutOfRangeException(null, Parameters.Offset,
                    "Offset must be non-negative.");
            }
        }

        var request = new Grpc.QueryRequest
        {
            CollectionName = CollectionName,
            // A whitespace-only expression is treated as "no expression" (fetch-all) by hasExpression above;
            // send the trimmed empty string so the proxy does not fail parsing literal whitespace.
            Expr = hasIds ? MilvusClientV2.BuildPrimaryKeyExpression(primaryKeyField!, Parameters!.Ids!) : Expression.Trim()
        };

        if (Parameters is not null)
        {
            if (Parameters.PartitionNamesInternal?.Count > 0)
            {
                request.PartitionNames.AddRange(Parameters.PartitionNamesInternal);
            }
            if (Parameters.OutputFieldsInternal?.Count > 0)
            {
                request.OutputFields.AddRange(Parameters.OutputFieldsInternal);
            }
            if (Parameters.Limit is not null)
            {
                request.QueryParams.Add(new Grpc.KeyValuePair { Key = "limit", Value = Parameters.Limit.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) });
            }
            if (Parameters.Offset is not null)
            {
                request.QueryParams.Add(new Grpc.KeyValuePair { Key = "offset", Value = Parameters.Offset.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) });
            }
            if (Parameters.TimeTravelTimestamp is not null)
            {
                request.TravelTimestamp = Parameters.TimeTravelTimestamp.Value;
            }
            if (Parameters.IgnoreGrowing is not null)
            {
                request.QueryParams.Add(new Grpc.KeyValuePair
                {
                    Key = "ignore_growing",
                    Value = Parameters.IgnoreGrowing.Value ? "true" : "false"
                });
            }
            if (Parameters.Timezone is not null)
            {
                request.QueryParams.Add(new Grpc.KeyValuePair { Key = "timezone", Value = Parameters.Timezone });
            }
            foreach (KeyValuePair<string, object> template in Parameters.FilterTemplates)
            {
                request.ExprTemplateValues[template.Key] = Milvus.Client.V2.MilvusClientV2.ToTemplateValue(template.Value);
            }
            foreach (KeyValuePair<string, string> extra in Parameters.ExtraParameters)
            {
                request.QueryParams.Add(new Grpc.KeyValuePair { Key = extra.Key, Value = extra.Value });
            }

            // Typed order-by/group-by fields ride the query params as "field:asc,field:desc" and
            // "field1,field2".
            foreach (KeyValuePair<string, string> orderGroupBy in Parameters.ToOrderAndGroupByParams())
            {
                request.QueryParams.Add(new Grpc.KeyValuePair { Key = orderGroupBy.Key, Value = orderGroupBy.Value });
            }
            if (Parameters.ConsistencyLevel is { } cl)
            {
                request.ConsistencyLevel = (Grpc.ConsistencyLevel)(int)cl;
            }
            else
            {
                // Unset consistency falls back to the collection's configured level (server default), the
                // same as when no QueryParameters are provided at all.
                request.UseDefaultConsistency = true;
            }
        }
        else
        {
            request.UseDefaultConsistency = true;
        }

        request.DbName = DatabaseName ?? "";

        // Query-scan function chains are a single QUERY_SCAN-stage chain with at least one op, mirroring
        // pymilvus's query_request validation (ParamError on more than one chain, a non-QUERY_SCAN chain, or an
        // op-less chain). QueryReq chains run on query candidates, unlike the rerank chains carried by
        // SearchReq, so a rerank-staged chain is rejected client-side here.
        if (FunctionChains.Count > 1)
        {
            throw new ArgumentException("QueryReq.FunctionChains must contain at most one chain.");
        }

        foreach (FunctionChain chain in FunctionChains)
        {
            if (chain.Stage != FunctionChainStage.QueryScan)
            {
                throw new ArgumentException(
                    "QueryReq.FunctionChains only supports the QueryScan stage (e.g. grep).");
            }

            if (chain.Ops.Count == 0)
            {
                throw new ArgumentException(
                    "QueryReq.FunctionChains must contain at least one operation.");
            }
        }

        foreach (FunctionChain chain in FunctionChains)
        {
            request.FunctionChains.Add(chain.ToGrpc());
        }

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
