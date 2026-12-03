using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Domain;

namespace StockFlow.Infrastructure;

public sealed class BackupService(SqlWork work)
{
    public Task<string> Backup(CancellationToken ct = default) => Execute(null, ct);
    public Task<string> Verify(string filename, CancellationToken ct = default) => Execute(filename, ct);

    private async Task<string> Execute(string? filename, CancellationToken ct)
    {
        var backupRoot = Environment.GetEnvironmentVariable("STOCKFLOW_SERVER_BACKUP_DIR");
        if (string.IsNullOrWhiteSpace(backupRoot))
            throw new BusinessRuleException("Configure the approved backup directory on the SQL Server host.");
        if (filename is not null && !System.Text.RegularExpressions.Regex.IsMatch(filename,
            "^[a-zA-Z0-9_-]{1,100}\\.bak\\z"))
            throw new BusinessRuleException("Enter a backup file name without a directory.");
        var result = await work.Read(Permission.Backup, async (db, actor) =>
        {
            var runtime = (SqlConnection)db.Database.GetDbConnection();
            var operatorSql = Environment.GetEnvironmentVariable("STOCKFLOW_BACKUP_SQL");
            await using var backupConnection = string.IsNullOrWhiteSpace(operatorSql) ? null : OperatorConnection(runtime, operatorSql);
            var connection = backupConnection ?? runtime;
            await connection.OpenAsync(ct);
            var file = filename ?? $"StockFlow-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.bak";
            var separator = backupRoot.StartsWith('/') ? '/' : '\\';
            var path = backupRoot.TrimEnd('/', '\\') + separator + file;
            await using var command = connection.CreateCommand();
            command.CommandTimeout = 600;
            command.Parameters.AddWithValue("@path", path);
            command.CommandText = filename is null
                ? $"BACKUP DATABASE [{connection.Database.Replace("]", "]]")}] TO DISK = @path WITH COPY_ONLY, CHECKSUM"
                : "RESTORE VERIFYONLY FROM DISK = @path WITH CHECKSUM";
            try
            {
                await command.ExecuteNonQueryAsync(ct);
                return (file, actor.Id, Error: (SqlException?)null);
            }
            catch (SqlException error)
            {
                return (file, actor.Id, Error: (SqlException?)error);
            }
        }, ct);

        await work.Atomic(async db =>
        {
            work.Audit(db, result.Id, result.Error is not null ? "Backup.Failed" :
                filename is null ? "Backup.Created" : "Backup.Verified", "Database", newValues: result.file);
            await new StockEngine(work).Notify(db, "Backup", Guid.Empty, result.Error is not null,
                "A SQL Server backup operation failed. Review backup history.", CancellationToken.None);
            return true;
        }, CancellationToken.None);

        if (result.Error is not null)
            throw new BusinessRuleException("SQL Server could not perform the backup operation. Check server permissions and the configured directory.");
        return result.file;
    }

    private static SqlConnection OperatorConnection(SqlConnection runtime, string configured)
    {
        var current = new SqlConnectionStringBuilder(runtime.ConnectionString);
        var backup = new SqlConnectionStringBuilder(configured);
        if (!string.Equals(current.DataSource, backup.DataSource, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(current.InitialCatalog, backup.InitialCatalog, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(backup.UserID, "sa", StringComparison.OrdinalIgnoreCase) ||
            backup.Encrypt == SqlConnectionEncryptOption.Optional)
            throw new BusinessRuleException("Configure an encrypted backup-operator login for the same server and database.");
        return new SqlConnection(backup.ConnectionString);
    }
}
