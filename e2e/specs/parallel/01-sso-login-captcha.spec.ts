import { test, expect } from '../../fixtures/test';
import { SsoLoginPage } from '../../pages/sso-login.page';
import { TargetWeb1Page } from '../../pages/target-web1.page';
import { logoutWithBearer } from '../../utils/api-client';
import { getAuthCookies } from '../../utils/cookie';
import { e2eConfig } from '../../utils/env';

test.describe('SSO Login & CAPTCHA Flow', () => {
  test('E2E-TC-01: unauthenticated visit redirects to SsoLogin and loads CAPTCHA', async ({ page }) => {
    await page.goto(`${e2eConfig.target1Url}/`);

    await expect(page).toHaveURL(/\/Home\/SsoLogin\?returnUrl=/i);
    const loginPage = new SsoLoginPage(page);
    const captchaId = await loginPage.waitForCaptchaLoaded();
    expect(captchaId.length).toBeGreaterThanOrEqual(16);
  });

  test('E2E-TC-02: clicking CAPTCHA image refreshes challenge and updates captchaId', async ({ page }) => {
    const loginPage = new SsoLoginPage(page);
    await loginPage.goto(e2eConfig.target1Url);

    const firstId = await loginPage.captchaIdInput.inputValue();
    const secondId = await loginPage.refreshCaptcha();

    expect(secondId).not.toBe(firstId);
    expect(secondId.length).toBeGreaterThanOrEqual(16);
  });

  test('E2E-TC-03: wrong CAPTCHA code is rejected and stays on SsoLogin', async ({ page }) => {
    const loginPage = new SsoLoginPage(page);
    await loginPage.goto(e2eConfig.target1Url, '/');

    await loginPage.submitCredentials(e2eConfig.ssoUsername, e2eConfig.ssoPassword, 'WRNG');

    await expect(page).toHaveURL(/\/Home\/SsoLogin/i);
    await expect(loginPage.errorAlert).toContainText('圖形驗證碼錯誤或已過期');

    const { accessCookie, refreshCookie } = await getAuthCookies(page.context(), e2eConfig.target1Url);
    expect(accessCookie).toBeUndefined();
    expect(refreshCookie).toBeUndefined();
  });

  test('E2E-TC-04: valid credentials and Testing CAPTCHA code sign in and redirect to returnUrl', async ({
    page,
    authHelpers,
  }) => {
    const loginPage = new SsoLoginPage(page);
    await loginPage.goto(e2eConfig.target1Url, '/');

    await loginPage.submitCredentials(
      e2eConfig.ssoUsername,
      e2eConfig.ssoPassword,
      e2eConfig.captchaCode,
    );

    await expect(page).toHaveURL(new RegExp(`^${e2eConfig.target1Url}/?$`));

    const { accessCookie, refreshCookie } = await getAuthCookies(page.context(), e2eConfig.target1Url);
    expect(accessCookie?.value).toBeTruthy();
    expect(accessCookie?.httpOnly).toBe(true);
    expect(refreshCookie?.value).toBeTruthy();
    expect(refreshCookie?.httpOnly).toBe(true);

    if (accessCookie?.value) {
      authHelpers.trackAccessToken(e2eConfig.target1Url, accessCookie.value);
    }

    const targetWeb1 = new TargetWeb1Page(page);
    await targetWeb1.expectAuthenticatedUser(e2eConfig.ssoUsername);
  });

  test('E2E-TC-05: replaying an already-consumed captchaId is rejected', async ({ page }) => {
    const loginPage = new SsoLoginPage(page);
    await loginPage.goto(e2eConfig.target1Url, '/');

    const captchaId = await loginPage.waitForCaptchaLoaded();
    const antiforgeryToken = await page
      .locator('#loginForm input[name="__RequestVerificationToken"]')
      .inputValue();

    // First consumption via form POST (wrong password so no session is created, but CAPTCHA is consumed)
    const firstSubmit = await page.request.post(`${e2eConfig.target1Url}/Login/SubmitSsoLogin`, {
      form: {
        __RequestVerificationToken: antiforgeryToken,
        username: e2eConfig.ssoUsername,
        password: 'wrong-password',
        captchaId,
        captchaInput: e2eConfig.captchaCode,
        returnUrl: '/',
      },
    });
    expect(firstSubmit.status()).toBeLessThan(500);

    // Replay the exact same consumed captchaId via the rendered form with valid credentials
    await loginPage.submitCredentials(
      e2eConfig.ssoUsername,
      e2eConfig.ssoPassword,
      e2eConfig.captchaCode,
    );

    await expect(page).toHaveURL(/\/Home\/SsoLogin/i);
    await expect(loginPage.errorAlert).toContainText('圖形驗證碼錯誤或已過期');

    const { accessCookie } = await getAuthCookies(page.context(), e2eConfig.target1Url);
    expect(accessCookie).toBeUndefined();
  });

  test('E2E-TC-06: valid CAPTCHA with invalid credentials fails without issuing cookies', async ({
    page,
  }) => {
    const loginPage = new SsoLoginPage(page);
    await loginPage.goto(e2eConfig.target1Url, '/');

    await loginPage.submitCredentials(e2eConfig.ssoUsername, 'invalid-pass-9999', e2eConfig.captchaCode);

    await expect(page).toHaveURL(/\/Home\/SsoLogin/i);
    await expect(loginPage.errorAlert).toBeVisible();

    const { accessCookie, refreshCookie } = await getAuthCookies(page.context(), e2eConfig.target1Url);
    expect(accessCookie).toBeUndefined();
    expect(refreshCookie).toBeUndefined();
  });

  test('E2E-TC-07: external returnUrl is normalized to prevent open redirect', async ({
    page,
    request,
  }) => {
    const loginPage = new SsoLoginPage(page);
    await loginPage.goto(e2eConfig.target1Url, 'https://evil.example/phish');

    const hiddenReturnUrl = await page
      .locator('#loginForm input[name="returnUrl"]')
      .inputValue();
    expect(hiddenReturnUrl).toBe('/');

    await loginPage.submitCredentials(
      e2eConfig.ssoUsername,
      e2eConfig.ssoPassword,
      e2eConfig.captchaCode,
    );

    await expect(page).toHaveURL(new RegExp(`^${e2eConfig.target1Url}/?$`));
    const { accessCookie } = await getAuthCookies(page.context(), e2eConfig.target1Url);
    if (accessCookie?.value) {
      await logoutWithBearer(request, e2eConfig.target1Url, accessCookie.value);
    }
  });
});
