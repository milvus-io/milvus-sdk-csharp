using Milvus.Client.V2.Requests.Collection;
using Milvus.Client.V2.Requests.Dml;
using Milvus.Client.V2.Responses.Collection;
using Milvus.Client.V2.Responses.Dml;
using Milvus.Client.V2.Types;
using Milvus.Client.V2.Utils;

namespace Milvus.Client.V2;

public sealed partial class MilvusClientV2
{
    // Builds a per-call retry config for conditional writes: a write_condition makes the write conditional on
    // the stored version column, so a replay of the RPC after it was sent could apply the write twice (e.g.
    // allocate a fresh AutoID PK and insert a duplicate row). It clones the client's configured retry policy and
    // only flips the transport-level (RpcException) retry off — the admission-level RateLimit retry and all
    // other user settings (MaxRetryTimes, backoff, RetryOnRateLimit, MaxRetryTimeout) are preserved.
    private RetryConfig WithNoTransportRetry()
    {
        RetryConfig clone = _retryConfig.Clone();
        clone.RetryOnTransportError = false;
        return clone;
    }
    /// <summary>
    /// Inserts rows into a collection, recording the mutation timestamp for Session consistency
    /// (see design doc §5.1.2).
    /// </summary>
    /// <example>
    /// Row-based insert:
    /// <code>
    /// MutationResp result = await client.InsertAsync(new InsertReq
    /// {
    ///     CollectionName = "book",
    ///     RowsData =
    ///     [
    ///         new Dictionary&lt;string, object?&gt; { ["id"] = 1L, ["title"] = "A", ["vector"] = new[] { 0.1f, 0.2f } },
    ///         new Dictionary&lt;string, object?&gt; { ["id"] = 2L, ["title"] = "B", ["vector"] = new[] { 0.3f, 0.4f } }
    ///     ]
    /// });
    /// </code>
    /// Column-based insert:
    /// <code>
    /// await client.InsertAsync(new InsertReq
    /// {
    ///     CollectionName = "book",
    ///     ColumnsData =
    ///     [
    ///         FieldData.Create("id", new long[] { 1, 2 }),
    ///         FieldData.CreateVarChar("title", new[] { "A", "B" })
    ///     ]
    /// });
    /// </code>
    /// <see cref="InsertReq.ColumnsData" /> and <see cref="InsertReq.RowsData" /> are mutually exclusive.
    /// </example>
    /// <param name="request">The request containing the collection name and field data.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    public async Task<MutationResp> InsertAsync(
        InsertReq request,
        CancellationToken cancellationToken = default)
    {
        // async (not a plain Task-return) so the parent span survives the awaits and brackets the whole
        // operation (schema load + insert + retry), not just until the Task is returned.
        using ApiSpanScope api = BeginApiSpan(nameof(InsertAsync));

        Verify.NotNull(request);
        return await RecordLogicalOperationAsync(
            "Insert", request.CollectionName,
            () => InsertAsync(request, allowRetry: true, cancellationToken)).ConfigureAwait(false);
    }

    private async Task<MutationResp> InsertAsync(
        InsertReq request,
        bool allowRetry,
        CancellationToken cancellationToken)
    {
        Verify.NotNull(request);

        // Surface connection/auth failures up front, then treat an empty data list as a no-op: return an
        // empty result without issuing the DML RPC (mirroring the Java SDK, which short-circuits empty
        // insert data to an empty InsertResp). Keeping the short-circuit after the connection check means a
        // misconfigured client fails rather than silently reporting success.
        await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);

        if (request.ColumnsData.Count == 0 && request.RowsData.Count == 0)
        {
            return MutationResp.Empty();
        }

        string databaseName = ResolveDatabaseName(request.DatabaseName);

        // Describe the collection (cache-served) to stamp the request with the schema timestamp, so the
        // server can detect a stale schema and return SchemaMismatch instead of mis-encoding the data.
        DescribeCollectionResp description = await DescribeCollectionAsync(
            new Requests.Collection.DescribeCollectionReq
            {
                DatabaseName = request.DatabaseName,
                CollectionName = request.CollectionName
            },
            cancellationToken).ConfigureAwait(false);

        request.SchemaTimestamp = description.UpdateTimestamp;
        ApplyRowData(request, description.Schema, isUpsert: false);
        ValidateDataAgainstSchema(request.ColumnsData, description.Schema, isUpsert: false, isPartialUpdate: false);
        Grpc.InsertRequest grpcRequest = request.ToGrpcInsertRequest();
        try
        {
            Grpc.MutationResult response = await InvokeAsync(
                    GrpcClient.InsertAsync, grpcRequest, static r => r.Status, cancellationToken)
                .ConfigureAwait(false);

            CollectionTsCache.Instance.Set(_endpoint, databaseName, request.CollectionName, unchecked((long)response.Timestamp));

            return MutationResp.FromGrpc(response);
        }
        catch (MilvusException ex)
        {
            // Any real server failure invalidates the cached schema (the collection may have been recreated or
            // altered under us), mirroring the C++ post-DML invalidation on every real failure. A
            // SchemaMismatch additionally triggers one force-refresh retry (the invalidate below forces the
            // retry's describe to reload), matching the C++ DATA_UNMATCH_SCHEMA recovery path.
            SchemaCache.Instance.Invalidate(_endpoint, databaseName, request.CollectionName);
            if (ex.ErrorCode != MilvusErrorCode.SchemaMismatch || !allowRetry)
            {
                throw;
            }

            return await InsertAsync(request, allowRetry: false, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Upserts (inserts or updates) rows into a collection, recording the mutation timestamp for Session
    /// consistency.
    /// </summary>
    /// <param name="request">The request containing the collection name and field data.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    public async Task<MutationResp> UpsertAsync(
        UpsertReq request,
        CancellationToken cancellationToken = default)
    {
        // async (not a plain Task-return) so the parent span survives the awaits and brackets the whole
        // operation (schema load + upsert + retry), not just until the Task is returned.
        using ApiSpanScope api = BeginApiSpan(nameof(UpsertAsync));

        Verify.NotNull(request);
        return await RecordLogicalOperationAsync(
            "Upsert", request.CollectionName,
            () => UpsertAsync(request, allowRetry: true, cancellationToken)).ConfigureAwait(false);
    }

    private async Task<MutationResp> UpsertAsync(
        UpsertReq request,
        bool allowRetry,
        CancellationToken cancellationToken)
    {
        Verify.NotNull(request);

        // Surface connection/auth failures up front, then treat an empty data list as a no-op: return an
        // empty result without issuing the DML RPC (mirroring the Java SDK, which short-circuits empty
        // upsert data to an empty UpsertResp).
        await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);

        if (request.ColumnsData.Count == 0 && request.RowsData.Count == 0)
        {
            return MutationResp.Empty();
        }

        string databaseName = ResolveDatabaseName(request.DatabaseName);

        // Same schema-timestamp stamping as InsertAsync (see above).
        DescribeCollectionResp description = await DescribeCollectionAsync(
            new Requests.Collection.DescribeCollectionReq
            {
                DatabaseName = request.DatabaseName,
                CollectionName = request.CollectionName
            },
            cancellationToken).ConfigureAwait(false);

        request.SchemaTimestamp = description.UpdateTimestamp;

        // Guard malformed FieldOps entries here (before the effectivePartialUpdate scan and
        // ValidateWriteConditionData below), mirroring the ToGrpcUpsertRequest guard, so a null entry surfaces
        // as a clear ArgumentException instead of a raw NullReferenceException.
        request.ValidateFieldOps();

        // A write_condition implies a partial update regardless of the explicit flag (mirroring pymilvus), so
        // the effective flag drives the schema-aware validation exactly like a FieldOps-based partial upsert.
        bool effectivePartialUpdate = request.PartialUpdate
            || request.FieldOps.Any(op => op.OpType != FieldPartialUpdateOpType.Replace)
            || request.WriteCondition is not null;

        // The write-condition version column must exist in the described schema. A cached schema can be stale
        // (e.g. the version column was just added), so mirror pymilvus's retry_on_schema_mismatch recovery on
        // a client-side miss: invalidate the cache and re-describe once before failing.
        if (request.WriteCondition is { } writeCondition)
        {
            description = await ValidateWriteConditionSchemaAsync(
                    request, writeCondition, description, allowRetry, cancellationToken)
                .ConfigureAwait(false);
            request.SchemaTimestamp = description.UpdateTimestamp;
        }

        ApplyRowData(request, description.Schema, isUpsert: true, isPartialUpdate: effectivePartialUpdate);
        ValidateDataAgainstSchema(request.ColumnsData, description.Schema, isUpsert: true, isPartialUpdate: effectivePartialUpdate);
        if (request.WriteCondition is { } condition)
        {
            ValidateWriteConditionData(request, condition);
        }

        Grpc.UpsertRequest grpcRequest = request.ToGrpcUpsertRequest();
        try
        {
            // A write_condition makes the write conditional on the stored version column, so a transport-level
            // replay after the RPC was sent could apply the write twice (e.g. allocate a fresh AutoID PK and
            // insert a duplicate row). The conditional-write design treats errors after the request is sent as
            // terminal: disable the transport retry and the global-cluster routing retry (both replay the whole
            // RPC), while preserving the user's full retry policy for the retained RateLimit retry.
            bool conditionalWrite = request.WriteCondition is not null;
            RetryConfig? retryConfig = conditionalWrite ? WithNoTransportRetry() : null;
            Grpc.MutationResult response = await InvokeAsync(
                    GrpcClient.UpsertAsync, grpcRequest, static r => r.Status, cancellationToken,
                    retryConfig: retryConfig, extraRetryable: conditionalWrite ? static _ => false : null)
                .ConfigureAwait(false);

            CollectionTsCache.Instance.Set(_endpoint, databaseName, request.CollectionName, unchecked((long)response.Timestamp));

            return MutationResp.FromGrpc(response);
        }
        catch (MilvusException ex)
        {
            // Same recreate/schema-change recovery as InsertAsync: invalidate on any real failure, retry once
            // on SchemaMismatch (force-refreshing the schema via the invalidate).
            SchemaCache.Instance.Invalidate(_endpoint, databaseName, request.CollectionName);
            if (ex.ErrorCode != MilvusErrorCode.SchemaMismatch || !allowRetry)
            {
                throw;
            }

            return await UpsertAsync(request, allowRetry: false, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Deletes rows from a collection by expression, recording the mutation timestamp for Session consistency.
    /// </summary>
    /// <param name="request">The request containing the collection name and delete expression.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    public async Task<MutationResp> DeleteAsync(
        DeleteReq request,
        CancellationToken cancellationToken = default)
    {
        using ApiSpanScope api = BeginApiSpan(nameof(DeleteAsync));
        Verify.NotNull(request);

        await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);

        string databaseName = ResolveDatabaseName(request.DatabaseName);

        string? primaryKeyField = null;
        if (request.Ids is { Count: > 0 })
        {
            DescribeCollectionResp description = await DescribeCollectionAsync(
                new Requests.Collection.DescribeCollectionReq
                {
                    DatabaseName = request.DatabaseName,
                    CollectionName = request.CollectionName
                },
                cancellationToken).ConfigureAwait(false);

            primaryKeyField = description.Schema.Fields.SingleOrDefault(f => f.IsPrimaryKey)?.Name
                ?? throw new MilvusException(MilvusErrorCode.UnexpectedError,
                    $"Collection '{request.CollectionName}' has no primary key field.");
        }

        Grpc.DeleteRequest grpcRequest = request.ToGrpcDeleteRequest(primaryKeyField);
        Grpc.MutationResult response = await InvokeAsync(
                GrpcClient.DeleteAsync, grpcRequest, static r => r.Status, cancellationToken)
            .ConfigureAwait(false);

        CollectionTsCache.Instance.Set(_endpoint, databaseName, request.CollectionName, unchecked((long)response.Timestamp));

        return MutationResp.FromGrpc(response);
    }

    // Converts row-based data (if any) to columnar FieldData using the collection schema, replacing the
    // request's Data. Both input shapes cannot be set at once. RowsData is consumed (cleared) after the
    // conversion so a SchemaMismatch retry re-entering this method does not hit the mutual-exclusion guard.
    private static void ApplyRowData(InsertReq request, CollectionSchema schema, bool isUpsert)
    {
        if (request.RowsData.Count > 0)
        {
            if (request.ColumnsData.Count > 0)
            {
                throw new ArgumentException("Data and Rows cannot both be set.", nameof(request));
            }

            request.ColumnsData = RowDataConverter.ConvertRows(request.RowsData, schema, isUpsert);
            request.RowsData = Array.Empty<IDictionary<string, object?>>();
        }
    }

    private static void ApplyRowData(UpsertReq request, CollectionSchema schema, bool isUpsert, bool isPartialUpdate)
    {
        if (request.RowsData.Count > 0)
        {
            if (request.ColumnsData.Count > 0)
            {
                throw new ArgumentException("Data and Rows cannot both be set.", nameof(request));
            }

            request.ColumnsData = RowDataConverter.ConvertRows(
                request.RowsData, schema, isUpsert, isPartialUpdate, request.FieldOps);
            request.RowsData = Array.Empty<IDictionary<string, object?>>();
        }
    }

    // Ensures the write-condition version column exists in the described schema and satisfies the proto's
    // field constraints. A cached schema may be stale (e.g. the column was just added to the collection), so on
    // the first miss this invalidates the schema cache and re-describes once before failing — mirroring pymilvus,
    // which raises DataNotMatchException so its schema-refresh retry recovers. Returns the (possibly refreshed)
    // description.
    private async Task<DescribeCollectionResp> ValidateWriteConditionSchemaAsync(
        UpsertReq request, WriteCondition condition, DescribeCollectionResp description,
        bool allowRetry, CancellationToken cancellationToken)
    {
        FieldSchema? field = description.Schema.Fields.FirstOrDefault(f => f.Name == condition.Field);
        if (field is null)
        {
            if (allowRetry)
            {
                SchemaCache.Instance.Invalidate(_endpoint, ResolveDatabaseName(request.DatabaseName), request.CollectionName);
                description = await DescribeCollectionAsync(
                    new Requests.Collection.DescribeCollectionReq
                    {
                        DatabaseName = request.DatabaseName,
                        CollectionName = request.CollectionName
                    },
                    cancellationToken).ConfigureAwait(false);

                field = description.Schema.Fields.FirstOrDefault(f => f.Name == condition.Field);
            }

            if (field is null)
            {
                throw new ArgumentException(
                    $"write_condition field '{condition.Field}' is absent from the schema of collection '{request.CollectionName}'.",
                    nameof(request));
            }
        }

        ValidateWriteConditionField(field, condition);
        return description;
    }

    // Enforces the proto's WriteCondition.Field constraints client-side, mirroring the schema-aware validation
    // posture used elsewhere in the SDK: the version column must be an ordinary Int8/Int16/Int32/Int64 scalar
    // that is not a primary key, partition key, clustering key or dynamic field. Struct sub-fields are already
    // excluded because they live under StructFields, not the top-level Fields scanned above.
    private static void ValidateWriteConditionField(FieldSchema field, WriteCondition condition)
    {
        bool validType = field.DataType is DataType.Int8 or DataType.Int16 or DataType.Int32 or DataType.Int64;
        if (field.IsPrimaryKey || field.IsPartitionKey || field.IsClusteringKey || field.IsDynamic || !validType)
        {
            throw new ArgumentException(
                $"write_condition field '{condition.Field}' must be an ordinary Int8/Int16/Int32/Int64 scalar " +
                "column that is not a primary key, partition key, clustering key or dynamic field.",
                nameof(condition));
        }
    }

    // Validates the write-condition inputs against the (already converted) columnar data, mirroring pymilvus's
    // _apply_write_condition: the version column must be supplied, and field_ops must stay compatible with the
    // comparison (GTE permits only REPLACE everywhere; the version field itself permits only REPLACE).
    private static void ValidateWriteConditionData(UpsertReq request, WriteCondition condition)
    {
        if (!request.ColumnsData.Any(f => f.FieldName == condition.Field))
        {
            throw new ArgumentException(
                $"write_condition version column '{condition.Field}' must be supplied in the upsert data.",
                nameof(request));
        }

        foreach (FieldPartialUpdateOp op in request.FieldOps)
        {
            if (op.OpType != FieldPartialUpdateOpType.Replace
                && (op.FieldName == condition.Field || condition.Op == WriteConditionOp.Gte))
            {
                throw new ArgumentException(
                    "write_condition is incompatible with the supplied field_ops: the version field permits only " +
                    "REPLACE" + (condition.Op == WriteConditionOp.Gte
                        ? " and a GTE condition permits only REPLACE on every field."
                        : "."),
                    nameof(request));
            }
        }
    }

    // Validates the provided columnar data against the collection schema, mirroring the C++ SDK's
    // CheckInsertInput: per-row vector dimension, text/array length caps, sparse index/value range, and the
    // auto-ID primary-key presence rule. This catches data the server would reject with a clearer error.
    private static void ValidateDataAgainstSchema(
        IReadOnlyList<FieldData> data, CollectionSchema schema, bool isUpsert, bool isPartialUpdate)
    {
        var schemaFields = new Dictionary<string, FieldSchema>(StringComparer.Ordinal);
        foreach (FieldSchema field in schema.Fields)
        {
            schemaFields[field.Name] = field;
        }

        var providedFields = new HashSet<string>(StringComparer.Ordinal);

        foreach (FieldData field in data)
        {
            if (field.IsDynamic || field.FieldName.Length == 0)
            {
                continue;
            }

            if (!schemaFields.TryGetValue(field.FieldName, out FieldSchema? schemaField))
            {
                // Unknown fields are either dynamic (handled above) or rejected server-side; skip.
                continue;
            }

            if (schemaField.IsFunctionOutput)
            {
                // Function output (e.g. BM25) fields are filled by the server; values must never be provided,
                // mirroring the C++ CheckInsertInput.
                throw new ArgumentException(
                    $"Field '{field.FieldName}' is a function output field and its value is filled by the server; " +
                    "it must not be provided in the data.", nameof(data));
            }

            providedFields.Add(field.FieldName);
            ValidateFieldData(field, schemaField);
        }

        // Missing required fields: non-nullable, no default, not auto-id and not a server-filled function
        // output must be present in the data (mirroring the C++ CheckInsertInput required-field check for the
        // columnar path; the row-based path enforces the same via RowDataConverter.IsInputRequired). A
        // partial-update upsert intentionally omits fields (they keep their stored values), so it is exempt.
        if (isPartialUpdate)
        {
            return;
        }

        foreach (FieldSchema field in schema.Fields)
        {
            if (field.IsDynamic || field.IsFunctionOutput || field.Nullable || field.DefaultValue is not null)
            {
                continue;
            }

            if (field.IsPrimaryKey && field.AutoId && !isUpsert)
            {
                // Auto-id primary key may be omitted on insert; upsert requires it (checked below).
                continue;
            }

            if (!providedFields.Contains(field.Name))
            {
                throw new ArgumentException(
                    $"Field '{field.Name}' is required (not nullable, no default value) but is missing from the data.",
                    nameof(data));
            }
        }

        // Auto-ID primary key: upsert requires it; on insert the server decides whether explicitly provided
        // auto-id values are accepted (allow_insert_auto_id), matching RowDataConverter which forwards them.
        FieldSchema? primaryKey = schema.Fields.FirstOrDefault(f => f.IsPrimaryKey);
        if (primaryKey is { AutoId: true })
        {
            bool present = providedFields.Contains(primaryKey.Name);
            if (isUpsert && !present)
            {
                throw new ArgumentException(
                    $"Upsert requires the auto-id primary key field '{primaryKey.Name}' to be present in the data.",
                    nameof(data));
            }
        }
    }

    private static void ValidateFieldData(FieldData field, FieldSchema schemaField)
    {
        // The column's DataType must match the schema field type (C++ CheckInsertInput DATA_UNMATCH_SCHEMA).
        // String is treated as an alias for VarChar.
        DataType schemaType = schemaField.DataType;
        DataType dataType = field.DataType;
        if (dataType != schemaType
            && !(dataType == DataType.String && schemaType == DataType.VarChar)
            && !(dataType == DataType.VarChar && schemaType == DataType.String))
        {
            throw new ArgumentException(
                $"Field '{field.FieldName}' has data type {dataType}, but the schema declares {schemaType}.",
                nameof(field));
        }

        switch (field.DataType)
        {
            case DataType.FloatVector:
                ValidateVectorDimension<ReadOnlyMemory<float>>(field, schemaField, f => f.Length);
                break;
            case DataType.Float16Vector:
            case DataType.BFloat16Vector:
                ValidateVectorDimension<ReadOnlyMemory<ushort>>(field, schemaField, f => f.Length);
                break;
            case DataType.Int8Vector:
                ValidateVectorDimension<ReadOnlyMemory<sbyte>>(field, schemaField, f => f.Length);
                break;
            case DataType.BinaryVector:
                ValidateVectorDimension<ReadOnlyMemory<byte>>(field, schemaField, f => f.Length * 8);
                break;
            case DataType.SparseFloatVector:
                ValidateSparse(field);
                break;
            case DataType.VarChar:
            case DataType.String:
            case DataType.Geometry:
            case DataType.Timestamptz:
                if (schemaField.MaxLength is { } maxLength)
                {
                    ValidateTextLength(field, maxLength);
                }

                break;
            case DataType.Array:
                if (schemaField.MaxCapacity is { } maxCapacity)
                {
                    ValidateArrayCapacity(field, maxCapacity);
                }

                break;
        }
    }

    private static void ValidateVectorDimension<T>(FieldData field, FieldSchema schemaField, Func<T, int> lengthOf)
    {
        if (schemaField.Dimension is not { } expectedDim)
        {
            return;
        }

        if (field is not FieldData<T> typed)
        {
            throw new ArgumentException(
                $"Field '{field.FieldName}' has type {field.DataType} but its data does not match.");
        }

        for (int i = 0; i < typed.RowCount; i++)
        {
            // A nullable row marked invalid (valid_data=false) carries no vector payload; skip its dimension.
            if (!typed.IsRowValid(i))
            {
                continue;
            }

            if (lengthOf(typed.Data[i]) != expectedDim)
            {
                throw new ArgumentException(
                    $"Row {i} of field '{field.FieldName}' has dimension {lengthOf(typed.Data[i])}, but the schema " +
                    $"declares {expectedDim}.");
            }
        }
    }

    private static void ValidateSparse(FieldData field)
    {
        if (field is not SparseFloatVectorFieldData typed)
        {
            return;
        }

        for (int i = 0; i < typed.RowCount; i++)
        {
            SparseVector<float> vector = typed.Data[i];
            foreach (int index in vector.Indices.Span)
            {
                if (index < 0)
                {
                    throw new ArgumentException(
                        $"Row {i} of sparse field '{field.FieldName}' has a negative index {index}.");
                }
            }

            foreach (float value in vector.Values.Span)
            {
                if (float.IsNaN(value) || float.IsInfinity(value))
                {
                    throw new ArgumentException(
                        $"Row {i} of sparse field '{field.FieldName}' has a NaN or infinite value.");
                }
            }
        }
    }

    private static void ValidateTextLength(FieldData field, int maxLength)
    {
        if (field is not FieldData<string> typed)
        {
            return;
        }

        for (int i = 0; i < typed.RowCount; i++)
        {
            string? value = typed.Data[i];
            if (value is not null && value.Length > maxLength)
            {
                throw new ArgumentException(
                    $"Row {i} of field '{field.FieldName}' has length {value.Length}, exceeding the schema max {maxLength}.");
            }
        }
    }

    private static void ValidateArrayCapacity(FieldData field, int maxCapacity)
    {
        for (int i = 0; i < field.RowCount; i++)
        {
            object? row = field.GetValueAsObject(i);
            if (row is System.Collections.ICollection collection && collection.Count > maxCapacity)
            {
                throw new ArgumentException(
                    $"Row {i} of array field '{field.FieldName}' has {collection.Count} elements, exceeding the " +
                    $"schema max capacity {maxCapacity}.");
            }
        }
    }
}
