# Managed .NET hosting

Use this profile for one .NET 10 process behind a loopback HTTPS reverse proxy. It uses SQLite, process-local SignalR and in-memory rate counters. Restarts reset those counters. Keep the default PostgreSQL and Redis profile for multiple instances. Changing profiles does not copy any data.

## First deployment

1. Publish with `dotnet publish src/Tuesday.Web -c Release -r linux-x64 --self-contained false -o ../release-host`. Package the published files at the archive root, including the native SQLite library and wwwroot. Exclude environment settings, credentials, databases and debug symbols.
2. Use the hosting control panel's private Production settings. Set `SingleHost:Enabled` to true, `AllowedHosts` to the site domain and local probe hosts, and separate random secrets for `IdentityServer:ClientSecret` and `IdentityServer:SigningCertificatePassword`. Keep HTTPS enabled and forward the original protocol. Enable WebSockets.
3. The directory layout `app/releases/<version>` uses `app/shared/tuesday` for state. Otherwise set `SingleHost:DataDirectory` to an absolute private, persistent, writable directory outside the release and all web roots.
4. Only on a new empty installation, set `SingleHost:Initialize` to true and start the release. Confirm both readiness checks pass. Then set it to false, supply `Bootstrap:AdminEmail` and `Bootstrap:AdminPassword` and restart. Sign in, remove both bootstrap values and restart again. Keep the identity secrets unchanged. Verify sign-in, change the admin password and enrol an authenticator through Account security.

## Updates and recovery

* Leave initialization disabled. A missing database or signing certificate should halt startup. Investigate the mount and restore missing state before resuming.
* Keep encrypted off-host backups of the private directory and store the production settings securely. Stop writes for a consistent snapshot of the database, SQLite sidecar files, signing certificate and uploaded files. The database contains the data protection key ring. Verify a restore in isolation before onboarding company data. Plan certificate rotation before its three-year expiry.
* SQLite schema version 1 uses a separate initialization path. For model changes, add a versioned SQLite upgrade and test it on a backup before publishing. PostgreSQL migrations do not run on this profile.
* Check HTTPS, the redirect to sign-in for unauthenticated requests, both dependencies at `/health/ready`, an authenticated page, WebSocket connectivity and persistence across releases. Roll back to the previous release only when its schema is compatible.
* Configure the production Hermes endpoint and external providers separately. Do not copy local test credentials or development seed data into production.
