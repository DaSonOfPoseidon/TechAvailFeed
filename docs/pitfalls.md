# Pitfalls

Classes of bug that reviews have caught here. Check every change against them, and add an entry when a review finds a new class.

- **Classifying a rounded double.** `Math.Round(share * 100)` on a ratio like 29/200 sees 14.499…, not 14.5, so a
  cell shown as 15% can be classified below 15%. When a rule must match a displayed rounded value, round the exact
  integers (`(200 * free + bookable) / (2 * bookable)`), not the double.

- **Cloudflare caches by file extension.** A URL ending in `.xlsx` (or another static-looking extension) is cached
  at the edge unless the response says otherwise, so an export can go stale behind the tunnel while localhost looks
  fine. Everything under `/api` sends `Cache-Control: no-store`; keep it that way for new routes.

- **Clipping a container hides its focus ring.** `overflow: hidden` on an element whose link fills it cuts off the
  global `:focus-visible` outline, so keyboard users lose the focus indicator. Round or shape decorations themselves
  instead of clipping their container (calendar level bar, #32).

- **Install rules applied to trouble calls.** Install has no Sunday booking windows, but TC shifts and tickets
  run every day. A rule that drops or zeroes a day because nothing happens then has to hold for the TC calendar
  and for tickets too, or depend on the data rather than the date (the Trends Sunday filter, #34).

- **Dropping a renamed region from a mapping.** Reports serve past snapshots too, so an old region name still
  arrives after MBS renames it. Add the old name to `InstallAvailability.Renamed`, or older reports fall into
  Unmapped (#39) and split one territory into two grouped rows (#65). `StatusUpdate.Regions` and
  `InstallAvailability.Areas` list only current names, since the exports print them (#40). Keys for ungrouped rows and
  region filters go through `CurrentName` too (`InRegion` compares current names), or one territory shows under two
  names and an old-name filter drops the current-named techs (#87, #88).

- **Counting a repeated feed row twice.** The feed can send the same row more than once. Anything that counts
  work (jobs, tickets, unassigned demand) dedupes by `(Kind, RefId, StartsAt, EndsAt)` first, as
  `Availability.Windows` does, or one job reads as two (#45).

- **Filtering by range when the dates have gaps.** The capacity export skips an unworked Sunday, so
  `WorkDate <= to` still lets that Sunday's rows in. Filter by the export's date list, not its bounds (#45).

- **Reading missing stats as zero.** A day without a morning plan (`no_morning`) has no `Job`/`Ticket` stats,
  so `?? 0` makes it look empty. Check the status before calling a day empty, or a missing snapshot is
  filtered out instead of shown (#38).

- **Date arithmetic past the last date.** `start=9999-12-31` makes `AddDays` throw, a 500 instead of a 422. Any date
  range built from a caller's `start` goes through `CheckSpan`, which allows for the loops' extra step (#44).

- **Filtering the inputs a rule borrows across.** A region filter picks the cell shown, but lending (#72) takes windows
  from other areas' techs. Hand `InstallAvailability.Build` the techs and work of every region and let it trim the
  shown area, or a filtered export never lends while the unfiltered one does. The same goes for the dates (`Availability.ExportDates`): taken from the filtered techs, a Sunday only another area works drops out of the filtered sheet.

- **Moving a window to a cell nobody shows.** Lending subtracts from the home cell, so the target must have a cell
  (`SecondaryLending.Lend`'s `cells`); otherwise the window leaves its home and appears nowhere.

- **Letting the requested dates decide who takes part.** Deriving a rule's cells from the techs inside the asked range
  makes a day read differently alone (`/calendar/{day}`) than inside a longer range (`/calendar?days=30`), and
  differently from the sheet. Take the set from the whole snapshot (`LentWindows`' `regions`), not from the range (#72).

- **Dropping a constraint by its default name.** A database that went through `0001_baseline`'s `blocks_legacy`
  rename can carry the `blocks` kind check under an auto-numbered name, so `DROP CONSTRAINT blocks_kind_check` misses it
  and the old list stays in force. Find the constraint in `pg_constraint` by what it checks (`0006_business_kinds`).
