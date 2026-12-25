# Growth Director

Open **Executive → CEO overview → Growth Director** or visit `/growth` as an administrator. [View a sample dashboard](assets/growth.jpg).

## Google reporting

Open **Integrations → Google reporting** as an administrator. Only the initial company setup needs a Google Cloud web client.

1. Enable Google Analytics Admin API, Google Analytics Data API and Google Search Console API in the [API Library](https://console.cloud.google.com/apis/library).
2. Configure the consent screen and add the Analytics and Search Console read-only scopes shown in Tuesday. Add your test users if your app is in testing.
3. Create a [Web application client](https://console.cloud.google.com/auth/clients). Copy the exact redirect URI from the portal into its authorised redirect URIs. On the hosted Tuesday instance this is `https://tuesday.adminsoftware.co.za/integrations/oauth/GoogleReports/callback`.
4. Save the client ID and secret in the portal. Keep the secret out of email, chat and source control.
5. Choose **Connect Google**. Select your reporting account and approve both services. Select a campaign and service, then choose a property and confirm the filter. Save each feed separately. Use the same connection across campaigns.
6. Check **Growth & SEO** after collection. If a property is missing, check its permissions and API settings. Use **Reconnect Google** if consent expired or only one service was approved.

Tuesday uses [Google web server OAuth](https://developers.google.com/identity/protocols/oauth2/web-server) and saves encrypted refresh credentials per company and admin. [GA4 properties](https://developers.google.com/analytics/devguides/config/admin/v1/rest/v1beta/accountSummaries/list) and [Search Console sites](https://developers.google.com/webmaster-tools/v1/sites/list) are loaded from Google. Replacing a feed explicitly changes its source. Switching accounts does not redirect existing feeds to another identity. Disconnect reporting removes the local grant and leaves history intact. Remove app access in Google separately if desired. Gmail sending is independent.

## Growth & SEO Director

Open **Command centre → Growth & SEO** as an administrator. Each active campaign has two setup links.

1. Under **GA4 setup**, use the property ID and exact session campaign name. Tuesday compares sessions with `generate_lead` events. Several events can come from one visitor.
2. Under **Search Console setup**, enter the property and canonical HTTPS page. Use the Google connection above or expand the advanced service account option for a dedicated key. The two sources measure different audiences.
3. Create a **Competitor** knowledge entry per brand. Use its name alone as the title, with at least three characters. Approve the entry and enable agent use. The dashboard shows case-insensitive substring matches in your own search terms. This does not measure competitors’ traffic or positions. The separate HR For I.T source watch shows checks for your own monitored pages.
4. Enable a daily mode under **Daily briefing settings**. Collection starts at 05:00 SAST. Daily reviews from 07:00 store up to 30 days of decisions. The current priorities appear in Growth, the Orchestrator and `tuesday_growth_report`. Pausing plans or briefings prevents new decisions. The live dashboard remains available.

The Director checks for website losses first, then search losses. It uses two complete seven-day periods from one source with at least 100 sessions or impressions each. A fall of 20% in volume or response rate triggers a recovery recommendation. Otherwise it checks ranking opportunities and competitor mentions. It updates priorities automatically. Website edits, ad spending and publication stay under your control.

Search terms cover up to 14 reporting days ending four days ago, within campaign dates. Tuesday requests up to 1,000 rows per page, retains the 100 with most impressions inside the protected feed and displays up to 12, prioritising opportunities. Google may omit terms. A term needs 100 impressions and average position 4–15 or a top-three position with CTR below 3%. Stale snapshots are excluded. Raw terms stay out of the decision history and AI handoffs.

![Sample SEO dashboard](assets/seo.jpg)

## Choose a daily mode

- **Off** keeps the live report available on demand. This is the default.
- **Daily briefing** creates an in-app summary for the admin who saved the settings.
- **Briefing and drafts** also prepares internal social copy for eligible declines. Select one to five daily attempts. Review the drafts in Marketing. Existing approval, scheduling and publishing permissions still apply.

The worker checks every five minutes from 07:00 South African time. Enabling automation later in the day allows a same-day run. Saving again cannot trigger a second run that day. If the owner loses admin access, another admin must save the settings to take over.

## How to interpret the findings

The report prioritises neglected sales deals and checks active campaigns and those ended within the last 14 days. Connect daily analytics in Marketing or record verified results. Website conversions use leads per session. Search uses clicks per impression. Social channels use engagements per impression or view. Missing data appears as a tracking issue.

Comparisons require two complete seven-day periods from one source with at least 100 units of volume in each week. Campaigns with automatic collection allow four days of reporting lag. Others end yesterday. A drop of at least 20% in volume or response rate triggers a decline. Channel-level results cannot establish which post caused a change.

Automatic drafting requires an active campaign, a free date, current launch evidence where relevant, and no unpublished content for the same campaign and channel. The Marketing Director rechecks the plan before saving. Drafts remain internal. Sales, search and website findings link to review screens.

## Usage controls

In **CEO overview → Targets & controls**, pause plans or follow-ups to stop automatic growth drafts. Pause briefings to suppress the daily summary. Set the text rate and monthly budget to restrict automatic growth attempts by estimated activity cost. Set an image rate if images have been completed this month. Missing required rates prevent drafting when a budget is configured.

Each attempt is reserved before generation, including failures. Estimates use current rates and recorded activity, not provider billing. The monthly check applies to Growth Director automatic drafts only. Other model use, external charges and advertising spend are outside this limit.
