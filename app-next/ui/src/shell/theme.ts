// The theme of the page (UI-17): CSS only. "system" leaves the attribute off, so that the page follows Windows by itself.
import { call } from '../bridge';

export function applyTheme(choice: string) {
  const root = document.documentElement;
  if (choice === 'light' || choice === 'dark') root.dataset.theme = choice;
  else delete root.dataset.theme;
}

/** At start: what Settings holds. Until it answers the window has set the same through the browser's color scheme. */
export const loadTheme = () => call('settings.read').then((view) => applyTheme(view.theme), () => {});
