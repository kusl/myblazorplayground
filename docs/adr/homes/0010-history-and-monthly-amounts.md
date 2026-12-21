# 0010 Edit history and monthly amounts

Status: accepted

- Every saved detail is its own immutable `fact` entry in `nest_entry` (ADR 0007), so an old price is never lost. The home page shows them under History, below the comments, newest first: one item per entry with its time and each field it changed, as "set to", "old → new" or "cleared (was …)". An entry that changes nothing is left out.
- History is computed when a home is resolved, the same way in C# (`ListingIndex`, for the prerender) and JavaScript (`merge.js`). `tests/fixtures/nest/listings.json` pins both.
- Property taxes and home insurance are entered per month (`tax`, `insurance`), next to HOA per month, because Redfin shows them that way and multiplying by hand is error prone.
- Old `taxes` (per year) entries are not rewritten: browsers hold copies of every entry and the database rows must keep matching them. Instead `taxes` is a replaced field: never shown in the form, still valid in entries, and read as `tax` = yearly ÷ 12, rounded half up to whole dollars. The newest of either wins. History shows the yearly amount that was entered next to the monthly one.
