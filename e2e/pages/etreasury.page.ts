import { expect, type Page } from '@playwright/test';
import { e2eConfig } from '../utils/env';

export class EtreasuryPage {
  readonly page: Page;

  constructor(page: Page) {
    this.page = page;
  }

  async gotoHome(baseUrl = e2eConfig.target3Url): Promise<void> {
    await this.page.goto(`${baseUrl}/etreasury/index`);
  }

    async expectHomeLoaded(): Promise<void> {
        await expect(this.page.getByText('已圈存金額', { exact: true })).toBeVisible({ timeout: 10_000 });
        await expect(this.page.getByText(/交割專戶\(e財庫帳號\)/)).toBeVisible();
        await expect(this.page.getByText('9228-7000307')).toBeVisible();
    }

  async openPrepaymentModalAndSubmit(): Promise<void> {
    await this.page.getByRole('button', { name: /證券預收款申請/ }).click();
    await expect(this.page.getByRole('heading', { name: '證券預收款申請' })).toBeVisible();
    await this.page.getByRole('button', { name: '確認申請' }).click();
    await expect(this.page.getByText('已送出證券預收款查詢申請')).toBeVisible();
  }
}
