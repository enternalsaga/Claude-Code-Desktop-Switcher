// The sign-in routing question and the step Windows leaves to the user (Request-SignInRouting, Show-RouterPickHint).
import { call } from '../../bridge';
import { Dialog } from '../../components/Dialog';
import { failureText, tell } from './store';

export function RoutingQuestion({ onAnswer, onClose }: { onAnswer: (send: boolean) => void; onClose: () => void }) {
  return (
    <Dialog
      title="Sign-in routing"
      onClose={onClose}
      actions={
        <>
          <button type="button" class="btn" onClick={() => onAnswer(false)}>
            No
          </button>
          <button type="button" class="btn pri" onClick={() => onAnswer(true)}>
            Yes
          </button>
        </>
      }
    >
      <p>
        <b>Send browser sign-ins to the account that asked for them?</b>
      </p>
      <p>
        Signing in to Claude finishes with a claude:// link, and Windows sends all of those to your original account. With this on, the switcher handles those
        links and passes each sign-in to the new account instead. Other links still go to your original account.
      </p>
      <p>This changes which program Windows uses for claude:// links. The original is saved, and turning it off in Settings puts it back.</p>
    </Dialog>
  );
}

export function PickHint({ onClose }: { onClose: () => void }) {
  const open = () => {
    call('routing.openDefaultApps').catch((e) => tell('routing', 'warn', failureText(e)));
    onClose();
  };
  return (
    <Dialog
      title="Sign-in routing"
      onClose={onClose}
      actions={
        <>
          <button type="button" class="btn" onClick={onClose}>
            Later
          </button>
          <button type="button" class="btn pri" onClick={open}>
            Open Default apps
          </button>
        </>
      }
    >
      <p>
        <b>One more step, which only you can do.</b>
      </p>
      <p>
        Windows lets the Store version of Claude keep claude:// links unless you choose otherwise. In Default apps, set CLAUDE to “Claude Profile Router”, then
        sign in.
      </p>
    </Dialog>
  );
}
