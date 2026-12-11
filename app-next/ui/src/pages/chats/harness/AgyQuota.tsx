// The quota of an Antigravity account on its page, every group of models. It shows what "Refresh quota" last kept.
import { useEffect, useState } from 'preact/hooks';
import { call } from '../../../bridge';
import type { AgyQuotaResult, QuotaWindow } from '../../../generated/contracts';
import { percent } from '../../../shell/quota';
import { reading, type ShellProfile } from '../../../shell/store';
import { stamp } from '../../../shell/time';

const part = (label: string, w: QuotaWindow | null) =>
  w && `${label} ${percent(w.usedPercent)} used${w.resetsAt ? `, resets ${stamp(new Date(w.resetsAt))}` : ''}`;

export function AgyQuota({ profile }: { profile: ShellProfile }) {
  const [read, setRead] = useState<{ key: string; result: AgyQuotaResult } | null>(null);
  const asking = reading.value.has(profile.key);
  useEffect(() => {
    void call('agy.quota', { profileId: profile.id }).then((result) => setRead({ key: profile.key, result })).catch(() => {});
  }, [profile.key, profile.quota?.capturedAt, asking]);

  const result = read?.key === profile.key ? read.result : null;
  return (
    <div class="aq" role="status">
      {result?.groups.map((g) => (
        <div key={g.name}>
          <b>{g.name}</b> {[part('5h', g.fiveHour), part('week', g.sevenDay)].filter(Boolean).join(' · ')}
        </div>
      ))}
      <div class="at">
        {asking ? 'Reading the quota…' : result?.capturedAt ? `As of ${stamp(new Date(result.capturedAt))}` : 'Quota not read yet. “Refresh quota” asks the agy CLI for it.'}
      </div>
    </div>
  );
}
