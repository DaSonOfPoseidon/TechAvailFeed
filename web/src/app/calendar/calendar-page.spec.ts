import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { Capacity, CalendarRange } from '../api/models';
import { CalendarPage, rows } from './calendar-page';
import { utilizationStep } from './utilization';

function cap(free: number, utilization: number | null, bookable = 5): Capacity {
  return {
    techs_on: 1,
    techs_off: 0,
    shift_h: 9,
    available_h: 8,
    booked_h: 8 - free,
    free_h: free,
    bookable_slots: bookable,
    booked_slots: bookable - free,
    free_slots: free,
    jobs: 1,
    tickets: 0,
    unassigned_jobs: 0,
    unassigned_tickets: 0,
    unassigned: 0,
    unassigned_h: 0,
    utilization,
    net_slots: free,
    net_h: free,
  };
}

describe('calendar rows', () => {
  const range: CalendarRange = {
    snapshot: null,
    start: '2026-10-10',
    end: '2026-10-11',
    days: [
      {
        date: '2026-10-10',
        totals: cap(10, 0.4),
        by_region: [
          { ...cap(4, 0.5), region: 'South', secondary_slots: 0 },
          { ...cap(6, 0.2), region: '', secondary_slots: 0 },
        ],
      },
      {
        date: '2026-10-11',
        totals: cap(2, 0.9),
        by_region: [{ ...cap(2, 0.9), region: 'South', secondary_slots: 0 }],
      },
    ],
  };

  it('has a row per region, then the totals, with gaps where a region has no capacity', () => {
    const grid = rows(range);
    expect(grid.map((r) => r.region)).toEqual(['No region', 'South', 'All regions']);
    expect(grid[0].cells[1]).toBeNull();
    expect(grid[0].filter).toBe('(none)');
    expect(grid[1].cells.map((c) => c?.free_slots)).toEqual([4, 2]);
    expect(grid[2].filter).toBeNull();
  });

  it('steps utilisation into the five shades', () => {
    expect([null, 0, 0.29, 0.3, 0.69, 0.84, 0.85, 1.2].map(utilizationStep)).toEqual([
      0, 1, 1, 2, 3, 4, 5, 5,
    ]);
  });
});

@Component({ template: '' })
class Blank {}

describe('calendar page', () => {
  it('asks for grouped rows and opens the day for the area', async () => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: '**', component: Blank }]),
        provideHttpClient(),
        provideHttpClientTesting(),
      ],
    });
    await TestBed.inject(Router).navigateByUrl('/calendar?regions=grouped');
    const page = TestBed.createComponent(CalendarPage);
    TestBed.tick();

    const request = TestBed.inject(HttpTestingController).expectOne(
      (r) => r.url === '/api/v1/calendar',
    );
    expect(request.request.params.get('regions')).toBe('grouped');
    request.flush({
      snapshot: null,
      start: '2026-10-10',
      end: '2026-10-10',
      days: [
        {
          date: '2026-10-10',
          totals: cap(10, 0.4),
          by_region: [{ ...cap(10, 0.4), region: 'Central MO', secondary_slots: 0 }],
        },
      ],
    } satisfies CalendarRange);
    for (let i = 0; i < 5; i++) await Promise.resolve();
    TestBed.tick();

    const cell = (page.nativeElement as HTMLElement).querySelector('a[href*="region="]');
    expect(cell?.getAttribute('href')).toBe(
      '/calendar/2026-10-10?regions=grouped&region=Central%20MO',
    );
  });
});

describe('secondary slots', () => {
  async function render(url: string) {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: '**', component: Blank }]),
        provideHttpClient(),
        provideHttpClientTesting(),
      ],
    });
    await TestBed.inject(Router).navigateByUrl(url);
    const page = TestBed.createComponent(CalendarPage);
    TestBed.tick();
    TestBed.inject(HttpTestingController)
      .expectOne((r) => r.url === '/api/v1/calendar')
      .flush({
        snapshot: null,
        start: '2026-10-10',
        end: '2026-10-10',
        days: [
          {
            date: '2026-10-10',
            totals: cap(3, 0.5, 10),
            by_region: [
              { ...cap(0, 1), region: 'Central MO', secondary_slots: 3 },
              { ...cap(3, 0.4), region: 'South', secondary_slots: 0 },
              // No techs of its own that day: only the borrowed windows.
              { ...cap(0, null, 0), region: 'West', secondary_slots: 2 },
            ],
          },
        ],
      } satisfies CalendarRange);
    for (let i = 0; i < 5; i++) await Promise.resolve();
    TestBed.tick();
    return page;
  }

  const marks = (el: HTMLElement) =>
    [...el.querySelectorAll('td .secondary')].map((e) => e.textContent?.trim());

  const tooltip = (page: { componentInstance: unknown }, cell: object) =>
    (
      page.componentInstance as {
        tooltip(region: string, date: string, cell: object): string;
      }
    ).tooltip('Central MO', '2026-10-10', cell);

  it('shows +N beside the free windows', async () => {
    const el = (await render('/calendar')).nativeElement as HTMLElement;
    // The empty West cell keeps its dash, with the borrowed windows beside it.
    expect(marks(el)).toEqual(['+3', '+2']);
    expect(el.querySelector('.legend .secondary')?.parentElement?.textContent).toContain(
      'secondary region',
    );
  });

  it('ignores an old unit link', async () => {
    const el = (await render('/calendar?unit=jobs')).nativeElement as HTMLElement;
    expect(marks(el)).toEqual(['+3', '+2']);
    expect(el.querySelector('mat-button-toggle-group[aria-label="Show"]')).toBeNull();
  });

  it('names the borrowed slots in the tooltip, since free_slots no longer holds them', async () => {
    const page = await render('/calendar');
    expect(tooltip(page, { ...cap(0, 1), secondary_slots: 3 })).toContain(
      '3 more 2-hour slots lent by techs whose secondary region',
    );
  });

  it('counts slots in the cells and the tooltip, with a dash where nothing is bookable', async () => {
    const page = await render('/calendar');
    const el = page.nativeElement as HTMLElement;
    const free = [...el.querySelectorAll('tbody td .free')].map((c) => c.textContent?.trim());
    expect(free).toEqual(['0', '3', '—', '3']);
    expect(el.querySelector('caption')?.textContent).toContain('Free booking windows');
    const text = tooltip(page, cap(2, 0.6));
    expect(text).toContain('2 free of 5 bookable 2-hour slots (60% booked)');
    expect(text).not.toContain('1-hour');
    expect(text).toContain('Nothing unassigned');
  });

  it('reports the unassigned count the API gives', async () => {
    const page = await render('/calendar');
    const base = { ...cap(2, 0.6), unassigned_jobs: 1, unassigned_tickets: 1 };
    expect(tooltip(page, { ...base, unassigned: 2 })).toContain('1 jobs and 1 tickets unassigned');
    expect(tooltip(page, { ...base, unassigned: 0 })).toContain('Nothing unassigned');
  });

  it('shades a cell by the share of its slots booked', async () => {
    const el = (await render('/calendar')).nativeElement as HTMLElement;
    const steps = [...el.querySelectorAll('tbody td')].map((c) => c.getAttribute('data-step'));
    expect(steps).toEqual(['5', '2', '0', '3']);
  });
});
