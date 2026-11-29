namespace ssoproxymgr.Repository.StopIndustry;

public interface IStopIndustryDao
{
    Task<List<StopIndustryRecord>> GetAllAsync();
    Task<StopIndustryRecord?> GetByIdAsync(string industryId);
    Task<int> UpsertAsync(StopIndustryRecord record);
    Task<int> DeleteAsync(string industryId);
}

public sealed record StopIndustryRecord(
    string IndustryId,
    string IndustryName,
    bool IsEnabled,
    DateTime StartTime,
    DateTime EndTime,
    DateTime CreatedAt,
    DateTime UpdatedAt);
