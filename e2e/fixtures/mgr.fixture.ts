import type { Browser, Page } from '@playwright/test';
import { MgrLoginPage } from '../pages/mgr-login.page';
import { e2eConfig } from '../utils/env';

export interface MgrFixtures {
  mgrPage: Page;
}

export async function createAuthenticatedMgrPage(browser: Browser): Promise<{
  context: import('@playwright/test').BrowserContext;
  page: Page;
}> {
  if (!e2eConfig.mgrPassword) {
    throw new Error(
      'E2E_MGR_PASSWORD (or MGR_PASSWORD in .env) must be set to run ssoproxymgr E2E tests.',
    );
  }

  const context = await browser.newContext();
  const page = await context.newPage();
  const loginPage = new MgrLoginPage(page);

  await loginPage.goto();
  await loginPage.login(e2eConfig.mgrUsername, e2eConfig.mgrPassword);
  await loginPage.expectLoginSuccess();

  return { context, page };
}
