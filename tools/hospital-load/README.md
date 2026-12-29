# Hospital load test (local only)

`load.mjs` signs in a number of users and has each of them open the busy hospital screens in turn for a set time,
then reports per screen how many requests succeeded or failed and the 50th, 95th and slowest response time.

```
node tools/hospital-load/load.mjs --user <test user> --password-file <file with a "password: ..." line> --users 10 --seconds 60 --out load-report.json
```

Options: `--users` 1-50 (default 10), `--seconds` 10-600 (default 60), `--screens /Hospital,/Hospital/Bills,...`,
`--no-idle` (skip the idle baseline), `--base` (default `https://localhost:7183`).

## Where it runs

- **Only against this machine.** Any address other than `localhost` / `127.0.0.1` is refused before anything is sent.
- **Only against the local database.** The row count reads `CrossBuyDB2` on `localhost` and stops if the server is
  the production one.
- The password is read from a file and never printed. Use a test account, never the owner's or an administrator's.
- One failed sign-in stops the run, so the sign-in throttle (5 failures per name in 15 minutes) is never reached.

## What it writes

The tool itself writes nothing: it only opens screens (GET). No form is posted and no patient record is opened.

The app writes its own rows while it serves the screens, and the tool **measures** them rather than guessing:

1. It counts the rows of every table of the local `CrossBuyDB2`, waits for the same length as the run, and counts
   again. This is what the background services write with nobody using the system.
2. It counts again, runs the load, and counts a last time.
3. The report's `written` lists the tables that grew during the load beyond what they grew while idle.

Measured on 2026-12-29 (10 users, 60 seconds, 711 requests):

| Table | Rows | What they are |
|---|---|---|
| `dbo.AppCache` | 10 | one sign-in session per user (the app's session store) |

Nothing else changed: no patient, clinical, billing or log table grew.

## Cleanup

Nothing needs to be deleted by hand. A session entry lives 8 hours after it was last used (`IdleTimeout` in
`Program.cs`), and the session store removes expired entries by itself, at most 30 minutes later. So the 10 rows are gone
8 hours 30 minutes after the run at the latest.

They are not deleted on the spot because their rows cannot be told apart from the sessions of the people using the
system at the same time; deleting those would sign them out.

If `written` ever lists any other table, look at its rows before anything else. A scheduled job can land inside the
load window by chance: on the second run (below) `dbo.IntegrityCheckRuns` grew by 14 and `dbo.Notifications` by 1, and
every one of those rows was the nightly integrity check (`Source = Scheduled`, one row per company, and its
notification), not the load. If the rows are not a scheduled job's, stop: a screen in the list has started writing on a
GET, and that is a fault to fix, not data to clean up.

## Result, 2026-12-29 (10 users for 60 seconds, local machine)

| Screen | Requests | Failed | 50% (ms) | 95% (ms) | Slowest (ms) |
|---|---|---|---|---|---|
| Hospital home | 80 | 0 | 326 | 419 | 549 |
| Dashboard | 78 | 0 | 740 | 958 | 1094 |
| Emergency | 79 | 0 | 428 | 593 | 635 |
| Nursing station | 78 | 0 | 458 | 642 | 729 |
| Appointments | 79 | 0 | 310 | 389 | 485 |
| **Bills** | 80 | 0 | **4486** | **5166** | **5349** |
| Downtime copies | 80 | 0 | 449 | 602 | 723 |
| Digital maturity (EMRAM) | 79 | 0 | 348 | 459 | 506 |
| Front desk board | 78 | 0 | 82 | 130 | 154 |

11.8 requests a second; no failures. Every screen stays under about one second except **Bills**: about 0.6 s for two users
and 4.5 s for ten. The bills page computed every bill in full (`BillAsync`, about 12-15 queries each) for up to the latest
300 bills, only to fill its four summary boxes, and its table (`Bills/Data`) did the same for every page. With 125 bills
that was close to 2,000 queries each time.

**Fixed the same day.** The list now reads what every bill reads the same way (lines, payments, charity, credit notes,
settings, currency, price list) once for all its bills, and still computes each bill through the one copy of the
arithmetic (`BillCoreAsync`). Proof that nothing changed: the 125 rows of the table (all, open, closed) and the four boxes
were captured before and after, and are identical. Second run, same conditions:

| Screen | Requests | Failed | 50% (ms) | 95% (ms) | Slowest (ms) |
|---|---|---|---|---|---|
| Hospital home | 130 | 0 | 317 | 430 | 682 |
| Dashboard | 128 | 0 | 718 | 894 | 953 |
| Emergency | 129 | 0 | 401 | 506 | 1211 |
| Nursing station | 130 | 0 | 461 | 578 | 1382 |
| Appointments | 131 | 0 | 326 | 419 | 442 |
| **Bills** | 132 | 0 | **1372** | **1623** | **1759** |
| Downtime copies | 133 | 0 | 509 | 663 | 807 |
| Digital maturity (EMRAM) | 131 | 0 | 367 | 484 | 551 |
| Front desk board | 129 | 0 | 92 | 128 | 253 |

19.6 requests a second (was 11.8), 1,173 requests, no failures. Bills is still the slowest screen: what depends on each
bill itself (running accommodation, the insurer's split) is still read bill by bill. With one user the page takes about
0.15 s (was 0.7 s).
