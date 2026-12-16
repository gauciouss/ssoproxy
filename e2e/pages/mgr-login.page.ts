import { expect, type Locator, type Page } from '@playwright/test';
import { e2eConfig } from '../utils/env';

export class MgrLoginPage {
  readonly page: Page;
  readonly usernameInput: Locator;
  readonly passwordInput: Locator;
  readonly submitButton: Locator;
  readonly errorBox: Locator;

  constructor(page: Page) {
    this.page = page;
    this.usernameInput = page.locator('#username');
    this.passwordInput = page.locator('#password');
    this.submitButton = page.locator('button[type="submit"]');
    this.errorBox = page.locator('.error');
  }

  async goto(mgrUrl = e2eConfig.mgrUrl): Promise<void> {
    await this.page.goto(`${mgrUrl}/Account/Login`);
  }

  async login(username: string, password: string): Promise<void> {
    await this.usernameInput.fill(username);
    await this.passwordInput.fill(password);
    await this.submitButton.click();
  }

  async expectLoginSuccess(): Promise<void> {
    await expect(this.page).not.toHaveURL(/\/Account\/Login/i, { timeout: 10_000 });
  }
}
