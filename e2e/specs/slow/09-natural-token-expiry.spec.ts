import { test, expect } from '../../fixtures/test';
import { TargetWeb1Page } from '../../pages/target-web1.page';
import { getAuthCookies } from '../../utils/cookie';
import { e2eConfig } from '../../utils/env';

test.describe('Natural Token Expiry (@slow)', () => {
  test('E2E-TC-23: @slow access token natural Redis TTL expiry triggers 3B silent refresh', async ({
    authSession,
    authHelpers,
  }) => {
    test.skip(
      e2eConfig.tokenExpiryMinutes !== 1,
      'Requires E2E_TOKEN_EXPIRY_MINUTES=1 when starting docker-compose.e2e.yml',
    );
    test.setTimeout(120_000);

    const { context, page, tokens, targetUrl } = authSession;
    expect(tokens.expiresInMinutes).toBe(1);

    const web1 = new TargetWeb1Page(page);
    await web1.goto(targetUrl);
    await web1.expectAuthenticatedUser(e2eConfig.ssoUsername);

    // Wait past 1-minute Access Token TTL in Redis
    await page.waitForTimeout(65_000);

    await page.goto(`${targetUrl}/?_e2e_slow_refresh=${Date.now()}`);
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
});
