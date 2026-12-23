# Marketing Hub

Open /marketing as a member or admin. The MarketingHub migration adds campaigns, creative items, images and review records to PostgreSQL. Back up the database before deployment. These records are separate from older campaign board rows.

1. Create a campaign with a date range, audience, offer and objectives. Spend and budget are in rand. Metrics are cumulative totals entered manually. Saving replaces the old figures.
2. Open the campaign to brief the campaign strategist, SEO specialist, social strategist or content editor. Review the prompt before submitting to Hermes. Use a saved expert response from your private review screen to prefill a new creative. Select the destination campaign and edit the copy before saving. A saved creative becomes visible to the internal team.
3. Create content with a channel, South African date and time and optional PNG or JPEG up to 3 MB. Inspect the saved preview. An item holds one image. Older images remain available to staff in saved revisions. Uploaded bytes retain original metadata, so remove sensitive metadata before uploading.
4. Choose internal review or one existing guest. Guests visit /marketing after signing in. Review access is independent of board grants and exposes the saved creative, channel and time. No review emails are sent. Any internal member can decide an internal review. An assigned partner review requires that guest's decision. Withdraw the request to revoke access before a decision. Previously downloaded copies cannot be recalled.
5. A change request requires feedback. Saving edits returns the content to draft. Review history includes staff-only snapshots from the PartnerWorkspace migration onward. See [partner workspaces](partners.md) for access rules and notifications. After approval, publish on the selected platform and mark the item published in Tuesday. Calendar entries do not dispatch posts.
6. Executive overview shows lifetime campaign spend, leads, spend per lead and clicks divided by impressions. It also shows the company's open and weighted pipeline and monthly wins. Revenue is not attributed to individual campaigns.

Run scripts/test-portal.ps1 for automated tests. Before use with customers, verify your partner identities, test withdrawal with separate signed-in accounts and configure your own Hermes service as described in phase-3.md.
