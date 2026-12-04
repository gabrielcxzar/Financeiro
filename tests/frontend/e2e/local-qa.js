import { expect } from '@playwright/test';

export async function requireLocalQa(page, request, email) {
  const api = new URL(process.env.FINFLOW_E2E_API_URL);
  const frontend = new URL(page.url());
  const proof = process.env.FINFLOW_LOCAL_QA_PROOF;
  if (api.protocol !== 'http:' || api.hostname !== '127.0.0.1' || api.pathname !== '/'
      || frontend.protocol !== 'http:' || frontend.hostname !== '127.0.0.1'
      || !/^[0-9a-f]{32}$/i.test(proof || '') || !email.endsWith('.invalid')) {
    throw new Error('O fluxo autenticado exige API, frontend e credenciais do QA local.');
  }

  const response = await request.get(new URL('/health/local-qa', api).toString(), {
    headers: { 'X-FinFlow-QA-Proof': proof }, maxRedirects: 0,
  });
  expect(response.status()).toBe(204);
  await page.route('**/*', async (route) => {
    const origin = new URL(route.request().url()).origin;
    if (origin === api.origin || origin === frontend.origin) await route.continue();
    else await route.abort();
  });
  return api;
}
