# TMSpline accounts in authentik

TMSpline signs in through authentik (application `tmspline`, bound to the group `tmspline`). These blueprints add
the public signup, the password reset and a sign-out that ends authentik's session too. Import them in authentik's
admin, which is reachable only in the LAN: **Flows and Stages → Flows → Import**. An import either applies as a whole
or not at all, and importing a file again updates what it made.

| File | Makes | Open to the public |
|---|---|---|
| `tmspline-signup.yaml` | Flow `tmspline-signup`: form (user name, email, password) → account, inactive, in the group `tmspline` → confirmation mail → signed in → on to `https://tmspline.ddns.pixartist.de/login` | As soon as it is imported, at `/if/flow/tmspline-signup/` |
| `tmspline-login-recovery.yaml` | Flow `tmspline-recovery` (password reset by mail → signed in → on to `https://tmspline.ddns.pixartist.de/login`) and flow `tmspline-login` (authentik's default sign-in with "Sign up" and "Forgot password?" on it) | The reset as soon as it is imported; the sign-in page once the provider uses it |
| `tmspline-logout.yaml` | Flow `tmspline-logout`: ends the browser's authentik session, then back to `https://tmspline.ddns.pixartist.de/` | As soon as it is imported, at `/if/flow/tmspline-logout/` |

## Going live

1. Import `tmspline-signup.yaml`, then `tmspline-login-recovery.yaml`. The second one can take a couple of minutes, with the
   dialog only showing a spinner; the flows are there once it closes.
2. Try the signup with an address of your own, and the password reset with that account.
3. Provider **TMSpline → Authentication flow**: `tmspline-login`. From then on TMSpline's sign-in page carries both
   links. To undo, clear the field again.
4. Signups are open since 2026-12-31: the website's `appsettings.json` names the signup flow
   (`"Auth": { "SignupUrl": "https://auth.ddns.pixartist.de/if/flow/tmspline-signup/" }`) and the start page shows
   "Create account". To close them without a deploy, set `"Auth": { "SignupUrl": "" }` in `/opt/tmspline/site.json`
   on the Mac (read without a restart): the start page then says that accounts are by invitation.
5. Import `tmspline-logout.yaml`. The website's `appsettings.json` already names it
   (`"Auth": { "SignOutUrl": "https://auth.ddns.pixartist.de/if/flow/tmspline-logout/" }`). Without it "Sign out" only forgets the website's cookie: authentik signs the same
   account in again without asking, and nobody can switch accounts or reach the password reset, which is for
   browsers that are not signed in. It ends the authentik session as a whole, so other applications on the same
   authentik ask for a sign-in again once their own sessions run out.

## Mail

As imported, both mail stages use authentik's own mail settings (`use_global_settings`). For a sender of TMSpline's
own, open the stages `tmspline-signup-email` and `tmspline-recovery-email`, switch "Use global settings" off and enter
the mailbox: SMTP host and port, user name and password, TLS or SSL, and the from address. A stage takes the bare
address only (`name@domain`); `Name <address>` is refused there and works only in the global settings. The domain of
that address needs SPF and DKIM for the sending server, or the mails end in spam.

On the live server both stages send from the mailbox `tmspline@pixartist.de` (since 2026-12-31): host
`mail.your-server.de`, port 587, TLS on. The files make the two mail stages once (`state: created`) and a later
import leaves them as they are, so the mailbox stays; a change to a mail stage's subject, template or expiry in a
file therefore has to be made in the stage by hand.

If the mails go through a mail service that is not the operator's own server, name it on the privacy page:
`"Site": { "Operator": { "MailProvider": "…" } }` in `site.json`.

## What is checked at signup

- User name: 3 to 24 characters (letters, digits, dot, dash, underscore), not taken, not one of a few reserved names.
- Email: not used by another account.
- Password: at least 10 characters.

## Testing a signup

Use a private window and open the confirmation link in that same window. The link works once. It is refused
("Request has been denied – Unknown error") when the browser is signed in to authentik with another account or still
holds an unfinished signup for another account; the account then stays inactive and has to be deleted before its name
and address can be used again. If no mail arrives, **Dashboards → System Tasks** shows the "Send email" job and the
mail server's answer.

## Password reset

Only for accounts in the group `tmspline` that are not authentik administrators; for any other account the flow
stops (stage `tmspline-recovery-deny`). An unknown name or address gets the same "check your mail" page as a known one.

## Upkeep

An account whose mail is never confirmed stays behind, inactive, and keeps its user name and address taken. The
privacy page says such accounts are deleted regularly: **Directory → Users**, path `users/tmspline`, inactive, never
signed in.
