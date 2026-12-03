/*
 * The words for the password rule. The rule itself is shared with the site
 * and held to the server's; these are the sentences the phone says about it,
 * kept in one place so that every form a password is set in says the same.
 *
 * Russian, as everywhere in the app: t() finds the Ukrainian.
 */

/** The hint under every field a new password is typed into. */
export const PASSWORD_HINT = 'От 8 символов и не длиннее 72 латинских букв или 36 кириллических.';

/** What the server's two refusals read as here. */
export const PASSWORD_TOO_SHORT = 'Пароль — не короче 8 символов.';
export const PASSWORD_TOO_LONG = 'Пароль слишком длинный: не больше 72 латинских букв или 36 кириллических.';
