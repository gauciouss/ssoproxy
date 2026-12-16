import { test, expect } from '../../fixtures/test';
import { MgrLoginPage } from '../../pages/mgr-login.page';
import { e2eConfig } from '../../utils/env';

test.describe('ssoproxymgr Auth & Read-Only Navigation', () => {
  test('E2E-TC-19: unauthenticated mgr access redirects, invalid login fails, and admin opens all pages', async ({
    page,
    mgrPage,
  }) => {
    // 1. Unauthenticated access redirects to /Account/Login
    await page.goto(`${e2eConfig.mgrUrl}/Token`);
    await expect(page).toHaveURL(/\/Account\/Login/i);

    // 2. Invalid credentials rejected
    const mgrLogin = new MgrLoginPage(page);
    await mgrLogin.login('wrong-admin', 'wrong-password-123');
    await expect(page).toHaveURL(/\/Account\/Login/i);
    await expect(mgrLogin.errorBox).toBeVisible();

    // 3. Authenticated admin can navigate all core management pages
    const routes = ['/', '/Proxy', '/Token', '/StopIndustry', '/BulletinBoard'];
    for (const route of routes) {
      const response = await mgrPage.goto(`${e2eConfig.mgrUrl}${route}`);
      expect(response, `Expected non-null response for ${route}`).not.toBeNull();
      expect(response!.status(), `Unexpected status for ${route}`).toBeLessThan(400);
      await expect(mgrPage).not.toHaveURL(/\/Account\/Login/i);
    }
  });
});
