namespace ssoproxy.Models;

// 最底層的單筆帳號資訊
public class AccountDetail
{
    public string Acno { get; set; } = string.Empty;
    public string Bhno { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
}

// 單一使用者的 STK 與 OSB 帳號集合
public class UserAccountSet
{
    public List<AccountDetail> STK { get; set; } = new();
    public List<AccountDetail> OSB { get; set; } = new();
}
