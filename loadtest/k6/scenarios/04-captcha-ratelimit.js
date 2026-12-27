import http from 'k6/http';
import { check, fail } from 'k6';
import { Counter, Rate } from 'k6/metrics';
import { config, users } from '../lib/config.js';
import {
  generateCaptcha,
  getMe,
  preIssueTokenPool,
  revokeTokenPool,
} from '../lib/client.js';
import { createSummaryHandler } from '../lib/summary.js';

const captcha429Count = new Counter('captcha_429_count');
const internalBlock403Rate = new Rate('internal_block_403_rate');

// 此腳本須搭配「預設正式限流」之 docker-compose.yml（勿掛載 docker-compose.loadtest.yml）執行
export const options = {
  insecureSkipTLSVerify: config.insecureSkipTlsVerify,
  scenarios: {
    captcha_burst: {
      executor: 'constant-arrival-rate',
      exec: 'captchaBurstAndBoundary',
      rate: 2,
      timeUnit: '1s',
      duration: config.durationOverride || '45s',
      preAllocatedVUs: 5,
      maxVUs: 15,
    },
    proxy_isolation: {
      executor: 'constant-arrival-rate',
      exec: 'proxyIsolationTraffic',
      rate: Math.max(10, Math.min(config.targetRps, 50)),
      timeUnit: '1s',
      duration: config.durationOverride || '45s',
      preAllocatedVUs: 15,
      maxVUs: 50,
    },
  },
  thresholds: {
    captcha_429_count: ['count>0'],
    internal_block_403_rate: ['rate==1'],
    'http_req_duration{endpoint:proxy}': ['p(95)<100'],
    'http_req_failed{endpoint:proxy}': ['rate<0.001'],
  },
};

export const handleSummary = createSummaryHandler('04-captcha-ratelimit');

export function setup() {
  const pool = preIssueTokenPool(config.baseUrlWeb1, users, Math.min(config.tokenPoolSize, 5));
  if (pool.length === 0) {
    fail('Failed to pre-issue tokens for proxy isolation scenario');
  }
  return { tokenPool: pool };
}

export function captchaBurstAndBoundary() {
  const result = generateCaptcha(
    config.baseUrlWeb1,
    config.captchaAppId,
    config.captchaScene,
    [200, 429],
  );

  if (result.res.status === 429) {
    captcha429Count.add(1);
  }

  check(result.res, {
    'Captcha status is 200 or 429': (r) => r.status === 200 || r.status === 429,
  });

  // 定期檢核外部對內部驗證與健康檢查端點必須維持 403 阻斷
  if (__ITER % 5 === 0) {
    const verifyRes = http.post(
      `${config.baseUrlWeb1}/captcha/internal/v1/challenges/verify`,
      JSON.stringify({ header: {}, body: { appId: 'ssoproxy', scene: 'login', captchaId: 'probe', userInput: '0000' } }),
      {
        headers: { 'Content-Type': 'application/json' },
        responseCallback: http.expectedStatuses(403),
        tags: { endpoint: 'security_block', action: 'captcha_internal_verify' },
      },
    );
    const healthRes = http.get(`${config.baseUrlWeb1}/captcha/health`, {
      responseCallback: http.expectedStatuses(403),
      tags: { endpoint: 'security_block', action: 'captcha_health' },
    });

    internalBlock403Rate.add(verifyRes.status === 403);
    internalBlock403Rate.add(healthRes.status === 403);

    check(verifyRes, {
      'Internal verify blocked with 403': (r) => r.status === 403,
    });
    check(healthRes, {
      'Internal health blocked with 403': (r) => r.status === 403,
    });
  }
}

export function proxyIsolationTraffic(data) {
  const tokenItem = data.tokenPool[(__VU - 1 + __ITER) % data.tokenPool.length];
  if (__ITER % 2 === 0) {
    const jar = new http.CookieJar();
    jar.set(config.baseUrlWeb1, 'sso_token', tokenItem.token);
    const res = http.get(`${config.baseUrlWeb1}/`, {
      jar,
      headers: { Accept: 'text/html,application/xhtml+xml' },
      tags: { endpoint: 'proxy', action: 'isolation_web1' },
    });
    check(res, {
      'Isolation proxy web1 HTTP 200': (r) => r.status === 200,
    });
  } else {
    const meResult = getMe(config.baseUrlWeb1, tokenItem.token, { action: 'isolation_me' });
    check(meResult.res, {
      'Isolation /api/auth/Me HTTP 200': (r) => r.status === 200,
      'Isolation /api/auth/Me code 00-000': () => meResult.entity.code === '00-000',
    });
  }
}

export function teardown(data) {
  revokeTokenPool(config.baseUrlWeb1, data.tokenPool);
}
