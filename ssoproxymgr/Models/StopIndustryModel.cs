namespace ssoproxymgr.Models;

public sealed class StopIndustryModel
{
    public string IndustryId { get; set; } = string.Empty;
    public string IndustryName { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;
    public DateTime StartTime { get; set; }
    public DateTime EndTime { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class StopIndustryUpsertRequest
{
    public string IndustryId { get; set; } = string.Empty;
    public string IndustryName { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;
    public DateTime StartTime { get; set; }
    public DateTime EndTime { get; set; }
}
