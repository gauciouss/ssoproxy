import { test, expect } from '../../fixtures/test';
import { TargetWeb1Page } from '../../pages/target-web1.page';
import { TargetWeb2Page } from '../../pages/target-web2.page';
import { getMe } from '../../utils/api-client';
import { getAuthCookies } from '../../utils/cookie';
import { e2eConfig } from '../../utils/env';

test.describe('Proxy Forwarding, Whitelist & Logout', () => {
  test('E2E-TC-08: authenticated requests forward through proxy to target-web1 and target-web2', async ({
    authHelpers,
  }) => {
    const session1 = await authHelpers.createAuthenticatedSession(e2eConfig.target1Url);
    const web1 = new TargetWeb1Page(session1.page);
    await web1.goto(e2eConfig.target1Url);
    await web1.expectAuthenticatedUser(e2eConfig.ssoUsername);

    const session2 = await authHelpers.createAuthenticatedSession(e2eConfig.target2Url);
    const web2 = new TargetWeb2Page(session2.page);
    await web2.goto(e2eConfig.target2Url);
    await web2.expectAuthenticatedUser(e2eConfig.ssoUsername);
  });

  test('E2E-TC-09: whitelisted static and health paths bypass SSO redirect', async ({ request }) => {
    const staticAssetRes = await request.get(`${e2eConfig.target1Url}/js/sso-login.js`, {
      maxRedirects: 0,
    });
    expect(staticAssetRes.status()).toBe(200);

    const healthBypassRes = await request.get(`${e2eConfig.target1Url}/target-web/health`, {
      maxRedirects: 0,
    });
    const location = healthBypassRes.headers()['location'] ?? '';
    expect(healthBypassRes.status()).not.toBe(401);
    expect(location).not.toContain('/Home/SsoLogin');
  });

  test('E2E-TC-10: logout from target-web1 revokes session and clears cookies', async ({
    authSession,
    request,
  }) => {
    const { page, tokens, targetUrl } = authSession;
    const web1 = new TargetWeb1Page(page);

    await web1.goto(targetUrl);
    await web1.expectAuthenticatedUser(e2eConfig.ssoUsername);

    await web1.logout();
    await expect(page).toHaveURL(/\/Home\/SsoLogin/i, { timeout: 10_000 });

    const { accessCookie, refreshCookie } = await getAuthCookies(page.context(), targetUrl);
    expect(accessCookie).toBeUndefined();
    expect(refreshCookie).toBeUndefined();

    const { response } = await getMe(request, targetUrl, { accessToken: tokens.token });
    expect(response.status()).toBe(401);
  });
});
