namespace ssoproxymgr.Models;

public sealed class BulletinBoardModel
{
    public int SerialNo { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;
    public DateTime StartTime { get; set; }
    public DateTime EndTime { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class BulletinBoardUpsertRequest
{
    public string Title { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;
    public DateTime StartTime { get; set; }
    public DateTime EndTime { get; set; }
}
