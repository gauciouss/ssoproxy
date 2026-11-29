using gd.Util;
using NLog;
using ssoproxymgr.Models;
using ssoproxymgr.Repository.StopIndustry;

namespace ssoproxymgr.Services;

public sealed class StopIndustryService
{
    private readonly IStopIndustryDao _dao;
    private static readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public StopIndustryService(IStopIndustryDao dao)
    {
        _dao = dao ?? throw new ArgumentNullException(nameof(dao));
    }

    public async Task<List<StopIndustryModel>> GetAllAsync()
    {
        var profiler = new Profiler("ssoproxymgr.Services.StopIndustryService.GetAllAsync");
        _logger.Trace(profiler.StartLog("params: (none)"));

        try
        {
            var records = await _dao.GetAllAsync();
            var result = records.Select(MapModel).ToList();
            _logger.Info(profiler.StopLog("params: (none), result={@Result}"), result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: (none), error={Error}"), ex.Message);
            throw;
        }
    }

    public async Task<StopIndustryModel?> GetByIdAsync(string industryId)
    {
        var profiler = new Profiler("ssoproxymgr.Services.StopIndustryService.GetByIdAsync");
        _logger.Trace(profiler.StartLog("params: industryId={IndustryId}"), industryId);

        try
        {
            if (string.IsNullOrWhiteSpace(industryId))
            {
                _logger.Info(profiler.StopLog("params: industryId={IndustryId}, result=null"), industryId);
                return null;
            }

            var record = await _dao.GetByIdAsync(industryId.Trim());
            var result = record is null ? null : MapModel(record);
            _logger.Info(profiler.StopLog("params: industryId={IndustryId}, result={@Result}"), industryId, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: industryId={IndustryId}, error={Error}"), industryId, ex.Message);
            throw;
        }
    }

    public async Task<StopIndustryModel> SaveAsync(StopIndustryUpsertRequest request)
    {
        var profiler = new Profiler("ssoproxymgr.Services.StopIndustryService.SaveAsync");
        _logger.Trace(profiler.StartLog("params: request={@Request}"), request);

        try
        {
            ValidateRequest(request);

            var industryId = request.IndustryId.Trim();
            var industryName = request.IndustryName.Trim();
            var now = DateTime.UtcNow;

            await _dao.UpsertAsync(new StopIndustryRecord(
                industryId,
                industryName,
                request.IsEnabled,
                request.StartTime,
                request.EndTime,
                now,
                now));

            var result = (await GetByIdAsync(industryId))
                ?? new StopIndustryModel
                {
                    IndustryId = industryId,
                    IndustryName = industryName,
                    IsEnabled = request.IsEnabled,
                    StartTime = request.StartTime,
                    EndTime = request.EndTime,
                    CreatedAt = now,
                    UpdatedAt = now
                };

            _logger.Info(profiler.StopLog("params: request={@Request}, result={@Result}"), request, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: request={@Request}, error={Error}"), request, ex.Message);
            throw;
        }
    }

    public async Task<bool> DeleteAsync(string industryId)
    {
        var profiler = new Profiler("ssoproxymgr.Services.StopIndustryService.DeleteAsync");
        _logger.Trace(profiler.StartLog("params: industryId={IndustryId}"), industryId);

        try
        {
            if (string.IsNullOrWhiteSpace(industryId))
            {
                _logger.Info(profiler.StopLog("params: industryId={IndustryId}, result=false"), industryId);
                return false;
            }

            var affected = await _dao.DeleteAsync(industryId.Trim());
            var result = affected > 0;
            _logger.Info(profiler.StopLog("params: industryId={IndustryId}, result={Result}"), industryId, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: industryId={IndustryId}, error={Error}"), industryId, ex.Message);
            throw;
        }
    }

    private static void ValidateRequest(StopIndustryUpsertRequest request)
    {
        var profiler = new Profiler("ssoproxymgr.Services.StopIndustryService.ValidateRequest");
        _logger.Trace(profiler.StartLog("params: request={@Request}"), request);

        try
        {
            ArgumentNullException.ThrowIfNull(request);

            if (string.IsNullOrWhiteSpace(request.IndustryId))
            {
                throw new ArgumentException("業種代碼不可為空。");
            }

            if (request.IndustryId.Trim().Length > 128)
            {
                throw new ArgumentException("業種代碼長度不可超過 128 字元。");
            }

            if (string.IsNullOrWhiteSpace(request.IndustryName))
            {
                throw new ArgumentException("業種名稱不可為空。");
            }

            if (request.IndustryName.Trim().Length > 128)
            {
                throw new ArgumentException("業種名稱長度不可超過 128 字元。");
            }

            if (request.StartTime == default || request.EndTime == default)
            {
                throw new ArgumentException("請填寫有效的暫停服務開始時間與結束時間。");
            }

            if (request.EndTime < request.StartTime)
            {
                throw new ArgumentException("暫停服務結束時間不可早於開始時間。");
            }

            _logger.Info(profiler.StopLog("params: request={@Request}, result=void"), request);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: request={@Request}, error={Error}"), request, ex.Message);
            throw;
        }
    }

    private static StopIndustryModel MapModel(StopIndustryRecord record)
    {
        var profiler = new Profiler("ssoproxymgr.Services.StopIndustryService.MapModel");
        _logger.Trace(profiler.StartLog("params: record={@Record}"), record);

        try
        {
            var result = new StopIndustryModel
            {
                IndustryId = record.IndustryId,
                IndustryName = record.IndustryName,
                IsEnabled = record.IsEnabled,
                StartTime = record.StartTime,
                EndTime = record.EndTime,
                CreatedAt = record.CreatedAt,
                UpdatedAt = record.UpdatedAt
            };
            _logger.Info(profiler.StopLog("params: record={@Record}, result={@Result}"), record, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: record={@Record}, error={Error}"), record, ex.Message);
            throw;
        }
    }
}
