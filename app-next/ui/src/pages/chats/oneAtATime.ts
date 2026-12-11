/**
 * One run per key at a time. A call during a run is dropped, unless something changed since that run started reading
 * (<paramref>changed</paramref>): then exactly one more run follows it.
 */
export function oneAtATime(run: (key: string) => Promise<void>) {
  const running = new Set<string>();
  const again = new Set<string>();
  return async (key: string, changed = false) => {
    if (running.has(key)) {
      if (changed) again.add(key);
      return;
    }
    running.add(key);
    try {
      do {
        again.delete(key);
        await run(key);
      } while (again.has(key));
    } finally {
      running.delete(key);
    }
  };
}
