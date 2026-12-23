# Marketing and CRM workspace

Open `/workspace` after signing in. Admins and members can create boards. Choose the workspace explicitly, especially when the first workspace in the list is private.

- **Campaigns** groups work by Brief, Production, Review and Live. Use Channel and Budget alongside Owner and Due date.
- **Sales pipeline** groups deals by Lead, Qualified, Proposal, Won and Lost. Use Contact and Deal value. Agree on one currency per board.
- **General** retains Backlog, In progress and Done.

The colored bar counts top-level items in each group. Moving an item between groups changes the distribution on the next page load. Editing its status alone leaves the group unchanged.

## Partner pilot

1. Create a dedicated Shareable board in a workspace whose name can be disclosed. Team members with workspace access can still see it. All board content should be suitable for the partner.
2. As an admin invite a new email as Guest. Viewer has wider access. When email delivery is off, share the one-time invitation link privately. An account already registered in another tenant needs a separate address.
3. Under Partner access choose the guest email, board and Grant view. Review the list of guest views on shareable boards. Select Revoke view to remove one. This leaves other grants and the account intact.
4. Before production, test with a separate guest session, including direct board URLs, search, attachments, notifications and an already-open session after revocation. The dashboard uses existing Tuesday permissions. Revoking access cannot recall previously viewed data.

## Connect Hermes

For the local Docker stack and full test procedure, see [Phase 3](phase-3.md). The gateway must expose /v1/toolsets with all tools disabled.

Use the [Hermes API server guide](https://github.com/NousResearch/hermes-agent/blob/main/apps/docs/content/en/user-guide/features/api-server.md). Provision an isolated Hermes profile and model provider per company. Enable the API server with `API_SERVER_ENABLED=true` and a strong `API_SERVER_KEY`. Disable tools, persistent memory and access to other sessions on the service side. Verify these restrictions before connecting company data. Tuesday's system prompt alone cannot enforce them.

Set these Tuesday server environment variables in a secret store, replacing TENANT_GUID with the tenant ID including hyphens from the tenants table.

```text
Hermes__Tenants__TENANT_GUID__Endpoint=http://127.0.0.1:8642/v1/chat/completions
Hermes__Tenants__TENANT_GUID__ApiKey=REPLACE_WITH_API_SERVER_KEY
```

Restart Tuesday. The loopback example assumes both services share the same network namespace. Use a reachable HTTPS endpoint for a separate host or container. Keep credentials out of source control. The Generate draft button checks local configuration only.

Sign in as an admin or member. Select Sales coach, choose Brief only and enter “Suggest a next step after a first demo.” Check the draft. Repeat with a test board. Tuesday sends the role instructions, brief and optionally the first 30 group names and counts. Avoid confidential data in briefs and group names. Review Hermes and model provider retention settings.

Workspace quick drafts are single-turn requests. The Experts page supports private history and one-time scheduling. A failed request can still have reached the provider. Review before retrying.

## Verification

Run `dotnet build`, `dotnet test tests/Tuesday.Tests.Unit`, `dotnet test tests/Tuesday.Tests.Isolation` and `dotnet test tests/Tuesday.Tests.Integration --filter "FullyQualifiedName~HermesTests|FullyQualifiedName~ExpertDeskTests"`. The last test uses a fake HTTP handler. Run the full integration suite with the project's PostgreSQL and Redis services before deployment.

## Experts and CRM pilot

The PortalRecords migration adds four tables at startup. Back up the database and verify migration on staging before deploying. The app needs a running web process for scheduled tasks.

- Open /crm as an admin or member. Company profiles, contacts and logged interactions are shared across these roles within one tenant. Search by company, contact or email. Click a contact for their history. Email entries are manual notes. No mailbox is connected.
- Open /experts for a private conversation per specialist. The latest 100 requests are shown. Each new request reuses the last submitted guidance by default. The service sends up to four recent reviewed or pending drafts and their briefs to Hermes, including approved edits. CRM records are never attached automatically. Dismissing hides a draft from future context but retains the record. Guidance is independent of dismissal.
- Set an optional future UTC date and time for a single run. The worker polls every 30 seconds for configured tenants and checks membership before generation. Scheduled requests use the saved brief and guidance with history available at execution time. Open the entry to cancel before execution. Refresh to see results. Failed jobs require manual resubmission.
- Review, edit and approve your own draft. Eligible boards require edit access, a group, no explicit board grants and a non-shareable type. Approval publishes an item with an update to the first group. Everyone with board access may read the approved text. No outbound messages are sent. The review step governs Tuesday board writes only. Keep Hermes tools disabled independently.
- Before live use, define retention for CRM and conversation data, verify tenant isolation on PostgreSQL, and validate live Hermes requests against non-sensitive fixtures.