import { Redirect, useLocalSearchParams } from 'expo-router';

import { holdInvite, inviteCode } from '@/lib/invite-link';
import { useSession } from '@/store/session';

/**
 * shifter.ink/join?code=… opened in the app: the invite link a team hands
 * out, which the phone gives to the app instead of the browser once the app
 * is installed. The door itself is on the rota tab; this only carries the
 * code there. Somebody not signed in signs in first, and the code waits for
 * them (see the root layout).
 */
export default function JoinLink() {
  const params = useLocalSearchParams<{ code?: string }>();
  const session = useSession((state) => state.session);
  const code = inviteCode(params.code);

  if (session === null || session === undefined) {
    if (code !== null) holdInvite(code);

    return <Redirect href="/login" />;
  }

  return <Redirect href={code === null ? '/schedule' : { pathname: '/schedule', params: { join: code } }} />;
}
