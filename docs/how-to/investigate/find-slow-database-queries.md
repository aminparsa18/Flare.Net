# How to find slow database queries

The **Database** view lists the statements your services ran, with how often each ran, how slow it was and how much time it took in total. It reads the database spans Flare already stores. You don't need to change your instrumentation.

Use it for a query that is slow each time it runs. For a fast query that one request runs dozens of times, see [How to find N+1 queries](find-n-plus-one-queries.md).

## Find a slow query

1. Open **Traces**, then the **Database** tab.
2. Pick a time window, from 5 minutes to 24 hours. Optionally pick a service or a database system, or type part of a statement and press Enter.
3. The table starts with the highest **p95**. Click another column to rank by it:
   - **Total time** shows what the database spends most time on. A 5 ms query that runs constantly can matter more than a 2 s report.
   - **Rate** shows the statements that run most often.
   - **Errors** shows the statements that fail most.
4. Click **Slowest trace** to open the trace of the slowest call, with that span selected.

The table shows up to 100 statements. When more match, a note below it says so.

## How statements are grouped

There is one row per service, database system and statement.

- A span is a database span when it carries `db.system.name` (or the older `db.system`).
- The statement is the query text (`db.query.text` or `db.statement`) with string and number literals replaced by `?`. An `IN` list becomes `IN (?)` whatever its length.
- When a span has no query text, Flare uses the operation and table, then the operation alone (`GET` for Redis), then the span name.

If two libraries record the same call, for example an ORM and its database driver, both spans are counted.

With [trace sampling](../../explanation/sampling-clustering-and-cost.md) on, rates, errors, percentiles and total time are estimates for all calls, not only the stored ones.

## Query it from the API

The page calls `POST /api/traces/db-statements`. Every field is optional:

```json
{
  "windowMinutes": 60,
  "service": "orders-api",
  "system": "postgresql",
  "search": "invoices",
  "sortBy": "TotalDuration"
}
```

`sortBy` is `P95` (the default), `TotalDuration`, `CallCount` or `ErrorCount`.
