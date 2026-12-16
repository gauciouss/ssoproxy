import { expect, type Locator, type Page } from '@playwright/test';
import { e2eConfig } from '../utils/env';

export class SsoLoginPage {
  readonly page: Page;
  readonly usernameInput: Locator;
  readonly passwordInput: Locator;
  readonly captchaInput: Locator;
  readonly captchaImage: Locator;
  readonly captchaIdInput: Locator;
  readonly captchaError: Locator;
  readonly errorAlert: Locator;
  readonly submitButton: Locator;

  constructor(page: Page) {
    this.page = page;
    this.usernameInput = page.locator('#username');
    this.passwordInput = page.locator('#password');
    this.captchaInput = page.locator('#captchaInput');
    this.captchaImage = page.locator('#captchaImage');
    this.captchaIdInput = page.locator('#captchaId');
    this.captchaError = page.locator('#captchaError');
    this.errorAlert = page.locator('.alert-danger');
    this.submitButton = page.locator('#loginForm button[type="submit"]');
  }

  async goto(baseUrl = e2eConfig.target1Url, returnUrl?: string): Promise<void> {
    const url = returnUrl
      ? `${baseUrl}/Home/SsoLogin?returnUrl=${encodeURIComponent(returnUrl)}`
      : `${baseUrl}/Home/SsoLogin`;
    await this.page.goto(url);
    await this.waitForCaptchaLoaded();
  }

  async waitForCaptchaLoaded(): Promise<string> {
    await expect(this.captchaIdInput).toHaveValue(/^[a-f0-9]{16,}$/i, { timeout: 10_000 });
    await expect(this.captchaImage).toHaveAttribute('src', /^data:image\/png;base64,.+/);
    return this.captchaIdInput.inputValue();
  }

  async refreshCaptcha(): Promise<string> {
    const previousId = await this.captchaIdInput.inputValue();
    await this.captchaImage.click();
    await expect(this.captchaIdInput).not.toHaveValue(previousId, { timeout: 10_000 });
    await expect(this.captchaImage).toHaveAttribute('src', /^data:image\/png;base64,.+/);
    return this.captchaIdInput.inputValue();
  }

  async submitCredentials(username: string, password: string, captchaCode: string): Promise<void> {
    await this.usernameInput.fill(username);
    await this.passwordInput.fill(password);
    await this.captchaInput.fill(captchaCode);
    await this.submitButton.click();
  }
}
