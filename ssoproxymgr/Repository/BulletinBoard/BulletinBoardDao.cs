using System.Data.Common;
using ssoproxymgr.Repository;

namespace ssoproxymgr.Repository.BulletinBoard;

public sealed class BulletinBoardDao : IBulletinBoardDao
{
    private readonly SqlConnectionFactory _connectionFactory;

    public BulletinBoardDao(SqlConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
    }

    public Task<List<BulletinBoardRecord>> GetAllAsync() =>
        QueryListAsync(
            """
            SELECT serial_no, title, content, is_enabled, starttime, endtime, created_at, updated_at
            FROM dbo.bulletin_board
            ORDER BY serial_no DESC;
            """,
            MapRecord);

    public Task<List<BulletinBoardRecord>> GetActiveAsync(DateTime now) =>
        QueryListAsync(
            """
            SELECT serial_no, title, content, is_enabled, starttime, endtime, created_at, updated_at
            FROM dbo.bulletin_board
            WHERE is_enabled = 1
              AND starttime <= @now
              AND endtime >= @now
            ORDER BY starttime DESC, serial_no DESC;
            """,
            MapRecord,
            new { now });

    public async Task<BulletinBoardRecord?> GetByIdAsync(int serialNo)
    {
        var items = await QueryListAsync(
            """
            SELECT serial_no, title, content, is_enabled, starttime, endtime, created_at, updated_at
            FROM dbo.bulletin_board
            WHERE serial_no = @serialNo;
            """,
            MapRecord,
            new { serialNo });

        return items.FirstOrDefault();
    }

    public async Task<int> CreateAsync(BulletinBoardRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        await using var connection = _connectionFactory.CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO dbo.bulletin_board (title, content, is_enabled, starttime, endtime)
            OUTPUT INSERTED.serial_no
            VALUES (@title, @content, @isEnabled, @startTime, @endTime);
            """;
        AddParameters(command, new
        {
            title = record.Title,
            content = record.Content,
            isEnabled = record.IsEnabled ? 1 : 0,
            startTime = record.StartTime,
            endTime = record.EndTime
        });

        var scalar = await command.ExecuteScalarAsync();
        return Convert.ToInt32(scalar);
    }

    public Task<int> UpdateAsync(BulletinBoardRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        return ExecuteAsync(
            """
            UPDATE dbo.bulletin_board
            SET title = @title,
                content = @content,
                is_enabled = @isEnabled,
                starttime = @startTime,
                endtime = @endTime,
                updated_at = SYSUTCDATETIME()
            WHERE serial_no = @serialNo;
            """,
            new
            {
                serialNo = record.SerialNo,
                title = record.Title,
                content = record.Content,
                isEnabled = record.IsEnabled ? 1 : 0,
                startTime = record.StartTime,
                endTime = record.EndTime
            });
    }

    public Task<int> DeleteAsync(int serialNo) =>
        ExecuteAsync(
            """
            DELETE FROM dbo.bulletin_board
            WHERE serial_no = @serialNo;
            """,
            new { serialNo });

    private static BulletinBoardRecord MapRecord(DbDataReader reader) =>
        new(
            reader.GetInt32(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetBoolean(3),
            reader.GetDateTime(4),
            reader.GetDateTime(5),
            reader.GetDateTime(6),
            reader.GetDateTime(7));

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
