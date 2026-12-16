import { expect, type Locator, type Page } from '@playwright/test';
import { e2eConfig } from '../utils/env';

export class TargetWeb2Page {
  readonly page: Page;
  readonly statusBanner: Locator;
  readonly userInfoPre: Locator;

  constructor(page: Page) {
    this.page = page;
    this.statusBanner = page.locator('#status');
    this.userInfoPre = page.locator('#userInfo');
  }

  async goto(baseUrl = e2eConfig.target2Url): Promise<void> {
    await this.page.goto(`${baseUrl}/`);
  }

  async expectAuthenticatedUser(expectedId = e2eConfig.ssoUsername): Promise<void> {
    await expect(this.statusBanner).toContainText('Authenticated user:', { timeout: 10_000 });
    await expect(this.userInfoPre).toContainText(expectedId, { timeout: 10_000 });
  }
}
