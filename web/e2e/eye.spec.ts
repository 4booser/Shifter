import { expect, test } from '@playwright/test';

import { apiPost, apiPut, createShiftTemplate, registerUser, signIn } from './helpers';

/** The eye's warden. */
test('the shut eye leaves no hryvnia figures behind', async ({ page }) => {
  const user = await registerUser();
  const shift = await createShiftTemplate(user.token);

  // A place of work, so /dashboard is the dashboard proper with its daily
  // brief, whose sentences carry sums the server wrote into them.
  await apiPost(user.token, '/locations', {
    name: 'Bar',
    address: null,
    colour: '#4f46e5',
    pay_period: 'monthly',
    pay_day: 10,
    pay_anchor: null,
    overtime_weekly_hours: 40,
    overtime_multiplier: 1.5,
    night_multiplier: 1.3,
    night_from: '22:00',
    night_to: '06:00',
    public_holiday_multiplier: 1,
    holiday_country: 'UA',
    tip_out_of_tips_percent: 0,
    tip_out_of_sales_percent: 0,
    meal_deduction: 0,
    tax_percent: 0,
    tax_tips: false,
    holiday_percent: 0,
    currency: null,
  });

  // Three fresh days counting back from today, so the stats month always
  // has something to hide no matter when this runs.
  const stamp = (back: number) => {
    const d = new Date();
    d.setDate(d.getDate() - back);
    const mm = String(d.getMonth() + 1).padStart(2, '0');
    const dd = String(d.getDate()).padStart(2, '0');
    return `${d.getFullYear()}-${mm}-${dd}`;
  };

  for (const day of [stamp(0), stamp(1), stamp(2)]) {
    await apiPut(user.token, `/days/${day}`, {
      shifts: [{
        shift_id: shift,
        worked: true,
        needs_cover: false,
        actual_start: null,
        actual_end: null,
        break_minutes: null,
        revenue: null,
      }],
      sales: [],
      tips: 350,
      tips_cash: null,
      deductions: 0,
      deduction_reason: null,
      note: null,
    });
  }

  await signIn(page, user);
  await page.addInitScript(() => {
    localStorage.setItem(
      'shifter.settings',
      JSON.stringify({ theme: 'light', language: 'ru', hideAmounts: true }),
    );
  });

  // /schedule and /team render join screens for a crewless account — no
  // figures, but the walk still proves no formatter leaks on the shell.
  for (const path of ['/dashboard', '/stats', '/payouts', '/bank', '/schedule', '/team']) {
    await page.goto(path);
    await page.waitForLoadState('networkidle');
    await page.waitForTimeout(700);

    const text = await page.evaluate(() => document.body.innerText);

    // ₴ glued to digits on the same line, in either order — the client money formats.
    const leaks = text.match(/₴[  ]?\d|\d[  ]?₴/g) ?? [];

    expect(leaks, `${path} shows money with the eye shut: ${leaks.slice(0, 5).join(' | ')}`).toEqual([]);

    // The pass must mean «hidden», not «empty»: the money pages are seeded,
    // so at least one shuttered figure has to be on screen.
    if (path === '/dashboard' || path === '/stats' || path === '/payouts') {
      expect(text, `${path} rendered no ₴••• at all — did the page load?`).toContain('₴•••');
    }
  }
});
