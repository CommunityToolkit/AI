// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Data.Common;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.VectorData;
using Microsoft.Extensions.VectorData.ProviderServices;
using Microsoft.Shared.Diagnostics;

namespace CommunityToolkit.VectorData.SqliteVec;

/// <summary>
/// Command builder for queries in SQLite database.
/// </summary>
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "User input is passed using command parameters.")]
internal static class SqliteCommandBuilder
{
    internal const string DistancePropertyName = "distance";
    internal const string KeyParameterName = "@key";

    public static DbCommand BuildTableCountCommand(SqliteConnection connection, string tableName)
    {
        Throw.IfNullOrWhitespace(tableName);

        const string SystemTable = "sqlite_master";
        const string ParameterName = "@tableName";

        var query = $"SELECT count(*) FROM {SystemTable} WHERE type='table' AND name={ParameterName};";

        var command = connection.CreateCommand();

        command.CommandText = query;

        command.Parameters.Add(new SqliteParameter(ParameterName, tableName));

        return command;
    }

    public static DbCommand BuildCreateTableCommand(SqliteConnection connection, string tableName, IReadOnlyList<SqliteColumn> columns, bool ifNotExists)
    {
        var builder = new StringBuilder();

        builder.Append("CREATE TABLE ");
        if (ifNotExists)
        {
            builder.Append("IF NOT EXISTS ");
        }
        builder.AppendIdentifier(tableName).AppendLine(" (");

        builder.AppendLine(string.Join(",\n", columns.Select(column => GetColumnDefinition(column, quote: true, includeNullability: true))));
        builder.AppendLine(");");

        foreach (var column in columns)
        {
            if (column.HasIndex)
            {
                builder.Append("CREATE INDEX ");
                if (ifNotExists)
                {
                    builder.Append("IF NOT EXISTS ");
                }
                builder.AppendIdentifier($"{tableName}_{column.Name}_index").Append(" ON ")
                    .AppendIdentifier(tableName).Append('(').AppendIdentifier(column.Name).AppendLine(");");
            }
        }

        var command = connection.CreateCommand();

        command.CommandText = builder.ToString();

        return command;
    }

    public static DbCommand BuildCreateVirtualTableCommand(
        SqliteConnection connection,
        string tableName,
        IReadOnlyList<SqliteColumn> columns,
        bool ifNotExists)
    {
        var builder = new StringBuilder();

        builder.Append("CREATE VIRTUAL TABLE ");
        if (ifNotExists)
        {
            builder.Append("IF NOT EXISTS ");
        }
        builder.AppendIdentifier(tableName).AppendLine(" USING vec0(");

        // The vector extension is currently uncapable of handling quoted identifiers.
        builder.AppendLine(string.Join(",\n", columns.Select(column => GetColumnDefinition(column, quote: false, includeNullability: false))));
        builder.Append(");");

        var command = connection.CreateCommand();

        command.CommandText = builder.ToString();

        return command;
    }

    public static DbCommand BuildDropTableCommand(SqliteConnection connection, string tableName)
    {
        var builder = new StringBuilder();
        builder.Append("DROP TABLE IF EXISTS ").AppendIdentifier(tableName).Append(';');

        var command = connection.CreateCommand();
        command.CommandText = builder.ToString();
        return command;
    }

    public static DbCommand BuildInsertCommand(
        SqliteConnection connection,
        string tableName,
        CollectionModel model,
        IReadOnlyList<PropertyModel> properties,
        bool isRecordKeyDatabaseGenerated,
        bool replaceIfExists = false)
    {
        var sql = new StringBuilder();
        var command = connection.CreateCommand();

        var keyProperty = model.KeyProperty;

        sql.Append("INSERT");

        if (replaceIfExists && !isRecordKeyDatabaseGenerated)
        {
            sql.Append(" OR REPLACE");
        }

        sql.Append(" INTO ").AppendIdentifier(tableName).Append(" (");

        var propertyIndex = 0;
        foreach (var property in properties)
        {
            if (property is KeyPropertyModel && isRecordKeyDatabaseGenerated)
            {
                continue;
            }

            if (propertyIndex++ > 0)
            {
                sql.Append(", ");
            }

            sql.AppendIdentifier(property.StorageName);
        }

        sql.AppendLine(")");

        sql.Append("VALUES (");

        propertyIndex = 0;
        foreach (var property in properties)
        {
            if (property is KeyPropertyModel && isRecordKeyDatabaseGenerated)
            {
                continue;
            }

            var parameterName = GetParameterName(property.StorageName);

            if (propertyIndex++ > 0)
            {
                sql.Append(", ");
            }

            sql.Append(parameterName);

            command.Parameters.Add(new SqliteParameter { ParameterName = parameterName });
        }

        sql.AppendLine(")");

        if (isRecordKeyDatabaseGenerated)
        {
            sql.Append("RETURNING ").AppendIdentifier(keyProperty.StorageName);
        }

        sql.AppendLine(";");

        command.CommandText = sql.ToString();

        return command;
    }

    public static IReadOnlyList<PropertyModel> GetDataInsertProperties(CollectionModel model)
        => [.. model.KeyProperties, .. model.DataProperties];

    public static IReadOnlyList<PropertyModel> GetVectorInsertProperties(CollectionModel model)
        => [.. model.KeyProperties, .. model.VectorProperties];

    public static void SetInsertParameterValues(
        DbCommand command, IReadOnlyList<PropertyModel> properties, bool isRecordKeyDatabaseGenerated,
        object record, int recordIndex = 0,
        Dictionary<VectorPropertyModel, IReadOnlyList<Embedding<float>>>? generatedEmbeddings = null)
    {
        for (var i = 0; i < properties.Count; i++)
        {
            var property = properties[i];
            var value = property.GetValueAsObject(record);

            switch (property)
            {
                case KeyPropertyModel { IsAutoGenerated: true } keyProperty:
                    {
                        switch (value)
                        {
                            // Database ROWID generation. We don't specify the value in INSERT, and read it back later via RETURNING.
                            case int or long when isRecordKeyDatabaseGenerated:
                                continue;

                            case Guid g when g == Guid.Empty:
                                // As SQLite has no built-in GUID generation, we generate client-side
                                // If the key is a Guid and auto-generated, generate a new Guid for any record where the key is empty.
                                if (keyProperty.IsAutoGenerated && keyProperty.Type == typeof(Guid))
                                {
                                    g = Guid.CreateVersion7();
                                    value = g;
                                    keyProperty.SetValue<Guid>(record, g);
                                }
                                break;

                            // We're configured for auto-generation but the user specified an explicit value.
                            case int or long or Guid:
                                break;

                            default:
                                throw new UnreachableException();
                        }

                        break;
                    }

                case VectorPropertyModel vectorProperty:
                    {
                        if (generatedEmbeddings?[vectorProperty] is IReadOnlyList<Embedding> ge)
                        {
                            value = ((Embedding<float>)ge[recordIndex]).Vector;
                        }

                        value = value switch
                        {
                            ReadOnlyMemory<float> m => SqlitePropertyMapping.MapVectorForStorageModel(m, vectorProperty),
                            Embedding<float> e => SqlitePropertyMapping.MapVectorForStorageModel(e.Vector, vectorProperty),
                            float[] a => SqlitePropertyMapping.MapVectorForStorageModel(a, vectorProperty),
                            null => null,

                            _ => throw new InvalidOperationException($"Retrieved value for vector property '{property.StorageName}' which is not a ReadOnlyMemory<float> ('{value?.GetType().Name}').")
                        };
                        break;
                    }
            }

            command.Parameters[GetParameterName(property.StorageName)].Value = value ?? DBNull.Value;
        }
    }

    public static DbCommand BuildSelectDataCommand<TRecord>(
        SqliteConnection connection,
        string tableName,
        CollectionModel model,
        List<SqliteWhereCondition> conditions,
        FilteredRecordRetrievalOptions<TRecord>? filterOptions = null,
        string? extraWhereFilter = null,
        Dictionary<string, object>? extraParameters = null,
        int top = 0,
        int skip = 0)
    {
        var builder = new StringBuilder();

        var (command, whereClause) = GetCommandWithWhereClause(connection, conditions, extraWhereFilter, extraParameters);

        builder.Append("SELECT ");
        builder.AppendColumnNames(includeVectors: false, model.Properties);
        builder.Append("FROM ").AppendIdentifier(tableName).AppendLine();
        builder.AppendWhereClause(whereClause);

        if (filterOptions is not null)
        {
            builder.AppendOrderBy(model, filterOptions);
        }

        builder.AppendLimits(top, skip);

        command.CommandText = builder.ToString();

        return command;
    }

    public static DbCommand BuildSelectInnerJoinCommand<TRecord>(
        SqliteConnection connection,
        string vectorTableName,
        string dataTableName,
        string keyColumnName,
        CollectionModel model,
        IReadOnlyList<SqliteWhereCondition> conditions,
        bool includeDistance,
        FilteredRecordRetrievalOptions<TRecord>? filterOptions = null,
        string? extraWhereFilter = null,
        Dictionary<string, object>? extraParameters = null,
        int top = 0,
        int skip = 0,
        double? scoreThreshold = null)
    {
        var builder = new StringBuilder();

        var subqueryCommand = BuildSelectDataCommand(
                connection,
                dataTableName,
                model,
                [],
                filterOptions,
                extraWhereFilter,
                extraParameters,
                top,
                skip);

        var queryExtraFilter = new StringBuilder()
            .AppendIdentifier(vectorTableName).Append('.').AppendIdentifier(keyColumnName)
            .Append(" IN (SELECT ").AppendIdentifier(keyColumnName).Append(" FROM (").Append(subqueryCommand.CommandText).Append("))")
            .ToString();
        var (command, whereClause) = GetCommandWithWhereClause(connection, conditions, queryExtraFilter, []);

        foreach (var parameter in subqueryCommand.Parameters)
        {
            command.Parameters.Add(parameter);
        }

        builder.Append("SELECT ");
        builder.AppendColumnNames(includeVectors: true, model.Properties, vectorTableName, dataTableName);
        if (includeDistance)
        {
            builder.Append(", ").AppendIdentifier(vectorTableName).Append('.').AppendIdentifier(DistancePropertyName)
                .Append(" AS ").AppendIdentifier(GetDistanceColumnName(model)).AppendLine();
        }
        builder.Append("FROM ").AppendIdentifier(vectorTableName).AppendLine();
        builder.Append("INNER JOIN ").AppendIdentifier(dataTableName).Append(" ON ")
            .AppendIdentifier(vectorTableName).Append('.').AppendIdentifier(keyColumnName).Append(" = ")
            .AppendIdentifier(dataTableName).Append('.').AppendIdentifier(keyColumnName).AppendLine();

        // SQLite vec only supports distance metrics (lower = more similar), so filter with <=
        if (scoreThreshold.HasValue)
        {
            var scoreThresholdClause = new StringBuilder()
                .AppendIdentifier(vectorTableName).Append('.').AppendIdentifier(DistancePropertyName).Append(" <= @scoreThreshold")
                .ToString();
            whereClause = string.IsNullOrEmpty(whereClause)
                ? scoreThresholdClause
                : $"{whereClause} AND {scoreThresholdClause}";
            command.Parameters.Add(new SqliteParameter("@scoreThreshold", scoreThreshold.Value));
        }

        builder.AppendWhereClause(whereClause);

        if (filterOptions is not null)
        {
            builder.AppendOrderBy(model, filterOptions, dataTableName);
        }
        else if (includeDistance)
        {
            builder.Append("ORDER BY ").AppendIdentifier(vectorTableName).Append('.').AppendIdentifier(DistancePropertyName).AppendLine();
        }

        builder.AppendLimits(top, skip);

        command.CommandText = builder.ToString();

        return command;
    }

    public static DbCommand BuildDeleteCommand(
        SqliteConnection connection,
        string tableName,
        IReadOnlyList<SqliteWhereCondition> conditions)
    {
        var builder = new StringBuilder();

        var (command, whereClause) = GetCommandWithWhereClause(connection, conditions);

        builder.Append("DELETE FROM ").AppendIdentifier(tableName).AppendLine();
        builder.AppendWhereClause(whereClause);

        command.CommandText = builder.ToString();

        return command;
    }

    public static DbCommand BuildDeleteByKeyCommand(
        SqliteConnection connection,
        string tableName,
        string keyColumnName)
    {
        var command = connection.CreateCommand();

        command.CommandText = new StringBuilder()
            .Append("DELETE FROM ").AppendIdentifier(tableName)
            .Append(" WHERE ").AppendIdentifier(keyColumnName)
            .Append(" = ").Append(KeyParameterName)
            .ToString();

        command.Parameters.Add(new SqliteParameter { ParameterName = KeyParameterName });

        return command;
    }

    /// <summary>
    /// Gets the name of the distance column in the search results. The results are read by column name,
    /// so it can't be the storage name of a property.
    /// </summary>
    internal static string GetDistanceColumnName(CollectionModel model)
    {
        string name = DistancePropertyName;
        for (int i = 1; model.Properties.Any(p => string.Equals(p.StorageName, name, StringComparison.OrdinalIgnoreCase)); i++)
        {
            name = DistancePropertyName + "_" + i.ToString(CultureInfo.InvariantCulture);
        }

        return name;
    }

    /// <summary>
    /// Appends a properly quoted and escaped SQLite identifier to the StringBuilder.
    /// In SQLite, identifiers are quoted with double quotes, and embedded double quotes are escaped by doubling them.
    /// </summary>
    internal static StringBuilder AppendIdentifier(this StringBuilder sb, string identifier)
        => sb.Append('"').Append(identifier.Replace("\"", "\"\"")).Append('"');

    #region private

    private static StringBuilder AppendColumnNames(this StringBuilder builder, bool includeVectors, IReadOnlyList<PropertyModel> properties,
        string? vectorTableName = null, string? dataTableName = null)
    {
        foreach (var property in properties)
        {
            string? tableName = dataTableName;
            if (property is VectorPropertyModel)
            {
                if (!includeVectors)
                {
                    continue;
                }
                tableName = vectorTableName;
            }

            if (tableName is not null)
            {
                builder.AppendIdentifier(tableName).Append('.').AppendIdentifier(property.StorageName).Append(',');
            }
            else
            {
                builder.AppendIdentifier(property.StorageName).Append(',');
            }
        }

        builder.Length--; // Remove the trailing comma
        builder.AppendLine();
        return builder;
    }

    private static StringBuilder AppendOrderBy<TRecord>(this StringBuilder builder, CollectionModel model,
        FilteredRecordRetrievalOptions<TRecord> options, string? tableName = null)
    {
        var orderBy = options.OrderBy?.Invoke(new()).Values;
        if (orderBy is { Count: > 0 })
        {
            builder.Append("ORDER BY ");

            foreach (var sortInfo in orderBy)
            {
                var storageName = model.GetDataOrKeyProperty(sortInfo.PropertySelector).StorageName;

                if (tableName is not null)
                {
                    builder.AppendIdentifier(tableName).Append('.');
                }

                builder.AppendIdentifier(storageName).Append(sortInfo.Ascending ? " ASC," : " DESC,");
            }

            builder.Length--; // remove the last comma
            builder.AppendLine();
        }

        return builder;
    }

    private static StringBuilder AppendLimits(this StringBuilder builder, int top, int skip)
    {
        if (top > 0)
        {
            builder.AppendFormat("LIMIT {0}", top).AppendLine();
        }

        if (skip > 0)
        {
            builder.AppendFormat("OFFSET {0}", skip).AppendLine();
        }

        return builder;
    }

    private static StringBuilder AppendWhereClause(this StringBuilder builder, string? whereClause)
    {
        if (!string.IsNullOrWhiteSpace(whereClause))
        {
            builder.AppendLine($"WHERE {whereClause}");
        }

        return builder;
    }

    private static string GetColumnDefinition(SqliteColumn column, bool quote, bool includeNullability)
    {
        const string PrimaryKeyIdentifier = "PRIMARY KEY";

        List<string> columnDefinitionParts = [quote ? QuoteIdentifier(column.Name) : column.Name, column.Type];

        if (column.IsPrimary)
        {
            columnDefinitionParts.Add(PrimaryKeyIdentifier);
        }

        if (includeNullability && !column.IsPrimary && !column.IsNullable)
        {
            columnDefinitionParts.Add("NOT NULL");
        }

        if (column.Configuration is { Count: > 0 })
        {
            columnDefinitionParts.AddRange(column.Configuration
                .Select(configuration => $"{configuration.Key}={configuration.Value}"));
        }

        return string.Join(" ", columnDefinitionParts);
    }

    private static string QuoteIdentifier(string identifier)
        => $"\"{identifier.Replace("\"", "\"\"")}\"";

    private static (DbCommand Command, string WhereClause) GetCommandWithWhereClause(
        SqliteConnection connection,
        IReadOnlyList<SqliteWhereCondition> conditions,
        string? extraWhereFilter = null,
        Dictionary<string, object>? extraParameters = null)
    {
        const string WhereClauseOperator = " AND ";

        var command = connection.CreateCommand();
        var whereClauseParts = new List<string>();

        foreach (var condition in conditions)
        {
            var parameterNames = new List<string>();

            for (var parameterIndex = 0; parameterIndex < condition.Values.Count; parameterIndex++)
            {
                var parameterName = GetParameterName(condition.Operand, parameterIndex);

                parameterNames.Add(parameterName);

                command.Parameters.Add(new SqliteParameter(parameterName, condition.Values[parameterIndex]));
            }

            whereClauseParts.Add(condition.BuildQuery(parameterNames));
        }

        var whereClause = string.Join(WhereClauseOperator, whereClauseParts);

        if (extraWhereFilter is not null)
        {
            if (conditions.Count > 0)
            {
                whereClause += " AND ";
            }

            whereClause += extraWhereFilter;

            Debug.Assert(extraParameters is not null, "extraParameters must be provided when extraWhereFilter is provided.");
            foreach (var p in extraParameters!)
            {
                command.Parameters.Add(new SqliteParameter(p.Key, p.Value));
            }
        }

        return (command, whereClause);
    }

    private static string GetParameterName(string propertyName, int index)
        => GetParameterName(propertyName) + index;

    private static string GetParameterName(string propertyName) => $"@{propertyName}";

    #endregion
}