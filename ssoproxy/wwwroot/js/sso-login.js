(function () {
    "use strict";

    async function refreshCaptcha() {
        const captchaImage = document.getElementById("captchaImage");
        const captchaIdInput = document.getElementById("captchaId");
        const captchaInput = document.getElementById("captchaInput");
        const captchaError = document.getElementById("captchaError");

        try {
            const response = await fetch("/Home/Captcha", { method: "GET", cache: "no-store" });
            if (!response.ok) {
                throw new Error("Failed to refresh CAPTCHA");
            }

            const data = await response.json();
            if (!data || !data.captchaId || !data.imageDataUrl) {
                throw new Error("Invalid CAPTCHA response");
            }

            captchaIdInput.value = data.captchaId;
            captchaImage.src = data.imageDataUrl;
            captchaInput.value = "";
            captchaInput.focus();
            captchaError.textContent = "";
            captchaError.classList.add("d-none");
        } catch (_err) {
            captchaError.textContent = "驗證碼重新載入失敗，請稍後再試。";
            captchaError.classList.remove("d-none");
        }
    }

    document.addEventListener("DOMContentLoaded", function () {
        const captchaImage = document.getElementById("captchaImage");
        if (captchaImage) {
            captchaImage.addEventListener("click", refreshCaptcha);
        }
    });
})();
