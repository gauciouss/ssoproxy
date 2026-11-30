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

    /// <summary>
    /// 取得所有業種選項
    /// </summary>
    /// <returns></returns>
    public async Task<List<IndustryOptionModel>> GetIndustryOptionsAsync()
    {
        var profiler = new Profiler("ssoproxymgr.Services.StopIndustryService.GetIndustryOptionsAsync");
        _logger.Trace(profiler.StartLog("params: (none)"));

        try
        {
            var industries = await _dao.GetIndustriesAsync();
            var result = industries
                .Select(x => new IndustryOptionModel
                {
                    IndustryId = x.IndustryId,
                    IndustryName = x.IndustryName,
                    SortOrder = x.SortOrder
                })
                .ToList();

            _logger.Info(profiler.StopLog("params: (none), result={@Result}"), result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: (none), error={Error}"), ex.Message);
            throw;
        }
    }

    public async Task<List<StopIndustryModel>> GetAllAsync()
    {
        var profiler = new Profiler("ssoproxymgr.Services.StopIndustryService.GetAllAsync");
        _logger.Trace(profiler.StartLog("params: (none)"));

        try
        {
            var industries = await _dao.GetIndustriesAsync();
            var records = await _dao.GetAllAsync();
            var recordMap = records
                .GroupBy(x => x.IndustryId.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var result = industries
                .Select(industry => recordMap.TryGetValue(industry.IndustryId.Trim(), out var record)
                    ? MapModel(record, industry)
                    : CreateUnconfiguredModel(industry))
                .ToList();

            _logger.Info(profiler.StopLog("params: (none), result={@Result}"), result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: (none), error={Error}"), ex.Message);
            throw;
        }
    }

    /// <summary>
    /// 取得指定停站業種設定
    /// </summary>
    /// <param name="industryId"></param>
    /// <returns></returns>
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

            var industry = await _dao.GetIndustryByIdAsync(industryId.Trim());
            if (industry is null)
            {
                _logger.Info(profiler.StopLog("params: industryId={IndustryId}, result=null"), industryId);
                return null;
            }

            var record = await _dao.GetByIdAsync(industry.IndustryId);
            var result = record is null ? null : MapModel(record, industry);
            _logger.Info(profiler.StopLog("params: industryId={IndustryId}, result={@Result}"), industryId, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: industryId={IndustryId}, error={Error}"), industryId, ex.Message);
            throw;
        }
    }

    /// <summary>
    /// 新增或更新業種設定
    /// </summary>
    /// <param name="request"></param>
    /// <returns></returns>
    public async Task<StopIndustryModel> SaveAsync(StopIndustryUpsertRequest request)
    {
        var profiler = new Profiler("ssoproxymgr.Services.StopIndustryService.SaveAsync");
        _logger.Trace(profiler.StartLog("params: request={@Request}"), request);

        try
        {
            var industry = await ValidateRequestAsync(request);

            var industryId = industry.IndustryId;
            var industryName = industry.IndustryName;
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
                    IsConfigured = true,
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

    /// <summary>
    /// 刪除停站業種設定
    /// </summary>
    /// <param name="industryId"></param>
    /// <returns></returns>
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

            var industry = await _dao.GetIndustryByIdAsync(industryId.Trim());
            if (industry is null)
            {
                _logger.Info(profiler.StopLog("params: industryId={IndustryId}, result=false"), industryId);
                return false;
            }

            var affected = await _dao.DeleteAsync(industry.IndustryId);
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

    private async Task<IndustryMasterRecord> ValidateRequestAsync(StopIndustryUpsertRequest request)
    {
        var profiler = new Profiler("ssoproxymgr.Services.StopIndustryService.ValidateRequestAsync");
        _logger.Trace(profiler.StartLog("params: request={@Request}"), request);

        try
        {
            ArgumentNullException.ThrowIfNull(request);

            if (string.IsNullOrWhiteSpace(request.IndustryId))
            {
                throw new ArgumentException("業種代碼不可為空。");
            }

            var trimmedId = request.IndustryId.Trim();
            var industry = await _dao.GetIndustryByIdAsync(trimmedId);
            if (industry is null)
            {
                var allowed = await _dao.GetIndustriesAsync();
                var allowedText = allowed.Count > 0
                    ? $"，目前資料庫啟用業種：{string.Join("、", allowed.Select(x => $"{x.IndustryId}（{x.IndustryName}）"))}"
                    : "，目前資料庫 industries 尚無啟用中的業種資料";
                throw new ArgumentException($"業種代碼「{trimmedId}」不存在於業種主檔或未啟用{allowedText}。");
            }

            if (request.StartTime == default || request.EndTime == default)
            {
                throw new ArgumentException("請填寫有效的暫停服務開始時間與結束時間。");
            }

            if (request.EndTime < request.StartTime)
            {
                throw new ArgumentException("暫停服務結束時間不可早於開始時間。");
            }

            _logger.Info(profiler.StopLog("params: request={@Request}, result={@Industry}"), request, industry);
            return industry;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: request={@Request}, error={Error}"), request, ex.Message);
            throw;
        }
    }

    private static StopIndustryModel CreateUnconfiguredModel(IndustryMasterRecord industry)
    {
        return new StopIndustryModel
        {
            IndustryId = industry.IndustryId,
            IndustryName = industry.IndustryName,
            IsConfigured = false,
            IsEnabled = false,
            StartTime = null,
            EndTime = null,
            CreatedAt = null,
            UpdatedAt = null
        };
    }

    private static StopIndustryModel MapModel(StopIndustryRecord record, IndustryMasterRecord industry)
    {
        var profiler = new Profiler("ssoproxymgr.Services.StopIndustryService.MapModel");
        _logger.Trace(profiler.StartLog("params: record={@Record}"), record);

        try
        {
            var result = new StopIndustryModel
            {
                IndustryId = industry.IndustryId,
                IndustryName = industry.IndustryName,
                IsConfigured = true,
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
