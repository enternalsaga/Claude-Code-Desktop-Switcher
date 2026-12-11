/** 24-hour "14:02", as the mockup shows times. */
export const clock = (at: Date) => at.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', hourCycle: 'h23' });

/** The same, with the date in front when it is not today: "Dec 9, 22:47". */
export const stamp = (at: Date, now = new Date()) =>
  at.toDateString() === now.toDateString() ? clock(at) : `${at.toLocaleDateString('en-US', { month: 'short', day: 'numeric' })}, ${clock(at)}`;
