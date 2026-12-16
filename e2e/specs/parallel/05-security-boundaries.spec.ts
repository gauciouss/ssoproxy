import { test, expect } from '../../fixtures/test';
import { getAuthCookies } from '../../utils/cookie';
import { e2eConfig } from '../../utils/env';

test.describe('Edge Security Boundaries & Headers', () => {
  test('E2E-TC-17: Nginx LB blocks external access to internal CAPTCHA endpoints with 403', async ({
    request,
  }) => {
    const internalVerifyRes = await request.post(`${e2eConfig.target1Url}/captcha/internal/verify`, {
      data: {},
    });
    expect(internalVerifyRes.status()).toBe(403);

    const internalHealthRes = await request.get(`${e2eConfig.target1Url}/captcha/health`);
    expect(internalHealthRes.status()).toBe(403);
  });

  test('E2E-TC-18: security response headers, no-store cache headers, and HttpOnly cookies are enforced', async ({
    page,
    authSession,
  }) => {
    const loginRes = await page.goto(`${e2eConfig.target1Url}/Home/SsoLogin`);
    expect(loginRes).not.toBeNull();
    const loginHeaders = loginRes!.headers();

    expect(loginHeaders['x-frame-options']?.toUpperCase()).toBe('DENY');
    expect(loginHeaders['content-security-policy']).toContain("frame-ancestors 'none'");
    expect(loginHeaders['referrer-policy']).toBeTruthy();
    expect(loginHeaders['cache-control']?.toLowerCase()).toContain('no-store');
    const serverHeader = loginHeaders['server'];
    if (serverHeader !== undefined) {
        expect(serverHeader.toLowerCase()).toBe('nginx');
        expect(serverHeader).not.toMatch(/\//);
        expect(serverHeader.toLowerCase()).not.toContain('kestrel');
    }

    // Verify proxied page also carries frame-ancestors 'none'
    const proxiedRes = await authSession.page.goto(`${e2eConfig.target1Url}/`);
    expect(proxiedRes).not.toBeNull();
    const proxiedHeaders = proxiedRes!.headers();
    expect(proxiedHeaders['content-security-policy']).toContain("frame-ancestors 'none'");

    const { accessCookie, refreshCookie } = await getAuthCookies(
      authSession.context,
      e2eConfig.target1Url,
    );
    expect(accessCookie?.httpOnly).toBe(true);
    expect(refreshCookie?.httpOnly).toBe(true);
  });
});
