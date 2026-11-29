using ssoproxymgr.Models;
using ssoproxymgr.Repository.StopIndustry;

namespace ssoproxymgr.Services;

public sealed class StopIndustryService
{
    private readonly IStopIndustryDao _dao;
    private readonly NLog.Logger _logger = NLog.LogManager.GetCurrentClassLogger();

    public StopIndustryService(IStopIndustryDao dao)
    {
        _dao = dao ?? throw new ArgumentNullException(nameof(dao));
    }

    public async Task<List<StopIndustryModel>> GetAllAsync()
    {
        var records = await _dao.GetAllAsync();
        return records.Select(MapModel).ToList();
    }

    public async Task<StopIndustryModel?> GetByIdAsync(string industryId)
    {
        if (string.IsNullOrWhiteSpace(industryId))
        {
            return null;
        }

        var record = await _dao.GetByIdAsync(industryId.Trim());
        return record is null ? null : MapModel(record);
    }

    public async Task<StopIndustryModel> SaveAsync(StopIndustryUpsertRequest request)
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

        _logger.Info("Saved stop industry setting. industry_id={0}", industryId);
        return (await GetByIdAsync(industryId))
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
    }

    public async Task<bool> DeleteAsync(string industryId)
    {
        if (string.IsNullOrWhiteSpace(industryId))
        {
            return false;
        }

        var affected = await _dao.DeleteAsync(industryId.Trim());
        if (affected > 0)
        {
            _logger.Info("Deleted stop industry setting. industry_id={0}", industryId.Trim());
        }

        return affected > 0;
    }

    private static void ValidateRequest(StopIndustryUpsertRequest request)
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
    }

    private static StopIndustryModel MapModel(StopIndustryRecord record) =>
        new()
        {
            IndustryId = record.IndustryId,
            IndustryName = record.IndustryName,
            IsEnabled = record.IsEnabled,
            StartTime = record.StartTime,
            EndTime = record.EndTime,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt
        };
}
