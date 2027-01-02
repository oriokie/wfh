# Workforce

Workforce is a departmental planner for leave, remote work, qualified shift coverage and task assignments. Employees can plan leave immediately when staffing and their balance allow it. Formal leave applications and decisions stay in the corporate system.

## Try it locally

Use the .NET 10 SDK. The demo runs on loopback with fictional people and an isolated SQLite file. Run from the solution folder, with no corporate connection string set.

```sh
dotnet restore Wfh.slnx
ASPNETCORE_ENVIRONMENT=Development dotnet run --project Workforce --urls http://127.0.0.1:5219
```

Open [Workforce](http://127.0.0.1:5219). Use the initials menu to switch demo profiles. The demo preserves changes across restarts. For a fresh demo, set `Workforce__LocalDb` to a new SQLite file using `Data Source=/path/to/new.db`. Keep personal data and credentials out of the demo and repository.

| Demo profile | What to try |
|---|---|
| Maya Cole · Employee | Plan leave, book WFH, compare dates, change or cancel a plan, check the inbox and download a calendar. |
| Jo Bell · Clearing supervisor | Draft a roster, pin an assignment, validate and publish. Add a task and confirm the suggested team. |
| Sofia Diaz · Item Processing supervisor | Propose a temporary WFH limit under Requests → Staffing exceptions. |
| Ali Roy · Department manager | Review an exception, assess both units, compare fair access and simulate a revised limit in Outlook. |
| Lee West · Administrator | Configure staff, skills, roles, leave accounts and calendar exceptions. Simulate changes, enter a reason and review audit history. |

## Booking rules

- The Monday–Sunday week allows one WFH day per eligible person. The default department limit is four per day, with three in Clearing and one in Item Processing. Outlook tests whether the actual skills, shifts, bookings and limits permit a place for everyone.
- WFH opens at 09:00 department time, 28 calendar days ahead. Ordinary requests use receipt order. Monday and Friday give first access to people without a competitive day in the preceding eight weeks. A later competitive reservation also prevents booking in reverse order for extra priority. At noon two operating days ahead, remaining places open by frozen score, then receipt order. Queue position is indicative while eligibility changes.
- Leave uses working days. Annual and sick leave can be a morning or afternoon half-day. Multi-day plans reserve all eligible workdays together. **Local leave review defaults to off.** Enable it under Settings → Planning rules → Require local leave review. A pending review holds capacity and balance. A change awaiting review holds the original dates only. Overdue reviews escalate after 48 hours by default.
- A waitlist entry holds no new capacity. Cancellations and amendments rerun eligibility and coverage. A persisted queue worker also handles timed releases, escalations and retries. Notices appear in Requests → Inbox. An emergency records the actual absence and alerts management even when replacement cover is needed.
- A dated staffing exception can change a unit WFH limit within the department ceiling. Late WFH and staffing exceptions require independent review. Publication review is optional. No review authorizes conflicting assignments or relaxes required qualifications.

## Calendar and downloads

Use **Team sheet** for the monthly grid with the same codes as the leave workbook, and **Leave summary** for allowance, carried forward, taken and remaining days. Use **Calendar** to move between week, month, year and list views. Click a date to check cover and inspect work. Filter by scope and status. Employees see personal details and team totals. Supervisors and managers can inspect named schedules within their scope.

Select **Download**, choose the format and period, then **Prepare file**. When it is ready, select the download link.

| Format | Contents |
|---|---|
| Excel month | Overview and the selected month, including every calendar day |
| Excel full year | Overview and twelve month sheets |
| iCalendar (.ics) | Week, month, full year or custom period of up to 366 dates. Includes confirmed WFH and planned leave. Published roles and confirmed tasks are optional. |

The calendar file defaults to personal scope. Import it into a separate calendar and replace the previous import after changes. These are snapshots. Downloads omit leave reasons and categories. The server encrypts temporary copies and expires links after 15 minutes. Anyone who saves a file must protect their copy.

## Build and verify

```sh
dotnet test Wfh.slnx -c Release
cd browser
npm ci
npx playwright install chromium
npm test
```

Use Node 24 for browser tests. Playwright starts a fresh loopback app on port 5218. Set `CHROME_PATH` to use a local Chromium-compatible executable. Run only on disposable synthetic data. The suite changes policies, publishes a roster and records an emergency absence.

The [checks workflow](.github/workflows/checks.yml) runs a second set of integration tests against isolated SQL Server databases. It compares the [installation script](database/001-initial.sql) to the EF model, runs the browser suite against SQL Server, then restores a backup to a separate database and compares reservations and audit history.

## Application layout

- [Domain](Workforce/Domain) defines policy, calendars, competencies, requests, reservations and workflow states.
- [Application](Workforce/Application) owns allocation, staffing, CP-SAT scheduling, configuration, exceptions and exports.
- [Infrastructure](Workforce/Infrastructure) handles EF Core storage, identity, transactional writes, worker recovery and demonstration fixtures.
- [Components](Workforce/Components) contains Blazor views. This is an interactive server application with a single deployment.
- [Tests](Tests) and [browser](browser) cover the business rules, database and real browser interactions.

To host it with Docker, nginx and MariaDB, see the [deployment guide](deploy/README.md).

See [Operations and pilot checklist](OPERATIONS.md) before configuring a corporate environment.
