using System.Data.Common;
using ssoproxymgr.Repository;

namespace ssoproxymgr.Repository.StopIndustry;

public sealed class StopIndustryDao : IStopIndustryDao
{
    private readonly SqlConnectionFactory _connectionFactory;

    public StopIndustryDao(SqlConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
    }

    public Task<List<StopIndustryRecord>> GetAllAsync() =>
        QueryListAsync(
            """
            SELECT industry_id, industry_name, is_enabled, starttime, endtime, created_at, updated_at
            FROM dbo.stop_industry
            ORDER BY industry_id ASC;
            """,
            MapRecord);

    public async Task<StopIndustryRecord?> GetByIdAsync(string industryId)
    {
        var items = await QueryListAsync(
            """
            SELECT industry_id, industry_name, is_enabled, starttime, endtime, created_at, updated_at
            FROM dbo.stop_industry
            WHERE industry_id = @industryId;
            """,
            MapRecord,
            new { industryId });

        return items.FirstOrDefault();
    }

    public Task<int> UpsertAsync(StopIndustryRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        return ExecuteAsync(
            """
            IF EXISTS (SELECT 1 FROM dbo.stop_industry WHERE industry_id = @industryId)
            BEGIN
                UPDATE dbo.stop_industry
                SET industry_name = @industryName,
                    is_enabled = @isEnabled,
                    starttime = @startTime,
                    endtime = @endTime,
                    updated_at = SYSUTCDATETIME()
                WHERE industry_id = @industryId;
            END
            ELSE
            BEGIN
                INSERT INTO dbo.stop_industry (industry_id, industry_name, is_enabled, starttime, endtime)
                VALUES (@industryId, @industryName, @isEnabled, @startTime, @endTime);
            END;
            """,
            new
            {
                industryId = record.IndustryId,
                industryName = record.IndustryName,
                isEnabled = record.IsEnabled ? 1 : 0,
                startTime = record.StartTime,
                endTime = record.EndTime
            });
    }

    public Task<int> DeleteAsync(string industryId) =>
        ExecuteAsync(
            """
            DELETE FROM dbo.stop_industry
            WHERE industry_id = @industryId;
            """,
            new { industryId });

    private static StopIndustryRecord MapRecord(DbDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetBoolean(2),
            reader.GetDateTime(3),
            reader.GetDateTime(4),
            reader.GetDateTime(5),
            reader.GetDateTime(6));

    private async Task<List<T>> QueryListAsync<T>(string sql, Func<DbDataReader, T> projector, object? parameters = null)
    {
        await using var connection = _connectionFactory.CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        if (parameters is not null)
        {
            AddParameters(command, parameters);
        }

        await using var reader = await command.ExecuteReaderAsync();
        var results = new List<T>();
        while (await reader.ReadAsync())
        {
            results.Add(projector(reader));
        }

        return results;
    }

    private async Task<int> ExecuteAsync(string sql, object parameters)
    {
        await using var connection = _connectionFactory.CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        AddParameters(command, parameters);
        return await command.ExecuteNonQueryAsync();
    }

    private static void AddParameters(DbCommand command, object parameters)
    {
        foreach (var property in parameters.GetType().GetProperties())
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = $"@{property.Name}";
            parameter.Value = property.GetValue(parameters) ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }
    }
}
