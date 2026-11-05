import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Page } from '@playwright/test';

const WEB = 'http://localhost:5180';
const MESSENGER = 'http://localhost:5181';

async function expectNoAccessibilityViolations(page: Page) {
  const { violations } = await new AxeBuilder({ page })
    .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa'])
    .analyze();
  expect(violations.map((v) => `${v.id}: ${v.nodes.map((n) => n.target).join(', ')}`)).toEqual([]);
}

test.describe('staff app shell', () => {
  test('shows the API as operational, end to end', async ({ page }) => {
    await page.goto(WEB);
    await expect(page.getByRole('heading', { level: 1, name: 'Overview' })).toBeVisible();
    await expect(page.getByRole('status')).toContainText('Operational');
  });

  test('NFR-12 has an error state with a retry when the API is down', async ({ page }) => {
    await page.route('**/health', (route) => route.fulfill({ status: 503, body: '{}' }));
    await page.goto(WEB);
    await expect(page.getByRole('status')).toContainText('Unavailable');
    await page.unroute('**/health');
    await page.getByRole('button', { name: 'Try again' }).click();
    await expect(page.getByRole('status')).toContainText('Operational');
  });

  for (const theme of ['Light', 'Dark'] as const) {
    test(`NFR-12 has no automated accessibility violations in the ${theme} theme`, async ({ page }) => {
      await page.goto(WEB);
      await page.getByLabel('Theme').selectOption({ label: theme });
      await expect(page.getByRole('status')).toContainText('Operational');
      await expectNoAccessibilityViolations(page);
    });
  }

  test('NFR-12 the theme choice survives a reload', async ({ page }) => {
    await page.goto(WEB);
    await page.getByLabel('Theme').selectOption({ label: 'Dark' });
    await page.reload();
    await expect(page.locator('html')).toHaveAttribute('data-theme', 'dark');
    await expect(page.getByLabel('Theme')).toHaveValue('dark');
  });

  test('uses the Kavanii brand colours and font', async ({ page }) => {
    await page.goto(WEB);
    await page.getByLabel('Theme').selectOption({ label: 'Light' });
    const sidebar = page.getByRole('navigation', { name: 'Main navigation' });
    await expect(sidebar).toHaveCSS('background-color', 'rgb(25, 30, 87)');
    await expect(page.locator('body')).toHaveCSS('font-family', /Poppins/);
    await expect(page.getByAltText('Kavanii')).toBeVisible();
  });

  test('NFR-12 the keyboard reaches the skip link first, and it moves focus to the content', async ({
    page,
  }) => {
    await page.goto(WEB);
    await page.keyboard.press('Tab');
    await expect(page.getByRole('link', { name: 'Skip to main content' })).toBeFocused();
    await page.keyboard.press('Enter');
    await expect(page.locator('#main')).toBeFocused();
  });
});

test.describe('messenger widget shell', () => {
  test('NFR-12 opens and closes by keyboard, returning focus to the launcher', async ({ page }) => {
    await page.goto(MESSENGER);
    const launcher = page.getByRole('button', { name: 'Chat with us' });
    await launcher.focus();
    await page.keyboard.press('Enter');
    await expect(page.getByRole('heading', { name: 'Messages' })).toBeVisible();
    await page.getByRole('button', { name: 'Close chat' }).focus();
    await page.keyboard.press('Escape');
    await expect(page.getByRole('heading', { name: 'Messages' })).toBeHidden();
    await expect(launcher).toBeFocused();
  });

  test('NFR-12 has no automated accessibility violations when open', async ({ page }) => {
    await page.goto(MESSENGER);
    await page.getByRole('button', { name: 'Chat with us' }).click();
    await expect(page.getByRole('heading', { name: 'Messages' })).toBeVisible();
    await expectNoAccessibilityViolations(page);
  });
});
