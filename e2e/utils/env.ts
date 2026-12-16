import fs from 'node:fs';
import path from 'node:path';

function parseEnvFile(filePath: string): Record<string, string> {
  if (!fs.existsSync(filePath)) {
    return {};
  }

  const content = fs.readFileSync(filePath, 'utf8');
  const parsed: Record<string, string> = {};

  for (const rawLine of content.split(/\r?\n/)) {
    const line = rawLine.trim();
    if (!line || line.startsWith('#')) {
      continue;
    }

    const eqIndex = line.indexOf('=');
    if (eqIndex <= 0) {
      continue;
    }

    const key = line.slice(0, eqIndex).trim();
    let value = line.slice(eqIndex + 1).trim();
    if (
      (value.startsWith('"') && value.endsWith('"')) ||
      (value.startsWith("'") && value.endsWith("'"))
    ) {
      value = value.slice(1, -1);
    }

    if (key) {
      parsed[key] = value;
    }
  }

  return parsed;
}

const repoRoot = path.resolve(__dirname, '../..');
const e2eEnv = parseEnvFile(path.join(repoRoot, '.env.e2e'));
const rootEnv = parseEnvFile(path.join(repoRoot, '.env'));

function readSetting(key: string, fallback = '', fallbackKeys: string[] = []): string {
  const fromProcess = process.env[key]?.trim();
  if (fromProcess) {
    return fromProcess;
  }

  const fromE2eFile = e2eEnv[key]?.trim();
  if (fromE2eFile) {
    return fromE2eFile;
  }

  for (const altKey of fallbackKeys) {
    const altFromProcess = process.env[altKey]?.trim();
    if (altFromProcess) {
      return altFromProcess;
    }
    const altFromE2e = e2eEnv[altKey]?.trim();
    if (altFromE2e) {
      return altFromE2e;
    }
    const altFromRoot = rootEnv[altKey]?.trim();
    if (altFromRoot) {
      return altFromRoot;
    }
  }

  return fallback;
}

export interface E2EConfig {
  target1Url: string;
  target2Url: string;
  target3Url: string;
  mgrUrl: string;
  ssoUsername: string;
  ssoPassword: string;
  mgrUsername: string;
  mgrPassword: string;
  captchaCode: string;
  tokenExpiryMinutes: number;
}

const parsedExpiry = Number.parseInt(readSetting('E2E_TOKEN_EXPIRY_MINUTES', '30'), 10);

export const e2eConfig: E2EConfig = {
  target1Url: readSetting('E2E_TARGET1_URL', 'http://test1.gd.com').replace(/\/+$/, ''),
  target2Url: readSetting('E2E_TARGET2_URL', 'http://test2.gd.com').replace(/\/+$/, ''),
  target3Url: readSetting('E2E_TARGET3_URL', 'http://test3.gd.com').replace(/\/+$/, ''),
  mgrUrl: readSetting('E2E_MGR_URL', 'http://localhost:5001').replace(/\/+$/, ''),
  ssoUsername: readSetting('E2E_SSO_USERNAME', 'Y789000130'),
  ssoPassword: readSetting('E2E_SSO_PASSWORD', '0000'),
  mgrUsername: readSetting('E2E_MGR_USERNAME', 'admin', ['MGR_USERNAME']),
  mgrPassword: readSetting('E2E_MGR_PASSWORD', '', ['MGR_PASSWORD']),
  captchaCode: readSetting('E2E_CAPTCHA_CODE', '2468'),
  tokenExpiryMinutes: Number.isFinite(parsedExpiry) && parsedExpiry > 0 ? parsedExpiry : 30,
};
