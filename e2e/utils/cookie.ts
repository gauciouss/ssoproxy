import type { BrowserContext, Cookie } from '@playwright/test';

export const SSO_TOKEN_COOKIE = 'sso_token';
export const SSO_REFRESH_COOKIE = 'sso_refresh_token';

export async function injectAuthCookies(
  context: BrowserContext,
  url: string,
  token: string,
  refreshToken?: string,
): Promise<void> {
  const cookies: Array<{
    name: string;
    value: string;
    url: string;
    httpOnly: boolean;
    sameSite: 'Lax';
  }> = [
    {
      name: SSO_TOKEN_COOKIE,
      value: token,
      url,
      httpOnly: true,
      sameSite: 'Lax',
    },
  ];

  if (refreshToken) {
    cookies.push({
      name: SSO_REFRESH_COOKIE,
      value: refreshToken,
      url,
      httpOnly: true,
      sameSite: 'Lax',
    });
  }

  await context.addCookies(cookies);
}

export async function getAuthCookies(
  context: BrowserContext,
  url: string,
): Promise<{ accessCookie?: Cookie; refreshCookie?: Cookie }> {
  const cookies = await context.cookies(url);
  return {
    accessCookie: cookies.find((c) => c.name === SSO_TOKEN_COOKIE || c.name === `__Host-${SSO_TOKEN_COOKIE}`),
    refreshCookie: cookies.find((c) => c.name === SSO_REFRESH_COOKIE || c.name === `__Host-${SSO_REFRESH_COOKIE}`),
  };
}

export async function removeAccessCookieKeepRefresh(
  context: BrowserContext,
  url: string,
): Promise<void> {
  const allCookies = await context.cookies();
  const keptCookies = allCookies.filter(
    (c) => c.name !== SSO_TOKEN_COOKIE && c.name !== `__Host-${SSO_TOKEN_COOKIE}`,
  );
  await context.clearCookies();
  if (keptCookies.length > 0) {
    await context.addCookies(keptCookies);
  }
}

export async function tamperAccessCookie(
  context: BrowserContext,
  url: string,
  invalidValue = 'invalid.jwe.token.value.tampered',
): Promise<void> {
  await context.addCookies([
    {
      name: SSO_TOKEN_COOKIE,
      value: invalidValue,
      url,
      httpOnly: true,
      sameSite: 'Lax',
    },
  ]);
}
