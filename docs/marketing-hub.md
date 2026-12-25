# Marketing Hub

Open /marketing as a member or admin. The MarketingHub migration adds campaigns, creative items, images and review records to PostgreSQL. Back up the database before deployment. These records are separate from older campaign board rows.

1. Create a campaign with a date range, audience, offer and objectives. Spend and budget are in rand. Metrics are cumulative totals entered manually. Saving replaces the old figures.
2. Open the campaign to brief the campaign strategist, SEO specialist, social strategist or content editor. Review the prompt before submitting to Hermes. Use a saved expert response from your private review screen to prefill a new creative. Select the destination campaign and edit the copy before saving. A saved creative becomes visible to the internal team.
3. Create content with a channel, South African date and time and optional PNG or JPEG up to 3 MB. Inspect the saved preview. An item holds one image. Older images remain available to staff in saved revisions. Uploaded bytes retain original metadata, so remove sensitive metadata before uploading.
4. Choose internal review or one existing guest. Guests visit /marketing after signing in. Review access is independent of board grants and exposes the saved creative, channel and time. No review emails are sent. Any internal member can decide an internal review. An assigned partner review requires that guest's decision. Withdraw the request to revoke access before a decision. Previously downloaded copies cannot be recalled.
5. A change request requires feedback. Saving edits returns the content to draft. Review history includes staff-only snapshots from the PartnerWorkspace migration onward. See [partner workspaces](partners.md) for access rules and notifications. After approval, queue a supported social post for delivery through Tuesday. Calendar entries do not dispatch posts. [Schedule the approved delivery](integrations.md#scheduled-publishing) for automatic publication.
6. Executive overview shows lifetime campaign spend, leads, spend per lead and clicks divided by impressions. It also shows the company's open and weighted pipeline and monthly wins. Revenue is not attributed to individual campaigns.

Run scripts/test-portal.ps1 for automated tests. Before use with customers, verify your partner identities, test withdrawal with separate signed-in accounts and configure your own Hermes service as described in phase-3.md.

## Publish through Tuesday

1. Open the approved LinkedIn post in **Marketing → Creative studio**. Choose **Queue for LinkedIn**. The saved revision, including its optional image, goes to **Integrations → Outbox**. The agent can also queue this revision through MCP.
2. An admin checks the author, copy, attached image and publication rights in Tuesday. Tick the confirmation and select **Approve & publish**. A profile and company Page are separate destinations. If the account changed, cancel and prepare a fresh request.
3. Tuesday uploads the image through the [LinkedIn Images API](https://learn.microsoft.com/en-us/linkedin/marketing/community-management/shares/images-api) and creates the post through the [Posts API](https://learn.microsoft.com/en-us/linkedin/marketing/community-management/shares/posts-api). Check the outbox result and review history for the returned post ID. A creation receipt does not guarantee feed visibility.
4. If the provider rejects the request, resolve the error in Tuesday and queue again. If the outcome is **Uncertain** or the request stays in **Sending**, do not duplicate the post. Check for an existing publication first.

Older social posts marked manually appear as **Unverified**. If the post never went live, an admin can choose **Restore approval without sending**. Tuesday checks that the previous approved copy and image match and that no unresolved or accepted delivery exists. The correction stays in the review history. Queue the restored revision separately.

## Image studio

An admin needs managed Hermes with model runs enabled and their own [linked ChatGPT account](integrations.md#personal-chatgpt-subscription). Image generation uses Codex regardless of the text model. Access and limits depend on the account.

1. Open **Experts** and choose a marketing expert such as Social strategist. Write a brief and choose **Companion image** to get a medium-quality image with an immediate draft. Leave **Text only** selected for scheduled work. From a saved marketing draft, choose **Create an image from this draft** to edit the visual brief first.
2. For a standalone visual, open **Marketing → Image studio**. Choose the agent, describe the scene, audience, colours and any space needed for a headline. Try “An owner welcoming a new colleague to a sunlit South African studio. Warm editorial photograph, violet accents, space on the left for a heading. No lettering.”
3. Request a square social graphic, landscape slide or portrait cover. Try low quality for a concept and high for final artwork. Actual dimensions and quality can vary. Check the brief before generating. OpenAI receives the visual brief and art direction, including saved instructions for a custom agent. Companion images also use your original request and resulting copy. Omit confidential details.
4. **Generate one image** starts a background job. You can leave and return to your library. If it fails, check your connection and usage before trying again. Tuesday does not automatically retry an interrupted generation.
5. Check any lettering, facts, brand details and people in the preview. **Download image** gives you a PNG or JPEG up to 3 MB for a report, proposal or slide. For marketing, use the post link, review the copy and save. If your editor is already open, choose **Refresh images** and select the result without leaving the draft.

Your library is private to you and your authorised MCP clients. Saving a post copies the image to the team draft and resets approval. Partners only see the copy through assigned reviews. No generation publishes a post.

## Campaign intelligence

Choose **Marketing → Intelligence**, pick a campaign and select **View campaign**. Expand daily sources to check the data behind each rate. [Sample dashboard with simulated data](assets/intelligence.jpg)

Tuesday reads linked wins from Sales. Use daily collection or supply external data through [MCP imports](MCP.md#campaign-intelligence). Publishing access does not collect analytics. Scheduled Hermes experts with campaign context receive weekly signals for up to 12 campaigns ending in the last week or later. Enable pipeline context to include weekly sales. Ask the expert to propose one measurable test for future drafts. Publication still follows the outbox workflow.

## Daily collection

Open **Marketing → Intelligence**, select a campaign, click **View campaign**, then **Manage daily collection**. An administrator connects each source individually. Save and collect queues the first check. Revisit the tab to see its status.

| Source | Setup | What Tuesday counts |
| --- | --- | --- |
| Website | Enable the Google Analytics Data API. Grant the service account GA4 Viewer access. Enter the numeric property ID and exact session campaign name. | Sessions and generate_lead event counts in the property time zone. Confirm event tracking before interpreting zeros. |
| Search | Enable the Search Console API. Give the service account read access. Use the exact site property and canonical HTTPS campaign URL. | Final organic impressions and clicks on that page by Pacific date. |
| Facebook | Page token with read_insights and pages_read_engagement | Page media views and post engagements |
| Instagram | Linked professional account with instagram_manage_insights | Views and total interactions |
| LinkedIn | Organisation with rw_organization_admin and approved API access | Organic impressions and the sum of clicks, likes, comments and shares |

For Google, use [Connect Google](growth.md#google-reporting) to choose properties with OAuth. For the advanced alternative, create a dedicated service account in Google Cloud and paste its JSON key only into the admin form. Tuesday encrypts it with tenant and source specific data protection. Keep the key ring persistent. Disconnect stops future collection and removes the saved configuration. Revoke unused keys in Google Cloud.

For social reporting, enable the integration, select the optional analytics permissions in OAuth settings and sign in again if necessary. Update Meta Business Login configuration separately when applicable. Social requests use UTC day boundaries. Only confirm dedicated accounts. These totals include all account activity for the day. Shared accounts need campaign-specific imports. LinkedIn personal profiles are unsupported.

The worker checks every minute for feeds due at 05:00 SAST. It fills missing campaign dates inside the last 14 reporting days, ending four days ago. Existing rows remain intact. The same cutoff applies to the whole campaign report. Confirm that the campaign dates cover the intended period. Provider errors are retried at the next daily check. After a configuration change save again to request an earlier check.

Tuesday notifies the connecting admin in the portal on a collection error or a relative decline of at least 20% in volume or response rate. A comparison needs 14 days from a consistent source and at least 100 denominator events per week. Scheduled Hermes experts with campaign context receive guidance to propose a revised headline, call to action and test. No publication, spending or schedule changes are authorised by collection.

## Marketing Director

In **Marketing → Intelligence**, select a campaign and open **Marketing Director** as an administrator. A 20% relative decline in channel volume or response rate gets priority when two comparable weeks meet the [collection thresholds](#daily-collection). Check both denominators in Intelligence before deciding what to test.

Tuesday checks the next seven campaign days from tomorrow or the campaign start, skipping dates with same-channel creative or scheduled and paused deliveries, including those in other campaigns. For weekday ranking it uses up to 56 reporting days from one source. Each eligible weekday needs three observations and 100 denominator events. With at least two qualifying weekdays it prefers the available day with the highest pooled response rate. Otherwise it suggests the first available date. Daily reports cannot establish an optimal hour. The proposed 09:00 SAST is an experiment.

**Draft follow-up** sends the campaign brief and most recent accepted example, when available, to the Social Media Manager in Hermes. Review all claims. The optional Codex image is private until you choose to attach it. Review and schedule the new item through Tuesday's existing approval and outbox controls. Existing posts are unchanged.

**Review Monday report template** previews a Monday 08:00 SAST Marketing Director plan. Check the mission, model, permissions and any existing handoff before saving. Saving changes your current plan and can resume a paused plan. Campaign context is selected. Pipeline context is optional and adds linked sales and open deals. Reports appear under **Experts → Approvals**. No plan is started by opening the page.
