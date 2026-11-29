using ssoproxymgr.Models;
using ssoproxymgr.Repository.BulletinBoard;

namespace ssoproxymgr.Services;

public sealed class BulletinBoardService
{
    private readonly IBulletinBoardDao _dao;
    private readonly NLog.Logger _logger = NLog.LogManager.GetCurrentClassLogger();

    public BulletinBoardService(IBulletinBoardDao dao)
    {
        _dao = dao ?? throw new ArgumentNullException(nameof(dao));
    }

    public async Task<List<BulletinBoardModel>> GetAllAsync()
    {
        var records = await _dao.GetAllAsync();
        return records.Select(MapModel).ToList();
    }

    public async Task<List<BulletinBoardModel>> GetActiveAsync()
    {
        var records = await _dao.GetActiveAsync(DateTime.Now);
        return records.Select(MapModel).ToList();
    }

    public async Task<BulletinBoardModel?> GetByIdAsync(int serialNo)
    {
        var record = await _dao.GetByIdAsync(serialNo);
        return record is null ? null : MapModel(record);
    }

    public async Task<BulletinBoardModel> CreateAsync(BulletinBoardUpsertRequest request)
    {
        ValidateRequest(request);

        var now = DateTime.UtcNow;
        var serialNo = await _dao.CreateAsync(new BulletinBoardRecord(
            0,
            request.Title.Trim(),
            request.Content.Trim(),
            request.IsEnabled,
            request.StartTime,
            request.EndTime,
            now,
            now));

        _logger.Info("Created bulletin board item. serial_no={0}", serialNo);
        return (await GetByIdAsync(serialNo))
            ?? new BulletinBoardModel
            {
                SerialNo = serialNo,
                Title = request.Title.Trim(),
                Content = request.Content.Trim(),
                IsEnabled = request.IsEnabled,
                StartTime = request.StartTime,
                EndTime = request.EndTime,
                CreatedAt = now,
                UpdatedAt = now
            };
    }

    public async Task<BulletinBoardModel?> UpdateAsync(int serialNo, BulletinBoardUpsertRequest request)
    {
        ValidateRequest(request);

        var existing = await _dao.GetByIdAsync(serialNo);
        if (existing is null)
        {
            return null;
        }

        await _dao.UpdateAsync(new BulletinBoardRecord(
            serialNo,
            request.Title.Trim(),
            request.Content.Trim(),
            request.IsEnabled,
            request.StartTime,
            request.EndTime,
            existing.CreatedAt,
            DateTime.UtcNow));

        _logger.Info("Updated bulletin board item. serial_no={0}", serialNo);
        return await GetByIdAsync(serialNo);
    }

    public async Task<bool> DeleteAsync(int serialNo)
    {
        var affected = await _dao.DeleteAsync(serialNo);
        if (affected > 0)
        {
            _logger.Info("Deleted bulletin board item. serial_no={0}", serialNo);
        }

        return affected > 0;
    }

    private static void ValidateRequest(BulletinBoardUpsertRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.Title))
        {
            throw new ArgumentException("公告標題不可為空。");
        }

        if (request.Title.Trim().Length > 256)
        {
            throw new ArgumentException("公告標題長度不可超過 256 字元。");
        }

        if (string.IsNullOrWhiteSpace(request.Content))
        {
            throw new ArgumentException("公告內容不可為空。");
        }

        if (request.StartTime == default || request.EndTime == default)
        {
            throw new ArgumentException("請填寫有效的上架開始時間與下架結束時間。");
        }

        if (request.EndTime < request.StartTime)
        {
            throw new ArgumentException("下架結束時間不可早於上架開始時間。");
        }
    }

    private static BulletinBoardModel MapModel(BulletinBoardRecord record) =>
        new()
        {
            SerialNo = record.SerialNo,
            Title = record.Title,
            Content = record.Content,
            IsEnabled = record.IsEnabled,
            StartTime = record.StartTime,
            EndTime = record.EndTime,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt
        };
}
