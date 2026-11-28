const { test, expect } = require('@playwright/test');

test('WorkBuddy session and phone approval sharing are off by default', async ({ page }) => {
  await page.goto('/settings/#general');
  await expect(page.locator('#workbuddyHookBtn')).toBeVisible();
  // the demo's hook mock answers installed, like the demo's work feed does (#701 review)
  await expect(page.locator('#workbuddyHookState')).toHaveText('Installed in ~/.workbuddy/settings.json');
  await expect(page.locator('[data-bind="workBuddy.sessions"]')).not.toBeChecked();
  await expect(page.locator('[data-bind="workBuddy.phoneApprovals"]')).not.toBeChecked();
});
