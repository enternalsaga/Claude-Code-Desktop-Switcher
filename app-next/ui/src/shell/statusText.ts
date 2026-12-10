// The one place that turns a status or reason of the services, or a bridge error code, into what the user reads. The strings
// are the same as the PowerShell app's. A lane that adds a status adds its row here.
export interface StatusText {
  text: string;
  /** Offer Retry: the user can remove the cause and try the same action again. */
  retry?: boolean;
}

export interface StatusContext {
  profile?: string;
  root?: string;
  /** The message of the error, shown when the code has no text of its own. */
  message?: string;
}

const profileName = (c: StatusContext) => c.profile ?? 'the profile';

const texts: Record<string, (c: StatusContext) => StatusText> = {
  'old-switcher-running': () => ({ text: 'Close the old switcher to make changes.', retry: true }),
  'cancelled': () => ({ text: 'Cancelled.' }),
  'invalid': (c) => ({ text: c.message ?? 'The request was not valid.' }),
  'internal': (c) => ({ text: c.message ? `Something went wrong: ${c.message}` : 'Something went wrong.' }),
  'profile-running': (c) => ({ text: `Close ${profileName(c)} first. It is running.`, retry: true }),
  'close-first': (c) => ({ text: `Close ${profileName(c)} first, then try again. Its chat list is not refreshed while it is open.`, retry: true }),
  'cannot-check': (c) => ({ text: `Close ${profileName(c)} first. The running apps could not be checked.`, retry: true }),
  'needs-root': (c) => ({ text: `Choose where the folder '${c.root ?? ''}' is on this machine, then try again.`, retry: true }),
};

/** A status without a row is shown as it is. */
export function statusText(status: string, context: StatusContext = {}): StatusText {
  return Object.hasOwn(texts, status) ? texts[status](context) : { text: status };
}
