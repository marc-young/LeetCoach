using System.Data;
using LeetCoach.Core.Problems;
using Microsoft.Data.SqlClient;

namespace LeetCoach.Infrastructure.Judging.Sql;

/// <summary>Creating, filling and dropping the judge's scratch databases (spec §13.3).</summary>
internal static class SqlDatabase
{
    /// <summary>The judge's collation (spec §13.3): SQL Server's default, case-insensitive, as an interview's server would be.</summary>
    public const string Collation = "SQL_Latin1_General_CP1_CI_AS";

    public static string NewName() => SqlServerHost.DatabasePrefix + Guid.NewGuid().ToString("N");

    public static async Task CreateAsync(SqlConnection master, string name, CancellationToken cancellationToken)
    {
        await using var command = master.CreateCommand();
        command.CommandText = $"CREATE DATABASE {SqlSchema.Quote(name)} COLLATE {Collation}";
        command.CommandTimeout = 60;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Drops a database if it exists, closing any connection a cancelled query left behind first.</summary>
    public static async Task DropAsync(SqlConnection master, string name, CancellationToken cancellationToken)
    {
        var quoted = SqlSchema.Quote(name);
        await using var command = master.CreateCommand();
        command.CommandText =
            $"IF DB_ID(@name) IS NOT NULL BEGIN ALTER DATABASE {quoted} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {quoted}; END";
        command.Parameters.AddWithValue("@name", name);
        command.CommandTimeout = 60;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public static async Task CreateTablesAsync(SqlConnection connection, SqlSchema schema, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = schema.ToDdl();
        command.CommandTimeout = 60;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// Inserts a Test Case's rows inside the transaction, parents before children. Bulk copy checks keys and foreign keys
    /// (<see cref="SqlBulkCopyOptions.CheckConstraints"/>) and keeps nulls as nulls, so a case that breaks a constraint is
    /// refused here, as invalid data, rather than giving the query rows that could never exist.
    /// </summary>
    public static async Task InsertAsync(SqlConnection connection, SqlTransaction transaction, IReadOnlyList<SqlTableRows> tables, SqlSchema schema, CancellationToken cancellationToken)
    {
        var byName = tables.ToDictionary(t => t.Table.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var table in schema.InsertOrder())
        {
            if (!byName.TryGetValue(table.Name, out var rows) || rows.Rows.Count == 0)
            {
                continue;
            }

            using var data = new DataTable(table.Name) { Locale = System.Globalization.CultureInfo.InvariantCulture };
            foreach (var column in table.Columns)
            {
                data.Columns.Add(column.Name, ClrType(column.Kind));
            }

            foreach (var row in rows.Rows)
            {
                data.Rows.Add(row.Select(v => v ?? DBNull.Value).ToArray());
            }

            using var bulk = new SqlBulkCopy(connection, SqlBulkCopyOptions.CheckConstraints | SqlBulkCopyOptions.KeepNulls, transaction)
            {
                DestinationTableName = SqlSchema.Quote(table.Name),
                BulkCopyTimeout = 60,
            };
            foreach (var column in table.Columns)
            {
                bulk.ColumnMappings.Add(column.Name, column.Name);
            }

            try
            {
                await bulk.WriteToServerAsync(data, cancellationToken);
            }
            catch (InvalidOperationException ex) when (ex.InnerException is SqlException inner)
            {
                // Bulk copy wraps a server error met while it looks up the table ("Cannot access destination table") in
                // an InvalidOperationException, which would hide a killed session or a stopped server from the runner's
                // handling of SQL Server failures. Rethrow the server's own error.
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(inner);
            }
        }
    }

    private static Type ClrType(SqlColumnKind kind) => kind switch
    {
        SqlColumnKind.WholeNumber => typeof(long),
        SqlColumnKind.ExactNumber => typeof(decimal),
        SqlColumnKind.ApproximateNumber => typeof(double),
        SqlColumnKind.Date or SqlColumnKind.DateTime => typeof(DateTime),
        SqlColumnKind.Time => typeof(TimeSpan),
        SqlColumnKind.Bit => typeof(bool),
        _ => typeof(string),
    };
}
