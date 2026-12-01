using Milvus.Client.V2.Utils;

namespace Milvus.Client.V2.Types;

/// <summary>
/// Describes a function in a collection schema, such as a BM25 full-text-search or text-embedding function.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1716:IdentifiersShouldNotMatchKeywords",
    Justification = "Type name mirrors the Java/C++/Rust SDKs' user-facing 'Function' creation type; the wire type stays Grpc.FunctionSchema.")]
public sealed class Function
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Function"/> class.
    /// </summary>
    /// <param name="name">The name of the function.</param>
    /// <param name="type">The type of the function.</param>
    /// <param name="inputFieldNames">The names of the input fields.</param>
    /// <param name="outputFieldNames">The names of the output fields.</param>
    /// <param name="description">An optional description of the function.</param>
    /// <param name="id">An optional ID for the function.</param>
    public Function(string name, FunctionType type, IEnumerable<string> inputFieldNames, IEnumerable<string> outputFieldNames, string description = "", long id = 0)
    {
        Verify.NotNullOrWhiteSpace(name);
        Verify.NotNull(inputFieldNames);
        Verify.NotNull(outputFieldNames);
        Name = name;
        Id = id;
        Type = type;
        _inputFieldNames.AddRange(inputFieldNames);
        _outputFieldNames.AddRange(outputFieldNames);
        Description = description;
    }

    private readonly List<string> _inputFieldNames = new();
    private readonly List<string> _outputFieldNames = new();
    private readonly List<long> _inputFieldIds = new();
    private readonly List<long> _outputFieldIds = new();

    /// <summary>
    /// The ID of the function.
    /// </summary>
    public long Id { get; }

    /// <summary>
    /// The name of the function.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// The type of the function.
    /// </summary>
    public FunctionType Type { get; }

    /// <summary>
    /// A description of the function.
    /// </summary>
    public string Description { get; }

    /// <summary>
    /// The names of the input fields.
    /// </summary>
    public IList<string> InputFieldNames => _inputFieldNames;

    /// <summary>
    /// The names of the output fields.
    /// </summary>
    public IList<string> OutputFieldNames => _outputFieldNames;

    /// <summary>
    /// The IDs of the input fields. Server-assigned, populated only by <c>describe_collection</c>; not sent on
    /// create (mirrors the Java SDK's <c>inputFieldIds</c>).
    /// </summary>
    public IList<long> InputFieldIds => _inputFieldIds;

    /// <summary>
    /// The IDs of the output fields. Server-assigned, populated only by <c>describe_collection</c>; not sent on
    /// create (mirrors the Java SDK's <c>outputFieldIds</c>).
    /// </summary>
    public IList<long> OutputFieldIds => _outputFieldIds;

    /// <summary>
    /// Optional function parameters sent to the server, e.g. BM25 knn settings or, for a
    /// <see cref="FunctionType.TextEmbedding" /> function, the embedding <c>model_name</c> and related settings.
    /// Defaults to <see langword="null" />.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA2227:CollectionPropertiesShouldBeReadOnly",
        Justification = "Params is a nullable per-function configuration blob the caller replaces wholesale to configure a function, mirroring Java's setParams / Rust's set_params; null means unset.")]
    public IDictionary<string, string>? Params { get; set; }

    internal static Function FromGrpc(Grpc.FunctionSchema grpc)
    {
        var function = new Function(
            grpc.Name,
            (FunctionType)grpc.Type,
            grpc.InputFieldNames,
            grpc.OutputFieldNames,
            grpc.Description,
            grpc.Id)
        {
            Params = grpc.Params.Count > 0 ? grpc.Params.ToDictionary(p => p.Key, p => p.Value) : null
        };
        function._inputFieldIds.AddRange(grpc.InputFieldIds);
        function._outputFieldIds.AddRange(grpc.OutputFieldIds);
        return function;
    }

    internal Grpc.FunctionSchema ToGrpcFunctionSchema()
    {
        var result = new Grpc.FunctionSchema
        {
            Name = Name,
            Id = Id,
            Type = (Grpc.FunctionType)(int)Type,
            Description = Description
        };
        result.InputFieldNames.AddRange(_inputFieldNames);
        result.OutputFieldNames.AddRange(_outputFieldNames);
        if (Params is not null)
        {
            foreach (KeyValuePair<string, string> parameter in Params)
            {
                result.Params.Add(new Grpc.KeyValuePair { Key = parameter.Key, Value = parameter.Value });
            }
        }
        return result;
    }
}
