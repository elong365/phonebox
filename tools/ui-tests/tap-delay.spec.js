// After a cold start Android's WebView waits after every tap for a double tap (zoom), and two quick taps give no click.
// A desktop browser does not do that, so this only checks the rule that turns it off.
const { test, expect } = require('@playwright/test');

test('the panel turns the double tap that zooms off', async ({ page }) => {
  await page.goto('/panel/');
  await expect(page.locator('html')).toHaveCSS('touch-action', 'manipulation');
});
