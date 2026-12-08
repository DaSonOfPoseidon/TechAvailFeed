import { Interval, TechDetail, WorkRow } from '../api/models';
import { hhmm, minutes } from '../shared/time';

// Positioned in percent of the visible window.
export interface Bar {
  left: number;
  width: number;
  kind: 'shift' | 'off' | 'job' | 'ticket' | 'business' | 'free';
  label: string;
}

export interface Window {
  from: number; // minutes since midnight
  to: number;
}

// Spans work as well as shifts, so work booked outside every shift still shows.
export function windowFor(techs: TechDetail[], date: string): Window {
  let from = 8 * 60;
  let to = 18 * 60;
  for (const tech of techs) {
    for (const s of tech.shifts) {
      from = Math.min(from, clamp(s.start, date));
      to = Math.max(to, clamp(s.end, date));
    }
    for (const w of tech.work) {
      from = Math.min(from, clamp(w.starts_at, date));
      to = Math.max(to, clamp(w.ends_at, date));
    }
  }
  return { from: Math.floor(from / 60) * 60, to: Math.ceil(to / 60) * 60 };
}

// Time off can span days.
function clamp(stamp: string, date: string): number {
  const day = stamp.slice(0, 10);
  return day < date ? 0 : day > date ? 24 * 60 : minutes(stamp);
}

function bar(
  window: Window,
  date: string,
  start: string,
  end: string,
  kind: Bar['kind'],
  label: string,
): Bar | null {
  const from = Math.max(window.from, clamp(start, date));
  const to = Math.min(window.to, clamp(end, date));
  if (to <= from) return null;
  const span = window.to - window.from;
  return {
    left: ((from - window.from) / span) * 100,
    width: ((to - from) / span) * 100,
    kind,
    label,
  };
}

function isBusiness(w: WorkRow): boolean {
  return w.kind.endsWith('_business');
}

function workLabel(w: WorkRow): string {
  const noun = w.kind.startsWith('ticket') ? 'ticket' : 'job';
  const name = isBusiness(w) ? `Business ${noun}` : noun === 'ticket' ? 'Ticket' : 'Job';
  return `${name} ${w.ref_id}: ${w.status}, ${hhmm(w.starts_at)}–${hhmm(w.ends_at)}`;
}

// Back to front.
export function bars(tech: TechDetail, date: string, window: Window): Bar[] {
  const span = (i: Interval) => `${hhmm(i.start)}–${hhmm(i.end)}`;
  return [
    ...tech.shifts.map((s) => bar(window, date, s.start, s.end, 'shift', `Shift ${span(s)}`)),
    ...tech.time_off.map((s) => bar(window, date, s.start, s.end, 'off', `Time off ${span(s)}`)),
    ...tech.free.map((f) =>
      bar(
        window,
        date,
        f.open_from,
        f.open_until,
        'free',
        `Free ${hhmm(f.open_from)}–${hhmm(f.open_until)} (${f.open_minutes} min)`,
      ),
    ),
    ...tech.work.map((w) =>
      bar(
        window,
        date,
        w.starts_at,
        w.ends_at,
        isBusiness(w) ? 'business' : w.kind === 'ticket' ? 'ticket' : 'job',
        workLabel(w),
      ),
    ),
  ].filter((b): b is Bar => b !== null);
}
