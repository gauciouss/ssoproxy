import { test, expect } from '../../fixtures/test';
import { TargetWeb1Page } from '../../pages/target-web1.page';
import {
  getMe,
  issueTokenPair,
  logoutWithBearer,
  parseResponseEntity,
  readBodyField,
  refreshWithBearer,
} from '../../utils/api-client';
import {
  getAuthCookies,
  injectAuthCookies,
  removeAccessCookieKeepRefresh,
  tamperAccessCookie,
} from '../../utils/cookie';
import { e2eConfig } from '../../utils/env';

test.describe('Refresh Token & Silent Renewal Flows', () => {
  test('E2E-TC-13: 3B browser inline silent refresh rotates cookies when access cookie is missing', async ({
    authSession,
    authHelpers,
  }) => {
    const { context, page, tokens, targetUrl } = authSession;
    const web1 = new TargetWeb1Page(page);

    await web1.goto(targetUrl);
    await web1.expectAuthenticatedUser(e2eConfig.ssoUsername);

    // Remove sso_token while keeping sso_refresh_token to trigger BR-03 3B inline refresh
    await removeAccessCookieKeepRefresh(context, targetUrl);

    await page.goto(`${targetUrl}/?_e2e_refresh=${Date.now()}`);
    await expect(page).not.toHaveURL(/\/Home\/SsoLogin/i);
    await web1.expectAuthenticatedUser(e2eConfig.ssoUsername);

    const { accessCookie, refreshCookie } = await getAuthCookies(context, targetUrl);
    expect(accessCookie?.value).toBeTruthy();
    expect(accessCookie?.value).not.toBe(tokens.token);
    expect(refreshCookie?.value).toBeTruthy();
    expect(refreshCookie?.value).not.toBe(tokens.refreshToken);

    if (accessCookie?.value) {
      authHelpers.trackAccessToken(targetUrl, accessCookie.value);
    }
  });

  test('E2E-TC-14: AJAX /api/auth/Me returns 401 SSO-003 when sso_token is missing and refresh cookie exists', async ({
    authSession,
  }) => {
    const { context, targetUrl } = authSession;

    await removeAccessCookieKeepRefresh(context, targetUrl);

    const { response, entity } = await getMe(context.request, targetUrl);
    expect(response.status()).toBe(401);
    expect(entity.code).toBe('SSO-003');
  });

  test('E2E-TC-15: tampered sso_token does not trigger 3B refresh and rejects with login redirect / SSO-001', async ({
    authSession,
  }) => {
    const { context, page, targetUrl } = authSession;

    await tamperAccessCookie(context, targetUrl);

    // AJAX request must receive 401 SSO-001
    const { response, entity } = await getMe(context.request, targetUrl);
    expect(response.status()).toBe(401);
    expect(entity.code).toBe('SSO-001');

    // Full browser navigation must redirect to SsoLogin instead of silently refreshing
    await page.goto(`${targetUrl}/`);
    await expect(page).toHaveURL(/\/Home\/SsoLogin/i);
  });

  test('E2E-TC-16: explicit /api/auth/refresh supports Bearer, Cookie CSRF protection, and replay revocation', async ({
    browser,
    request,
    authHelpers,
  }) => {
    test.setTimeout(35_000);

    const targetUrl = e2eConfig.target1Url;

    // 1. Bearer rotation mode
    const initial = await issueTokenPair(
      request,
      targetUrl,
      e2eConfig.ssoUsername,
      e2eConfig.ssoPassword,
    );
    authHelpers.trackAccessToken(targetUrl, initial.token);

    const rotated1 = await refreshWithBearer(request, targetUrl, initial.refreshToken);
    expect(rotated1.response.status()).toBe(200);
    expect(rotated1.entity.code).toBe('00-000');
    const secondAccessToken = String(readBodyField(rotated1.entity.body, 'token') ?? '');
    const secondRefreshToken = String(readBodyField(rotated1.entity.body, 'refreshToken') ?? '');
    expect(secondAccessToken).toBeTruthy();
    expect(secondAccessToken).not.toBe(initial.token);
    expect(secondRefreshToken).toBeTruthy();
    expect(secondRefreshToken).not.toBe(initial.refreshToken);
    authHelpers.trackAccessToken(targetUrl, secondAccessToken);

    // 2. Cookie mode + CSRF check
    const cookieCtx = await browser.newContext();
    try {
      await injectAuthCookies(cookieCtx, targetUrl, secondAccessToken, secondRefreshToken);

      // Cross-origin request must be blocked with 403 and must NOT consume secondRefreshToken
      const csrfRes = await cookieCtx.request.post(`${targetUrl}/api/auth/refresh`, {
        headers: { Origin: 'https://evil.example' },
      });
      expect(csrfRes.status()).toBe(403);

      // Same-origin request succeeds and omits plaintext refreshToken in response body (BR-10)
      const sameOriginRes = await cookieCtx.request.post(`${targetUrl}/api/auth/refresh`, {
        headers: { Origin: targetUrl },
      });
      expect(sameOriginRes.status()).toBe(200);
      const sameOriginEntity = await parseResponseEntity(sameOriginRes);
      expect(sameOriginEntity.code).toBe('00-000');
      expect(readBodyField(sameOriginEntity.body, 'refreshToken')).toBeUndefined();

      const { accessCookie: thirdAccessCookie } = await getAuthCookies(cookieCtx, targetUrl);
      expect(thirdAccessCookie?.value).toBeTruthy();
      if (thirdAccessCookie?.value) {
        authHelpers.trackAccessToken(targetUrl, thirdAccessCookie.value);
      }

      // 3. Wait past RefreshGraceWindowSeconds (10s) and replay consumed initial.refreshToken -> revokes entire family
      await new Promise((resolve) => setTimeout(resolve, 11_000));

      const replayRes = await refreshWithBearer(request, targetUrl, initial.refreshToken);
      expect(replayRes.response.status()).toBe(401);

      // Family revocation must invalidate the latest access token as well
      const meAfterReplay = await getMe(request, targetUrl, {
        accessToken: thirdAccessCookie?.value,
      });
      expect(meAfterReplay.response.status()).toBe(401);
    } finally {
      await cookieCtx.close().catch(() => undefined);
      await logoutWithBearer(request, targetUrl, secondAccessToken).catch(() => undefined);
    }
  });
});
