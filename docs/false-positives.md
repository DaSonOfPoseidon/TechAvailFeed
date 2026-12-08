# False positives

Review findings that were judged wrong, each as one narrow pattern with the reason it's fine. Don't re-raise these.

- **The install sheet's availability note doesn't mention lending.** `CapacityExport.AvailabilityNote` says only
  "the share of … windows that its working techs still have free to book minus unassigned work", by the user's choice
  (2026-12-08). It simplifies on purpose: a borrowing area's share also counts windows lent by other areas' techs,
  and the About sheet's "Availability" definition explains that. Don't ask for a lending clause in the note
  (`fix/availability-note`).
