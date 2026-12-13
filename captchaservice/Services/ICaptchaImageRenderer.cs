namespace captchaservice.Services;

public interface ICaptchaImageRenderer
{
    /// <summary>
    /// 將驗證碼顯示文字繪製為防 OCR 干擾之 PNG 位元組陣列。
    /// </summary>
    byte[] Render(string displayText);
}
