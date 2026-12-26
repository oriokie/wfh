const { test, expect } = require('@playwright/test');

function monday(weeks) {
  const date = new Date();
  date.setUTCDate(date.getUTCDate() + 7 * weeks - ((date.getUTCDay() + 6) % 7));
  return date.toISOString().slice(0, 10);
}

async function profile(page, id) {
  await page.goto('/requests');
  await page.locator('summary[aria-label="Account and demo profiles"]').click();
  await page.getByRole('combobox', {name:'Demo profile'}).selectOption(id);
  await Promise.all([
    page.waitForURL(url => url.pathname === '/'),
    page.getByRole('button', { name: 'Switch profile' }).click()
  ]);
}

const button = (page, name) => page.getByRole('button', { name, exact: true });
async function apply(page, reason) {
  await page.getByLabel(/Change reason/).fill(reason);
  await page.getByLabel(/Change reason/).blur();
  await button(page, 'Simulate impact').click();
  await expect(page.locator('main [role="alert"], main [role="status"]').last()).toBeVisible({timeout:30000});
  const issue = page.locator('main [role="alert"]');
  if (await issue.count()) throw new Error('Settings validation: ' + await issue.first().innerText());
  await expect(button(page, 'Apply change')).toBeEnabled({timeout: 30000});
  await button(page, 'Apply change').click();
  await expect(page.getByText(/Configuration saved/)).toBeVisible();
}

async function reviewMode(page, enabled) {
  await profile(page, 'lee');
  await page.goto('/settings');
  const check = page.getByLabel('Require local leave review');
  await check.setChecked(enabled);
  await apply(page, enabled ? 'Review pilot' : 'Restore planning mode');
  await page.reload();
  await expect(check).toBeChecked({ checked: enabled });
}

test('review is optional, a pending change keeps its original reservation', async ({ page }) => {
  await page.goto('/settings');
  await expect(page.getByText('Administrator access is required', {exact: false})).toBeVisible();
  await reviewMode(page, true);
  try {
    await profile(page, 'maya');
    await page.goto('/plan?date=' + monday(14));
    await button(page, 'Request review').click();
    await expect(page.locator('main')).toContainText('Pending review');
    await profile(page, 'jo');
    await page.goto('/requests?tab=review');
    await button(page, 'Review request').click();
    await page.getByLabel('Reason shared with the employee').fill('Confirmed distinct role coverage');
    await button(page, 'Recheck and confirm').click();
    await expect(page.getByText('Coverage confirmed.')).toBeVisible();

    await profile(page, 'maya');
    await page.goto('/requests');
    const held = page.getByRole('article').filter({hasText: 'Confirmed distinct role coverage'});
    await held.getByRole('link', {name:'Change dates'}).click();
    await page.getByLabel('From', {exact: true}).fill(monday(15));
    await expect(page.getByLabel('To', {exact: true})).toHaveValue(monday(15));
    await button(page, 'Request review').click();
    await expect(page.locator('main')).toContainText('Change requested');
    await page.goto('/requests');
    const amendment = page.getByRole('article').filter({hasText:'Change requested'});
    await button(amendment, 'Cancel request').click();
    await button(amendment, 'Confirm cancellation').click();
    await expect(amendment).toHaveCount(0);
    await button(held, 'Cancel request').click();
    await button(held, 'Confirm cancellation').click();
    await expect(held).toHaveCount(0);
  } finally {
    await reviewMode(page, false);
  }
});

test('configure a new unit, skill, employee and holiday with an audit record', async ({ page }) => {
  await profile(page, 'lee');
  await page.goto('/settings');
  const name = 'Special projects ' + Date.now();
  const team = page.getByRole('combobox', {name:'Unit', exact:true});
  await button(page, 'Units').click();
  await button(page, 'Add unit').click();
  await expect(page.getByRole('heading', {name:'New unit'})).toBeVisible();
  await page.getByLabel('Unit name').fill(name);
  await apply(page, 'Set up specialist unit');
  await expect(page.getByLabel('Unit name')).toHaveValue(name);

  await button(page, 'Roles').click();
  await button(page, 'Add role').click();
  await expect(page.getByRole('heading', {name:'New role'})).toBeVisible();
  await page.getByLabel('Role name').fill('Controller');
  await page.getByLabel('Role name').blur();
  await team.selectOption({label:name});
  await page.getByLabel(/Required skills/).fill('Validation');
  await apply(page, 'Require one controller');

  await button(page, 'People').click();
  await button(page, 'Add employee').click();
  await expect(page.getByRole('heading', {name:'New employee'})).toBeVisible();
  await page.getByLabel('Employee name').fill('Fictional planner');
  await page.getByLabel('Entra object ID').fill(require('node:crypto').randomUUID());
  await page.getByLabel('Entra object ID').blur();
  await team.selectOption({label:name});
  await page.getByLabel('Skills · comma separated').fill('Validation');
  await page.getByLabel('WFH eligible').uncheck();
  await apply(page, 'Add qualified member');

  await button(page, 'Units').click();
  await page.getByRole('combobox', {name:'Choose a record'}).selectOption({label:name + ' · Setup'});
  await expect(page.getByLabel('Unit name')).toHaveValue(name);
  await page.getByLabel('Open this unit for planning').check();
  await apply(page, 'Activate specialist unit');

  await button(page, 'Working calendar').click();
  // An empty working calendar opens a new record immediately. Avoid replacing a
  // live form with a second blank while the first input change is in flight.
  const records = page.getByRole('combobox', {name:'Choose a record'});
  await expect(page.getByLabel('Event name')).toBeVisible();
  if (await records.inputValue()) await button(page, 'Add calendar exception').click();
  await expect(page.getByRole('heading', {name:'New calendar exception'})).toBeVisible();
  await page.getByLabel('Event name').fill('Local holiday');
  await page.getByLabel('Date', {exact:true}).fill(monday(19));
  await page.getByLabel('Scope').selectOption({label:name});
  await expect(page.getByLabel('Event name')).toHaveValue('Local holiday');
  await expect(page.getByLabel('Date', {exact:true})).toHaveValue(monday(19));
  await expect(page.getByLabel('Scope').locator('option:checked')).toHaveText(name);
  await apply(page, 'Close unit for approved holiday');
  await button(page, 'Audit history').click();
  await page.getByLabel('Filter by event or record').fill('Close unit for approved holiday');
  await expect(page.locator('tbody tr')).toHaveCount(1);
  await page.getByText('Details', {exact:true}).first().click();
  await expect(page.getByText(/Local holiday/)).toBeVisible();
});
