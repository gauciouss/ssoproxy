import { test, expect } from '../../fixtures/test';
import { MgrBulletinPage } from '../../pages/mgr-bulletin.page';
import { e2eConfig } from '../../utils/env';

const E2E_PREFIX = '[E2E]';

test.describe('ssoproxymgr Stateful CRUD (Isolated & Auto-Cleaned)', () => {
  test.describe.configure({ mode: 'serial' });

  test.afterEach(async ({ mgrPage }) => {
    const bulletinPage = new MgrBulletinPage(mgrPage);
    await bulletinPage.deleteBulletinsByPrefix(E2E_PREFIX, e2eConfig.mgrUrl);
  });

  test('E2E-TC-22: create, search, edit, and delete an isolated [E2E] bulletin board item', async ({
    mgrPage,
  }) => {
    const uniqueSuffix = Date.now();
    const initialTitle = `${E2E_PREFIX} 自動化測試公告 ${uniqueSuffix}`;
    const updatedTitle = `${E2E_PREFIX} 自動化測試公告-已更新 ${uniqueSuffix}`;

    const bulletinPage = new MgrBulletinPage(mgrPage);
    await bulletinPage.goto(e2eConfig.mgrUrl);

    await bulletinPage.createBulletin({
      title: initialTitle,
      content: 'Playwright E2E 建立之測試公告內容',
      isEnabled: true,
    });

    await bulletinPage.keywordInput.fill(String(uniqueSuffix));
    await expect(bulletinPage.tableBody).toContainText(initialTitle);

    await bulletinPage.editBulletinByTitle(initialTitle, {
      title: updatedTitle,
      content: 'Playwright E2E 更新後之測試公告內容',
    });
    await expect(bulletinPage.tableBody).toContainText(updatedTitle);

    await bulletinPage.deleteBulletinByTitle(updatedTitle);
    await expect(bulletinPage.tableBody).not.toContainText(updatedTitle);
  });
});
