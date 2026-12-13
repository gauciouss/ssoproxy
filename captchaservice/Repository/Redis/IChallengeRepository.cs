namespace captchaservice.Repository.Redis;

public interface IChallengeRepository
{
    /// <summary>
    /// 儲存圖形驗證碼答案雜湊並設定過期時間。
    /// </summary>
    Task StoreAnswerHashAsync(string key, string answerHashHex, TimeSpan expiry, CancellationToken ct = default);

    /// <summary>
    /// 原子讀取並立即刪除圖形驗證碼答案雜湊（Redis GETDEL）。
    /// </summary>
    Task<string?> GetAndDeleteAnswerHashAsync(string key, CancellationToken ct = default);
}
