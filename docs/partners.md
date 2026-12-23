# Partner workspaces

The PartnerWorkspace migration creates the partner tables and adds snapshot fields to creative reviews. Back up PostgreSQL before upgrading. Existing board grants and review assignments remain independent. Previous review events do not gain retroactive snapshots.

## Onboarding

1. An admin invites each partner employee as a Guest under Workspace. A Viewer has wider team board access and cannot join a partner space.
2. Open Partners, select Add company, then add existing guest accounts. Select campaigns to share. Company access changes are audited. Internal members and admins can work in every partner space in their tenant.
3. Open the workspace and select Branding as an admin. Choose a colour and optionally upload a PNG or JPEG logo up to 1 MB.
4. Verify the space as a guest before uploading customer material. Each assigned guest can see campaign names and dates, the corresponding shared discussions and all files for that partner. Progress bars show calendar time elapsed, not work completed. Campaign budgets, performance and briefs stay internal. A campaign shared with multiple companies has separate discussions for each.
5. Use the shared library for PNG, JPEG and PDF files up to 8 MB each. Team members can remove any file and guests can remove their own uploads. Files are stored in PostgreSQL. Filename, size and signature checks do not scan for malware. Provide scanning and retention controls before accepting untrusted uploads.

## Creative reviews

Under Marketing, request a review from a named guest. The guest receives an in-app notification and can approve or request changes. The requester receives an in-app response. No automatic email is sent. The partner dashboard highlights individual assignments on shared campaigns. The full review inbox also contains independent assignments. Other guests cannot review a colleague's assignment.

Staff can view saved versions, images and feedback on the content page. Retained versions increase database storage. Keep this in mind when setting retention and backup policies.

## Offboarding

Remove the guest from each company under Manage access. This blocks subsequent company file, logo and discussion requests. Separately withdraw outstanding individual creative reviews and revoke any board grants. Prior downloads and pages already displayed cannot be recalled. Unsharing a campaign hides the associated conversation. Re-sharing creates a new conversation. Earlier notes are retained in the database.

Run scripts/test-portal.ps1 to verify the solution using disposable PostgreSQL and Redis services.
