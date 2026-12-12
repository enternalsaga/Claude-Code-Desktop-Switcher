import { useEffect } from 'preact/hooks';
import { MissingDialog } from '../dialogs/missing/MissingDialog';
import { ProfileDialogs } from '../dialogs/profile/ProfileDialogs';
import { SettingsDialog } from '../dialogs/settings/SettingsDialog';
import { Notices } from './Notices';
import { readPending, readQueue } from './queue';
import { PendingQueueDialog } from './PendingQueueDialog';
import { QueueDialog } from './QueueDialog';
import { CurrentPage } from './Pages';
import { Sidebar } from './Sidebar';
import { checkWrites, page, rail, refresh, refreshByUser } from './store';

export function App() {
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== 'F5') return;
      // F5 reads the data again; it must not reload the page, which WebView2 would do
      e.preventDefault();
      void refreshByUser();
    };
    const onFocus = () => void checkWrites();
    addEventListener('keydown', onKey);
    addEventListener('focus', onFocus);
    void refresh();
    void readQueue();
    void readPending();
    return () => {
      removeEventListener('keydown', onKey);
      removeEventListener('focus', onFocus);
    };
  }, []);

  return (
    <div class={`body${rail.value ? ' rail' : ''}`}>
      <Sidebar />
      <main class="main">
        <Notices />
        <CurrentPage id={page.value} />
      </main>
      <MissingDialog />
      <ProfileDialogs />
      <SettingsDialog />
      <QueueDialog />
      <PendingQueueDialog />
    </div>
  );
}
