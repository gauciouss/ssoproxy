import type { BrowserContext, Page } from '@playwright/test';
import { issueTokenPair, logoutWithBearer, type TokenPairResult } from '../utils/api-client';
import { injectAuthCookies } from '../utils/cookie';
import { e2eConfig } from '../utils/env';

export interface AuthenticatedSession {
  context: BrowserContext;
  page: Page;
  tokens: TokenPairResult;
  targetUrl: string;
}

export interface AuthHelpers {
  createAuthenticatedSession: (targetUrl?: string) => Promise<AuthenticatedSession>;
  trackAccessToken: (baseUrl: string, accessToken: string) => void;
}

export interface AuthFixtures {
  authPage: Page;
  authSession: AuthenticatedSession;
  authHelpers: AuthHelpers;
}

export interface TrackedToken {
  baseUrl: string;
  accessToken: string;
}

export async function revokeTrackedTokens(
  tokens: TrackedToken[],
  request: Page['request'],
): Promise<void> {
  for (const entry of tokens) {
    try {
      await logoutWithBearer(request, entry.baseUrl, entry.accessToken);
    } catch {
      // Ignore cleanup errors when token was already revoked or expired during test
    }
  }
}

export async function buildAuthenticatedSession(
  browser: Page['context'] extends never ? never : import('@playwright/test').Browser,
  request: Page['request'],
  targetUrl: string,
  trackedTokens: TrackedToken[],
): Promise<AuthenticatedSession> {
  const tokens = await issueTokenPair(
    request,
    targetUrl,
    e2eConfig.ssoUsername,
    e2eConfig.ssoPassword,
  );
  trackedTokens.push({ baseUrl: targetUrl, accessToken: tokens.token });

  const context = await browser.newContext();
  await injectAuthCookies(context, targetUrl, tokens.token, tokens.refreshToken);
  const page = await context.newPage();

  return {
    context,
    page,
    tokens,
    targetUrl,
  };
}
