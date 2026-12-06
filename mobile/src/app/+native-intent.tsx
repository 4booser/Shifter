import { inviteRedirect } from '@/lib/invite-link';
import { useSession } from '@/store/session';

/**
 * Every link the system opens the app with passes through here before a
 * screen is chosen. Only the team invite is rewritten (see inviteRedirect);
 * anything else goes where it says.
 */
export function redirectSystemPath({ path }: { path: string; initial: boolean }): string {
  try {
    const session = useSession.getState().session;

    return inviteRedirect(path, session !== null && session !== undefined) ?? path;
  } catch {
    return path;
  }
}
