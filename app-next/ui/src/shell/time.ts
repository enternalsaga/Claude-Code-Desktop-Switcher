/** 24-hour "14:02", as the mockup shows times. */
export const clock = (at: Date) => at.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', hourCycle: 'h23' });
