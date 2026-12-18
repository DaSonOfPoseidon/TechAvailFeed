# Feed format

The scheduling system emails one CSV attachment per scheduled run. Headers are matched case-insensitively,
because some exporters upper-case them. A header with a `kind` column selects the **blocks** format below; otherwise the parser
expects the legacy **slots** (pre-computed gaps) format. `tests/fixtures/sample_feed.csv` is a fake example.

## Blocks format

Required columns (`FeedParser.BlockColumns` in `src/TechAvail.Core/Parsing/FeedParser.cs`):

| Column | Meaning |
|---|---|
| `generated_at` | When the query ran (ISO 8601 with offset); used for delivery latency |
| `kind` | `shift`, `shift_tc`, `job`, `ticket`, `time_off`, `job_moved`, `ticket_moved`, `job_unassigned`, `ticket_unassigned`, `job_business`, `ticket_business`, `closed`. `time_off` is sent only for techs with a live schedule in the window. `*_business` is assigned FIELDBUS work, sent only to block its tech's time (no unassigned or moved business rows). `closed` is a company-wide closure (MBS time off linked to no tech, shown as '-All-'): the tech and region are blank, and `ref_id` is the time-off id. It is still accepted, but nothing reads it: a holiday is read from the techs' own time off |
| `work_date` | The schedule date |
| `tech_id`, `tech_name` | Assigned tech (blank for `*_unassigned` and `closed`) |
| `starts_at`, `ends_at` | Local timestamps |
| `ref_id` | Job or ticket ID |
| `status` | Task/ticket status code |
| `region` | Shift: the tech's region. Work: the region the service address geocodes to |
| `skills` | Comma-separated skill codes: a shift's tech's skills, or a job's/ticket's own (`tm_task_skill`/`tr_ticket_skill`; blank until MBS's hourly rules set one) |

Optional columns (`OptionalBlockColumns`), read as blank when absent so older exports still parse:
`department`, `task_type`, `modified_at`, `modified_by`, `enroute_at`, `inprogress_at`, `Pre-Reqs Status`,
`address_issue`, `latitude`, `longitude`, `gps_precision`, `set_region` (the region set on the job or ticket itself in MBS,
by name; `region` is its address's), `incomplete_reason` (the code for why a job wasn't completed; blank reads as
null, like an absent column), `secondary_regions` (shift: the tech's secondary regions, by name, `;`-separated; blank
on work rows; blank reads as null, like an absent column).

The feed never carries address text or customer names: only an `address_issue` flag and coordinates, which
are rounded before being served (see the README's **Coordinates** section).

## Slots format (legacy)

`generated_at`, `work_date`, `tech_id`, `tech_name`, `open_from`, `open_until`, `open_minutes`, `region`, `skills`.
