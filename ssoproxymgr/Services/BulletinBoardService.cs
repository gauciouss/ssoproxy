using gd.Util;
using NLog;
using ssoproxymgr.Models;
using ssoproxymgr.Repository.BulletinBoard;

namespace ssoproxymgr.Services;

public sealed class BulletinBoardService
{
    private readonly IBulletinBoardDao _dao;
    private static readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public BulletinBoardService(IBulletinBoardDao dao)
    {
        _dao = dao ?? throw new ArgumentNullException(nameof(dao));
    }

    public async Task<List<BulletinBoardModel>> GetAllAsync()
    {
        var profiler = new Profiler("ssoproxymgr.Services.BulletinBoardService.GetAllAsync");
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

    public async Task<List<BulletinBoardModel>> GetActiveAsync()
    {
        var profiler = new Profiler("ssoproxymgr.Services.BulletinBoardService.GetActiveAsync");
        _logger.Trace(profiler.StartLog("params: (none)"));

        try
        {
            var records = await _dao.GetActiveAsync(DateTime.Now);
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

    public async Task<BulletinBoardModel?> GetByIdAsync(int serialNo)
    {
        var profiler = new Profiler("ssoproxymgr.Services.BulletinBoardService.GetByIdAsync");
        _logger.Trace(profiler.StartLog("params: serialNo={SerialNo}"), serialNo);

        try
        {
            var record = await _dao.GetByIdAsync(serialNo);
            var result = record is null ? null : MapModel(record);
            _logger.Info(profiler.StopLog("params: serialNo={SerialNo}, result={@Result}"), serialNo, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: serialNo={SerialNo}, error={Error}"), serialNo, ex.Message);
            throw;
        }
    }

    public async Task<BulletinBoardModel> CreateAsync(BulletinBoardUpsertRequest request)
    {
        var profiler = new Profiler("ssoproxymgr.Services.BulletinBoardService.CreateAsync");
        _logger.Trace(profiler.StartLog("params: request={@Request}"), request);

        try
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

            var result = (await GetByIdAsync(serialNo))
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

            _logger.Info(profiler.StopLog("params: request={@Request}, result={@Result}"), request, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: request={@Request}, error={Error}"), request, ex.Message);
            throw;
        }
    }

    public async Task<BulletinBoardModel?> UpdateAsync(int serialNo, BulletinBoardUpsertRequest request)
    {
        var profiler = new Profiler("ssoproxymgr.Services.BulletinBoardService.UpdateAsync");
        _logger.Trace(profiler.StartLog("params: serialNo={SerialNo}, request={@Request}"), serialNo, request);

        try
        {
            ValidateRequest(request);

            var existing = await _dao.GetByIdAsync(serialNo);
            if (existing is null)
            {
                _logger.Info(profiler.StopLog("params: serialNo={SerialNo}, request={@Request}, result=null"), serialNo, request);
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

            var result = await GetByIdAsync(serialNo);
            _logger.Info(profiler.StopLog("params: serialNo={SerialNo}, request={@Request}, result={@Result}"), serialNo, request, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: serialNo={SerialNo}, request={@Request}, error={Error}"), serialNo, request, ex.Message);
            throw;
        }
    }

    public async Task<bool> DeleteAsync(int serialNo)
    {
        var profiler = new Profiler("ssoproxymgr.Services.BulletinBoardService.DeleteAsync");
        _logger.Trace(profiler.StartLog("params: serialNo={SerialNo}"), serialNo);

        try
        {
            var affected = await _dao.DeleteAsync(serialNo);
            var result = affected > 0;
            _logger.Info(profiler.StopLog("params: serialNo={SerialNo}, result={Result}"), serialNo, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: serialNo={SerialNo}, error={Error}"), serialNo, ex.Message);
            throw;
        }
    }

    private static void ValidateRequest(BulletinBoardUpsertRequest request)
    {
        var profiler = new Profiler("ssoproxymgr.Services.BulletinBoardService.ValidateRequest");
        _logger.Trace(profiler.StartLog("params: request={@Request}"), request);

        try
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

            _logger.Info(profiler.StopLog("params: request={@Request}, result=void"), request);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: request={@Request}, error={Error}"), request, ex.Message);
            throw;
        }
    }

    private static BulletinBoardModel MapModel(BulletinBoardRecord record)
    {
        var profiler = new Profiler("ssoproxymgr.Services.BulletinBoardService.MapModel");
        _logger.Trace(profiler.StartLog("params: record={@Record}"), record);

        try
        {
            var result = new BulletinBoardModel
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
