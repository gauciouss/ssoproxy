import { expect, type Locator, type Page } from '@playwright/test';
import { e2eConfig } from '../utils/env';

export interface BulletinFormInput {
  title: string;
  content: string;
  isEnabled?: boolean;
}

interface BulletinApiItem {
  serialNo: number;
  title: string;
}

export class MgrBulletinPage {
  readonly page: Page;
  readonly openCreateButton: Locator;
  readonly modal: Locator;
  readonly titleInput: Locator;
  readonly contentInput: Locator;
  readonly isEnabledCheckbox: Locator;
  readonly saveButton: Locator;
  readonly keywordInput: Locator;
  readonly tableBody: Locator;
  readonly statusToast: Locator;

  constructor(page: Page) {
    this.page = page;
    this.openCreateButton = page.locator('#openCreateBulletinBtn');
    this.modal = page.locator('#bulletinModal');
    this.titleInput = page.locator('#bulletinTitleInput');
    this.contentInput = page.locator('#bulletinContentInput');
    this.isEnabledCheckbox = page.locator('#bulletinIsEnabledInput');
    this.saveButton = page.locator('#saveBulletinBtn');
    this.keywordInput = page.locator('#bulletinKeyword');
    this.tableBody = page.locator('#bulletinTableBody');
    this.statusToast = page.locator('#bulletinStatus');
  }

  async goto(mgrUrl = e2eConfig.mgrUrl): Promise<void> {
    await this.page.goto(`${mgrUrl}/BulletinBoard`);
    await expect(this.statusToast).toContainText('公告資料已載入', { timeout: 10_000 });
  }

    async createBulletin(input: BulletinFormInput): Promise<void> {
        await this.openCreateButton.click();
        await expect(this.modal).toHaveClass(/show/, { timeout: 10_000 });
        await this.titleInput.fill(input.title);
        await this.contentInput.fill(input.content);
        if (input.isEnabled === false) {
            await this.isEnabledCheckbox.uncheck();
        } else {
            await this.isEnabledCheckbox.check();
        }
        const [createRes] = await Promise.all([
            this.page.waitForResponse(
                (res) => res.url().includes('/api/bulletin') && res.request().method() === 'POST',
            ),
            this.saveButton.click(),
        ]);
        expect(createRes.ok()).toBeTruthy();
        await expect(this.modal).not.toHaveClass(/show/, { timeout: 10_000 });
        await expect(this.tableBody).toContainText(input.title, { timeout: 10_000 });
    }

    async editBulletinByTitle(currentTitle: string, nextInput: BulletinFormInput): Promise<void> {
        const row = this.tableBody.locator('tr', { hasText: currentTitle }).first();
        await expect(row).toBeVisible({ timeout: 10_000 });
        await row.locator('.btn-edit').click();
        await expect(this.modal).toHaveClass(/show/, { timeout: 10_000 });
        await this.titleInput.fill(nextInput.title);
        await this.contentInput.fill(nextInput.content);
        const [updateRes] = await Promise.all([
            this.page.waitForResponse(
                (res) => res.url().includes('/api/bulletin/') && res.request().method() === 'PUT',
            ),
            this.saveButton.click(),
        ]);
        expect(updateRes.ok()).toBeTruthy();
        await expect(this.modal).not.toHaveClass(/show/, { timeout: 10_000 });
        await expect(this.tableBody).toContainText(nextInput.title, { timeout: 10_000 });
    }

    async deleteBulletinByTitle(title: string): Promise<void> {
        const row = this.tableBody.locator('tr', { hasText: title }).first();
        await expect(row).toBeVisible({ timeout: 10_000 });
        this.page.once('dialog', (dialog) => dialog.accept());
        const [deleteRes] = await Promise.all([
            this.page.waitForResponse(
                (res) => res.url().includes('/api/bulletin/') && res.request().method() === 'DELETE',
            ),
            row.locator('.btn-delete').click(),
        ]);
        expect(deleteRes.ok()).toBeTruthy();
        await expect(this.tableBody).not.toContainText(title, { timeout: 10_000 });
    }

  async deleteBulletinsByPrefix(prefix: string, mgrUrl = e2eConfig.mgrUrl): Promise<void> {
    const listRes = await this.page.request.get(`${mgrUrl}/api/bulletin`);
    if (!listRes.ok()) {
      return;
    }

    const items = (await listRes.json()) as BulletinApiItem[];
    for (const item of items) {
      if (typeof item.title === 'string' && item.title.startsWith(prefix)) {
        await this.page.request.delete(`${mgrUrl}/api/bulletin/${item.serialNo}`);
      }
    }
  }
}
