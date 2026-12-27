import http from 'k6/http';
import { check, fail } from 'k6';
import { config, users, buildScenarios, buildThresholds } from '../lib/config.js';
import {
  issueTokenPair,
  refreshWithBearer,
  getMe,
  logoutWithBearer,
  browserSsoLogin,
  preIssueTokenPool,
  revokeTokenPool,
  getField,
} from '../lib/client.js';
import { createSummaryHandler } from '../lib/summary.js';

const activeGroups = ['proxy', 'etreasury', 'refresh', 'auth'];
if (config.enableBrowserLogin) {
  activeGroups.push('captcha');
}

export const options = {
  insecureSkipTLSVerify: config.insecureSkipTlsVerify,
  scenarios: buildScenarios(config.profile, config.targetRps, { exec: 'mixedWorkload' }),
  thresholds: buildThresholds(config.profile, activeGroups),
};

export const handleSummary = createSummaryHandler('06-mixed-workload');

// Soak 長時間測試下，當共用 tokenPool 接近過期回傳 401 時，每個 VU 可自動切換至獨立快取 Token
let vuFallbackToken = null;

function getReadToken(data) {
  if (vuFallbackToken && Date.now() < vuFallbackToken.refreshAtMs) {
    return vuFallbackToken.token;
  }
  const poolItem = data.tokenPool[(__VU - 1 + __ITER) % data.tokenPool.length];
  return poolItem.token;
}

function ensureVuFallbackToken() {
  const user = users[(__VU - 1) % users.length];
  const pair = issueTokenPair(config.baseUrlWeb1, user.username, user.password, { action: 'soak_reissue' });
  if (pair) {
    const ttlMs = Math.max(60, (pair.expiresInMinutes - 2) * 60) * 1000;
    vuFallbackToken = {
      token: pair.token,
      refreshToken: pair.refreshToken,
      refreshAtMs: Date.now() + ttlMs,
    };
    return pair.token;
  }
  return null;
}

export function setup() {
  const pool = preIssueTokenPool(config.baseUrlWeb1, users, config.tokenPoolSize);
  if (pool.length === 0) {
    fail('Failed to pre-issue tokens for mixed workload test');
  }
  return { tokenPool: pool };
}

export function mixedWorkload(data) {
  const roll = Math.floor(Math.random() * 100);
  const user = users[(__VU - 1 + __ITER) % users.length];

  // 0–59 (60%): 核心 YARP 轉發 (target-web1/2) 與 /api/auth/Me
  if (roll < 60) {
    let token = getReadToken(data);
    const sub = roll % 3;

    if (sub === 0) {
      const jar = new http.CookieJar();
      jar.set(config.baseUrlWeb1, 'sso_token', token);
      let res = http.get(`${config.baseUrlWeb1}/`, {
        jar,
        redirects: 0,
        headers: { Accept: 'text/html,application/xhtml+xml' },
        responseCallback: http.expectedStatuses(200, 302),
        tags: { endpoint: 'proxy', action: 'mixed_web1' },
      });
      if (res.status === 302) {
        const refreshed = ensureVuFallbackToken();
        if (refreshed) {
          token = refreshed;
          jar.set(config.baseUrlWeb1, 'sso_token', token);
          res = http.get(`${config.baseUrlWeb1}/`, {
            jar,
            headers: { Accept: 'text/html,application/xhtml+xml' },
            tags: { endpoint: 'proxy', action: 'mixed_web1_retry' },
          });
        }
      }
      check(res, { 'Mixed proxy web1 HTTP 200': (r) => r.status === 200 });
      return;
    }

    if (sub === 1) {
      const jar = new http.CookieJar();
      jar.set(config.baseUrlWeb2, 'sso_token', token);
      let res = http.get(`${config.baseUrlWeb2}/`, {
        jar,
        redirects: 0,
        headers: { Accept: 'text/html,application/xhtml+xml' },
        responseCallback: http.expectedStatuses(200, 302),
        tags: { endpoint: 'proxy', action: 'mixed_web2' },
      });
      if (res.status === 302) {
        const refreshed = ensureVuFallbackToken();
        if (refreshed) {
          token = refreshed;
          jar.set(config.baseUrlWeb2, 'sso_token', token);
          res = http.get(`${config.baseUrlWeb2}/`, {
            jar,
            headers: { Accept: 'text/html,application/xhtml+xml' },
            tags: { endpoint: 'proxy', action: 'mixed_web2_retry' },
          });
        }
      }
      check(res, { 'Mixed proxy web2 HTTP 200': (r) => r.status === 200 });
      return;
    }

    let meResult = getMe(config.baseUrlWeb1, token, { action: 'mixed_me' }, [200, 401]);
    if (meResult.res.status === 401) {
      const refreshed = ensureVuFallbackToken();
      if (refreshed) {
        meResult = getMe(config.baseUrlWeb1, refreshed, { action: 'mixed_me_retry' }, [200]);
      }
    }
    check(meResult.res, {
      'Mixed /api/auth/Me HTTP 200': (r) => r.status === 200,
      'Mixed /api/auth/Me code 00-000': () => meResult.entity.code === '00-000',
    });
    return;
  }

  // 60–79 (20%): eTreasury Nuxt SSR 與 Session Check
  if (roll < 80) {
    let token = getReadToken(data);
    const jar = new http.CookieJar();
    jar.set(config.baseUrlWeb3, 'sso_token', token);

    if (roll % 2 === 0) {
      let pageRes = http.get(`${config.baseUrlWeb3}/etreasury/index`, {
        jar,
        redirects: 0,
        headers: { Accept: 'text/html,application/xhtml+xml' },
        responseCallback: http.expectedStatuses(200, 302),
        tags: { endpoint: 'etreasury', action: 'mixed_ssr_index' },
      });
      if (pageRes.status === 302) {
        const refreshed = ensureVuFallbackToken();
        if (refreshed) {
          token = refreshed;
          jar.set(config.baseUrlWeb3, 'sso_token', token);
          pageRes = http.get(`${config.baseUrlWeb3}/etreasury/index`, {
            jar,
            headers: { Accept: 'text/html,application/xhtml+xml' },
            tags: { endpoint: 'etreasury', action: 'mixed_ssr_index_retry' },
          });
        }
      }
      check(pageRes, { 'Mixed eTreasury index HTTP 200': (r) => r.status === 200 });
      return;
    }

    let checkRes = http.get(`${config.baseUrlWeb3}/etreasury/api/session/check`, {
      jar,
      headers: {
        Accept: 'application/json',
        'X-Requested-With': 'XMLHttpRequest',
      },
      responseCallback: http.expectedStatuses(200, 401),
      tags: { endpoint: 'etreasury', action: 'mixed_session_check' },
    });
    if (checkRes.status === 401) {
      const refreshed = ensureVuFallbackToken();
      if (refreshed) {
        jar.set(config.baseUrlWeb3, 'sso_token', refreshed);
        checkRes = http.get(`${config.baseUrlWeb3}/etreasury/api/session/check`, {
          jar,
          headers: {
            Accept: 'application/json',
            'X-Requested-With': 'XMLHttpRequest',
          },
          tags: { endpoint: 'etreasury', action: 'mixed_session_check_retry' },
        });
      }
    }
    check(checkRes, { 'Mixed eTreasury session check HTTP 200': (r) => r.status === 200 });
    return;
  }

  // 80–89 (10%): Refresh Token 輪換與 3B 瀏覽器無感續期（採獨立 Token 避免干擾共用 Pool）
  if (roll < 90) {
    const pair = issueTokenPair(config.baseUrlWeb1, user.username, user.password, { action: 'mixed_refresh_setup' });
    if (!pair) {
      return;
    }

    let activeAccess = pair.token;
    if (roll < 86) {
      const refreshed = refreshWithBearer(config.baseUrlWeb1, pair.refreshToken, { action: 'mixed_refresh_bearer' });
      const newAccess = refreshed.entity.body ? String(getField(refreshed.entity.body, 'token') || '') : '';
      check(refreshed.res, {
        'Mixed bearer refresh HTTP 200': (r) => r.status === 200,
        'Mixed bearer refresh code 00-000': () => refreshed.entity.code === '00-000',
      });
      if (newAccess) {
        activeAccess = newAccess;
      }
    } else {
      const jar = new http.CookieJar();
      jar.set(config.baseUrlWeb1, 'sso_refresh_token', pair.refreshToken);
      const inlineRes = http.get(`${config.baseUrlWeb1}/`, {
        jar,
        redirects: 0,
        headers: { Accept: 'text/html,application/xhtml+xml' },
        tags: { endpoint: 'refresh', action: 'mixed_3b_inline' },
      });
      const cookies = jar.cookiesForURL(config.baseUrlWeb1);
      const rotatedAccess = (cookies.sso_token || cookies['__Host-sso_token'] || [])[0] || '';
      check(inlineRes, {
        'Mixed 3B inline refresh HTTP 200': (r) => r.status === 200,
        'Mixed 3B rotated sso_token set': () => rotatedAccess.length > 0,
      });
      if (rotatedAccess) {
        activeAccess = rotatedAccess;
      }
    }

    logoutWithBearer(config.baseUrlWeb1, activeAccess, { action: 'mixed_refresh_cleanup' });
    return;
  }

  // 90–94 (5%): 完整登入 / Me / 登出週期（預設 API 登入；ENABLE_BROWSER_LOGIN=true 時改走 SsoLogin + CAPTCHA）
  if (roll < 95) {
    if (config.enableBrowserLogin) {
      const loginResult = browserSsoLogin(
        config.baseUrlWeb1,
        user.username,
        user.password,
        config.captchaCode,
        config.captchaAppId,
        config.captchaScene,
      );
      if (loginResult.ok && loginResult.accessToken) {
        getMe(config.baseUrlWeb1, loginResult.accessToken, { action: 'mixed_browser_login_me' });
        logoutWithBearer(config.baseUrlWeb1, loginResult.accessToken, { action: 'mixed_browser_logout' });
      }
      return;
    }

    const pair = issueTokenPair(config.baseUrlWeb1, user.username, user.password, { action: 'mixed_login' });
    if (pair) {
      const meResult = getMe(config.baseUrlWeb1, pair.token, { action: 'mixed_login_me' });
      check(meResult.res, { 'Mixed login->Me HTTP 200': (r) => r.status === 200 });
      const logoutRes = logoutWithBearer(config.baseUrlWeb1, pair.token, { action: 'mixed_logout' });
      check(logoutRes, { 'Mixed logout HTTP 200': (r) => r.status === 200 });
    }
    return;
  }

  // 95–99 (5%): 白名單免驗證路徑與未認證攔截 (302 / 401)
  if (roll < 98) {
    const healthRes = http.get(`${config.baseUrlWeb1}/target-web/health`, {
      redirects: 0,
      responseCallback: http.expectedStatuses(200, 404),
      tags: { endpoint: 'proxy', action: 'mixed_whitelist' },
    });
    const loc = healthRes.headers.Location || healthRes.headers.location || '';
    check(healthRes, {
      'Mixed whitelist bypass not 401': (r) => r.status !== 401,
      'Mixed whitelist bypass not redirected to SsoLogin': () => !loc.includes('/Home/SsoLogin'),
    });
    return;
  }

  if (roll === 98) {
    const unauthPageRes = http.get(`${config.baseUrlWeb1}/`, {
      redirects: 0,
      headers: { Accept: 'text/html,application/xhtml+xml' },
      responseCallback: http.expectedStatuses(302),
      tags: { endpoint: 'proxy', action: 'mixed_unauth_page' },
    });
    check(unauthPageRes, {
      'Mixed unauth page HTTP 302': (r) => r.status === 302,
    });
    return;
  }

  const unauthApiRes = http.get(`${config.baseUrlWeb1}/api/auth/Me`, {
    headers: {
      Accept: 'application/json',
      'X-Requested-With': 'XMLHttpRequest',
    },
    responseCallback: http.expectedStatuses(401),
    tags: { endpoint: 'proxy', action: 'mixed_unauth_api' },
  });
  check(unauthApiRes, {
    'Mixed unauth API HTTP 401': (r) => r.status === 401,
  });
}

export function teardown(data) {
  revokeTokenPool(config.baseUrlWeb1, data.tokenPool);
}
