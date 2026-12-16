import { expect, type APIRequestContext, type APIResponse } from '@playwright/test';

export interface TokenPairResult {
  token: string;
  refreshToken: string;
  expiresInMinutes: number;
  refreshExpiresInMinutes: number;
  refreshExpiresAtUtc: string;
}

export interface NormalizedResponseEntity {
  code: string;
  message: string;
  body: Record<string, unknown> | null;
  raw: Record<string, unknown>;
}

function getCaseInsensitive<T = unknown>(obj: unknown, key: string): T | undefined {
  if (!obj || typeof obj !== 'object') {
    return undefined;
  }
  const record = obj as Record<string, unknown>;
  if (key in record) {
    return record[key] as T;
  }
  const lower = key.toLowerCase();
  for (const [k, v] of Object.entries(record)) {
    if (k.toLowerCase() === lower) {
      return v as T;
    }
  }
  return undefined;
}

export async function parseResponseEntity(response: APIResponse): Promise<NormalizedResponseEntity> {
  const raw = (await response.json()) as Record<string, unknown>;
  const header = getCaseInsensitive<Record<string, unknown>>(raw, 'header') ?? {};
  const code = String(getCaseInsensitive(header, 'code') ?? '');
  const message = String(getCaseInsensitive(header, 'message') ?? '');
  const body = getCaseInsensitive<Record<string, unknown> | null>(raw, 'body') ?? null;

  return { code, message, body, raw };
}

export function readBodyField<T = unknown>(body: Record<string, unknown> | null, key: string): T | undefined {
  return getCaseInsensitive<T>(body, key);
}

export async function issueTokenPair(
  request: APIRequestContext,
  baseUrl: string,
  username: string,
  password: string,
): Promise<TokenPairResult> {
  const response = await request.post(`${baseUrl}/api/auth/token`, {
    data: { username, password },
  });
  expect(response.ok(), `POST ${baseUrl}/api/auth/token failed with HTTP ${response.status()}`).toBeTruthy();

  const entity = await parseResponseEntity(response);
  expect(entity.code, `Expected 00-000 from /api/auth/token, got ${entity.code}: ${entity.message}`).toBe('00-000');
  expect(entity.body).toBeTruthy();

  const token = String(readBodyField(entity.body, 'token') ?? '');
  const refreshToken = String(readBodyField(entity.body, 'refreshToken') ?? '');
  expect(token.length).toBeGreaterThan(0);
  expect(refreshToken.length).toBeGreaterThan(0);

  return {
    token,
    refreshToken,
    expiresInMinutes: Number(readBodyField(entity.body, 'expiresInMinutes') ?? 30),
    refreshExpiresInMinutes: Number(readBodyField(entity.body, 'refreshExpiresInMinutes') ?? 480),
    refreshExpiresAtUtc: String(readBodyField(entity.body, 'refreshExpiresAtUtc') ?? ''),
  };
}

export async function refreshWithBearer(
  request: APIRequestContext,
  baseUrl: string,
  refreshToken: string,
): Promise<{ response: APIResponse; entity: NormalizedResponseEntity }> {
  const response = await request.post(`${baseUrl}/api/auth/refresh`, {
    data: { refreshToken },
  });
  const entity = await parseResponseEntity(response);
  return { response, entity };
}

export async function logoutWithBearer(
  request: APIRequestContext,
  baseUrl: string,
  accessToken: string,
): Promise<APIResponse> {
  return request.post(`${baseUrl}/api/auth/logout`, {
    headers: {
      Authorization: `Bearer ${accessToken}`,
    },
  });
}

export async function getMe(
  request: APIRequestContext,
  baseUrl: string,
  options?: {
    accessToken?: string;
    headers?: Record<string, string>;
  },
): Promise<{ response: APIResponse; entity: NormalizedResponseEntity }> {
  const headers: Record<string, string> = {
    Accept: 'application/json',
    'X-Requested-With': 'XMLHttpRequest',
    ...(options?.headers ?? {}),
  };

  if (options?.accessToken) {
    headers.Authorization = `Bearer ${options.accessToken}`;
  }

  const response = await request.get(`${baseUrl}/api/auth/Me`, { headers });
  const entity = await parseResponseEntity(response);
  return { response, entity };
}
