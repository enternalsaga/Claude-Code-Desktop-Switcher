// Add account, rename and delete. A write that did not happen stays in its dialog (the pattern of sc12).
import type { ComponentChildren } from 'preact';
import { useEffect, useState } from 'preact/hooks';
import { call } from '../../bridge';
import { Dialog } from '../../components/Dialog';
import { Icon } from '../../components/Icon';
import { hideNotice, profiles, refresh, selected, showNotice, type ShellProfile } from '../../shell/store';
import { PickHint, RoutingQuestion } from './routing';
import { addAccount, deleteProfile, failureText, profileDialog, renameProfile, show, tell } from './store';
import './profile.css';

const close = () => (profileDialog.value = null);

export function Refusal({ text, retry }: { text: string; retry?: () => void }) {
  return (
    <div class="msg err" role="alert">
      <Icon name="warn" />
      <span class="tx">{text}</span>
      {retry && (
        <button type="button" class="btn" onClick={retry}>
          <Icon name="refresh" />
          Retry
        </button>
      )}
    </div>
  );
}

const Cancel = () => (
  <button type="button" class="btn" onClick={close}>
    Cancel
  </button>
);

function Add() {
  const [step, setStep] = useState<'working' | 'ask' | 'pick' | 'failed'>('working');
  const [error, setError] = useState('');

  const add = async (sendSignIns?: boolean) => {
    setStep('working');
    try {
      const r = await call('profile.add', { sendSignIns: sendSignIns ?? null });
      if (r.status === 'ask-routing') return setStep('ask');
      if (r.status !== 'added') {
        setError(r.reason ?? 'Could not add an account.');
        return setStep('failed');
      }
      if (r.reason) tell('add', 'warn', r.reason);
      else showNotice({ id: 'add', kind: 'info', needsAction: true, dismiss: () => hideNotice('add'),
        text: `Sign in to '${r.name}' in the new Claude window. Rename it afterwards to give it a better name.` });
      await show(r.id!);
      if (r.pickNeeded) setStep('pick');
      else close();
    } catch (e) {
      setError(failureText(e));
      setStep('failed');
    }
  };
  useEffect(() => void add(), []);

  if (step === 'ask') return <RoutingQuestion onAnswer={(yes) => void add(yes)} onClose={close} />;
  if (step === 'pick') return <PickHint onClose={close} />;
  return (
    <Dialog title="Add account" onClose={close} actions={<Cancel />}>
      {step === 'failed' ? <Refusal text={error} retry={() => void add()} /> : <p role="status">Adding an account…</p>}
    </Dialog>
  );
}

function Confirm({ title, action, danger, errorBelow, profile, run, children }: {
  title: string;
  action: string;
  danger?: boolean;
  /** The refusal goes under the field it is about, not over it. */
  errorBelow?: boolean;
  profile: ShellProfile;
  /** Null when done, else why not; a text alone offers Retry, inal does not: the same input would be refused again. */
  run: () => Promise<string | { final: string } | null>;
  children: ComponentChildren;
}) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | { final: string }>('');
  const go = async () => {
    if (busy) return;
    setBusy(true);
    setError('');
    try {
      const refused = await run();
      if (refused === null) close();
      else setError(refused);
    } catch (e) {
      setError(failureText(e));
    } finally {
      setBusy(false);
    }
  };
  const refusal = error && (typeof error === 'string' ? <Refusal text={error} retry={() => void go()} /> : <Refusal text={error.final} />);
  return (
    <Dialog
      title={`${title} · ${profile.name}`}
      onClose={close}
      actions={
        <>
          <Cancel />
          <button type="button" class={`btn ${danger ? 'dng' : 'pri'}`} aria-disabled={busy || undefined} onClick={() => void go()}>
            {action}
          </button>
        </>
      }
    >
      {!errorBelow && refusal}
      <form
        onSubmit={(e) => {
          e.preventDefault();
          void go();
        }}
      >
        {children}
      </form>
      {errorBelow && refusal}
    </Dialog>
  );
}

function Rename({ profile }: { profile: ShellProfile }) {
  const [name, setName] = useState(profile.name);
  const run = async () => {
    if (name === profile.name) return null;
    const claude = profile.harness === 'claude';
    const r = await call(claude ? 'profile.rename' : `${profile.harness as 'codex' | 'agy'}.rename`, { profileId: profile.id, name });
    if (r.status === 'refused') return { final: r.reason ?? 'Could not rename.' };
    if (r.status !== 'done') return r.reason ?? 'Could not rename.';
    tell('rename', 'ok', `Renamed '${profile.name}' to '${name}'.`);
    // a page of another harness stays selected: only the lists are read again
    await (claude ? show(profile.id) : refresh());
    return null;
  };
  return (
    <Confirm title="Rename" action="Rename" errorBelow profile={profile} run={run}>
      <label class="fld">
        <span>New name for “{profile.name}”. Its sign-in and data stay as they are.</span>
        <input type="text" value={name} maxLength={40} autofocus onInput={(e) => setName(e.currentTarget.value)} onFocus={(e) => e.currentTarget.select()} />
      </label>
    </Confirm>
  );
}

function Delete({ profile }: { profile: ShellProfile }) {
  const agy = profile.harness === 'agy';
  const run = async () => {
    const r = await call(agy ? 'agy.remove' : 'profile.delete', { profileId: profile.id });
    if (r.status === 'running') return `Close ${profile.name} first. It is running.`;
    if (r.status !== 'done') return r.reason ?? 'Could not delete.';
    tell('delete', 'ok', `Deleted '${profile.name}'.`);
    if (agy) {
      await refresh();
      selected.value = 'agy|app';
    } else await show('Default');
    return null;
  };
  return (
    <Confirm title="Delete" action="Delete" danger profile={profile} run={run}>
      <p>
        {agy
          ? `Delete the “${profile.name}” Antigravity account? Its folder with its chats and saved sign-in on this computer is removed. Your main Antigravity is untouched.`
          : `Delete the “${profile.name}” profile and sign that account out on this computer? Its folder, saved login and shortcuts are removed. Your other profiles are untouched.`}
      </p>
    </Confirm>
  );
}

// Ctrl+N anywhere; F2 and Del only on the profile list, where they mean the selected profile (Del: not Codex)
function onKey(e: KeyboardEvent) {
  if (profileDialog.value || document.querySelector('dialog[open]')) return;
  if (e.ctrlKey && e.key.toLowerCase() === 'n') {
    e.preventDefault();
    addAccount();
    return;
  }
  if (!(e.target as Element).closest?.('.pr')) return;
  const p = profiles.value.find((x) => x.key === selected.value);
  if (!p) return;
  const agy = p.harness === 'agy';
  if (e.key === 'F2' && (!agy || p.can?.rename)) renameProfile(p);
  else if (e.key === 'Delete' && (p.harness === 'claude' ? !p.isOriginal : agy && p.can?.remove && !p.running)) deleteProfile(p);
}

export function ProfileDialogs() {
  useEffect(() => {
    addEventListener('keydown', onKey);
    return () => removeEventListener('keydown', onKey);
  }, []);
  const d = profileDialog.value;
  if (!d) return null;
  if (d.kind === 'add') return <Add />;
  return d.kind === 'rename' ? <Rename profile={d.profile} /> : <Delete profile={d.profile} />;
}
