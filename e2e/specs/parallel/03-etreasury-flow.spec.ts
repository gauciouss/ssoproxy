import { test, expect } from '../../fixtures/test';
import { EtreasuryPage } from '../../pages/etreasury.page';
import { e2eConfig } from '../../utils/env';

test.describe('eTreasury (target-web3) Integration', () => {
  test('E2E-TC-11: unauthenticated visit redirects to SsoLogin; authenticated session loads etreasury home', async ({
    page,
    authHelpers,
  }) => {
    await page.goto(`${e2eConfig.target3Url}/`);
    await expect(page).toHaveURL(/\/Home\/SsoLogin/i);

    const session = await authHelpers.createAuthenticatedSession(e2eConfig.target3Url);
    const etreasury = new EtreasuryPage(session.page);
    await etreasury.gotoHome(e2eConfig.target3Url);
    await etreasury.expectHomeLoaded();

    const sessionCheckRes = await session.page.request.get(
      `${e2eConfig.target3Url}/etreasury/api/session/check`,
    );
    expect(sessionCheckRes.status()).toBe(200);
  });

  test('E2E-TC-12: navigate etreasury sub-pages and prepayment modal while keeping SSO session', async ({
    authHelpers,
  }) => {
    const session = await authHelpers.createAuthenticatedSession(e2eConfig.target3Url);
    const etreasury = new EtreasuryPage(session.page);

    await etreasury.gotoHome(e2eConfig.target3Url);
    await etreasury.expectHomeLoaded();

    await etreasury.openPrepaymentModalAndSubmit();

    await session.page.getByRole('link', { name: /出金申請/ }).click();
    await expect(session.page).toHaveURL(/\/etreasury\/transfer\/withdraw/);
    await expect(session.page.getByRole('heading', { name: '出金申請' })).toBeVisible();

    await session.page.goto(`${e2eConfig.target3Url}/etreasury/inquiry/details`);
    await expect(session.page.getByRole('heading', { name: '帳務明細' })).toBeVisible();

    await session.page.goto(`${e2eConfig.target3Url}/etreasury/accounts`);
    await expect(session.page).toHaveURL(/\/etreasury\/accounts/);
    await expect(session.page).not.toHaveURL(/\/Home\/SsoLogin/i);
  });
});
