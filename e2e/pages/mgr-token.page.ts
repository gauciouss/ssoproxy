import { expect, type Locator, type Page } from '@playwright/test';
import { e2eConfig } from '../utils/env';

export class MgrTokenPage {
  readonly page: Page;
  readonly searchInput: Locator;
  readonly searchButton: Locator;
  readonly clearButton: Locator;
  readonly reloadButton: Locator;
  readonly tableBody: Locator;
  readonly statusToast: Locator;
  readonly detailModal: Locator;
  readonly detailModalTableBody: Locator;
  readonly detailModalStatus: Locator;
  readonly confirmRevokeIdnoButton: Locator;

  constructor(page: Page) {
    this.page = page;
    this.searchInput = page.locator('#idnoSearchInput');
    this.searchButton = page.locator('#searchIdnoBtn');
    this.clearButton = page.locator('#clearSearchBtn');
    this.reloadButton = page.locator('#reloadTokensBtn');
    this.tableBody = page.locator('#tokenTableBody');
    this.statusToast = page.locator('#tokenStatus');
    this.detailModal = page.locator('#tokenDetailModal');
    this.detailModalTableBody = page.locator('#detailModalTableBody');
    this.detailModalStatus = page.locator('#detailModalStatus');
    this.confirmRevokeIdnoButton = page.locator('#confirmRevokeIdnoBtn');
  }

  async goto(mgrUrl = e2eConfig.mgrUrl): Promise<void> {
    await this.page.goto(`${mgrUrl}/Token`);
    await expect(this.tableBody).toBeVisible();
  }

  async searchIdno(idno: string): Promise<void> {
    await this.searchInput.fill(idno);
    await this.searchButton.click();
    await expect(this.tableBody).not.toContainText('載入中...');
  }

  async openDetailModalForIdno(idno: string): Promise<void> {
    const detailBtn = this.page.locator(`.js-detail-btn[data-idno="${idno}"]`);
    await expect(detailBtn).toBeVisible({ timeout: 10_000 });
    await detailBtn.click();
    await expect(this.detailModal).toHaveClass(/show/, { timeout: 10_000 });
  }

    async revokeAllForIdno(idno: string): Promise<void> {
        const revokeBtn = this.page.locator(`.js-revoke-idno-btn[data-idno="${idno}"]`);
        await expect(revokeBtn).toBeVisible({ timeout: 10_000 });
        await revokeBtn.click();
        await expect(this.confirmRevokeIdnoButton).toBeVisible({ timeout: 10_000 });
        const [revokeRes] = await Promise.all([
            this.page.waitForResponse(
                (res) => res.url().includes('/api/tokens/revoke-idno') && res.request().method() === 'POST',
            ),
            this.confirmRevokeIdnoButton.click(),
        ]);
        expect(revokeRes.ok()).toBeTruthy();
        await expect(revokeBtn).toHaveCount(0, { timeout: 10_000 });
    }
}
