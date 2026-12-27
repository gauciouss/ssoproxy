import http from 'k6/http';
import { check, fail } from 'k6';
import { config, users, buildScenarios, buildThresholds } from '../lib/config.js';
import {
  issueTokenPair,
  refreshWithBearer,
  getMe,
  logoutWithBearer,
  getField,
  parseResponseEntity,
} from '../lib/client.js';
import { createSummaryHandler } from '../lib/summary.js';

export const options = {
  insecureSkipTLSVerify: config.insecureSkipTlsVerify,
  scenarios: buildScenarios(config.profile, config.targetRps, { exec: 'authRefreshFlow' }),
  thresholds: buildThresholds(config.profile, ['auth', 'refresh', 'proxy']),
};

export const handleSummary = createSummaryHandler('02-auth-refresh');

export function authRefreshFlow() {
  const user = users[(__VU - 1 + __ITER) % users.length];
  const roll = Math.floor(Math.random() * 100);

  // 1. 登入簽發雙憑證
  const pair = issueTokenPair(config.baseUrlWeb1, user.username, user.password);
  if (!pair) {
    fail('Failed to issue initial token pair');
  }

  // 2. 驗證 Access Token 可讀取 /api/auth/Me
  const meResult = getMe(config.baseUrlWeb1, pair.token, { endpoint: 'auth', action: 'auth_me_after_login' });
  check(meResult.res, {
    'Me after login HTTP 200': (r) => r.status === 200,
    'Me after login code 00-000': () => meResult.entity.code === '00-000',
  });

  let activeAccessToken = pair.token;

  if (roll < 50) {
    // 3A. 單筆 Bearer Refresh 輪換
    const refreshed = refreshWithBearer(config.baseUrlWeb1, pair.refreshToken);
    const newAccess = refreshed.entity.body ? String(getField(refreshed.entity.body, 'token') || '') : '';
    const newRefresh = refreshed.entity.body ? String(getField(refreshed.entity.body, 'refreshToken') || '') : '';

    check(refreshed.res, {
      'Bearer refresh HTTP 200': (r) => r.status === 200,
      'Bearer refresh code 00-000': () => refreshed.entity.code === '00-000',
      'Bearer refresh rotates access token': () => newAccess.length > 0 && newAccess !== pair.token,
      'Bearer refresh rotates refresh token': () => newRefresh.length > 0 && newRefresh !== pair.refreshToken,
    });

    if (newAccess) {
      activeAccessToken = newAccess;
    }
  } else if (roll < 80) {
    // 3B. 瀏覽器整頁導覽現場無感續期（僅帶 sso_refresh_token Cookie）
    const jar = new http.CookieJar();
    jar.set(config.baseUrlWeb1, 'sso_refresh_token', pair.refreshToken);

    const inlineRes = http.get(`${config.baseUrlWeb1}/`, {
      jar,
      redirects: 0,
      headers: {
        Accept: 'text/html,application/xhtml+xml',
      },
      tags: { endpoint: 'refresh', action: 'inline_3b_refresh' },
    });

    const cookies = jar.cookiesForURL(config.baseUrlWeb1);
    const rotatedAccess = (cookies.sso_token || cookies['__Host-sso_token'] || [])[0] || '';
    const rotatedRefresh = (cookies.sso_refresh_token || cookies['__Host-sso_refresh_token'] || [])[0] || '';

    check(inlineRes, {
      '3B inline refresh HTTP 200': (r) => r.status === 200,
      '3B inline refresh sets new sso_token': () => rotatedAccess.length > 0 && rotatedAccess !== pair.token,
      '3B inline refresh rotates sso_refresh_token': () => rotatedRefresh.length > 0 && rotatedRefresh !== pair.refreshToken,
    });

    if (rotatedAccess) {
      activeAccessToken = rotatedAccess;
    }
  } else {
    // 3C. 併發 10s 寬限期刷新（同一 Refresh Token 同時送出兩筆請求）
    const payload = JSON.stringify({ refreshToken: pair.refreshToken });
    const reqParams = {
      headers: {
        'Content-Type': 'application/json',
        Accept: 'application/json',
      },
      tags: { endpoint: 'refresh', action: 'grace_concurrent_refresh' },
    };

    const [res1, res2] = http.batch([
      ['POST', `${config.baseUrlWeb1}/api/auth/refresh`, payload, reqParams],
      ['POST', `${config.baseUrlWeb1}/api/auth/refresh`, payload, reqParams],
    ]);

    const entity1 = parseResponseEntity(res1);
    const entity2 = parseResponseEntity(res2);
    const token1 = entity1.body ? String(getField(entity1.body, 'token') || '') : '';
    const token2 = entity2.body ? String(getField(entity2.body, 'token') || '') : '';
    const refresh1 = entity1.body ? String(getField(entity1.body, 'refreshToken') || '') : '';
    const refresh2 = entity2.body ? String(getField(entity2.body, 'refreshToken') || '') : '';

    check(res1, {
      'Grace batch[0] HTTP 200': (r) => r.status === 200,
      'Grace batch[0] code 00-000': () => entity1.code === '00-000',
    });
    check(res2, {
      'Grace batch[1] HTTP 200': (r) => r.status === 200,
      'Grace batch[1] code 00-000': () => entity2.code === '00-000',
      'Grace returns identical access token': () => token1.length > 0 && token1 === token2,
      'Grace returns identical refresh token': () => refresh1.length > 0 && refresh1 === refresh2,
    });

    if (token1) {
      activeAccessToken = token1;
    }
  }

  // 4. 登出並清理 Redis Session Chain
  const logoutRes = logoutWithBearer(config.baseUrlWeb1, activeAccessToken);
  check(logoutRes, {
    'Logout HTTP 200': (r) => r.status === 200,
  });
}
