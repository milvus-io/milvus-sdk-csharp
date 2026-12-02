using Milvus.Client.V2.Utils;

namespace Milvus.Client.V2.Types;

/// <summary>
/// A set of optional parameters for performing a query.
/// </summary>
public sealed class QueryParameters
{
    internal List<string>? OutputFieldsInternal { get; private set; }
    internal List<string>? PartitionNamesInternal { get; private set; }

    /// <summary>
    /// The maximum number of rows to return. For a one-shot query this must be positive (the server enforces
    /// the offset+limit bound itself: 16,384 by default, 1,000,000 for collections with
    /// <c>query_mode=large_topk</c>). A query iterator instead accepts <c>0</c> (no rows) and a negative
    /// value (no limit), matching the C++/Rust/Java iterators.
    /// </summary>
    public int? Limit { get; set; }

    /// <summary>
    /// Number of rows to skip. Must be non-negative for a one-shot query; the server enforces the offset+limit
    /// bound itself (16,384 by default, 1,000,000 for collections with <c>query_mode=large_topk</c>).
    /// </summary>
    public int? Offset { get; set; }

    /// <summary>
    /// The consistency level to be used in the query. Defaults to the consistency level configured for the
    /// collection.
    /// </summary>
    public ConsistencyLevel? ConsistencyLevel { get; set; }

    /// <summary>
    /// If set, guarantee that the query is performed after any updates up to the provided timestamp.
    /// </summary>
    public ulong? GuaranteeTimestamp { get; set; }

    /// <summary>
    /// Specifies an optional time travel timestamp; the query will get results based on the data at that point in
    /// time.
    /// </summary>
    public ulong? TimeTravelTimestamp { get; set; }

    /// <summary>
    /// An optional list of partitions to be queried in the collection.
    /// </summary>
    public IList<string> PartitionNames => PartitionNamesInternal ??= new();

    /// <summary>
    /// The names of fields to be returned from the query.
    /// </summary>
    public IList<string> OutputFields => OutputFieldsInternal ??= new();

    /// <summary>
    /// Whether to ignore the growing segments during the query.
    /// </summary>
    public bool? IgnoreGrowing { get; set; }

    /// <summary>
    /// The timezone used for the query, e.g. <c>"+08:00"</c> or <c>"America/New_York"</c>.
    /// </summary>
    public string? Timezone { get; set; }

    /// <summary>
    /// Named expression-template values used by the query's filter expression, for parameterized filters.
    /// </summary>
    /// <example>
    /// <code>
    /// Expression = "age &gt; {minAge} and city in {cities}"
    /// Parameters.FilterTemplates["minAge"] = 21;
    /// Parameters.FilterTemplates["cities"] = new[] { "NYC", "SFO" };
    /// </code>
    /// Placeholders are written with curly braces inside the expression; values may be a scalar
    /// (bool/int/long/float/double/string) or an enumerable of those.
    /// </example>
    public IDictionary<string, object> FilterTemplates { get; } = new Dictionary<string, object>();

    /// <summary>
    /// The primary key values identifying the rows to return. Mutually exclusive with the query's expression;
    /// when set, an expression is generated from the collection's primary key field.
    /// </summary>
    public IReadOnlyList<object>? Ids { get; set; }

    /// <summary>
    /// The ordered list of fields to sort the query results by, carried on the wire <c>order_by_fields</c> key.
    /// </summary>
    public IList<OrderByField> OrderByFields { get; } = new List<OrderByField>();

    /// <summary>
    /// The fields to group the query results by, carried on the wire <c>group_by_fields</c> key (a
    /// comma-separated list of field names).
    /// </summary>
    public IList<string> GroupByFields { get; } = new List<string>();

    /// <summary>
    /// Additional query parameters passed through to the server verbatim (e.g. <c>"advanced_query"</c>),
    /// mirroring the Java SDK's <c>QueryReq.queryParams</c> map.
    /// </summary>
    public IDictionary<string, string> ExtraParameters { get; } = new Dictionary<string, string>();

    // Emits the typed order-by/group-by fields as query params (order_by_fields is "field:asc,field:desc",
    // group_by_fields is "field1,field2"). Supplying the same key through ExtraParameters too would send both
    // and let the proxy keep the first match, silently ignoring the typed list, so it is rejected up front
    // with the same "provide it only once" rule as SearchParameters.
    internal IEnumerable<KeyValuePair<string, string>> ToOrderAndGroupByParams()
    {
        if (OrderByFields.Count > 0 && ExtraParameters.ContainsKey(Constants.OrderByFields))
        {
            throw new ArgumentException(
                "order_by_fields is set both via OrderByFields and via ExtraParameters; provide it only once.",
                nameof(OrderByFields));
        }

        if (GroupByFields.Count > 0 && ExtraParameters.ContainsKey(Constants.GroupByFields))
        {
            throw new ArgumentException(
                "group_by_fields is set both via GroupByFields and via ExtraParameters; provide it only once.",
                nameof(GroupByFields));
        }

        if (OrderByFields.Count > 0)
        {
            yield return new KeyValuePair<string, string>(
                Constants.OrderByFields, string.Join(",", OrderByFields.Select(f => f.ToWireString())));
        }

        if (GroupByFields.Count > 0)
        {
            yield return new KeyValuePair<string, string>(
                Constants.GroupByFields, string.Join(",", GroupByFields));
        }
    }
}
