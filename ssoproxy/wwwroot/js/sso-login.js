(function () {
    "use strict";

    async function refreshCaptcha(shouldFocusInput) {
        const captchaImage = document.getElementById("captchaImage");
        const captchaIdInput = document.getElementById("captchaId");
        const captchaInput = document.getElementById("captchaInput");
        const captchaError = document.getElementById("captchaError");

        if (!captchaImage || !captchaIdInput || !captchaInput || !captchaError) {
            return;
        }

        const endpoint = captchaImage.dataset.captchaEndpoint || "/captcha/api/v1/challenges";
        const appId = captchaImage.dataset.captchaAppId || "ssoproxy";
        const scene = captchaImage.dataset.captchaScene || "login";

        try {
            const response = await fetch(endpoint, {
                method: "POST",
                cache: "no-store",
                headers: {
                    "Content-Type": "application/json"
                },
                body: JSON.stringify({
                    header: {},
                    body: {
                        appId: appId,
                        scene: scene
                    }
                })
            });

            if (response.status === 429) {
                captchaIdInput.value = "";
                captchaError.textContent = "驗證碼請求過於頻繁，請稍後再點擊圖片重試。";
                captchaError.classList.remove("d-none");
                return;
            }

            if (!response.ok) {
                throw new Error("Failed to refresh CAPTCHA");
            }

            const payload = await response.json();
            const header = payload && payload.header;
            const body = payload && payload.body;
            if (!header || header.code !== "00-000" || !body || !body.captchaId || !body.imageDataUrl) {
                throw new Error("Invalid CAPTCHA response");
            }

            captchaIdInput.value = body.captchaId;
            captchaImage.src = body.imageDataUrl;
            captchaInput.value = "";
            if (shouldFocusInput) {
                captchaInput.focus();
            }
            captchaError.textContent = "";
            captchaError.classList.add("d-none");
        } catch (_err) {
            captchaIdInput.value = "";
            captchaError.textContent = "驗證碼載入失敗，請點擊圖片重試或稍後再試。";
            captchaError.classList.remove("d-none");
        }
    }

    document.addEventListener("DOMContentLoaded", function () {
        const captchaImage = document.getElementById("captchaImage");
        if (captchaImage) {
            captchaImage.addEventListener("click", function () {
                refreshCaptcha(true);
            });
            refreshCaptcha(false);
        }
    });
})();
