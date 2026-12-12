namespace ssoproxymgr.Models;

public sealed class IndustryOptionModel
{
    public string IndustryId { get; set; } = string.Empty;
    public string IndustryName { get; set; } = string.Empty;
    public int SortOrder { get; set; }
}

public sealed class StopIndustryModel
{
    public string IndustryId { get; set; } = string.Empty;
    public string IndustryName { get; set; } = string.Empty;
    public bool IsConfigured { get; set; }
    public bool IsEnabled { get; set; }
    public DateTime? StartTime { get; set; }
    public DateTime? EndTime { get; set; }
    public DateTime? CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

public sealed class StopIndustryUpsertRequest
{
    public string IndustryId { get; set; } = string.Empty;
    public string IndustryName { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;
    public DateTime StartTime { get; set; }
    public DateTime EndTime { get; set; }
}
