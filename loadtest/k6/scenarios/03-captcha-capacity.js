import { check } from 'k6';
import { config, users, buildScenarios, buildThresholds } from '../lib/config.js';
import {
  generateCaptcha,
  browserSsoLogin,
  logoutWithBearer,
  getField,
} from '../lib/client.js';
import { createSummaryHandler } from '../lib/summary.js';

// 此腳本須搭配 docker-compose.loadtest.yml（放寬雙層限流與 Testing 固定驗證碼）執行
export const options = {
  insecureSkipTLSVerify: config.insecureSkipTlsVerify,
  scenarios: buildScenarios(config.profile, config.targetRps, { exec: 'captchaCapacityFlow' }),
  thresholds: buildThresholds(config.profile, ['captcha', 'auth']),
};

export const handleSummary = createSummaryHandler('03-captcha-capacity');

export function captchaCapacityFlow() {
  const user = users[(__VU - 1 + __ITER) % users.length];

  // 80% 純驗證碼 PNG 產生；20% 完整瀏覽器 SsoLogin（含核銷與登出清理）
  if (Math.random() < 0.8) {
    const result = generateCaptcha(
      config.baseUrlWeb1,
      config.captchaAppId,
      config.captchaScene,
      [200],
    );
    const captchaId = result.entity.body ? String(getField(result.entity.body, 'captchaId') || '') : '';
    const imageDataUrl = result.entity.body ? String(getField(result.entity.body, 'imageDataUrl') || '') : '';

    check(result.res, {
      'Captcha generate HTTP 200': (r) => r.status === 200,
      'Captcha code 00-000': () => result.entity.code === '00-000',
      'Captcha ID returned': () => captchaId.length >= 16,
      'Captcha PNG data URL returned': () => imageDataUrl.startsWith('data:image/png;base64,'),
    });
    return;
  }

  const loginResult = browserSsoLogin(
    config.baseUrlWeb1,
    user.username,
    user.password,
    config.captchaCode,
    config.captchaAppId,
    config.captchaScene,
  );

  if (loginResult.ok && loginResult.accessToken) {
    const logoutRes = logoutWithBearer(config.baseUrlWeb1, loginResult.accessToken);
    check(logoutRes, {
      'Captcha login cleanup logout HTTP 200': (r) => r.status === 200,
    });
  }
}
