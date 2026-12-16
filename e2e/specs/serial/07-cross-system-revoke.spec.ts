import { test, expect } from '../../fixtures/test';
import { MgrTokenPage } from '../../pages/mgr-token.page';
import { TargetWeb1Page } from '../../pages/target-web1.page';
import { e2eConfig } from '../../utils/env';

interface OnlineTokensResponse {
  items?: Array<{
    idno: string;
    tokens?: Array<{ tokenId: string }>;
  }>;
}

async function listTokenIdsForIdno(
  request: import('@playwright/test').APIRequestContext,
  idno: string,
): Promise<Set<string>> {
  const res = await request.get(`${e2eConfig.mgrUrl}/api/tokens?idno=${encodeURIComponent(idno)}`);
  expect(res.ok()).toBeTruthy();
  const data = (await res.json()) as OnlineTokensResponse;
  const matched = data.items?.find((item) => item.idno.toLowerCase() === idno.toLowerCase());
  return new Set((matched?.tokens ?? []).map((t) => t.tokenId));
}

test.describe('Cross-System Token Revocation', () => {
  test.describe.configure({ mode: 'serial' });

  test('E2E-TC-20: revoking a single token in ssoproxymgr invalidates that user session immediately', async ({
    authHelpers,
    mgrPage,
  }) => {
    const beforeTokenIds = await listTokenIdsForIdno(mgrPage.request, e2eConfig.ssoUsername);

    const session = await authHelpers.createAuthenticatedSession(e2eConfig.target1Url);
    const web1 = new TargetWeb1Page(session.page);
    await web1.goto(e2eConfig.target1Url);
    await web1.expectAuthenticatedUser(e2eConfig.ssoUsername);

    const afterTokenIds = await listTokenIdsForIdno(mgrPage.request, e2eConfig.ssoUsername);
    const targetTokenId = [...afterTokenIds].find((id) => !beforeTokenIds.has(id));
    expect(targetTokenId, 'Newly issued tokenId must appear in ssoproxymgr token list').toBeTruthy();

    const tokenPage = new MgrTokenPage(mgrPage);
    await tokenPage.goto(e2eConfig.mgrUrl);
    await tokenPage.searchIdno(e2eConfig.ssoUsername);
    await tokenPage.openDetailModalForIdno(e2eConfig.ssoUsername);

    const singleRevokeBtn = tokenPage.detailModalTableBody.locator(
      `.js-revoke-single-btn[data-token-id="${targetTokenId}"]`,
    );
    await expect(singleRevokeBtn).toBeVisible({ timeout: 10_000 });
    await singleRevokeBtn.click();
    await expect(tokenPage.detailModalStatus).toContainText('已強制過期', { timeout: 10_000 });

    // User's next navigation must be rejected and redirected to SsoLogin
    await session.page.goto(`${e2eConfig.target1Url}/?_e2e_revoke=${Date.now()}`);
    await expect(session.page).toHaveURL(/\/Home\/SsoLogin/i, { timeout: 10_000 });
  });

  test('E2E-TC-21: revoking all tokens by IDNO in ssoproxymgr terminates multiple active sessions', async ({
    authHelpers,
    mgrPage,
  }) => {
    const sessionA = await authHelpers.createAuthenticatedSession(e2eConfig.target1Url);
    const sessionB = await authHelpers.createAuthenticatedSession(e2eConfig.target2Url);

    const web1 = new TargetWeb1Page(sessionA.page);
    await web1.goto(e2eConfig.target1Url);
    await web1.expectAuthenticatedUser(e2eConfig.ssoUsername);

    await sessionB.page.goto(`${e2eConfig.target2Url}/`);
    await expect(sessionB.page.locator('#userInfo')).toContainText(e2eConfig.ssoUsername, {
      timeout: 10_000,
    });

    const tokenPage = new MgrTokenPage(mgrPage);
    await tokenPage.goto(e2eConfig.mgrUrl);
    await tokenPage.searchIdno(e2eConfig.ssoUsername);
    await tokenPage.revokeAllForIdno(e2eConfig.ssoUsername);

    await sessionA.page.goto(`${e2eConfig.target1Url}/?_e2e_revoke=${Date.now()}`);
    await expect(sessionA.page).toHaveURL(/\/Home\/SsoLogin/i, { timeout: 10_000 });

    await sessionB.page.goto(`${e2eConfig.target2Url}/?_e2e_revoke=${Date.now()}`);
    await expect(sessionB.page).toHaveURL(/\/Home\/SsoLogin/i, { timeout: 10_000 });
  });
});
