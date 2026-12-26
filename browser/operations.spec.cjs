const { test, expect } = require('@playwright/test');

// Avoid the open booking window used by the employee journeys. The demo clock uses UTC.
function mondayAhead(weeks) {
  const d = new Date();
  d.setUTCDate(d.getUTCDate() + 7 * weeks - ((d.getUTCDay() + 6) % 7));
  return d.toISOString().slice(0, 10);
}

async function signIn(page, profile) {
  await page.goto('/roster');
  await expect(page.getByText(/unit supervisors and department managers can build/i)).toBeVisible();
  await page.locator('summary[aria-label="Account and demo profiles"]').click();
  await page.getByRole('combobox', { name: 'Demo profile' }).selectOption(profile);
  await Promise.all([
    page.waitForURL(url => url.pathname === '/'),
    page.getByRole('button', { name: 'Switch profile' }).click()
  ]);
}

test('supervisor generates, adjusts, validates and publishes a roster', async ({ page }) => {
  await signIn(page, 'jo');
  const day = mondayAhead(7);
  await page.goto('/roster?date=' + day);
  await expect(page.getByLabel('Start date')).toHaveValue(day);
  await page.getByRole('button', { name: 'Generate draft' }).click();
  await expect(page.getByText(/Draft saved/)).toBeVisible();
  const seat = page.getByRole('combobox', { name: /Assign Inputter seat 1/ });
  const next = await seat.inputValue() === 'maya' ? 'jo' : 'maya';
  await seat.selectOption(next);
  await expect(page.getByText(/Assignment pinned/)).toBeVisible();
  await expect(seat).toHaveValue(next);
  await page.getByRole('button', { name: 'Validate' }).click();
  await expect(page.getByText(/draft covers every required position/)).toBeVisible();
  await page.getByRole('button', { name: 'Publish roster' }).click();
  await expect(page.getByText(/Roster published/)).toBeVisible();
  await page.reload();
  await expect(page.getByText('2 published · 0 drafted · 2 required')).toBeVisible();
  await expect(page.locator('main tbody tr').first()).toContainText(next === 'maya' ? 'Maya Cole' : 'Jo Bell');
});

test('supervisor revises skill demand and confirms the suggested team', async ({ page }) => {
  await signIn(page, 'jo');
  await page.goto('/tasks?date=' + mondayAhead(8));
  await page.getByRole('button', { name: 'New task' }).click();
  await page.getByLabel('Task name').fill('Check suspense report');
  await page.getByLabel('People required').fill('2');
  await page.getByLabel('Required skills').fill('Review');
  await page.getByRole('combobox', { name: 'Location' }).selectOption('site');
  await page.getByRole('button', { name: 'Save draft' }).click();
  const card = page.getByRole('article').filter({ hasText: 'Check suspense report' });
  await expect(card).toContainText('120 person-minutes');
  await expect(card).toContainText('On site');
  await card.getByRole('button', { name: 'Edit draft' }).click();
  await page.getByLabel('People required').fill('3');
  await page.getByRole('button', { name: 'Save draft' }).click();
  await expect(card).toContainText('180 person-minutes');
  await expect(card.locator('span.tag.good')).toHaveCount(3);
  await card.getByRole('button', { name: 'Confirm team' }).click();
  await expect(page.getByText(/Task confirmed/)).toBeVisible();
  await page.reload();
  await expect(card).toContainText('Confirmed');
  await expect(card).toContainText('Assigned');
  await card.getByRole('button', { name: 'Return to draft' }).click();
  await card.getByLabel('Reason for release').fill('Reassign to a different shift');
  await card.getByRole('button', { name: 'Release assignments' }).click();
  await expect(page.getByText(/Assignments released/)).toBeVisible();
  await expect(card.getByRole('button', { name: 'Confirm team' })).toBeEnabled();
});

test('manager tests a capacity change and drills into daily cover', async ({ page }) => {
  await signIn(page, 'ali');
  await page.goto('/outlook');
  await expect(page.getByRole('heading', { name: 'Department outlook' })).toBeVisible();
  await expect(page.getByRole('progressbar')).toHaveCount(2);
  await page.getByText('Trial a revised unit cap').click();
  await page.getByLabel('Daily WFH cap').fill('0');
  await page.getByRole('button', { name: 'Run trial' }).click();
  await expect(page.locator('details p[role=status]')).toBeVisible();
  await page.getByRole('combobox', { name: 'Forecast period' }).selectOption({ label: 'Month' });
  await expect.poll(() => page.locator('main tbody tr').count()).toBeGreaterThan(14);
  await page.locator('main tbody tr').first().getByRole('link').click();
  await expect(page.getByRole('heading', { name: 'Roster studio' })).toBeVisible();
  await expect(page.getByText(/Skills and availability/).first()).toBeVisible();
});
