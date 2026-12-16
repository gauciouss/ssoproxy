import { e2eConfig } from './utils/env';

async function checkReachable(url: string, label: string): Promise<void> {
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), 5_000);

  try {
    const response = await fetch(url, {
      method: 'GET',
      redirect: 'manual',
      signal: controller.signal,
    });
    if (response.status >= 500) {
      throw new Error(`${label} returned HTTP ${response.status} at ${url}`);
    }
  } catch (error) {
    const message = error instanceof Error ? error.message : String(error);
    throw new Error(
      `[E2E Global Setup] ${label} is unreachable at ${url} (${message}).\n` +
        `Please ensure:\n` +
        `1. E2E Docker stack is running: npm run e2e:up\n` +
        `2. /etc/hosts maps test1.gd.com, test2.gd.com, test3.gd.com -> 127.0.0.1\n` +
        `3. .env.e2e is configured (copy from .env.e2e.example)`,
    );
  } finally {
    clearTimeout(timer);
  }
}

export default async function globalSetup(): Promise<void> {
  if (process.env.E2E_SKIP_PREFLIGHT === 'true') {
    return;
  }

  await checkReachable(`${e2eConfig.target1Url}/Home/SsoLogin`, 'SSO Proxy (target-web1)');
  await checkReachable(`${e2eConfig.mgrUrl}/Account/Login`, 'SSO Proxy Manager (ssoproxymgr)');
}
