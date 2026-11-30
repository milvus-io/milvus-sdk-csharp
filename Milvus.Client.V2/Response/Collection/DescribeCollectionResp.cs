using Milvus.Client.V2.Types;
using Milvus.Client.V2.Utils;

using System.Globalization;
using System.Text.Json;

namespace Milvus.Client.V2.Responses.Collection;

/// <summary>
/// Represents the result of a <c>DescribeCollection</c> operation.
/// </summary>
public sealed class DescribeCollectionResp
{
    private DescribeCollectionResp(
        long collectionId, string collectionName, CollectionSchema schema, int shardsNum,
        ConsistencyLevel consistencyLevel, ulong createdTimestamp, ulong updateTimestamp,
        IReadOnlyList<string> aliases, IReadOnlyDictionary<string, string> properties,
        string databaseName, long? numPartitions, ulong createdUtcTimestamp, int? schemaVersion)
    {
        CollectionId = collectionId;
        CollectionName = collectionName;
        Schema = schema;
        ShardsNum = shardsNum;
        ConsistencyLevel = consistencyLevel;
        CreatedTimestamp = createdTimestamp;
        UpdateTimestamp = updateTimestamp;
        Aliases = aliases;
        Properties = properties;
        DatabaseName = databaseName;
        NumPartitions = numPartitions;
        CreatedUtcTimestamp = createdUtcTimestamp;
        SchemaVersion = schemaVersion;
    }

    internal static DescribeCollectionResp FromGrpc(Grpc.DescribeCollectionResponse response)
    {
        // DescribeCollectionResponse.properties is a proto repeated KeyValuePair, so duplicate keys are legal
        // on the wire; use last-wins indexer assignment (as elsewhere in this file) so a duplicated property
        // does not abort the whole describe.
        var properties = new Dictionary<string, string>();
        foreach (Grpc.KeyValuePair property in response.Properties)
        {
            properties[property.Key] = property.Value;
        }

        return new(
            response.CollectionID,
            // Guard the singular schema message before dereferencing it (ConvertSchema degrades to an empty
            // schema when null); fall back to the dedicated CollectionName field so the describe still works.
            response.Schema is null ? response.CollectionName : response.Schema.Name,
            ConvertSchema(response.Schema),
            response.ShardsNum,
            (ConsistencyLevel)response.ConsistencyLevel,
            response.CreatedTimestamp,
            response.UpdateTimestamp,
            response.Aliases.ToList(),
            properties,
            response.DbName,
            response.NumPartitions == 0 ? null : response.NumPartitions,
            response.CreatedUtcTimestamp,
            // schema.version is 0 when the collection was created before 2.6.5 (or never altered since);
            // expose it only when the server actually stamped it.
            response.Schema is null ? null : (int?)response.Schema.Version);
    }

    /// <summary>
    /// The collection id.
    /// </summary>
    public long CollectionId { get; }

    /// <summary>
    /// The collection name.
    /// </summary>
    public string CollectionName { get; }

    /// <summary>
    /// The collection schema.
    /// </summary>
    public CollectionSchema Schema { get; }

    /// <summary>
    /// The number of shards.
    /// </summary>
    public int ShardsNum { get; }

    /// <summary>
    /// The consistency level of the collection.
    /// </summary>
    public ConsistencyLevel ConsistencyLevel { get; }

    /// <summary>
    /// The hybrid timestamp at which the collection was created.
    /// </summary>
    public ulong CreatedTimestamp { get; }

    /// <summary>
    /// The hybrid timestamp at which the collection's schema was last updated (e.g. by a field or property
    /// change). Matching the C++ SDK's <c>CollectionDesc::UpdateTime()</c>.
    /// </summary>
    public ulong UpdateTimestamp { get; }

    /// <summary>
    /// The database the collection belongs to, as reported by the server.
    /// </summary>
    public string DatabaseName { get; }

    /// <summary>
    /// The number of default physical partitions, populated for a partition-key collection; <c>null</c> when
    /// not applicable.
    /// </summary>
    public long? NumPartitions { get; }

    /// <summary>
    /// The UTC timestamp at which the collection was created, as reported by the server.
    /// </summary>
    public ulong CreatedUtcTimestamp { get; }

    /// <summary>
    /// The version of the collection's schema, incremented by the server on every schema update
    /// (e.g. a field or property change), and <c>0</c> when the collection was created before the version was
    /// tracked. Mirrors the Java SDK's <c>schemaVersion</c> / pymilvus's <c>schema_version</c>.
    /// </summary>
    public int? SchemaVersion { get; }

    /// <summary>
    /// The aliases of the collection.
    /// </summary>
    public IReadOnlyList<string> Aliases { get; }

    /// <summary>
    /// The collection-level properties (e.g. TTL, consistency override, timezone), as set at creation time or
    /// via <c>AlterCollectionProperties</c>.
    /// </summary>
    public IReadOnlyDictionary<string, string> Properties { get; }

    internal static CollectionSchema ConvertSchema(Grpc.CollectionSchema? grpcSchema)
    {
        if (grpcSchema is null)
        {
            // An empty/partial response may omit the schema message; degrade instead of aborting the describe.
            return new CollectionSchema();
        }

        var schema = new CollectionSchema
        {
            Name = grpcSchema.Name,
            Description = string.IsNullOrEmpty(grpcSchema.Description) ? null : grpcSchema.Description,
            EnableDynamicFields = grpcSchema.EnableDynamicField,
            ExternalSource = string.IsNullOrEmpty(grpcSchema.ExternalSource) ? null : grpcSchema.ExternalSource,
            ExternalSpec = string.IsNullOrEmpty(grpcSchema.ExternalSpec) ? null : grpcSchema.ExternalSpec
        };

        foreach (Grpc.KeyValuePair property in grpcSchema.Properties)
        {
            schema.Properties[property.Key] = property.Value;
        }

        foreach (Grpc.FunctionSchema grpcFunction in grpcSchema.Functions)
        {
            schema.Functions.Add(FunctionSchema.FromGrpc(grpcFunction));
        }

        foreach (Grpc.FieldSchema grpcField in grpcSchema.Fields)
        {
            var rawTypeParams = new Dictionary<string, string>(StringComparer.Ordinal);
            var field = new FieldSchema(
                grpcField.Name,
                (DataType)grpcField.DataType,
                grpcField.IsPrimaryKey,
                grpcField.AutoID,
                grpcField.IsPartitionKey,
                grpcField.Description)
            {
                ElementDataType = grpcField.ElementType == Grpc.DataType.None ? null : (DataType)grpcField.ElementType,
                Nullable = grpcField.Nullable,
                IsFunctionOutput = grpcField.IsFunctionOutput,
                IsClusteringKey = grpcField.IsClusteringKey,
                IsDynamic = grpcField.IsDynamic,
                ExternalField = string.IsNullOrEmpty(grpcField.ExternalField) ? null : grpcField.ExternalField,
                FieldId = grpcField.FieldID,
                RawTypeParams = rawTypeParams
            };

            if (grpcField.DefaultValue is not null)
            {
                field.DefaultValue = ConvertDefaultValue(grpcField.DefaultValue, field.DataType);
            }

            foreach (Grpc.KeyValuePair parameter in grpcField.TypeParams)
            {
                rawTypeParams[parameter.Key] = parameter.Value;

                // The kernel does not validate type_params, so a malformed value must degrade to the default
                // rather than abort the whole DescribeCollection (and any SchemaCache population) -- the Java
                // SDK deliberately try/catches these same parses.
                switch (parameter.Key)
                {
                    // Range-check the long parse against int.MaxValue so a malformed oversized value degrades
                    // to the default instead of silently wrapping negative.
                    case "max_length" when long.TryParse(parameter.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long maxLength) && maxLength <= int.MaxValue:
                        field.MaxLength = (int)maxLength;
                        break;
                    case "dim" when long.TryParse(parameter.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long dim) && dim <= int.MaxValue:
                        field.Dimension = (int)dim;
                        break;
                    case "max_capacity" when long.TryParse(parameter.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long maxCapacity) && maxCapacity <= int.MaxValue:
                        field.MaxCapacity = (int)maxCapacity;
                        break;
                    case "enable_analyzer" when bool.TryParse(parameter.Value, out bool enableAnalyzer):
                        field.EnableAnalyzer = enableAnalyzer;
                        break;
                    case "analyzer_params":
                        try
                        {
                            field.AnalyzerParams = DeserializeAnalyzerParams(parameter.Value);
                        }
                        catch (JsonException)
                        {
                            // Malformed analyzer params degrade to null instead of aborting the describe.
                        }

                        break;
                    case "enable_match" when bool.TryParse(parameter.Value, out bool enableMatch):
                        field.EnableMatch = enableMatch;
                        break;
                    case "multi_analyzer_params":
                        try
                        {
                            field.MultiAnalyzerParams = DeserializeAnalyzerParams(parameter.Value);
                        }
                        catch (JsonException)
                        {
                            // Malformed multi-analyzer params degrade to null instead of aborting the describe.
                        }

                        break;
                }
            }

            schema.Fields.Add(field);
        }

        foreach (Grpc.StructArrayFieldSchema grpcStruct in grpcSchema.StructArrayFields)
        {
            var structField = new StructFieldSchema(
                grpcStruct.Name,
                string.IsNullOrEmpty(grpcStruct.Description) ? "" : grpcStruct.Description)
            {
                Nullable = grpcStruct.Nullable,
                ExternalField = string.IsNullOrEmpty(grpcStruct.ExternalField) ? null : grpcStruct.ExternalField
            };

            foreach (Grpc.KeyValuePair parameter in grpcStruct.TypeParams)
            {
                structField.TypeParams[parameter.Key] = parameter.Value;
            }

            // Read the struct-level capacity once from the wire. Every sub-field carries the same
            // max_capacity type param (a nested Array sub-field instead carries it on the root of its
            // recursive type_schema), but relying on that invariant would let the last sub-field win; parse a
            // single time from either location.
            string? capacityParam = grpcStruct.Fields
                .SelectMany(f => f.TypeParams.Where(p => p.Key == "max_capacity"))
                .Concat(grpcStruct.Fields
                    .Where(f => f.TypeSchema is not null)
                    .Select(f => f.TypeSchema!.TypeParams.Where(p => p.Key == "max_capacity"))
                    .SelectMany(p => p))
                .Select(p => p.Value)
                .FirstOrDefault();
            if (capacityParam is not null
                && long.TryParse(capacityParam, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsedCapacity)
                && parsedCapacity <= int.MaxValue)
            {
                structField.MaxCapacity = (int)parsedCapacity;
            }

            foreach (Grpc.FieldSchema grpcSubField in grpcStruct.Fields)
            {
                // The wire type is Array (scalar) or ArrayOfVector (vector); the real type lives in
                // element_type. A missing element_type is a malformed schema: skip the sub-field rather than
                // silently mislabeling it as an int8 scalar (Int8 is a real type, not an "unknown" sentinel).
                if (grpcSubField.ElementType == Grpc.DataType.None)
                {
                    continue;
                }

                // A nested Array sub-field carries element_type = Array plus a recursive type_schema whose
                // root -> inner -> leaf describe the inner-array capacity and leaf type/nullability; the SDK
                // field becomes an Array whose element type is the leaf type.
                Grpc.TypeSchema? inner = grpcSubField.TypeSchema?.ArrayElement;
                Grpc.TypeSchema? leaf = inner?.ArrayElement;
                bool isNestedArray = grpcSubField.ElementType == Grpc.DataType.Array && leaf is not null;

                var subField = new FieldSchema(
                    // A sub-field added via the bracketed struct[sub] path may be echoed back with its wire
                    // name still carrying the "struct[" prefix; strip it so the user-facing name matches what
                    // was declared at create time (mirroring pymilvus/Java). Create-time sub-fields are already
                    // plain names and pass through unchanged.
                    StructFieldUtils.StripStructSubFieldName(structField.Name, grpcSubField.Name),
                    isNestedArray ? DataType.Array : (DataType)grpcSubField.ElementType,
                    description: string.IsNullOrEmpty(grpcSubField.Description) ? "" : grpcSubField.Description)
                {
                    IsDynamic = grpcSubField.IsDynamic,
                    // The wire element_nullable carries the sub-field's element-level nullability (whether a
                    // struct element's value for this sub-field may be null); the wire nullable carries the
                    // struct's row-level nullability and is not stored per sub-field.
                    Nullable = grpcSubField.ElementNullable,
                    ElementDataType = isNestedArray ? (DataType)leaf!.LeafType : null,
                    ExternalField = string.IsNullOrEmpty(grpcSubField.ExternalField) ? null : grpcSubField.ExternalField
                };

                if (isNestedArray)
                {
                    subField.ElementNullable = leaf!.Nullable;
                    ReadCapacityParam(inner!.TypeParams, value => subField.MaxCapacity = value);
                    ReadLengthParam(leaf.TypeParams, value => subField.MaxLength = value);
                }

                foreach (Grpc.KeyValuePair parameter in grpcSubField.TypeParams)
                {
                    switch (parameter.Key)
                    {
                        // Range-check the long parse against int.MaxValue (like the top-level field loop) so a
                        // malformed oversized value degrades to the default instead of wrapping negative.
                        case "max_length" when long.TryParse(parameter.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long maxLength) && maxLength <= int.MaxValue:
                            subField.MaxLength = (int)maxLength;
                            break;
                        case "dim" when long.TryParse(parameter.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long dim) && dim <= int.MaxValue:
                            subField.Dimension = (int)dim;
                            break;
                        case "max_capacity":
                            // Consumed above for the struct's MaxCapacity; not a sub-field property.
                            break;
                    }
                }

                structField.Fields.Add(subField);
            }

            schema.StructFields.Add(structField);
        }

        return schema;
    }

    private static object? ConvertDefaultValue(Grpc.ValueField value, DataType dataType)
        => dataType switch
        {
            DataType.Bool => value.BoolData,
            DataType.Int8 or DataType.Int16 or DataType.Int32 => value.IntData,
            DataType.Int64 => value.LongData,
            DataType.Float => value.FloatData,
            DataType.Double => value.DoubleData,
            DataType.VarChar or DataType.String => value.StringData,
            // JSON defaults travel in the StringData slot (the create path encodes them as a JSON string, and the
            // proxy round-trips them there); surface the JSON string so write/read stay symmetric.
            DataType.Json => value.StringData,
            // The proxy rewrites timestamptz defaults to the StringData slot as an ISO-8601 string (see Milvus
            // timestamptz.go RewriteTimestampTzDefaultValueToString), so read that first; fall back to the
            // epoch-microsecond slot only when the proxy did not rewrite it. Preserve the full microsecond
            // precision (the raw slot is epoch microseconds; FromUnixTimeMilliseconds(.../1000) would truncate).
            // The offset the original default carried is not recoverable from the absolute epoch value, so the
            // fallback renders in UTC.
            DataType.Timestamptz => !string.IsNullOrEmpty(value.StringData)
                ? value.StringData
                : new DateTimeOffset(1970, 1, 1, 0, 0, 0, TimeSpan.Zero)
                    .AddTicks(value.TimestamptzData * 10)
                    .ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            _ => null
        };

    // Analyzer params are round-tripped through JSON. Deserialize into the same CLR value types the request
    // accepts (string/long/double/bool and nested dictionaries) so that, unlike raw JsonElement values,
    // comparisons like AnalyzerParams["type"] == "english" work and re-serialization keeps the same shape.
    private static Dictionary<string, object>? DeserializeAnalyzerParams(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.ValueKind != JsonValueKind.Object
            ? null
            : document.RootElement.EnumerateObject()
                .ToDictionary(p => p.Name, p => ConvertJsonValue(p.Value));
    }

    private static object ConvertJsonValue(JsonElement element)
        => element.ValueKind switch
        {
            JsonValueKind.String => element.GetString()!,
            JsonValueKind.Number when element.TryGetInt64(out long longValue) => longValue,
            JsonValueKind.Number => element.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null => null!,
            JsonValueKind.Array => element.EnumerateArray().Select(ConvertJsonValue).ToList(),
            _ => element.EnumerateObject().ToDictionary(p => p.Name, p => ConvertJsonValue(p.Value))
        };

    // Parses the max_capacity type param of a nested Array type_schema node, degrading silently like the
    // top-level type_params parses (a malformed value must not abort the whole describe).
    private static void ReadCapacityParam(
        IEnumerable<Grpc.KeyValuePair> parameters, Action<int> assign)
    {
        Grpc.KeyValuePair? capacity = parameters.FirstOrDefault(p => p.Key == "max_capacity");
        if (capacity is not null
            && long.TryParse(capacity.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed)
            && parsed <= int.MaxValue)
        {
            assign((int)parsed);
        }
    }

    // Parses the max_length type param of a nested Array type_schema leaf, degrading silently like the
    // top-level type_params parses.
    private static void ReadLengthParam(
        IEnumerable<Grpc.KeyValuePair> parameters, Action<int> assign)
    {
        Grpc.KeyValuePair? length = parameters.FirstOrDefault(p => p.Key == "max_length");
        if (length is not null
            && long.TryParse(length.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed)
            && parsed <= int.MaxValue)
        {
            assign((int)parsed);
        }
    }
}
