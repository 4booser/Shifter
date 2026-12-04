import { expect, test } from '@playwright/test';

import { apiGet, apiPost, registerUser, signIn } from './helpers';

interface Team {
  id: number;
  invite_code: string | null;
  join_approval?: boolean | null;
}

test('an owner who lets people in by hand sees who is waiting and lets them in', async ({ browser }) => {
  const owner = await registerUser();
  const newcomer = await registerUser();

  const made = (await apiPost(owner.token, '/teams', { name: 'Door Crew' })) as Team;

  // The owner turns the door on from the team page, and is told how long the code works.
  const ownerPage = await (await browser.newContext()).newPage();

  await signIn(ownerPage, owner);
  await ownerPage.goto('/team');
  await expect(ownerPage.getByText(/Works until/)).toBeVisible();
  // The box follows the server's answer rather than the click, so it is
  // clicked and then waited on.
  await ownerPage.getByLabel('Let people in only once I or a manager says yes').click();
  await expect(ownerPage.getByLabel('Let people in only once I or a manager says yes')).toBeChecked();
  await expect
    .poll(async () => ((await apiGet(owner.token, '/teams')) as Team[]).find((team) => team.id === made.id)?.join_approval)
    .toBe(true);

  // The newcomer types the code and is told they are waiting, not that they are in.
  const newcomerPage = await (await browser.newContext()).newPage();

  await signIn(newcomerPage, newcomer);
  await newcomerPage.goto('/team');
  await newcomerPage.getByPlaceholder('ABC123').fill(made.invite_code!);
  await newcomerPage.getByPlaceholder('Name the crew sees (optional)').fill('Hnat');
  await newcomerPage.getByRole('button', { name: 'Join', exact: true }).click();
  await expect(newcomerPage.getByText(/Request sent/)).toBeVisible();
  await expect(newcomerPage.getByText('Waiting to be let into')).toBeVisible();

  // The owner lets them in.
  await ownerPage.reload();
  await expect(ownerPage.getByText('Hnat')).toBeVisible();
  await ownerPage.getByRole('button', { name: 'Let in' }).click();
  await expect(ownerPage.getByRole('button', { name: 'Let in' })).toHaveCount(0);

  // And the team is theirs to open.
  await newcomerPage.reload();
  await expect(newcomerPage.getByRole('heading', { name: 'Door Crew' })).toBeVisible();
  await expect(newcomerPage.getByText('Waiting to be let into')).toHaveCount(0);
});

test('a member says whether the crew sees their gigs, and the choice is kept', async ({ page }) => {
  const owner = await registerUser();
  const member = await registerUser();

  const made = (await apiPost(owner.token, '/teams', { name: 'Gig Crew' })) as Team;

  await apiPost(member.token, '/teams/join', { invite_code: made.invite_code, display_name: 'Member' });

  await signIn(page, member);
  await page.goto('/schedule');

  const share = page.getByLabel('Show my gigs to this crew');

  // Off until they say otherwise.
  await expect(share).not.toBeChecked();
  await share.click();
  await expect(share).toBeChecked();

  await page.reload();
  await expect(page.getByLabel('Show my gigs to this crew')).toBeChecked();
});
