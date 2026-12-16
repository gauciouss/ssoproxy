import { test as base, expect, type BrowserContext } from '@playwright/test';
import {
  buildAuthenticatedSession,
  revokeTrackedTokens,
  type AuthFixtures,
  type AuthHelpers,
  type AuthenticatedSession,
  type TrackedToken,
} from './auth.fixture';
import { createAuthenticatedMgrPage, type MgrFixtures } from './mgr.fixture';
import { e2eConfig } from '../utils/env';

type E2EFixtures = AuthFixtures & MgrFixtures;

export const test = base.extend<E2EFixtures>({
  authHelpers: async ({ browser, request }, use) => {
    const createdContexts: BrowserContext[] = [];
    const trackedTokens: TrackedToken[] = [];

    const helpers: AuthHelpers = {
      createAuthenticatedSession: async (targetUrl = e2eConfig.target1Url) => {
        const session = await buildAuthenticatedSession(browser, request, targetUrl, trackedTokens);
        createdContexts.push(session.context);
        return session;
      },
      trackAccessToken: (baseUrl: string, accessToken: string) => {
        if (accessToken) {
          trackedTokens.push({ baseUrl, accessToken });
        }
      },
    };

    await use(helpers);

    for (const ctx of createdContexts) {
      await ctx.close().catch(() => undefined);
    }
    await revokeTrackedTokens(trackedTokens, request);
  },

  authSession: async ({ authHelpers }, use) => {
    const session: AuthenticatedSession = await authHelpers.createAuthenticatedSession(
      e2eConfig.target1Url,
    );
    await use(session);
  },

  authPage: async ({ authSession }, use) => {
    await use(authSession.page);
  },

  mgrPage: async ({ browser }, use) => {
    const { context, page } = await createAuthenticatedMgrPage(browser);
    await use(page);
    await context.close().catch(() => undefined);
  },
});

export { expect };
