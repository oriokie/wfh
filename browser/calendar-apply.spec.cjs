const { test, expect } = require('@playwright/test');

function nextWeekday(offset) {
  const date = new Date();
  date.setUTCDate(date.getUTCDate() + offset);
  while (date.getUTCDay() === 0 || date.getUTCDay() === 6) date.setUTCDate(date.getUTCDate() + 1);
  return date.toISOString().slice(0, 10);
}
function dayButton(page, day) {
  return page.locator('.cal-date[data-date="' + day + '"], .cal-board-day [data-date="' + day + '"]').first();
}

async function profile(page, id) {
  await page.goto('/requests');
  await page.locator('summary[aria-label="Account and demo profiles"]').click();
  await page.getByRole('combobox', { name: 'Demo profile' }).selectOption(id);
  await Promise.all([
    page.waitForURL(url => url.pathname === '/'),
    page.getByRole('button', { name: 'Switch profile' }).click()
  ]);
}

test('apply from the calendar, show pending, cancel, and let a manager approve', async ({ page }) => {
  test.setTimeout(90000);
  const day = nextWeekday(10);
  await page.goto('/calendar?date=' + day + '&view=month&unit=clearing');
  await dayButton(page, day).click();
  await expect(page.getByRole('heading', { name: 'Apply from the calendar' })).toBeVisible();
  await expect(page.getByText(/Balance:/)).toBeVisible();
  await page.getByRole('button', { name: 'Submit for manager approval' }).click();
  await expect(page.getByText('Submitted for manager approval.')).toBeVisible();
  await expect(page.getByText('Maya Cole · pending')).toBeVisible();
  await page.getByRole('button', { name: 'Cancel request' }).click();
  await expect(page.getByText('Request cancelled.')).toBeVisible();

  await page.goto('/calendar?date=' + day + '&view=week');
  await dayButton(page, day).click();
  await page.getByRole('button', { name: 'Submit for manager approval' }).click();
  await expect(page.getByText('Submitted for manager approval.')).toBeVisible();

  await profile(page, 'ali');
  await page.goto('/calendar?date=' + day + '&view=month&unit=clearing');
  await dayButton(page, day).click();
  await page.getByRole('button', { name: 'Approve', exact: true }).click();
  await expect(page.getByText('Request approved.')).toBeVisible();
});
