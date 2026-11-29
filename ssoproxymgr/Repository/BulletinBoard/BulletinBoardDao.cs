using System.Data.Common;
using gd.Util;
using NLog;
using ssoproxymgr.Repository;

namespace ssoproxymgr.Repository.BulletinBoard;

public sealed class BulletinBoardDao : IBulletinBoardDao
{
    private readonly SqlConnectionFactory _connectionFactory;
    private static readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public BulletinBoardDao(SqlConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
    }

    public async Task<List<BulletinBoardRecord>> GetAllAsync()
    {
        var profiler = new Profiler("ssoproxymgr.Repository.BulletinBoard.BulletinBoardDao.GetAllAsync");
        _logger.Trace(profiler.StartLog("params: (none)"));

        try
        {
            var result = await QueryListAsync(
                """
                SELECT serial_no, title, content, is_enabled, starttime, endtime, created_at, updated_at
                FROM dbo.bulletin_board
                ORDER BY serial_no DESC;
                """,
                MapRecord);

            _logger.Info(profiler.StopLog("params: (none), result={@Result}"), result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: (none), error={Error}"), ex.Message);
            throw;
        }
    }

    public async Task<List<BulletinBoardRecord>> GetActiveAsync(DateTime now)
    {
        var profiler = new Profiler("ssoproxymgr.Repository.BulletinBoard.BulletinBoardDao.GetActiveAsync");
        _logger.Trace(profiler.StartLog("params: now={Now}"), now);

        try
        {
            var result = await QueryListAsync(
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

            _logger.Info(profiler.StopLog("params: now={Now}, result={@Result}"), now, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: now={Now}, error={Error}"), now, ex.Message);
            throw;
        }
    }

    public async Task<BulletinBoardRecord?> GetByIdAsync(int serialNo)
    {
        var profiler = new Profiler("ssoproxymgr.Repository.BulletinBoard.BulletinBoardDao.GetByIdAsync");
        _logger.Trace(profiler.StartLog("params: serialNo={SerialNo}"), serialNo);

        try
        {
            var items = await QueryListAsync(
                """
                SELECT serial_no, title, content, is_enabled, starttime, endtime, created_at, updated_at
                FROM dbo.bulletin_board
                WHERE serial_no = @serialNo;
                """,
                MapRecord,
                new { serialNo });

            var result = items.FirstOrDefault();
            _logger.Info(profiler.StopLog("params: serialNo={SerialNo}, result={@Result}"), serialNo, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: serialNo={SerialNo}, error={Error}"), serialNo, ex.Message);
            throw;
        }
    }

    public async Task<int> CreateAsync(BulletinBoardRecord record)
    {
        var profiler = new Profiler("ssoproxymgr.Repository.BulletinBoard.BulletinBoardDao.CreateAsync");
        _logger.Trace(profiler.StartLog("params: record={@Record}"), record);

        try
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
            var result = Convert.ToInt32(scalar);
            _logger.Info(profiler.StopLog("params: record={@Record}, result={Result}"), record, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: record={@Record}, error={Error}"), record, ex.Message);
            throw;
        }
    }

    public async Task<int> UpdateAsync(BulletinBoardRecord record)
    {
        var profiler = new Profiler("ssoproxymgr.Repository.BulletinBoard.BulletinBoardDao.UpdateAsync");
        _logger.Trace(profiler.StartLog("params: record={@Record}"), record);

        try
        {
            ArgumentNullException.ThrowIfNull(record);

            var result = await ExecuteAsync(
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

            _logger.Info(profiler.StopLog("params: record={@Record}, result={Result}"), record, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: record={@Record}, error={Error}"), record, ex.Message);
            throw;
        }
    }

    public async Task<int> DeleteAsync(int serialNo)
    {
        var profiler = new Profiler("ssoproxymgr.Repository.BulletinBoard.BulletinBoardDao.DeleteAsync");
        _logger.Trace(profiler.StartLog("params: serialNo={SerialNo}"), serialNo);

        try
        {
            var result = await ExecuteAsync(
                """
                DELETE FROM dbo.bulletin_board
                WHERE serial_no = @serialNo;
                """,
                new { serialNo });

            _logger.Info(profiler.StopLog("params: serialNo={SerialNo}, result={Result}"), serialNo, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: serialNo={SerialNo}, error={Error}"), serialNo, ex.Message);
            throw;
        }
    }

    private static BulletinBoardRecord MapRecord(DbDataReader reader)
    {
        var profiler = new Profiler("ssoproxymgr.Repository.BulletinBoard.BulletinBoardDao.MapRecord");
        var fieldCount = reader?.FieldCount ?? 0;
        _logger.Trace(profiler.StartLog("params: readerFieldCount={FieldCount}"), fieldCount);

        try
        {
            ArgumentNullException.ThrowIfNull(reader);

            var result = new BulletinBoardRecord(
                reader.GetInt32(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetBoolean(3),
                reader.GetDateTime(4),
                reader.GetDateTime(5),
                reader.GetDateTime(6),
                reader.GetDateTime(7));

            _logger.Info(profiler.StopLog("params: readerFieldCount={FieldCount}, result={@Result}"), fieldCount, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: readerFieldCount={FieldCount}, error={Error}"), fieldCount, ex.Message);
            throw;
        }
    }

    private async Task<List<T>> QueryListAsync<T>(string sql, Func<DbDataReader, T> projector, object? parameters = null)
    {
        var profiler = new Profiler("ssoproxymgr.Repository.BulletinBoard.BulletinBoardDao.QueryListAsync");
        _logger.Trace(profiler.StartLog("params: sql={Sql}, parameters={@Parameters}"), sql, parameters);

        try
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

            _logger.Info(profiler.StopLog("params: sql={Sql}, parameters={@Parameters}, resultCount={ResultCount}, result={@Result}"), sql, parameters, results.Count, results);
            return results;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: sql={Sql}, parameters={@Parameters}, error={Error}"), sql, parameters, ex.Message);
            throw;
        }
    }

    private async Task<int> ExecuteAsync(string sql, object parameters)
    {
        var profiler = new Profiler("ssoproxymgr.Repository.BulletinBoard.BulletinBoardDao.ExecuteAsync");
        _logger.Trace(profiler.StartLog("params: sql={Sql}, parameters={@Parameters}"), sql, parameters);

        try
        {
            await using var connection = _connectionFactory.CreateConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            AddParameters(command, parameters);
            var result = await command.ExecuteNonQueryAsync();
            _logger.Info(profiler.StopLog("params: sql={Sql}, parameters={@Parameters}, result={Result}"), sql, parameters, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: sql={Sql}, parameters={@Parameters}, error={Error}"), sql, parameters, ex.Message);
            throw;
        }
    }

    private static void AddParameters(DbCommand command, object parameters)
    {
        var profiler = new Profiler("ssoproxymgr.Repository.BulletinBoard.BulletinBoardDao.AddParameters");
        var commandText = command?.CommandText;
        _logger.Trace(profiler.StartLog("params: commandText={CommandText}, parameters={@Parameters}"), commandText, parameters);

        try
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(parameters);

            foreach (var property in parameters.GetType().GetProperties())
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = $"@{property.Name}";
                parameter.Value = property.GetValue(parameters) ?? DBNull.Value;
                command.Parameters.Add(parameter);
            }

            _logger.Info(profiler.StopLog("params: commandText={CommandText}, parameters={@Parameters}, result=ParameterCount({Count})"), commandText, parameters, command.Parameters.Count);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: commandText={CommandText}, parameters={@Parameters}, error={Error}"), commandText, parameters, ex.Message);
            throw;
        }
    }
}
