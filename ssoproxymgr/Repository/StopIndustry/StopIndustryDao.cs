using System.Data.Common;
using gd.Util;
using NLog;
using ssoproxymgr.Repository;

namespace ssoproxymgr.Repository.StopIndustry;

public sealed class StopIndustryDao : IStopIndustryDao
{
    private readonly SqlConnectionFactory _connectionFactory;
    private static readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public StopIndustryDao(SqlConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
    }

    public async Task<List<IndustryMasterRecord>> GetIndustriesAsync()
    {
        var profiler = new Profiler("ssoproxymgr.Repository.StopIndustry.StopIndustryDao.GetIndustriesAsync");
        _logger.Trace(profiler.StartLog("params: (none)"));

        try
        {
            var result = await QueryListAsync(
                """
                SELECT industry_id, industry_name, sort_order, is_enabled, created_at, updated_at
                FROM dbo.industries
                WHERE is_enabled = 1
                ORDER BY sort_order ASC, industry_id ASC;
                """,
                MapIndustryRecord);

            _logger.Info(profiler.StopLog("params: (none), result={@Result}"), result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: (none), error={Error}"), ex.Message);
            throw;
        }
    }

    public async Task<IndustryMasterRecord?> GetIndustryByIdAsync(string industryId)
    {
        var profiler = new Profiler("ssoproxymgr.Repository.StopIndustry.StopIndustryDao.GetIndustryByIdAsync");
        _logger.Trace(profiler.StartLog("params: industryId={IndustryId}"), industryId);

        try
        {
            var items = await QueryListAsync(
                """
                SELECT industry_id, industry_name, sort_order, is_enabled, created_at, updated_at
                FROM dbo.industries
                WHERE UPPER(industry_id) = UPPER(@industryId)
                  AND is_enabled = 1;
                """,
                MapIndustryRecord,
                new { industryId });

            var result = items.FirstOrDefault();
            _logger.Info(profiler.StopLog("params: industryId={IndustryId}, result={@Result}"), industryId, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: industryId={IndustryId}, error={Error}"), industryId, ex.Message);
            throw;
        }
    }

    public async Task<List<StopIndustryRecord>> GetAllAsync()
    {
        var profiler = new Profiler("ssoproxymgr.Repository.StopIndustry.StopIndustryDao.GetAllAsync");
        _logger.Trace(profiler.StartLog("params: (none)"));

        try
        {
            var result = await QueryListAsync(
                """
                SELECT industry_id, industry_name, is_enabled, starttime, endtime, created_at, updated_at
                FROM dbo.stop_industry
                ORDER BY industry_id ASC;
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

    public async Task<StopIndustryRecord?> GetByIdAsync(string industryId)
    {
        var profiler = new Profiler("ssoproxymgr.Repository.StopIndustry.StopIndustryDao.GetByIdAsync");
        _logger.Trace(profiler.StartLog("params: industryId={IndustryId}"), industryId);

        try
        {
            var items = await QueryListAsync(
                """
                SELECT industry_id, industry_name, is_enabled, starttime, endtime, created_at, updated_at
                FROM dbo.stop_industry
                WHERE industry_id = @industryId;
                """,
                MapRecord,
                new { industryId });

            var result = items.FirstOrDefault();
            _logger.Info(profiler.StopLog("params: industryId={IndustryId}, result={@Result}"), industryId, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: industryId={IndustryId}, error={Error}"), industryId, ex.Message);
            throw;
        }
    }

    public async Task<int> UpsertAsync(StopIndustryRecord record)
    {
        var profiler = new Profiler("ssoproxymgr.Repository.StopIndustry.StopIndustryDao.UpsertAsync");
        _logger.Trace(profiler.StartLog("params: record={@Record}"), record);

        try
        {
            ArgumentNullException.ThrowIfNull(record);

            var result = await ExecuteAsync(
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

            _logger.Info(profiler.StopLog("params: record={@Record}, result={Result}"), record, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: record={@Record}, error={Error}"), record, ex.Message);
            throw;
        }
    }

    public async Task<int> DeleteAsync(string industryId)
    {
        var profiler = new Profiler("ssoproxymgr.Repository.StopIndustry.StopIndustryDao.DeleteAsync");
        _logger.Trace(profiler.StartLog("params: industryId={IndustryId}"), industryId);

        try
        {
            var result = await ExecuteAsync(
                """
                DELETE FROM dbo.stop_industry
                WHERE industry_id = @industryId;
                """,
                new { industryId });

            _logger.Info(profiler.StopLog("params: industryId={IndustryId}, result={Result}"), industryId, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: industryId={IndustryId}, error={Error}"), industryId, ex.Message);
            throw;
        }
    }

    private static IndustryMasterRecord MapIndustryRecord(DbDataReader reader)
    {
        var profiler = new Profiler("ssoproxymgr.Repository.StopIndustry.StopIndustryDao.MapIndustryRecord");
        var fieldCount = reader?.FieldCount ?? 0;
        _logger.Trace(profiler.StartLog("params: readerFieldCount={FieldCount}"), fieldCount);

        try
        {
            ArgumentNullException.ThrowIfNull(reader);

            var result = new IndustryMasterRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetInt32(2),
                reader.GetBoolean(3),
                reader.GetDateTime(4),
                reader.GetDateTime(5));

            _logger.Info(profiler.StopLog("params: readerFieldCount={FieldCount}, result={@Result}"), fieldCount, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: readerFieldCount={FieldCount}, error={Error}"), fieldCount, ex.Message);
            throw;
        }
    }

    private static StopIndustryRecord MapRecord(DbDataReader reader)
    {
        var profiler = new Profiler("ssoproxymgr.Repository.StopIndustry.StopIndustryDao.MapRecord");
        var fieldCount = reader?.FieldCount ?? 0;
        _logger.Trace(profiler.StartLog("params: readerFieldCount={FieldCount}"), fieldCount);

        try
        {
            ArgumentNullException.ThrowIfNull(reader);

            var result = new StopIndustryRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetBoolean(2),
                reader.GetDateTime(3),
                reader.GetDateTime(4),
                reader.GetDateTime(5),
                reader.GetDateTime(6));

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
        var profiler = new Profiler("ssoproxymgr.Repository.StopIndustry.StopIndustryDao.QueryListAsync");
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
        var profiler = new Profiler("ssoproxymgr.Repository.StopIndustry.StopIndustryDao.ExecuteAsync");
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
        var profiler = new Profiler("ssoproxymgr.Repository.StopIndustry.StopIndustryDao.AddParameters");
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
