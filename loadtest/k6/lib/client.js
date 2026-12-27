import http from 'k6/http';
import { check } from 'k6';

function getCaseInsensitive(obj, key) {
  if (!obj || typeof obj !== 'object') {
    return undefined;
  }
  if (Object.prototype.hasOwnProperty.call(obj, key)) {
    return obj[key];
  }
  const lower = key.toLowerCase();
  const keys = Object.keys(obj);
  for (let i = 0; i < keys.length; i += 1) {
    if (keys[i].toLowerCase() === lower) {
      return obj[keys[i]];
    }
  }
  return undefined;
}

export function getField(obj, key) {
  return getCaseInsensitive(obj, key);
}

export function parseResponseEntity(res) {
  let raw = null;
  try {
    raw = res.json();
  } catch {
    return { code: '', message: 'invalid-json', body: null, raw: null };
  }

  const header = getCaseInsensitive(raw, 'header') || {};
  const code = String(getCaseInsensitive(header, 'code') ?? '');
  const message = String(getCaseInsensitive(header, 'message') ?? '');
  const body = getCaseInsensitive(raw, 'body') ?? null;
  return { code, message, body, raw };
}

export function issueTokenPair(baseUrl, username, password, tags = {}) {
  const res = http.post(
    `${baseUrl}/api/auth/token`,
    JSON.stringify({ username, password }),
    {
      headers: {
        'Content-Type': 'application/json',
        Accept: 'application/json',
      },
      tags: { endpoint: 'auth', action: 'issue_token', ...tags },
    },
  );

  const entity = parseResponseEntity(res);
  const ok = check(res, {
    'issueToken HTTP 200': (r) => r.status === 200,
    'issueToken code 00-000': () => entity.code === '00-000',
  });

  if (!ok || !entity.body) {
    return null;
  }

  const token = String(getField(entity.body, 'token') || '');
  const refreshToken = String(getField(entity.body, 'refreshToken') || '');
  if (!token || !refreshToken) {
    return null;
  }

  return {
    token,
    refreshToken,
    expiresInMinutes: Number(getField(entity.body, 'expiresInMinutes') ?? 30),
    refreshExpiresInMinutes: Number(getField(entity.body, 'refreshExpiresInMinutes') ?? 480),
    refreshExpiresAtUtc: String(getField(entity.body, 'refreshExpiresAtUtc') || ''),
  };
}

export function refreshWithBearer(baseUrl, refreshToken, tags = {}) {
  const res = http.post(
    `${baseUrl}/api/auth/refresh`,
    JSON.stringify({ refreshToken }),
    {
      headers: {
        'Content-Type': 'application/json',
        Accept: 'application/json',
      },
      tags: { endpoint: 'refresh', action: 'refresh_bearer', ...tags },
    },
  );

  const entity = parseResponseEntity(res);
  return { res, entity };
}

export function refreshWithCookie(baseUrl, refreshToken, tags = {}) {
  const jar = new http.CookieJar();
  jar.set(baseUrl, 'sso_refresh_token', refreshToken);

  const res = http.post(`${baseUrl}/api/auth/refresh`, '{}', {
    headers: {
      'Content-Type': 'application/json',
      Accept: 'application/json',
      Origin: baseUrl,
      Referer: `${baseUrl}/`,
    },
    jar,
    tags: { endpoint: 'refresh', action: 'refresh_cookie', ...tags },
  });

  const entity = parseResponseEntity(res);
  return { res, entity, jar };
}

export function getMe(baseUrl, accessToken, tags = {}, expectedStatuses = [200]) {
  const headers = {
    Accept: 'application/json',
    'X-Requested-With': 'XMLHttpRequest',
  };
  if (accessToken) {
    headers.Authorization = `Bearer ${accessToken}`;
  }

  const res = http.get(`${baseUrl}/api/auth/Me`, {
    headers,
    responseCallback: http.expectedStatuses(...expectedStatuses),
    tags: { endpoint: 'proxy', action: 'auth_me', ...tags },
  });

  const entity = parseResponseEntity(res);
  return { res, entity };
}

export function logoutWithBearer(baseUrl, accessToken, tags = {}) {
  return http.post(`${baseUrl}/api/auth/logout`, null, {
    headers: {
      Authorization: `Bearer ${accessToken}`,
      Accept: 'application/json',
    },
    responseCallback: http.expectedStatuses(200, 401),
    tags: { endpoint: 'auth', action: 'logout', ...tags },
  });
}

export function generateCaptcha(baseUrl, appId, scene, expectedStatuses = [200], tags = {}) {
  const payload = JSON.stringify({
    header: {},
    body: {
      appId,
      scene,
    },
  });

  const res = http.post(`${baseUrl}/captcha/api/v1/challenges`, payload, {
    headers: {
      'Content-Type': 'application/json',
      Accept: 'application/json',
      Origin: baseUrl,
      Referer: `${baseUrl}/Home/SsoLogin`,
    },
    responseCallback: http.expectedStatuses(...expectedStatuses),
    tags: { endpoint: 'captcha', action: 'generate_challenge', ...tags },
  });

  const entity = res.status === 200 ? parseResponseEntity(res) : { code: '', message: '', body: null, raw: null };
  return { res, entity };
}

function extractAntiforgeryToken(html) {
  if (!html) {
    return '';
  }
  const patterns = [
    /name=["']__RequestVerificationToken["'][^>]*value=["']([^"']+)["']/i,
    /value=["']([^"']+)["'][^>]*name=["']__RequestVerificationToken["']/i,
  ];
  for (let i = 0; i < patterns.length; i += 1) {
    const match = html.match(patterns[i]);
    if (match && match[1]) {
      return match[1];
    }
  }
  return '';
}

export function browserSsoLogin(baseUrl, username, password, captchaCode, captchaAppId, captchaScene) {
  const jar = new http.CookieJar();

  const loginPageRes = http.get(`${baseUrl}/Home/SsoLogin?returnUrl=%2F`, {
    jar,
    headers: {
      Accept: 'text/html,application/xhtml+xml',
    },
    tags: { endpoint: 'auth', action: 'login_page' },
  });

  const csrfToken = extractAntiforgeryToken(loginPageRes.body);
  const captchaResult = generateCaptcha(baseUrl, captchaAppId, captchaScene, [200], {
    action: 'login_captcha',
  });
  const captchaId = captchaResult.entity.body ? String(getField(captchaResult.entity.body, 'captchaId') || '') : '';

  const pageOk = check(loginPageRes, {
    'SsoLogin HTTP 200': (r) => r.status === 200,
    'SsoLogin has CSRF token': () => csrfToken.length > 0,
    'SsoLogin captchaId issued': () => captchaId.length > 0,
  });

  if (!pageOk) {
    return { ok: false, accessToken: '', refreshToken: '', jar, submitRes: null };
  }

  const submitRes = http.post(
    `${baseUrl}/Login/SubmitSsoLogin`,
    {
      __RequestVerificationToken: csrfToken,
      username,
      password,
      captchaId,
      captchaInput: captchaCode,
      returnUrl: '/',
    },
    {
      jar,
      redirects: 0,
      headers: {
        Origin: baseUrl,
        Referer: `${baseUrl}/Home/SsoLogin?returnUrl=%2F`,
      },
      responseCallback: http.expectedStatuses(302),
      tags: { endpoint: 'auth', action: 'submit_sso_login' },
    },
  );

  const cookies = jar.cookiesForURL(baseUrl);
  const accessCookies = cookies.sso_token || cookies['__Host-sso_token'] || [];
  const refreshCookies = cookies.sso_refresh_token || cookies['__Host-sso_refresh_token'] || [];
  const accessToken = accessCookies.length > 0 ? accessCookies[0] : '';
  const refreshToken = refreshCookies.length > 0 ? refreshCookies[0] : '';

  const location = submitRes.headers.Location || submitRes.headers.location || '';
  const submitOk = check(submitRes, {
    'SubmitSsoLogin HTTP 302': (r) => r.status === 302,
    'SubmitSsoLogin redirects to /': () => location === '/',
    'SubmitSsoLogin sets sso_token': () => accessToken.length > 0,
    'SubmitSsoLogin sets sso_refresh_token': () => refreshToken.length > 0,
  });

  return { ok: submitOk, accessToken, refreshToken, jar, submitRes };
}

export function preIssueTokenPool(baseUrl, users, poolSize) {
  const pool = [];
  for (let i = 0; i < poolSize; i += 1) {
    const user = users[i % users.length];
    const pair = issueTokenPair(baseUrl, user.username, user.password, { action: 'setup_issue_token' });
    if (pair) {
      pool.push({
        username: user.username,
        password: user.password,
        token: pair.token,
        refreshToken: pair.refreshToken,
      });
    }
  }
  return pool;
}

export function revokeTokenPool(baseUrl, pool) {
  if (!Array.isArray(pool) || pool.length === 0) {
    return;
  }

  const batchSize = 10;
  for (let i = 0; i < pool.length; i += batchSize) {
    const slice = pool.slice(i, i + batchSize);
    const reqs = slice.map((item) => [
      'POST',
      `${baseUrl}/api/auth/logout`,
      null,
      {
        headers: {
          Authorization: `Bearer ${item.token}`,
          Accept: 'application/json',
        },
        responseCallback: http.expectedStatuses(200, 401),
        tags: { endpoint: 'auth', action: 'teardown_logout' },
      },
    ]);
    http.batch(reqs);
  }
}
