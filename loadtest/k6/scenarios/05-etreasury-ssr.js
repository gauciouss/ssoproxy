import http from 'k6/http';
import { check, fail } from 'k6';
import { config, users, buildScenarios, buildThresholds } from '../lib/config.js';
import { preIssueTokenPool, revokeTokenPool } from '../lib/client.js';
import { createSummaryHandler } from '../lib/summary.js';

export const options = {
  insecureSkipTLSVerify: config.insecureSkipTlsVerify,
  scenarios: buildScenarios(config.profile, config.targetRps, { exec: 'etreasurySsrFlow' }),
  thresholds: buildThresholds(config.profile, ['etreasury']),
};

export const handleSummary = createSummaryHandler('05-etreasury-ssr');

export function setup() {
  const pool = preIssueTokenPool(config.baseUrlWeb1, users, config.tokenPoolSize);
  if (pool.length === 0) {
    fail('Failed to pre-issue tokens for eTreasury SSR load test');
  }
  return { tokenPool: pool };
}

export function etreasurySsrFlow(data) {
  const tokenItem = data.tokenPool[(__VU - 1 + __ITER) % data.tokenPool.length];
  const jar = new http.CookieJar();
  jar.set(config.baseUrlWeb3, 'sso_token', tokenItem.token);

  if (Math.random() < 0.7) {
    const pageRes = http.get(`${config.baseUrlWeb3}/etreasury/index`, {
      jar,
      headers: {
        Accept: 'text/html,application/xhtml+xml',
      },
      tags: { endpoint: 'etreasury', action: 'ssr_index' },
    });
    check(pageRes, {
      'eTreasury index HTTP 200': (r) => r.status === 200,
      'eTreasury SSR body present': (r) => typeof r.body === 'string' && (r.body.includes('已圈存金額') || r.body.includes('etreasury')),
    });
  } else {
    const checkRes = http.get(`${config.baseUrlWeb3}/etreasury/api/session/check`, {
      jar,
      headers: {
        Accept: 'application/json',
        'X-Requested-With': 'XMLHttpRequest',
      },
      tags: { endpoint: 'etreasury', action: 'session_check' },
    });
    check(checkRes, {
      'eTreasury session check HTTP 200': (r) => r.status === 200,
    });
  }
}

export function teardown(data) {
  revokeTokenPool(config.baseUrlWeb1, data.tokenPool);
}
