import { SharedArray } from 'k6/data';

function parseBool(value, defaultValue = false) {
  if (value === undefined || value === null || value === '') {
    return defaultValue;
  }
  const normalized = String(value).trim().toLowerCase();
  return normalized === 'true' || normalized === '1' || normalized === 'yes';
}

function parsePositiveInt(value, defaultValue) {
  const parsed = Number.parseInt(String(value ?? ''), 10);
  return Number.isFinite(parsed) && parsed > 0 ? parsed : defaultValue;
}

function loadUsers() {
  const csvPath = __ENV.USERS_CSV;
  if (csvPath && csvPath.trim() !== '') {
    return new SharedArray('loadtest-users', () => {
      const raw = open(csvPath);
      const lines = raw
        .split(/\r?\n/)
        .map((line) => line.trim())
        .filter((line) => line.length > 0 && !line.startsWith('#'));

      if (lines.length === 0) {
        throw new Error(`USERS_CSV is empty: ${csvPath}`);
      }

      const startIndex = lines[0].toLowerCase().startsWith('username,') ? 1 : 0;
      const users = [];
      for (let i = startIndex; i < lines.length; i += 1) {
        const parts = lines[i].split(',');
        if (parts.length < 2) {
          continue;
        }
        const username = parts[0].trim();
        const password = parts.slice(1).join(',').trim();
        if (username && password) {
          users.push({ username, password });
        }
      }

      if (users.length === 0) {
        throw new Error(`No valid username,password rows found in USERS_CSV: ${csvPath}`);
      }
      return users;
    });
  }

  const defaultUsername = __ENV.SSO_USERNAME || 'Y789000130';
  const defaultPassword = __ENV.SSO_PASSWORD || '0000';
  return new SharedArray('default-loadtest-user', () => [
    { username: defaultUsername, password: defaultPassword },
  ]);
}

export const users = loadUsers();

export const config = {
  baseUrlWeb1: (__ENV.BASE_URL_WEB1 || 'http://test1.gd.com').replace(/\/+$/, ''),
  baseUrlWeb2: (__ENV.BASE_URL_WEB2 || 'http://test2.gd.com').replace(/\/+$/, ''),
  baseUrlWeb3: (__ENV.BASE_URL_WEB3 || 'http://test3.gd.com').replace(/\/+$/, ''),
  profile: (__ENV.PROFILE || 'load').trim().toLowerCase(),
  targetRps: parsePositiveInt(__ENV.TARGET_RPS, 200),
  durationOverride: (__ENV.DURATION || '').trim(),
  captchaCode: __ENV.CAPTCHA_CODE || '2468',
  captchaAppId: __ENV.CAPTCHA_APP_ID || 'ssoproxy',
  captchaScene: __ENV.CAPTCHA_SCENE || 'login',
  tokenPoolSize: parsePositiveInt(__ENV.TOKEN_POOL_SIZE, 20),
  enableBrowserLogin: parseBool(__ENV.ENABLE_BROWSER_LOGIN, false),
  insecureSkipTlsVerify: parseBool(__ENV.INSECURE_SKIP_TLS_VERIFY, false),
  reportDir: (__ENV.REPORT_DIR || 'reports').replace(/\/+$/, ''),
  reportPrefix: (__ENV.REPORT_PREFIX || new Date().toISOString().replace(/[:.]/g, '-')).trim(),
  preAllocatedVUs: parsePositiveInt(__ENV.PRE_ALLOCATED_VUS, 0),
  maxVUs: parsePositiveInt(__ENV.MAX_VUS, 0),
};

export function pickUser(index) {
  return users[Math.abs(index) % users.length];
}

export function buildScenarios(profile, targetRps, options = {}) {
  const execName = options.exec || 'default';
  const baseRps = Math.max(1, targetRps);
  const preAllocatedVUs = config.preAllocatedVUs || Math.max(10, Math.ceil(baseRps * 0.5));
  const maxVUs = config.maxVUs || Math.max(preAllocatedVUs * 4, baseRps * 3);
  const duration = config.durationOverride;

  switch (profile) {
    case 'smoke':
      return {
        smoke: {
          executor: 'constant-arrival-rate',
          exec: execName,
          rate: Math.max(1, Math.min(5, baseRps)),
          timeUnit: '1s',
          duration: duration || '30s',
          preAllocatedVUs: Math.min(10, preAllocatedVUs),
          maxVUs: Math.min(20, maxVUs),
        },
      };

    case 'stress':
      return {
        stress_breakpoint: {
          executor: 'ramping-arrival-rate',
          exec: execName,
          startRate: Math.max(1, Math.ceil(baseRps * 0.5)),
          timeUnit: '1s',
          preAllocatedVUs,
          maxVUs: Math.max(maxVUs, baseRps * 6),
          stages: [
            { target: Math.max(1, Math.ceil(baseRps * 0.5)), duration: duration || '2m' },
            { target: baseRps, duration: duration || '2m' },
            { target: baseRps * 2, duration: duration || '2m' },
            { target: baseRps * 3, duration: duration || '2m' },
            { target: baseRps * 4, duration: duration || '2m' },
            { target: baseRps * 5, duration: duration || '2m' },
            { target: 0, duration: duration ? '15s' : '1m' },
          ],
        },
      };

    case 'spike':
      return {
        spike_surge: {
          executor: 'ramping-arrival-rate',
          exec: execName,
          startRate: Math.max(1, Math.ceil(baseRps * 0.5)),
          timeUnit: '1s',
          preAllocatedVUs,
          maxVUs: Math.max(maxVUs, baseRps * 5),
          stages: [
            { target: Math.max(1, Math.ceil(baseRps * 0.5)), duration: duration || '1m' },
            { target: baseRps * 4, duration: '20s' },
            { target: baseRps * 4, duration: duration || '1m' },
            { target: Math.max(1, Math.ceil(baseRps * 0.5)), duration: '20s' },
            { target: Math.max(1, Math.ceil(baseRps * 0.5)), duration: duration || '2m' },
            { target: 0, duration: '15s' },
          ],
        },
      };

    case 'soak':
      return {
        soak_endurance: {
          executor: 'ramping-arrival-rate',
          exec: execName,
          startRate: Math.max(1, Math.ceil(baseRps * 0.1)),
          timeUnit: '1s',
          preAllocatedVUs,
          maxVUs,
          stages: [
            { target: Math.max(1, Math.ceil(baseRps * 0.6)), duration: duration ? '15s' : '2m' },
            { target: Math.max(1, Math.ceil(baseRps * 0.6)), duration: duration || '2h' },
            { target: 0, duration: duration ? '15s' : '2m' },
          ],
        },
      };

    case 'chaos':
      return {
        chaos_ha: {
          executor: 'ramping-arrival-rate',
          exec: execName,
          startRate: Math.max(1, Math.ceil(baseRps * 0.25)),
          timeUnit: '1s',
          preAllocatedVUs,
          maxVUs,
          stages: [
            { target: Math.max(1, Math.ceil(baseRps * 0.75)), duration: duration ? '10s' : '30s' },
            { target: Math.max(1, Math.ceil(baseRps * 0.75)), duration: duration || '5m' },
            { target: 0, duration: duration ? '10s' : '30s' },
          ],
        },
      };

    case 'load':
    default:
      return {
        steady_load: {
          executor: 'ramping-arrival-rate',
          exec: execName,
          startRate: Math.max(1, Math.ceil(baseRps * 0.1)),
          timeUnit: '1s',
          preAllocatedVUs,
          maxVUs,
          stages: [
            { target: baseRps, duration: duration ? '10s' : '1m' },
            { target: baseRps, duration: duration || '10m' },
            { target: 0, duration: duration ? '10s' : '1m' },
          ],
        },
      };
  }
}

export function buildThresholds(profile, activeGroups = ['proxy']) {
  const isStress = profile === 'stress';
  const isChaos = profile === 'chaos';
  const thresholds = {};

  const abortOnFail = false;

  if (activeGroups.includes('proxy')) {
    thresholds['http_req_duration{endpoint:proxy}'] = isStress
      ? [{ threshold: 'p(95)<100', abortOnFail }]
      : ['p(95)<100', 'p(99)<250'];
  }

  if (activeGroups.includes('auth')) {
    thresholds['http_req_duration{endpoint:auth}'] = [{ threshold: 'p(95)<200', abortOnFail }];
  }

  if (activeGroups.includes('refresh')) {
    thresholds['http_req_duration{endpoint:refresh}'] = [{ threshold: 'p(95)<200', abortOnFail }];
  }

  if (activeGroups.includes('captcha')) {
    thresholds['http_req_duration{endpoint:captcha}'] = [{ threshold: 'p(95)<300', abortOnFail }];
  }

  if (activeGroups.includes('etreasury')) {
    thresholds['http_req_duration{endpoint:etreasury}'] = [{ threshold: 'p(95)<500', abortOnFail }];
  }

  if (isChaos) {
    thresholds.http_req_failed = [{ threshold: 'rate<0.005', abortOnFail }];
  } else if (!isStress) {
    thresholds.http_req_failed = [{ threshold: 'rate<0.001', abortOnFail }];
  } else {
    // Stress/Breakpoint 探索模式：記錄錯誤率供定位極限，不中止整體曲線採樣
    thresholds.http_req_failed = [{ threshold: 'rate<0.05', abortOnFail }];
  }

  return thresholds;
}
