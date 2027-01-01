// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Data.Common;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.VectorData;
using Microsoft.Extensions.VectorData.ProviderServices;
using Microsoft.Shared.Diagnostics;

namespace CommunityToolkit.VectorData.SqliteVec;

/// <summary>
/// Service for storing and retrieving vector records, that uses SQLite as the underlying storage.
/// </summary>
/// <typeparam name="TKey">The data type of the record key. Can be <see cref="string"/>, <see cref="int"/> or <see cref="long"/>.</typeparam>
/// <typeparam name="TRecord">The data model to use for adding, updating and retrieving data from storage.</typeparam>
#pragma warning disable CA1711 // Identifiers should not have incorrect suffix
public class SqliteCollection<TKey, TRecord> : VectorStoreCollection<TKey, TRecord>
    where TKey : notnull
    where TRecord : class
#pragma warning restore CA1711 // Identifiers should not have incorrect
{
    /// <summary>Metadata about vector store record collection.</summary>
    private readonly VectorStoreCollectionMetadata _collectionMetadata;

    /// <summary>The connection string for the SQLite database represented by this <see cref="SqliteVectorStore"/>.</summary>
    private readonly string _connectionString;

    /// <summary>Optional callback that runs on each connection after it is opened and the sqlite-vec extension is loaded.</summary>
    private readonly Func<SqliteConnection, CancellationToken, ValueTask>? _configureConnection;

    /// <summary>The mapper to use when mapping between the consumer data model and the SQLite record.</summary>
    private readonly SqliteMapper<TRecord> _mapper;

    /// <summary>The default options for vector search.</summary>
    private static readonly VectorSearchOptions<TRecord> s_defaultVectorSearchOptions = new();

    /// <summary>The model for this collection.</summary>
    private readonly CollectionModel _model;

    /// <summary>Flag which indicates whether vector properties exist in the consumer data model.</summary>
    private readonly bool _vectorPropertiesExist;

    /// <summary>The storage name of the key property.</summary>
    private readonly string _keyStorageName;

    /// <summary>Table name in SQLite for data properties.</summary>
    private readonly string _dataTableName;

    /// <summary>Table name in SQLite for vector properties.</summary>
    private readonly string _vectorTableName;

    /// <summary>Properties to bind on inserts into the data table.</summary>
    private readonly IReadOnlyList<PropertyModel> _dataInsertProperties;

    /// <summary>Properties to bind on inserts into the vector table.</summary>
    private readonly IReadOnlyList<PropertyModel> _vectorInsertProperties;

    /// <inheritdoc />
    public override string Name { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="SqliteCollection{TKey, TRecord}"/> class.
    /// </summary>
    /// <param name="connectionString">The connection string for the SQLite database represented by this <see cref="SqliteVectorStore"/>.</param>
    /// <param name="name">The name of the collection/table that this <see cref="SqliteCollection{TKey, TRecord}"/> will access.</param>
    /// <param name="options">Optional configuration options for this class.</param>
    [RequiresDynamicCode("This constructor is incompatible with NativeAOT. For dynamic mapping via Dictionary<string, object?>, instantiate SqliteDynamicCollection instead.")]
    [RequiresUnreferencedCode("This constructor is incompatible with trimming. For dynamic mapping via Dictionary<string, object?>, instantiate SqliteDynamicCollection instead")]
    public SqliteCollection(
        string connectionString,
        string name,
        SqliteCollectionOptions? options = default)
        : this(
            connectionString,
            name,
            static options => typeof(TRecord) == typeof(Dictionary<string, object?>)
                ? throw new NotSupportedException(VectorDataStrings.NonDynamicCollectionWithDictionaryNotSupported(typeof(SqliteDynamicCollection)))
                : new SqliteModelBuilder().Build(typeof(TRecord), typeof(TKey), options.Definition, options.EmbeddingGenerator),
            options)
    {
    }

    internal SqliteCollection(string connectionString, string name, Func<SqliteCollectionOptions, CollectionModel> modelFactory, SqliteCollectionOptions? options)
    {
        // Verify.
        Throw.IfNull(connectionString);
        Throw.IfNullOrWhitespace(name);

        if (typeof(TKey) != typeof(string)
            && typeof(TKey) != typeof(int)
            && typeof(TKey) != typeof(long)
            && typeof(TKey) != typeof(Guid)
            && typeof(TKey) != typeof(object))
        {
            throw new NotSupportedException("Only string, int, long and Guid keys are supported.");
        }

        options ??= SqliteCollectionOptions.Default;

        // Assign.
        _connectionString = connectionString;
        _configureConnection = options.ConfigureConnection;
        Name = name;
        _model = modelFactory(options);

        _dataTableName = name;
        _vectorTableName = GetVectorTableName(name, options);

        _vectorPropertiesExist = _model.VectorProperties.Count > 0;

        _dataInsertProperties = SqliteCommandBuilder.GetDataInsertProperties(_model);
        _vectorInsertProperties = SqliteCommandBuilder.GetVectorInsertProperties(_model);

        // Populate some collections of properties
        _keyStorageName = _model.KeyProperty.StorageName;
        _mapper = new SqliteMapper<TRecord>(_model);

        var connectionStringBuilder = new SqliteConnectionStringBuilder(connectionString);

        _collectionMetadata = new()
        {
            VectorStoreSystemName = SqliteConstants.VectorStoreSystemName,
            VectorStoreName = connectionStringBuilder.DataSource,
            CollectionName = name
        };
    }

    /// <inheritdoc />
    public override async Task<bool> CollectionExistsAsync(CancellationToken cancellationToken = default)
    {
        const string OperationName = "TableCount";

        using var connection = await GetConnectionAsync(cancellationToken).ConfigureAwait(false);
        using var command = SqliteCommandBuilder.BuildTableCountCommand(connection, _dataTableName);

        var result = await connection.ExecuteWithErrorHandlingAsync(
            _collectionMetadata,
            OperationName,
            () => command.ExecuteScalarAsync(cancellationToken),
            cancellationToken).ConfigureAwait(false);

        long count = result is not null ? (long)result : 0;

        return count > 0;
    }

    /// <inheritdoc />
    public override async Task EnsureCollectionExistsAsync(CancellationToken cancellationToken = default)
    {
        using var connection = await GetConnectionAsync(cancellationToken).ConfigureAwait(false);
        await InternalCreateCollectionAsync(connection, ifNotExists: true, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override async Task EnsureCollectionDeletedAsync(CancellationToken cancellationToken = default)
    {
        using var connection = await GetConnectionAsync(cancellationToken).ConfigureAwait(false);

        await DropTableAsync(connection, _dataTableName, cancellationToken).ConfigureAwait(false);

        if (_vectorPropertiesExist)
        {
            await DropTableAsync(connection, _vectorTableName, cancellationToken).ConfigureAwait(false);
        }
    }

    #region Search

    /// <inheritdoc />
    public override async IAsyncEnumerable<VectorSearchResult<TRecord>> SearchAsync<TInput>(
        TInput searchValue,
        int top,
        VectorSearchOptions<TRecord>? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Throw.IfNull(searchValue);
        Throw.IfLessThan(top, 1);

        const string LimitPropertyName = "k";

        options ??= s_defaultVectorSearchOptions;
        if (options.IncludeVectors && _model.EmbeddingGenerationRequired)
        {
            throw new NotSupportedException(VectorDataStrings.IncludeVectorsNotSupportedWithEmbeddingGeneration);
        }

        var vectorProperty = _model.GetVectorPropertyOrSingle(options);

        ReadOnlyMemory<float> vector = searchValue switch
        {
            ReadOnlyMemory<float> r => r,
            float[] f => new ReadOnlyMemory<float>(f),
            Embedding<float> e => e.Vector,
            _ when vectorProperty.EmbeddingGenerationDispatcher is not null
                => ((Embedding<float>)await vectorProperty.GenerateEmbeddingAsync(searchValue, cancellationToken).ConfigureAwait(false)).Vector,

            _ => vectorProperty.EmbeddingGenerator is null
                ? throw new NotSupportedException(VectorDataStrings.InvalidSearchInputAndNoEmbeddingGeneratorWasConfigured(searchValue.GetType(), SqliteModelBuilder.SupportedVectorTypes))
                : throw new InvalidOperationException(VectorDataStrings.IncompatibleEmbeddingGeneratorWasConfiguredForInputType(typeof(TInput), vectorProperty.EmbeddingGenerator.GetType()))
        };

        var mappedArray = SqlitePropertyMapping.MapVectorForStorageModel(vector, vectorProperty);

        // Simulating skip/offset logic locally, since OFFSET can work only with LIMIT in combination
        // and LIMIT is not supported in vector search extension, instead of LIMIT - "k" parameter is used.
        var limit = top + options.Skip;

        var conditions = new List<SqliteWhereCondition>()
        {
            new SqliteWhereMatchCondition(vectorProperty.StorageName, mappedArray) { TableName = _vectorTableName },
            new SqliteWhereEqualsCondition(LimitPropertyName, limit) { TableName = _vectorTableName }
        };

        string? extraWhereFilter = null;
        Dictionary<string, object>? extraParameters = null;

        if (options.Filter is not null)
        {
            SqliteFilterTranslator translator = new(_model, options.Filter);
            translator.Translate(appendWhere: false);
            extraWhereFilter = translator.Clause.ToString();
            extraParameters = translator.Parameters;
        }

        await foreach (var record in EnumerateAndMapSearchResultsAsync(
            conditions,
            extraWhereFilter,
            extraParameters,
            vectorProperty,
            options,
            cancellationToken)
            .ConfigureAwait(false))
        {
            yield return record;
        }
    }

    #endregion Search

    /// <inheritdoc />
    public override async IAsyncEnumerable<TRecord> GetAsync(Expression<Func<TRecord, bool>> filter, int top, FilteredRecordRetrievalOptions<TRecord>? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Throw.IfNull(filter);
        Throw.IfLessThan(top, 1);

        options ??= new();
        if (options.IncludeVectors && _model.EmbeddingGenerationRequired)
        {
            throw new NotSupportedException(VectorDataStrings.IncludeVectorsNotSupportedWithEmbeddingGeneration);
        }

        SqliteFilterTranslator translator = new(_model, filter);
        translator.Translate(appendWhere: false);

        using var connection = await GetConnectionAsync(cancellationToken).ConfigureAwait(false);

        using var command = options.IncludeVectors
            ? SqliteCommandBuilder.BuildSelectInnerJoinCommand(
                connection,
                _vectorTableName,
                _dataTableName,
                _keyStorageName,
                _model,
                conditions: [],
                includeDistance: false,
                filterOptions: options,
                translator.Clause.ToString(),
                translator.Parameters,
                top: top,
                skip: options.Skip)
            : SqliteCommandBuilder.BuildSelectDataCommand(
                connection,
                _dataTableName,
                _model,
                conditions: [],
                filterOptions: options,
                translator.Clause.ToString(),
                translator.Parameters,
                top: top,
                skip: options.Skip);

        const string OperationName = "Get";

        using var reader = await connection.ExecuteWithErrorHandlingAsync(
            _collectionMetadata,
            OperationName,
            () => command.ExecuteReaderAsync(cancellationToken),
            cancellationToken).ConfigureAwait(false);

        while (await reader.ReadWithErrorHandlingAsync(
            _collectionMetadata,
            OperationName,
            cancellationToken).ConfigureAwait(false))
        {
            yield return _mapper.MapFromStorageToDataModel(reader, options.IncludeVectors);
        }
    }

    /// <inheritdoc />
    public override async Task<TRecord?> GetAsync(TKey key, RecordRetrievalOptions? options = null, CancellationToken cancellationToken = default)
    {
        Throw.IfNull(key);

        using var connection = await GetConnectionAsync(cancellationToken).ConfigureAwait(false);

        var condition = new SqliteWhereEqualsCondition(_keyStorageName, key)
        {
            TableName = _dataTableName
        };

        return await InternalGetBatchAsync(connection, condition, options, cancellationToken)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<TRecord> GetAsync(IEnumerable<TKey> keys, RecordRetrievalOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Throw.IfNull(keys);
        var keysList = keys.Cast<object>().ToList();
        if (keysList.Count == 0)
        {
            yield break;
        }

        using var connection = await GetConnectionAsync(cancellationToken).ConfigureAwait(false);

        var condition = new SqliteWhereInCondition(_keyStorageName, keysList)
        {
            TableName = _dataTableName
        };

        await foreach (var record in InternalGetBatchAsync(connection, condition, options, cancellationToken).ConfigureAwait(false))
        {
            yield return record;
        }
    }

    /// <inheritdoc />
    public override Task UpsertAsync(TRecord record, CancellationToken cancellationToken = default)
        => DoUpsertAsync([record], cancellationToken);

    /// <inheritdoc />
    public override Task UpsertAsync(IEnumerable<TRecord> records, CancellationToken cancellationToken = default)
    {
        Throw.IfNull(records);

        return DoUpsertAsync(records, cancellationToken);
    }

    /// <inheritdoc />
    public override async Task DeleteAsync(TKey key, CancellationToken cancellationToken = default)
    {
        Throw.IfNull(key);

        using var connection = await GetConnectionAsync(cancellationToken).ConfigureAwait(false);

        await InternalDeleteBatchAsync(connection, [key], cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override async Task DeleteAsync(IEnumerable<TKey> keys, CancellationToken cancellationToken = default)
    {
        Throw.IfNull(keys);
        var keysList = keys.Cast<object>().ToList();
        if (keysList.Count == 0)
        {
            return;
        }

        using var connection = await GetConnectionAsync(cancellationToken).ConfigureAwait(false);

        await InternalDeleteBatchAsync(connection, keysList, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override object? GetService(Type serviceType, object? serviceKey = null)
    {
        Throw.IfNull(serviceType);

        return
            serviceKey is not null ? null :
            serviceType == typeof(VectorStoreCollectionMetadata) ? _collectionMetadata :
            serviceType.IsInstanceOfType(this) ? this :
            null;
    }

    #region private

    private ValueTask<SqliteConnection> GetConnectionAsync(CancellationToken cancellationToken = default)
        => SqliteConnectionFactory.OpenAsync(
            _connectionString,
            _configureConnection,
            loadVector: true,
            cancellationToken: cancellationToken);

    private async IAsyncEnumerable<VectorSearchResult<TRecord>> EnumerateAndMapSearchResultsAsync(
        List<SqliteWhereCondition> conditions,
        string? extraWhereFilter,
        Dictionary<string, object>? extraParameters,
        VectorPropertyModel vectorProperty,
        VectorSearchOptions<TRecord> searchOptions,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        const string OperationName = "VectorizedSearch";

        // sqlite-vec returns the cosine distance, and the cosine similarity is 1 - distance. The lowest distance is the highest
        // similarity, so the order is the same, and a similarity of at least x is a distance of at most 1 - x.
        var isCosineSimilarity = vectorProperty.DistanceFunction == DistanceFunction.CosineSimilarity;

        using var connection = await GetConnectionAsync(cancellationToken).ConfigureAwait(false);
        using var command = SqliteCommandBuilder.BuildSelectInnerJoinCommand<TRecord>(
            connection,
            _vectorTableName,
            _dataTableName,
            _keyStorageName,
            _model,
            conditions,
            includeDistance: true,
            extraWhereFilter: extraWhereFilter,
            extraParameters: extraParameters,
            scoreThreshold: isCosineSimilarity ? 1 - searchOptions.ScoreThreshold : searchOptions.ScoreThreshold);

        using var reader = await connection.ExecuteWithErrorHandlingAsync(
            _collectionMetadata,
            OperationName,
            () => command.ExecuteReaderAsync(cancellationToken),
            cancellationToken).ConfigureAwait(false);

        var distanceColumnName = SqliteCommandBuilder.GetDistanceColumnName(_model);

        for (var recordCounter = 0; await reader.ReadAsync(cancellationToken).ConfigureAwait(false); recordCounter++)
        {
            if (recordCounter >= searchOptions.Skip)
            {
                // The cosine distance is NULL for a stored vector of zeros, which earlier versions accepted: there is no score then.
                var distance = SqlitePropertyMapping.GetPropertyValue<double?>(reader, distanceColumnName);
                var record = _mapper.MapFromStorageToDataModel(reader, searchOptions.IncludeVectors);

                yield return new VectorSearchResult<TRecord>(record, isCosineSimilarity ? 1 - distance : distance);
            }
        }
    }

    private async Task InternalCreateCollectionAsync(SqliteConnection connection, bool ifNotExists, CancellationToken cancellationToken)
    {
        List<SqliteColumn> dataTableColumns = SqlitePropertyMapping.GetColumns(_model.Properties, data: true);

        await CreateTableAsync(connection, _dataTableName, dataTableColumns, ifNotExists, cancellationToken)
            .ConfigureAwait(false);

        if (_vectorPropertiesExist)
        {
            List<SqliteColumn> vectorTableColumns = SqlitePropertyMapping.GetColumns(_model.Properties, data: false);

            await CreateVirtualTableAsync(connection, _vectorTableName, vectorTableColumns, ifNotExists, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private Task<int> CreateTableAsync(SqliteConnection connection, string tableName, List<SqliteColumn> columns, bool ifNotExists, CancellationToken cancellationToken)
    {
        const string OperationName = "CreateTable";

        using var command = SqliteCommandBuilder.BuildCreateTableCommand(connection, tableName, columns, ifNotExists);

        return connection.ExecuteWithErrorHandlingAsync(
            _collectionMetadata,
            OperationName,
            () => command.ExecuteNonQueryAsync(cancellationToken),
            cancellationToken);
    }

    private Task<int> CreateVirtualTableAsync(SqliteConnection connection, string tableName, List<SqliteColumn> columns, bool ifNotExists, CancellationToken cancellationToken)
    {
        const string OperationName = "CreateVirtualTable";

        using var command = SqliteCommandBuilder.BuildCreateVirtualTableCommand(connection, tableName, columns, ifNotExists);

        return connection.ExecuteWithErrorHandlingAsync(
            _collectionMetadata,
            OperationName,
            () => command.ExecuteNonQueryAsync(cancellationToken),
            cancellationToken);
    }

    private Task<int> DropTableAsync(SqliteConnection connection, string tableName, CancellationToken cancellationToken)
    {
        const string OperationName = "DropTable";

        using var command = SqliteCommandBuilder.BuildDropTableCommand(connection, tableName);

        return connection.ExecuteWithErrorHandlingAsync(
            _collectionMetadata,
            OperationName,
            () => command.ExecuteNonQueryAsync(cancellationToken),
            cancellationToken);
    }

    private async IAsyncEnumerable<TRecord> InternalGetBatchAsync(
        SqliteConnection connection,
        SqliteWhereCondition condition,
        RecordRetrievalOptions? options,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        const string OperationName = "Select";

        bool includeVectors = options?.IncludeVectors is true && _vectorPropertiesExist;
        if (includeVectors && _model.EmbeddingGenerationRequired)
        {
            throw new NotSupportedException(VectorDataStrings.IncludeVectorsNotSupportedWithEmbeddingGeneration);
        }

        var command = includeVectors
            ? SqliteCommandBuilder.BuildSelectInnerJoinCommand<TRecord>(
                connection,
                _vectorTableName,
                _dataTableName,
                _keyStorageName,
                _model,
                [condition],
                includeDistance: false)
            : SqliteCommandBuilder.BuildSelectDataCommand<TRecord>(
                connection,
                _dataTableName,
                _model,
                [condition]);

        using var reader = await connection.ExecuteWithErrorHandlingAsync(
            _collectionMetadata,
            OperationName,
            () => command.ExecuteReaderAsync(cancellationToken),
            cancellationToken).ConfigureAwait(false);

        while (await reader.ReadWithErrorHandlingAsync(_collectionMetadata, OperationName, cancellationToken).ConfigureAwait(false))
        {
            yield return _mapper.MapFromStorageToDataModel(reader, includeVectors);
        }
    }

    private async Task DoUpsertAsync(IEnumerable<TRecord> records, CancellationToken cancellationToken)
    {
        Throw.IfNull(records);

        // With SQLite, we'll need to enumerate the records multiple times in almost all cases (e.g. because of the existence
        // of two separate tables for data and vectors). To avoid multiple enumerations, we materialize the records into a list here.
        var recordsList = records is IReadOnlyList<TRecord> r ? r : records.ToList();
        if (recordsList.Count == 0)
        {
            return;
        }
        records = recordsList;

        // If an embedding generator is defined, invoke it once per property for all records.
        Dictionary<VectorPropertyModel, IReadOnlyList<Embedding<float>>>? generatedEmbeddings = null;

        var vectorPropertyCount = _model.VectorProperties.Count;
        for (var i = 0; i < vectorPropertyCount; i++)
        {
            var vectorProperty = _model.VectorProperties[i];

            if (SqliteModelBuilder.IsVectorPropertyTypeValidCore(vectorProperty.Type, out _))
            {
                continue;
            }

            // We have a vector property whose type isn't natively supported - we need to generate embeddings.
            Debug.Assert(vectorProperty.EmbeddingGenerator is not null);

            // TODO: Ideally we'd group together vector properties using the same generator (and with the same input and output properties),
            // and generate embeddings for them in a single batch. That's some more complexity though.
            generatedEmbeddings ??= new Dictionary<VectorPropertyModel, IReadOnlyList<Embedding<float>>>(vectorPropertyCount);
            generatedEmbeddings[vectorProperty] = (IReadOnlyList<Embedding<float>>)await vectorProperty.GenerateEmbeddingsAsync(records.Select(r => vectorProperty.GetValueAsObject(r)), cancellationToken).ConfigureAwait(false);
        }

        var keyProperty = _model.KeyProperty;
        var isKeyPossiblyDatabaseGenerated = keyProperty.IsAutoGenerated
            && (keyProperty.Type == typeof(int) || keyProperty.Type == typeof(long));

        using var connection = await GetConnectionAsync(cancellationToken).ConfigureAwait(false);

        using var transaction = connection.BeginTransaction();

        DbCommand? insertCommandReturning = null;
        DbCommand? insertCommandNonReturning = null;
        List<TRecord>? recordsWithGeneratedKey = null;

        try
        {
            foreach (var record in records)
            {
                var isRecordKeyDatabaseGenerated = isKeyPossiblyDatabaseGenerated && (
                    (keyProperty.Type == typeof(int) && keyProperty.GetValue<int>(record) == default)
                    || (keyProperty.Type == typeof(long) && keyProperty.GetValue<long>(record) == default));

                DbCommand insertCommand;
                if (isRecordKeyDatabaseGenerated)
                {
                    insertCommandReturning ??= SqliteCommandBuilder.BuildInsertCommand(
                        connection,
                        _dataTableName,
                        _model,
                        _dataInsertProperties,
                        isRecordKeyDatabaseGenerated: true,
                        replaceIfExists: true);
                    insertCommand = insertCommandReturning;
                }
                else
                {
                    insertCommandNonReturning ??= SqliteCommandBuilder.BuildInsertCommand(
                        connection,
                        _dataTableName,
                        _model,
                        _dataInsertProperties,
                        isRecordKeyDatabaseGenerated: false,
                        replaceIfExists: true);
                    insertCommand = insertCommandNonReturning;
                }

                insertCommand.Transaction = transaction;

                SqliteCommandBuilder.SetInsertParameterValues(
                    insertCommand, _dataInsertProperties, isRecordKeyDatabaseGenerated, record);

                if (isRecordKeyDatabaseGenerated)
                {
                    var generatedKey = await connection.ExecuteWithErrorHandlingAsync(
                        _collectionMetadata,
                        "updateData",
                        () => insertCommand.ExecuteScalarAsync(cancellationToken),
                        cancellationToken).ConfigureAwait(false);

                    // Write the database-generated key back into the record so the vector table insert below references the right row.
                    if (generatedKey is not null)
                    {
                        (recordsWithGeneratedKey ??= []).Add(record);

                        if (keyProperty.Type == typeof(int))
                        {
                            keyProperty.SetValue(record, Convert.ToInt32(generatedKey));
                        }
                        else
                        {
                            keyProperty.SetValue(record, Convert.ToInt64(generatedKey));
                        }
                    }
                }
                else
                {
                    await connection.ExecuteWithErrorHandlingAsync(
                        _collectionMetadata,
                        "updateData",
                        () => insertCommand.ExecuteNonQueryAsync(cancellationToken),
                        cancellationToken).ConfigureAwait(false);
                }
            }

            // We've inserted the main data records, now insert the records into the vector virtual table as well.
            if (_vectorPropertiesExist)
            {
                var keys = recordsList.Select(r => keyProperty.GetValueAsObject(r)!).ToList();

                // Deleting vector records first since current version of vector search extension
                // doesn't support Upsert operation, only Delete/Insert.
                await DeleteVectorRowsAsync(connection, keys, transaction, cancellationToken).ConfigureAwait(false);

                using var vectorInsertCommand = SqliteCommandBuilder.BuildInsertCommand(
                    connection,
                    _vectorTableName,
                    _model,
                    _vectorInsertProperties,
                    isRecordKeyDatabaseGenerated: false);
                vectorInsertCommand.Transaction = transaction;

                for (int i = 0; i < recordsList.Count; i++)
                {
                    SqliteCommandBuilder.SetInsertParameterValues(
                        vectorInsertCommand, _vectorInsertProperties, isRecordKeyDatabaseGenerated: false,
                        recordsList[i], i, generatedEmbeddings);

                    await connection.ExecuteWithErrorHandlingAsync(
                        _collectionMetadata,
                        "VectorInsert",
                        () => vectorInsertCommand.ExecuteNonQueryAsync(cancellationToken),
                        cancellationToken).ConfigureAwait(false);
                }
            }

            transaction.Commit();
        }
        catch
        {
            // After the rollback SQLite can give the same keys to other records. A record that keeps its key would replace
            // one of them the next time it is upserted.
            foreach (var record in recordsWithGeneratedKey ?? [])
            {
                keyProperty.SetValueAsObject(record, keyProperty.Type == typeof(int) ? 0 : (object)0L);
            }

            throw;
        }
        finally
        {
            insertCommandReturning?.Dispose();
            insertCommandNonReturning?.Dispose();
        }
    }

    private async Task InternalDeleteBatchAsync(SqliteConnection connection, List<object> keys, CancellationToken cancellationToken)
    {
        using var transaction = connection.BeginTransaction();

        if (_vectorPropertiesExist)
        {
            await DeleteVectorRowsAsync(connection, keys, transaction, cancellationToken).ConfigureAwait(false);
        }

        // The data table is a regular table with an indexed primary key, so DELETE using IN is efficient.
        using var dataCommand = SqliteCommandBuilder.BuildDeleteCommand(
            connection,
            _dataTableName,
            [new SqliteWhereInCondition(_keyStorageName, keys)]);
        dataCommand.Transaction = transaction;

        await connection.ExecuteWithErrorHandlingAsync(
            _collectionMetadata,
            "DataDelete",
            () => dataCommand.ExecuteNonQueryAsync(cancellationToken),
            cancellationToken).ConfigureAwait(false);

        transaction.Commit();
    }

    private async Task DeleteVectorRowsAsync(SqliteConnection connection, IEnumerable<object> keys, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        // One DELETE per key because the vec0 virtual table cannot use an IN-list, so a single
        // batched DELETE would scan the whole table instead of using the primary key.
        using var vectorDeleteCommand = SqliteCommandBuilder.BuildDeleteByKeyCommand(
            connection,
            _vectorTableName,
            _keyStorageName);
        vectorDeleteCommand.Transaction = transaction;

        var keyParameter = vectorDeleteCommand.Parameters[SqliteCommandBuilder.KeyParameterName];

        foreach (var key in keys)
        {
            keyParameter.Value = key;

            await connection.ExecuteWithErrorHandlingAsync(
                _collectionMetadata,
                "VectorDelete",
                () => vectorDeleteCommand.ExecuteNonQueryAsync(cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Gets vector table name.
    /// </summary>
    /// <remarks>
    /// If custom vector table name is not provided, default one will be generated with a prefix to avoid name collisions.
    /// </remarks>
    private static string GetVectorTableName(
        string dataTableName,
        SqliteCollectionOptions options)
    {
        const string DefaultVirtualTableNamePrefix = "vec_";

        if (!string.IsNullOrWhiteSpace(options.VectorVirtualTableName))
        {
            return options.VectorVirtualTableName!;
        }

        return $"{DefaultVirtualTableNamePrefix}{dataTableName}";
    }

    #endregion
}
