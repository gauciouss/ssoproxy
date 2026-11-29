namespace ssoproxymgr.Repository.BulletinBoard;

public interface IBulletinBoardDao
{
    Task<List<BulletinBoardRecord>> GetAllAsync();
    Task<List<BulletinBoardRecord>> GetActiveAsync(DateTime now);
    Task<BulletinBoardRecord?> GetByIdAsync(int serialNo);
    Task<int> CreateAsync(BulletinBoardRecord record);
    Task<int> UpdateAsync(BulletinBoardRecord record);
    Task<int> DeleteAsync(int serialNo);
}

public sealed record BulletinBoardRecord(
    int SerialNo,
    string Title,
    string Content,
    bool IsEnabled,
    DateTime StartTime,
    DateTime EndTime,
    DateTime CreatedAt,
    DateTime UpdatedAt);
