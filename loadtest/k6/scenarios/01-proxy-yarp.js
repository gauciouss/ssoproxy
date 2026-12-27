import http from 'k6/http';
import { check, fail } from 'k6';
import { config, users, buildScenarios, buildThresholds } from '../lib/config.js';
import { getMe, preIssueTokenPool, revokeTokenPool } from '../lib/client.js';
import { createSummaryHandler } from '../lib/summary.js';

export const options = {
  insecureSkipTLSVerify: config.insecureSkipTlsVerify,
  scenarios: buildScenarios(config.profile, config.targetRps, { exec: 'proxyYarpFlow' }),
  thresholds: buildThresholds(config.profile, ['proxy']),
};

export const handleSummary = createSummaryHandler('01-proxy-yarp');

export function setup() {
  const pool = preIssueTokenPool(config.baseUrlWeb1, users, config.tokenPoolSize);
  if (pool.length === 0) {
    fail('Failed to pre-issue tokens for proxy YARP load test');
  }
  return { tokenPool: pool };
}

export function proxyYarpFlow(data) {
  const tokenItem = data.tokenPool[(__VU - 1 + __ITER) % data.tokenPool.length];
  const roll = Math.floor(Math.random() * 100);

  if (roll < 35) {
    // 35%: 已驗證轉發至 target-web1 (Cookie)
    const jar = new http.CookieJar();
    jar.set(config.baseUrlWeb1, 'sso_token', tokenItem.token);
    const res = http.get(`${config.baseUrlWeb1}/`, {
      jar,
      headers: { Accept: 'text/html,application/xhtml+xml' },
      tags: { endpoint: 'proxy', action: 'web1_forward' },
    });
    check(res, {
      'Proxy web1 HTTP 200': (r) => r.status === 200,
    });
    return;
  }

  if (roll < 65) {
    // 30%: 已驗證轉發至 target-web2 (Cookie)
    const jar = new http.CookieJar();
    jar.set(config.baseUrlWeb2, 'sso_token', tokenItem.token);
    const res = http.get(`${config.baseUrlWeb2}/`, {
      jar,
      headers: { Accept: 'text/html,application/xhtml+xml' },
      tags: { endpoint: 'proxy', action: 'web2_forward' },
    });
    check(res, {
      'Proxy web2 HTTP 200': (r) => r.status === 200,
    });
    return;
  }

  if (roll < 90) {
    // 25%: /api/auth/Me (Bearer JWE + Redis 驗證)
    const meResult = getMe(config.baseUrlWeb1, tokenItem.token, { action: 'auth_me' });
    check(meResult.res, {
      '/api/auth/Me HTTP 200': (r) => r.status === 200,
      '/api/auth/Me code 00-000': () => meResult.entity.code === '00-000',
    });
    return;
  }

  if (roll < 95) {
    // 5%: 白名單免驗證路徑（靜態檔與 /target-web/health）
    const healthRes = http.get(`${config.baseUrlWeb1}/target-web/health`, {
      redirects: 0,
      responseCallback: http.expectedStatuses(200, 404),
      tags: { endpoint: 'proxy', action: 'whitelist_health' },
    });
    const loc = healthRes.headers.Location || healthRes.headers.location || '';
    check(healthRes, {
      'Whitelist bypass not 401': (r) => r.status !== 401,
      'Whitelist bypass not redirected to SsoLogin': () => !loc.includes('/Home/SsoLogin'),
    });
    return;
  }

  // 5%: 未認證瀏覽器存取應回傳 302 導向 /Home/SsoLogin
  const unauthRes = http.get(`${config.baseUrlWeb1}/`, {
    redirects: 0,
    headers: { Accept: 'text/html,application/xhtml+xml' },
    responseCallback: http.expectedStatuses(302),
    tags: { endpoint: 'proxy', action: 'unauth_redirect' },
  });
  const redirectLoc = unauthRes.headers.Location || unauthRes.headers.location || '';
  check(unauthRes, {
    'Unauth redirect HTTP 302': (r) => r.status === 302,
    'Unauth redirect points to SsoLogin': () => redirectLoc.includes('/Home/SsoLogin'),
  });
}

export function teardown(data) {
  revokeTokenPool(config.baseUrlWeb1, data.tokenPool);
}
