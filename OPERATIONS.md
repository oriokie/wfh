# Operations and pilot checklist

## Corporate setup

To run on a Linux host with Docker, nginx and MariaDB, follow the [deployment guide](deploy/README.md). The steps below describe a SQL Server installation.

1. Build and test the selected revision. Publish the application with `dotnet publish Workforce -c Release -o ./publish`. Run the native solver smoke test on the intended operating system and architecture. Use a dedicated service identity.
2. Create an empty SQL Server database. Apply [001-initial.sql](database/001-initial.sql) once with a migration identity, for example `sqlcmd -S "$SERVER" -d "$DATABASE" -E -b -i database/001-initial.sql` when using integrated authentication. On failure, diagnose the reported batch and retry against a clean staging database. The script creates tables and indexes. It does not upgrade earlier installations. Subsequent schema changes need a new migration.
3. Use a separate runtime database principal with only the required read and write grants. Give audit history SELECT and INSERT only. Restrict direct access to the database and backups. Use encrypted SQL transport with certificate validation. Keep secrets and real data outside source control.
4. Configure an Entra web app for the tenant, with HTTPS callback paths `/signin-oidc` and `/signout-callback-oidc`. Assign authorized users. Map their tenant object IDs under Settings → People. Corporate mode checks tenant and object identity, then resolves active app membership. Roles in the app determine permissions. Use the organization's secret store for all credentials.
5. Terminate TLS at the application or a trusted ingress configured for HTTPS, the external host and WebSockets. Set allowed hosts. Keep the data protection key ring persistent and access-controlled, encrypted at rest and shared across instances. Configure session affinity for interactive server connections. Losing keys invalidates cookies and outstanding encrypted downloads.
6. Start the first instance with the initial administrator's object ID. Remove the bootstrap value after the account exists. Both initial units start inactive. There are no corporate leave allocations, employee schedules or operational role assignments until an administrator enters them.

| Environment setting | Purpose |
|---|---|
| ASPNETCORE_ENVIRONMENT | Production |
| Workforce__Demo | false. Demo profiles require Development and a demo database. Never proxy a demo service. |
| Workforce__Database | SqlServer (default) or MariaDb, version 10.6 or later |
| ConnectionStrings__Workforce | Dedicated connection string for that server with an explicit database |
| Workforce__EmailSignIn | true to allow email and password sign-in. Off by default. Entra settings are then optional. |
| Workforce__PublicUrl | External HTTPS address, used in links from `--sign-in-link` |
| Entra__TenantId | Directory GUID |
| Entra__ClientId | Web app client ID |
| Entra__ClientSecret | Credential supplied by the secret store |
| Workforce__FirstAdmin | Entra object ID or email address of the initial administrator, used for an empty database only |
| Workforce__ReadOnly | true to pause new decisions, queue processing and download access. Apply to every instance. |

## Configure and reconcile

Set the department time zone before creating work. UTC is the initial setting. Enter the authorized corporate HTTPS leave link, working days, staffing minima, absence ceilings, holidays, roles, incompatibilities, employee skills, qualification expiry, work intervals and daily workload limits. Use a supervisor per unit and an independent manager for exception decisions. Assign a second manager if manager-authored schedules require independent publication review.

Each leave account is a person, type and calendar year with a source date and gross planning allocation. To import a net corporate balance, add back only the matched days already deducted by both systems. Save the source reference with the change. Review emergency absences separately in the corporate system. Never add diagnoses, personal circumstances or credentials to reasons, task titles or notices. This version uses whole leave days, same-day operational intervals, employee-level skill expiry and manual balance reconciliation.

Simulate changes before applying them. Record a reason and verify the resulting policy version. Load both units before opening the pilot. Compare Outlook with a supervisor's independent schedule and review shortages before accepting live bookings. Existing reservations, pending reviews and published work must be reconciled before changing their underlying constraints.

## Monitor and recover

- Monitor `/health/live` for process availability and `/health/ready` for database readiness. Startup includes a native solver check. Verify sign-in separately. Monitor errors, decision latency, database growth, repeated failed jobs and the age of waiting commands, pending reviews and queued exports. Notices are in-app. Keep a named duty manager and an urgent channel available outside this planner.
- Commands use ordered database receipts, a revision check and transactional writes. Claims enforce one booking per day and one remote day per Monday-based week. Notifications and audit entries commit with the decision. The queue checks outstanding requests at startup and every 20 seconds. Export generation uses renewable work through a three-minute claim timeout and deletes expired files. Check a request's status before retrying an interrupted action.
- If safety is in doubt, stop incoming writes, restart all instances with the read-only setting and notify operations. Use the previous process while investigating. Preserve logs, audit history and the affected revision. Recheck actual attendance, all open requests, qualifications, assignments and staffing before enabling writes again. Use a compatible build for rollback.
- Arrange SQL full and transaction log backups, protected key backups, off-site copies and a retention schedule with the data owner. Restore into a separate database with application traffic and workers isolated. Run integrity checks. Compare claim counts and keys, policy versions, audits, notices, live holds and published work. Reconcile any events since the restore point before switching traffic. Measure the recovery time against the organization's target.
- Audit history persists in SQL. The admin screen searches the newest 500 entries. Temporary exports expire after 15 minutes. Set an authorized retention policy for the other records and include backups and legal holds. There is no automatic deletion of personnel or audit history.

## Release checks

The automated suite uses fictional data. To repeat the SQL integration suite locally, use a disposable SQL Server instance with permission to create and drop isolated test databases. Supply `WORKFORCE_TEST_SQL` and run `dotnet test Wfh.slnx -c Release --filter 'FullyQualifiedName~StoreTests|FullyQualifiedName~DecisionIntegrationTests'`. Browser tests modify the configured demo database. Leave the corporate connection string unset for local browser work.

Before a live pilot, verify tenant sign-in and logout, denied and revoked access, local time and holiday behavior, leave allocations, review routes and the official link. Import a representative calendar in the managed desktop client, open both workbook periods and verify accessibility using the organization's supported assistive technology. Load-test the intended team size and booking peak. The application reads a department-wide planning snapshot, so measure memory, SQL latency and solver time at the intended volume. Rehearse recovery with the production topology and key custody process before obtaining operational sign-off.
