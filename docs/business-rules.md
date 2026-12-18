# Business rules

How the rules in `src/TechAvail.Core` read the feed. The code holds the constants; this file holds the
reasoning that spans more than one member. Keep the two in step.

## Availability

`Availability` turns raw calendar blocks into free time, one calendar at a time.

- **Calendars.** A schedule comes as `shift` on the install calendar and `shift_tc` on the TC (trouble call)
  calendar; a dual tech's comes as both. A trouble call blocks a dual tech's install time, but an install
  doesn't block trouble calls.
- **Business work.** Assigned FIELDBUS work arrives as `job_business` and `ticket_business`. It blocks its
  tech's time like the base kind (an install-calendar block; a business ticket also blocks the TC calendar,
  a business job doesn't), with the base kind's not-busy statuses, and shows in the day view and `Booked`
  hours, and takes its booking windows, so the capacity KPIs' booked slots and utilization include it. It is in no job or ticket
  count, outcome, diagnostic, map point, arrival, jeopardy row, filter option or unassigned demand: those pick
  work by kind and skip it.
- **Tech days.** `TechDays` lists every tech and date in the range with a shift on the calendar, or time off.
  The range defaults to the shift dates. A day off counts on every calendar the tech has shifts on; a tech
  with no shifts at all stays on install (as before TC shifts were sent). A tech whose only shifts have no
  region is on no calendar. A day off belongs to the region the tech usually works in.
- **Closed days.** A holiday is entered in MBS as time off on each tech, so the feed doesn't say it is one. A date is
  closed when at least `Availability.ClosedPercent` (90) of its scheduled techs are off, in whole numbers (9 of 10 is
  closed, 8 of 9 is not). A tech counts when it has a shift that day, and is off when it is on time off with nothing
  left to book (`Availability.IsOff`): a tech off from noon, or a day off with no shift, doesn't change the share.
  Each calendar is judged on its own techs, so a day most install techs are off can still show the TC on-call techs.
  `CapacityFor` judges it on every region's techs before any region or skill filter, so a filtered view reads the same
  days as the sheet; a skill whose techs are all off on a normal day still reads No Techs. A closed date reads Closed in
  the install availability sheet (not No Techs, which is PTO), and the Summary has no rows for techs who are off, though
  an active unassigned job in it still gets its row (Available 0), as the job is demand. Whoever works a closed day is on
  call: their area keeps its windows and nothing is lent on that date. The calendar's hours don't change. A `closed` feed
  row (MBS time off linked to no tech) is still parsed and stored, but nothing reads it.
- **Hours.** For one tech's day, available = shift − lunch − time off; booked is the jobs and tickets inside
  it; free is the usable gaps (`FreeSlots`), so today's are clipped to now + the lead time.
  booked + free ≤ available: a gap shorter than `MinMinutes` is neither. The API still serves these hour
  fields (`shift_h`, `available_h`, `booked_h`, `free_h`, `unassigned_h`, `net_h`), but the dashboard shows
  none of them.
- **Booking windows.** The dashboard counts 2-hour booking windows, not hours (every job is two hours).
  - **Bookable** (`BookableWindows`): a window that hasn't started (by the lead time) and lies wholly inside
    the tech's available time, booked or not.
  - **Free** (`FreeWindows`): a bookable window with no work in it. A 1-hour job or a business job takes its whole
    window, and no 1-hour opening is counted.
  - **Booked**: bookable minus free.
  - **Utilization**: booked ÷ bookable, null when nothing is bookable. A tech with available time but no whole
    window (a 1-hour shift) counts no window and is not counted as on.
  - **Net**: free minus the unassigned jobs and tickets, each one whatever its length.
  - **Lent windows** leave the lender's bookable and free together, so the lender's utilization doesn't read them
    as booked; the day's totals still count each at its home.
  - **Trouble calls** run every day, so the TC calendar's Sunday has the weekday windows (`BookingWindows`),
    where the install calendar has none. The window summary uses the same rule.
- **Saturdays.** From `NewSaturdaysFrom`, Saturdays run the weekday schedule (lunch at 12:00, the weekday
  windows without 5 PM). Earlier Saturdays keep lunch at 13:00 and windows at 9, 11, 2 and 4, so past days
  don't change.

## Install availability (VP update)

`InstallAvailability` builds the VP's "Residential Install Availability" sheet, the first sheet of
`capacity.xlsx`.

- It covers 21 days from the start (`Availability.ExportDays`), laid out as three tables, one per seven-day week counted
  from the start date (not the calendar week). Each has its own total, over its own days. A Sunday nobody works is left
  out, so a week usually has six date columns. The exceptions text above them covers only the first two days.
- Availability is the share of an area's bookable booking windows still free (`FreeWindows /
  BookableWindows`). A tech with available time or a bookable window is working, and their share counts even
  when nothing is left, so an all-booked area reads 0%, Full. Share is null when no tech could take work
  (No Techs, Closed). Closed also covers a closed day (see Closed days), where an area with no one working reads Closed
  instead of No Techs.
- Unassigned jobs and tickets use free windows, since each will land in an open slot if one exists. One takes
  the free booking windows overlapping the time it is scheduled for, all from one tech in its area: the tech
  with the most of them free, then the one with the fewest free that day, then by tech id. Longest jobs are
  placed first, then by start and reference. A job with no free window on any tech, or none overlapping (evening,
  Sunday), uses nothing, and a cell can't go below 0 free. Bookable windows are unchanged. Skills aren't matched,
  as in the window summary. Work is counted once per feed row and only on the grid's days.
- The areas are the ones with install techs in the grid's days, so a renamed region leaves no stale row. A
  region-filtered export shows only that region's area, even when it has no techs.
- The API serves the same grouping. `regions=grouped` on `/calendar`, `/calendar/{day}`, `/kpis/capacity` and
  `/kpis/outcomes` keys `by_region` on the area (`AreaFor`), summing the underlying hours and counts and
  recomputing rates from the sums; without it, rows are per territory, under its current name (the capacity rows,
  `/calendar`, `/calendar/{day}`, `/kpis/capacity` and `/kpis/outcomes`). A territory's
  old name (`InstallAvailability.Renamed`) rolls up under its current one, and a `region` filter on either name selects
  both names' rows. A `region` filter takes a territory or an
  area name (`InRegion`): a territory in a group selects only itself, an area selects all of its territories, and an
  unknown name selects nothing. `/filters` lists the `areas` beside `regions`. Arrivals and jeopardy keep their own
  pickers. The dashboard shows areas by default and sends `regions=grouped` from Capacity, Day and Trends; its
  Grouped/MBS regions toggle (`regions=mbs` in the query string) switches to territories and the region dropdown to
  `regions`. The map has the same toggle, which only switches its dropdown (an area name filters the map). The Excel
  exports ignore it.
- The note under the legend lists the booking windows the grid offers: the starts that lie wholly inside some tech's
  available time on the grid's days (`InstallGrid.WindowStarts`), so 5-7 appears only when a tech covers it. Like
  the counts, a window that starts before now plus the lead time is left out, so a late export can drop today's.
- Exceptions text covers the same day and next day. A grid shorter than that speaks only for the days it
  has, and one that doesn't start today names its dates instead of "same day/next day". A day every area is
  Closed (a Sunday, a closed day, or no install techs anywhere) is one exception for all areas.

### Secondary regions

A tech can list other regions it also covers (`TechDay.SecondaryRegions`). The sheet counts the spare windows of such
techs in an area whose own techs are out of them (`SecondaryLending`, after the unassigned work is placed). This
describes a policy: MBS/Atlas books any linked tech, so it isn't how MBS books today. The rule was chosen after a
replay of 296 historic cross-region jobs (2026-12-07).

- **Borrowers** are areas (`AreaFor`, so a secondary region inside a group lends to the whole area) whose own techs are
  all filled or out: Full (0%), No Techs, or Closed on a booking day because no tech is scheduled. A Limited area does
  not borrow, and nothing is lent on a Sunday or a closed day. Borrowers are served in area-name order.
- **Lenders** are tech-days from another area that list the borrower and have free windows left after the placement,
  most spare windows first, then tech id. A lender gives one window at a time (its earliest), and only while its home
  cell is Open and stays Open after the window goes, by the percent it shows. So a small home at exactly 30% gives
  nothing (3/10 would read 22%), but a large one can (45/150 gives 44/149, which still shows 30%). The window moves:
  +1 bookable and free in the borrower, -1 of each at home. An area takes every window its lenders can give, not just
  enough to reach 30%.
- A borrower's unplaced unassigned work is placed on the lent windows first, by the same overlap rule, and uses them.
  They stay bookable but are no longer free.
- The cell records `Borrowed`. Its status follows its percent after lending, like any other cell's: a borrowing cell
  that still rounds to 0% reads Full (red), so a cell never shows 0% in Limited colours. The week Total sums the final
  cells and reads its own percent, and the exceptions use the final statuses.
- Only an area with a row can borrow, since a window lent to any other would leave its home and show nowhere. A region
  filter shows one area, but the grid is built from every area's techs and work (`capacity.xlsx` passes them whole), so
  an area filter shows the same cell as the unfiltered sheet. That includes an area without techs: the unfiltered sheet
  has no row for it, so it cannot borrow, and filtered it shows Closed, unborrowed. A territory filter
  inside a group trims the shown area to that territory's techs and work, as it always has, so its cell can borrow
  where the whole area wouldn't. A lent window's start also joins the note's window list.
- **The calendar** (install only) serves a row's borrowed windows as `secondary_slots` (`InstallAvailability.LentWindows`,
  the same pass as the sheet's `Borrowed`), so a grouped row matches the sheet's cell for that area and date. Its
  cells are the rows: areas when grouped, else territories. A lending row's `free_slots` drops by the windows it gives
  (the sheet's `Given`) and the borrower shows them as `secondary_slots`, so a window appears once; the day's totals
  still count each at its home. A cell with no techs or work that day gets a row for the windows it borrows, and any
  region a shift names can borrow whatever the request filters on, so a day reads the same alone as inside a longer range
  (rows use a territory's current name, so an old feed name borrows on the current one). The sheet lets only areas
  with techs on its own dates borrow, so the two differ for a borrowing area with shifts only on other dates, or none
  left after the skill filter: it has no sheet row, only the calendar lends to it, and the windows it takes change its
  lenders' homes and the counts of any area that borrows after it. The calendar is install only: the TC calendar shows
  no `secondary_slots` (the TC Summary rows do lend). A region filter picks the rows shown
  (inside a group a territory filter also trims that area's techs, as on the sheet), a skill filter narrows the lenders
  too.

## Window summary (Q778)

`WindowSummary` is MBSReporter's Q778 (`region_availability_summary.sql`) on the feed's tech days.

- A tech who is off all shift on a closed day adds no row (see Closed days).
- A window gets a row when a tech is scheduled in it, has free time in it, or unassigned work falls in it.
  One with no tech left over once the unassigned work and any lending are placed reads FULL (see below).
- A tech is scheduled in a window when their shift covers an hour of it that hasn't started (by the lead
  time), and available when a free slot covers an hour of it. An MDU-skilled tech has an MDU opening when a
  free hour starts in the window.
- Unassigned work counts once (the feed can repeat a row), in the first window it overlaps.
- The TC calendar's Sunday uses the weekday windows, as in [Booking windows](#availability).

### Secondary regions in the summary

The same policy as the install sheet's (see [Secondary regions](#secondary-regions)), applied one window at a time. It
diverges from Q778, which counts only a tech's own area. `Net` is `Available + Secondary - Lent - Unassigned`.

- **Borrowers** are rows with `Net` of 0 or less before any lending, whether the area has no techs left or more
  unassigned work than techs. A row above 0 borrows nothing, and only a row that exists can borrow, since a tech
  lent to any other would leave its home and show nowhere. Borrowers go in area-name order.
- **Lenders** are techs free in that window (the same test as `Available`) whose secondary regions map to the area
  (`AreaFor`), from another area whose own row had `Net` above 0, and only while that row's `Net` stays above 0 after
  the loan. A borrower takes every tech its lenders can give, lowest tech id first. A tech lends once per window.
- `Secondary` counts the techs a row borrowed; `Lent` those its own techs gave away, so a tech counts in one row only.
  A lent tech takes its MDU opening with it: the borrower's MDU column counts it and the lender's no longer does.
- Nothing is lent on a closed date (see [Closed days](#availability)), so its rows have `Secondary` and `Lent` of 0, as on the install sheet.
- A row with `Net` of 0 or less after lending reads FULL (red), as the install sheet's cells follow their percent.
- A region filter shows one area's rows, but the lending uses every area's techs and work (the controller hands in
  all of them, and the dates come from them too), so an area filter shows the same rows as the unfiltered sheet. A territory filter inside a group trims
  the shown area to that territory's techs and work, as on the install sheet, so its rows can borrow where the whole
  area wouldn't.

## Outcomes

`Outcomes` records what happened to the work planned for each day.

- The morning plan is the first snapshot in [06:00, 07:00) local. Without one the day has no plan; never
  guess.
- Checkpoints d0, d1 and d2 are the last snapshot before the midnight that ends the plan day, the next day
  and the day after. Before a boundary has passed, its checkpoint is the latest snapshot: the outcome so far.
- A day is final once d2 has ended; it is then written once (`outcome_days`, `job_outcomes`) and never
  recomputed.
- A job pulled from the plan day (canceled, unscheduled or rescheduled by d0) is split by how far the tech
  got that day, read from the status trace.
- The incomplete code (`IncompleteReasons`) says where a job was lost and who owns it: `CX_`/`SX_` canceled,
  `CR_`/`SR_` rescheduled, `CU_`/`SU_` unscheduled; `C` is the customer, `S` Socket. Any other value, including
  free text and deactivated codes, is not recognized. Precedence at each checkpoint: completed, then a canceled
  status (`U` or `X`), then the code, which decides the bucket only for a job with status `N` or one the
  position rules call unscheduled (no start and not handed off). Otherwise the existing position rules apply
  (handed off, unscheduled, rescheduled, unassigned, open), so a handed-off job that is not new stays handed
  off. MBS can leave a code on a job that was rebooked, so an active (`A`) job on its plan day stays open.
  Tickets ignore the code.
- A pulled job counts toward customer or Socket only when its d0 code names the bucket it ended in; otherwise
  it is "no reason", as is a day finalized before the reason was stored.

## Arrivals (Q851)

`Arrivals` rebuilds MBSReporter's on-time arrival report (`first_job_arrival_Q851`) from feed snapshots: the
8:00 jobs as of the 8:15 run, the day so far, and a past day's completed jobs.

- The 8:15 run is the first snapshot generated in [08:15, 09:00).
- One row per tech with an 8:00 job. As in Q851, the arrival is the tech's first In Progress mark on any of
  the day's jobs (techs swap job order), and its En Route mark is that job's. Without an arrival, the En Route
  mark is the 8:00 job's, else the latest on a job still En Route.
- A trace mark counts only on the report day and once it had happened, because the feed sends the latest
  mark from the last two days.

## Jeopardy and the status update

- A job is in jeopardy (JIJ) once it still isn't complete `Jeopardy.Lead` (30 minutes) before its scheduled
  end. The population is the arrival report's: FIELD/TC work that was or is being worked.
- `StatusUpdate` builds the VP's status update (10 AM, 1 PM, 3 PM and 5 PM): Green/Yellow/Red per region and
  the areas and techs behind it. The feed's region is the VP's area; `Regions` groups the areas the way
  MBSReporter's multiregion rules do.
- A region with no concerns is Green, one with up to `YellowMax` (2) is Yellow, and one with more is Red.
- A tech is a concern for a job running past its end that holds up their next one, then for jobs in jeopardy
  that reason doesn't already cover. An area is a concern when a slot that isn't over holds more open jobs
  than techs assigned to them (an unassigned job brings no tech).
