using gd.Core;

namespace ssoproxy.Core
{
    public class SsoProxyCode : gd.Core.GDExCode
    {
        public static readonly GDExCode InvalidToken = new("SSO-001", "無效的Token");
        public static readonly GDExCode UnauthorizedPath = new("SSO-002", "未註冊的路徑，請求被拒絕");

        public static readonly GDExCode TokenExpired = new("SSO-003", "Token已過期");

        public static readonly GDExCode CaptchaMismatch = new("SSO-004", "圖形驗證碼比對錯誤，請重新輸入");

        public static readonly GDExCode InvalidCredentials = new("SSO-005", "帳號或密碼錯誤");

        public static readonly GDExCode RedisConnectionError = new("SSO-006", "Redis 連線異常，請稍後再試");

        public static readonly GDExCode MissingCredentials = new("SSO-007", "帳號或密碼為空，請輸入有效的帳號與密碼");

        public static readonly GDExCode AccountLocked = new("SSO-008", "登入失敗次數過多，帳號已暫時鎖定，請稍後再試");

        public static readonly GDExCode TooManyRequests = new("SSO-009", "請求過於頻繁，請稍後再試");

        public static readonly GDExCode InvalidIdno = new("SSO-010", "找不到對應的使用者帳號資料");
    }
}
