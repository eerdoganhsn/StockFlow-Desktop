# Security

StockFlow uses ASP.NET Core Identity's versioned password hasher, account activation and lockout, and a session stamp that invalidates changed accounts. The application reloads the current role grants before workflow execution. The WPF client uses its sign-in grant snapshot to show navigation. Sign out and back in to refresh visible navigation after a role change.

Use encrypted SQL Server connections with trusted server certificates. Use a dedicated migration principal and a mapped database user with the supplied runtime role. Prefer Windows authentication where feasible. SQL authentication for runtime should be scoped to the StockFlow database. First-run connection data entered through WPF is encrypted using Windows DPAPI for the current user. Environment-based SQL configuration is intended for short-lived development or administrative sessions.

A direct SQL-connected client necessarily holds a database identity with the grants required for that client's workflows. Anyone with those credentials can use the granted operations outside WPF. SQL constraints, restricted grants and table-level append permissions reduce risk, but role policy in the desktop application can be bypassed through direct access. Use a service boundary or database-side identity enforcement for a deployment that requires security isolation between workstations.

Application diagnostics omit passwords, connection strings and SQL command values. Audit history stores action identifiers, reference IDs, workstation, correlation and selected before/after data. Use least-privilege administrative credentials and restrict access to SQL Server backups and logs.

The runtime role intentionally excludes database administration and restore. For backup, grant `BACKUP DATABASE` only to a controlled operator principal. SQL Server imposes separate requirements for backup verification. Use a dedicated administrative session and a disposable target for recovery drills.
