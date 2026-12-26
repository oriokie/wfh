const { test, expect } = require('@playwright/test');

const button = (scope, name) => scope.getByRole('button', { name, exact: true });

function weekdayFrom(minDays, weekday) {
  const date = new Date();
  date.setUTCDate(date.getUTCDate() + minDays);
  date.setUTCDate(date.getUTCDate() + (weekday - date.getUTCDay() + 7) % 7);
  return date.toISOString().slice(0, 10);
}

async function profile(page, id) {
  await page.goto('/requests');
  await page.locator('summary[aria-label="Account and demo profiles"]').click();
  await page.getByRole('combobox', { name: 'Demo profile' }).selectOption(id);
  await Promise.all([
    page.waitForURL(url => url.pathname === '/'),
    button(page, 'Switch profile').click()
  ]);
}

async function cancelBooking(page, id, receipt) {
  await profile(page, id);
  await page.goto('/requests');
  const booking = page.getByRole('article').filter({ hasText: receipt + ' · Work from home' });
  await booking.getByRole('button', { name: /Cancel request|Leave queue/ }).click();
  await button(booking, 'Confirm cancellation').click();
  await expect(page.getByText('Request cancelled.', { exact: true })).toBeVisible();
  await expect(booking).toHaveCount(0);
}

test('Item Processing promotes the waiting employee when its sole WFH place opens', async ({ page }) => {
  const plan = '/plan?kind=wfh&date=' + weekdayFrom(16, 3);
  const receipt = page.locator('section[role="status"]');
  await profile(page, 'kim');
  await page.goto(plan);
  await button(page, 'Book WFH').click();
  await expect(receipt).toContainText('Confirmed');
  let holder = await receipt.locator('span').first().innerText();
  let queued;
  try {
    await profile(page, 'ari');
    await page.goto(plan);
    await expect(button(page, 'Join queue')).toBeDisabled();
    await page.getByRole('checkbox', { name: /Join the queue/ }).check();
    await button(page, 'Join queue').click();
    await expect(receipt).toContainText('Waitlisted');
    queued = await receipt.locator('span').first().innerText();
    await page.getByRole('link', { name: 'View my requests' }).click();
    const booking = page.getByRole('article').filter({ hasText: queued + ' · Work from home' });
    await expect(booking).toContainText('Position 1');
    await expect(booking).toContainText('No new place held');

    await cancelBooking(page, 'kim', holder);
    holder = null;
    await profile(page, 'ari');
    await page.goto('/requests');
    await expect(booking).toContainText('Confirmed');
    await expect(booking).not.toContainText('Position');
    await page.getByRole('link', { name: /Inbox ·/ }).click();
    const promotions = page.getByRole('article').filter({ hasText: 'Promoted from queue' });
    await expect(promotions).toHaveCount(1);
    await expect(promotions).toContainText('Confirmed');
  } finally {
    if (queued) await cancelBooking(page, 'ari', queued);
    if (holder) await cancelBooking(page, 'kim', holder);
  }
});

test('a supervisor records an emergency absence and the employee gets a reconciliation reminder', async ({ page }) => {
  // An actual absence cannot be withdrawn. Keep it away from bookings and roster tests.
  const date = weekdayFrom(70, 2);
  const reason = 'Duty lead confirmed an unplanned absence';
  await profile(page, 'jo');
  await page.goto('/requests?tab=emergency');
  await page.getByRole('combobox', { name: 'Employee', exact: true }).selectOption('sam');
  await page.getByLabel('Workday').fill(date);
  await page.getByLabel(/Operational reason/).fill(reason);
  await button(page, 'Record absence and alert supervisors').click();
  await expect(page.getByText(/Emergency absence recorded. Review coverage/)).toBeVisible();
  await page.reload();
  const incident = page.locator('section').filter({ has: page.getByRole('heading', { name: /Sam Reed ·/ }) });
  await expect(incident).toContainText('Coverage feasible');
  await expect(incident.getByRole('link', { name: 'Review roster' })).toHaveAttribute('href', '/roster?date=' + date + '&unit=clearing');

  await profile(page, 'sam');
  await page.goto('/requests');
  const absence = page.getByRole('article').filter({ hasText: 'Emergency absence' });
  await expect(absence).toContainText('Planned');
  await expect(absence).not.toContainText(reason);
  await expect(button(absence, 'Cancel request')).toHaveCount(0);
  await page.goto('/requests?tab=inbox');
  await expect(page.getByText(/Emergency absence recorded. Reconcile your leave in the corporate system/)).toBeVisible();
});

async function removeLimit(page, date) {
  await profile(page, 'lee');
  await page.goto('/settings');
  await button(page, 'Working calendar').click();
  const records = page.getByRole('combobox', { name: 'Choose a record' });
  const limit = records.locator('option').filter({ hasText: 'Temporary WFH limit · Item Processing' });
  await records.selectOption(await limit.getAttribute('value'));
  await expect(page.getByLabel('Date', { exact: true })).toHaveValue(date);
  await expect(page.getByLabel('WFH limit per unit')).toHaveValue('0');
  await page.getByLabel('Remove this exception').check();
  await page.getByLabel(/Change reason/).fill('Restore regular Item Processing capacity');
  await page.getByLabel(/Change reason/).blur();
  await button(page, 'Simulate impact').click();
  await expect(button(page, 'Remove exception')).toBeEnabled({ timeout: 30000 });
  await button(page, 'Remove exception').click();
  await expect(page.getByText(/Configuration saved/)).toBeVisible();
  await expect(limit).toHaveCount(0);
}

test('a one-day staffing proposal requires another reviewer and changes only the requested unit limit', async ({ page }) => {
  const date = weekdayFrom(77, 4);
  const reason = 'All staff on site for supervised balancing ' + date;
  const decision = 'Validated coverage with the duty lead';
  await profile(page, 'sofia');
  await page.goto('/requests');
  await page.getByRole('link', { name: 'Staffing exceptions' }).click();
  await expect(page.getByRole('combobox', { name: 'Unit', exact: true })).toHaveValue('items');
  await page.getByLabel('Operating date').fill(date);
  await page.getByLabel('Requested WFH limit').fill('0');
  await page.getByLabel('Operational reason').fill(reason);
  await button(page, 'Send for review').click();
  const proposal = page.getByRole('article').filter({ hasText: reason });
  await expect(proposal).toContainText('Pending');
  await expect(proposal).toContainText('Sofia Diaz proposed 0 remote places');
  await expect(proposal.getByRole('button')).toHaveCount(0);
  await expect(page.getByText(/Current unit limit 1/)).toBeVisible();

  await profile(page, 'ali');
  await page.goto('/exceptions');
  await proposal.getByLabel('Decision reason').fill(decision);
  await button(proposal, 'Check and accept').click();
  await expect(proposal).toContainText('Accepted');
  try {
    await page.reload();
    await expect(proposal).toContainText(decision);
    await page.getByLabel('Operating date').fill(date);
    const unit = page.getByRole('combobox', { name: 'Unit', exact: true });
    await unit.selectOption('items');
    await expect(page.getByText(/Current unit limit 0/)).toBeVisible();
    await unit.selectOption('clearing');
    await expect(page.getByText(/Current unit limit 3/)).toBeVisible();
  } finally {
    await removeLimit(page, date);
  }
});
