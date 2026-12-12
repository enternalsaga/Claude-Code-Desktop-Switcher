// The frame of each page. Their content arrives with the lanes that own ui\src\pages.
import { SetupDialog } from '../dialogs/sync/SetupDialog';
import { SyncDialog } from '../dialogs/sync/SyncDialog';
import { ChatsPage } from '../pages/chats/ChatsPage';
import { DrivePage } from '../pages/drive/DrivePage';
import { ActionDialogs } from '../pages/storage/actions/Actions';
import { OrcaGroup } from '../pages/storage/Orca';
import { StoragePage } from '../pages/storage/StoragePage';
import type { Page } from './store';

const placeholders: Record<Exclude<Page, 'chats'>, string> = { drive: 'Drive', storage: 'Storage', orca: 'Orca', settings: 'Settings' };

export function CurrentPage({ id }: { id: Page }) {
  if (id === 'chats') return <><ChatsPage /><SyncDialog /><SetupDialog /></>;
  if (id === 'drive') return <><DrivePage /><SyncDialog /><SetupDialog /></>;
  if (id === 'storage') return <StoragePage />;
  if (id === 'orca') return <><OrcaGroup /><ActionDialogs /></>;
  return (
    <>
      <div class="ph">
        <div class="tl">
          <h1>{placeholders[id]}</h1>
        </div>
      </div>
      <div class="lv">
        <div class="emp">{placeholders[id]} comes in a later version.</div>
      </div>
    </>
  );
}
