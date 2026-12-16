import { expect, type Locator, type Page } from '@playwright/test';
import { e2eConfig } from '../utils/env';

export class TargetWeb1Page {
  readonly page: Page;
  readonly statusBanner: Locator;
  readonly userInfoPre: Locator;
  readonly logoutButton: Locator;

  constructor(page: Page) {
    this.page = page;
    this.statusBanner = page.locator('#status');
    this.userInfoPre = page.locator('#userInfo');
    this.logoutButton = page.locator('#logoutBtn');
  }

  async goto(baseUrl = e2eConfig.target1Url): Promise<void> {
    await this.page.goto(`${baseUrl}/`);
  }

  async expectAuthenticatedUser(expectedId = e2eConfig.ssoUsername): Promise<void> {
    await expect(this.statusBanner).toHaveAttribute('data-state', 'success', { timeout: 10_000 });
    await expect(this.userInfoPre).toContainText(expectedId, { timeout: 10_000 });
  }

  async logout(): Promise<void> {
    await this.logoutButton.click();
  }
}
