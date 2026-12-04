import { test, expect } from '@playwright/test';
import { requireLocalQa } from './local-qa.js';

const email = process.env.FINFLOW_E2E_EMAIL;
const password = process.env.FINFLOW_E2E_PASSWORD;

async function login(page) {
  await page.getByPlaceholder('Email').fill(email);
  await page.getByPlaceholder('Senha').fill(password);
  const summary = page.waitForResponse((response) => new URL(response.url()).pathname === '/api/dashboard/summary');
  await page.getByRole('button', { name: 'Entrar' }).click();
  expect((await summary).status()).toBe(200);
}

test.describe('Login e Dashboard', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/');
  });

  test('valida obrigatoriedade dos campos de login', async ({ page }) => {
    await page.getByRole('button', { name: 'Entrar' }).click();
    await expect(page.getByText('Insira seu email.')).toBeVisible();
    await expect(page.getByText('Insira sua senha.')).toBeVisible();
  });

  test('realiza login e carrega o dashboard sem erro de timeout', async ({ page, request }) => {
    test.skip(!email || !password, 'Defina FINFLOW_E2E_EMAIL e FINFLOW_E2E_PASSWORD para executar o fluxo autenticado.');
    await requireLocalQa(page, request, email);

    await login(page);
    await expect(page.getByText('Receitas do Mês', { exact: true })).toBeVisible({ timeout: 20000 });
    await expect(page.getByText('Análise Avançada & Projeção', { exact: true })).toBeVisible();
    await expect(page.getByText('Timeout de conexao com a API')).toHaveCount(0);
  });

  test('revisa e confirma um estorno sintético no cartão pelo modal de importação', async ({ page, request }) => {
    test.skip(!email || !password, 'Execute pelo roteiro do QA local para criar um cartão sintético.');
    page.setDefaultTimeout(12_000);
    const api = await requireLocalQa(page, request, email);
    const auth = await request.post(new URL('/api/auth/login', api).toString(), { data: { email, password }, maxRedirects: 0 });
    expect(auth.status()).toBe(200);
    const { token } = await auth.json();
    const account = 'Cartão QA Estorno';
    const setup = await request.post(new URL('/api/accounts', api).toString(), {
      headers: { Authorization: `Bearer ${token}` },
      data: { name: account, type: 'Checking', isCreditCard: true, closingDay: 10, dueDay: 20, creditLimit: 1000 },
      maxRedirects: 0,
    });
    expect(setup.ok()).toBeTruthy();

    await login(page);
    await page.getByRole('menuitem', { name: /Transações$/ }).click();
    await page.getByRole('button', { name: 'Importar extrato', exact: true }).click();
    const dialog = page.getByRole('dialog', { name: 'Importar extrato' });
    const accountControl = dialog.getByRole('combobox', { name: 'Conta ou cartão' });
    await accountControl.click();
    await accountControl.fill(account);
    await page.getByText(`Cartão · ${account}`, { exact: true }).filter({ visible: true }).click();
    await dialog.locator('input[type=file]').setInputFiles({
      name: 'sintetico.csv', mimeType: 'text/csv', buffer: Buffer.from('Data;Valor;Descricao\n07/11/2026;15,00;Estorno Shopee QA'),
    });
    await dialog.getByRole('button', { name: 'Gerar prévia' }).click();
    const confirm = dialog.getByRole('button', { name: 'Confirmar lote' });
    await expect(confirm).toBeDisabled();
    await dialog.getByRole('button', { name: 'Revisar', exact: true }).click();
    await expect(dialog.getByText('Estorno de cartão', { exact: true })).toBeVisible();
    await dialog.getByRole('button', { name: 'Salvar revisão' }).click();
    await expect(confirm).toBeEnabled();
    await confirm.click();
    await expect(dialog).toBeHidden();
    await expect(page.getByText('Importação confirmada.', { exact: true })).toBeVisible();
  });
});
