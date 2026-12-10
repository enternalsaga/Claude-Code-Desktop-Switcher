import { effect, signal } from '@preact/signals';
import { page, type Page } from '../../shell/store';

export const settingsOpen = signal(false);

// Settings is a dialog, not a page: the sidebar's Settings entry opens it over the page the user was on
let back: Page = 'chats';
effect(() => {
  if (page.value !== 'settings') {
    back = page.value;
    return;
  }
  settingsOpen.value = true;
  page.value = back;
});
