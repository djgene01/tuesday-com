# Phase 8 · Integrations and automation

Apply the IntegrationHub and SiteConnections migrations using the normal deployment process. Single-host SQLite creates the settings table on startup. Open **Integrations** in the sidebar or mobile account menu. Members can prepare requests and see their own outbox. Admins can configure connections, see the team queue, configure follow-up rules and approve deliveries, including their own requests. Guests and viewers have no access.

## Connect one account per channel and tenant

### Sign in with a provider

1. As an admin, open **Integrations → Setup guide** and choose the sending service. If you see **Sign in**, skip to step 3.
2. Open **Set up the OAuth app**. Follow the provider link, register the exact HTTPS redirect URL shown in Tuesday and grant the displayed scopes. Complete provider review or add approved test users as required. Enter the client ID and secret value in Tuesday, supply any channel-specific fields and select **Save OAuth app**. **App ready** means the fields were saved. The provider will check them at sign-in.
3. Select **Sign in**, choose the provider account and approve access. Return to the same browser, check the account or select a destination and choose **Use this account**. Cancelling leaves existing credentials in place.
4. The new account replaces the previous sender for the company. Delivery starts off. Verify the account, select an optional drafting assistant, check **Enable approved deliveries** and **Save settings**. Prepare a draft and inspect it in **Outbox**. Approving a request performs a real delivery.

| Channel | Provider setup and account selection |
| --- | --- |
| Gmail | [Google web app](https://developers.google.com/identity/protocols/oauth2/web-server) with Gmail API, consent screen and verified sender email. The app asks for offline access and permission to send. |
| Outlook | [Microsoft Entra web app](https://learn.microsoft.com/en-us/entra/identity-platform/v2-oauth2-auth-code-flow) that supports the common endpoint, delegated User.Read, Mail.Send and offline_access. Use the signed-in mailbox. |
| Facebook | [Facebook Login](https://developers.facebook.com/docs/facebook-login/guides/advanced/manual-flow/) and the [Pages API](https://developers.facebook.com/docs/pages-api/getting-started/). Share a Page with publishing rights and choose it from the list. |
| Instagram | Use [Instagram API with Facebook Login](https://developers.facebook.com/docs/instagram-platform/instagram-api-with-facebook-login/get-started) and select the professional profile linked to the shared Facebook Page. |
| WhatsApp | Use a Meta app with access to an existing Cloud API business account. Enter its business account ID. After Facebook Login choose a [registered phone number](https://developers.facebook.com/docs/graph-api/reference/whats-app-business-account/phone_numbers/). Set up new numbers in Meta. If your business requires embedded signup or a system-user key, complete that provisioning separately and use manual credentials. |
| LinkedIn | Enable [OpenID Connect](https://learn.microsoft.com/en-us/linkedin/consumer/integrations/self-serve/sign-in-with-linkedin-v2) and Share on LinkedIn for a personal feed. For a company Page, enter its numeric organisation ID and use an app with [organisation publishing access](https://learn.microsoft.com/en-us/linkedin/marketing/community-management/shares/posts-api). Check the ID and your Page role before approving. |

**Facebook Page setup**. Registering the app only enables sign-in. Sign in with Facebook and grant Page access. On returning to Tuesday choose the Page and select **Use this account** within ten minutes. You can reopen Facebook settings in the same browser during that window. Enable approved deliveries and save, or explicitly delegate activation of the selected Page to a management MCP agent. A pause revokes delegation. Reconnect in the portal if access expires.

Each channel has its own registration and redirect URL under `/integrations/oauth/{provider}/callback`. The exact provider names are `Gmail`, `Outlook`, `Facebook`, `Instagram`, `WhatsApp` and `LinkedIn`. A Meta app may have multiple registered URLs. For Facebook Login for Business supply the configuration ID for a user token with the displayed permissions. Use supported API versions for your app.

**Troubleshooting**. For redirect errors, copy the URL from the portal again and verify the public host and HTTPS scheme. For missing assets check the business permissions, account roles and selected assets. For expired access, select **Reconnect**. Gmail and Outlook refresh credentials when delivery is approved. Meta and LinkedIn may need periodic sign-in. Removing an app registration only disables new sign-ins. To remove stored delivery credentials, also disconnect the channel and revoke provider access separately.

**Hosting**. Sign-in state and the review step each last up to ten minutes. Both are tied to the company, admin, browser and settings revisions. Temporary grants live in server memory. On a multi-instance deployment keep requests on the same instance during sign-in. After a restart, start sign-in again. Exclude OAuth callback query strings and outbound provider requests from proxy and diagnostic logs. Preserve the Data Protection key ring.

### Manual setup and drafts

Open **Manual setup or drafts only** and expand **Where do I get access?** for the required permissions. Enter the account and API version where required. For mail, choose an access token or an OAuth refresh grant. Tuesday does not sync inboxes.

**Check fields** validates formats without contacting the provider or saving. With JavaScript enabled, your entries stay in the form. If the page reloads, re-enter any unsaved secrets. **Save settings** applies the change immediately. For draft-only use leave delivery disabled. To rotate credentials, replace the relevant secret fields. Blank secrets retain the saved values for the same account and credential type. A changed account requires new credentials. **Pause connection** keeps credentials. **Disconnect and clear settings** removes the site copy without reactivating a deployment default. Revoke the original token with the provider separately.

The first save creates a tenant override, including any retained deployment credentials. Later changes to server defaults do not affect that override. Site values are encrypted with ASP.NET Core Data Protection and scoped by tenant and provider. Protect the database, backups and key ring together. A database administrator with the key ring may be able to recover them. Audit records contain actions and revisions rather than credentials. A previous app version ignores these overrides and uses deployment defaults, so check those before rollback.

### Personal ChatGPT subscription

1. Sign in as an admin. Open **Integrations → ChatGPT subscription** at `/integrations/openai` and choose **Connect ChatGPT**.
2. Use **Open OpenAI sign-in**. Enter the one-time code only on `auth.openai.com` and approve access for your own account. Never share this code. If needed, enable device code login in ChatGPT security settings or ask your workspace admin. See [OpenAI authentication](https://developers.openai.com/codex/auth/).
3. Return to the same Tuesday browser and choose **Check connection**. If the code expires, start again. Use **Cancel** to end a pending sign-in.
4. Open **Agents & models**. Edit one agent and save a model from **ChatGPT subscription**. The next brief sends its selected context to OpenAI. Scheduled runs also count toward your plan. Other users cannot select your connection.

**Connected** means Hermes saved the sign-in. Account limits and model access are checked by OpenAI when you run a brief. If a grant is revoked or you want a different account, expand **Disconnect ChatGPT**, confirm removal and reconnect. Disconnect removes the local sign-in. Manage remote sessions separately in OpenAI. Assigned agents keep their settings and cannot run without the selected provider.

### Hermes connections

* **Hermes** controls model access for the company. On a managed bridge, an admin can test and replace the Nous key. The test consumes provider credits. The bridge retains the key. Personal agent models remain under **Experts → Hermes agents & models**. The site does not accept arbitrary provider URLs.
* Select a **Hermes drafting assistant** on a delivery channel to offer a prefilled brief. Review it before submitting. Adapt a response for email or WhatsApp, or move social content to Creative studio for review. This does not authorise delivery.
* **Hermes webhook** is an optional link to a separate [Hermes messaging gateway route](https://github.com/NousResearch/hermes-agent/blob/main/apps/docs/content/en/user-guide/messaging/webhooks.mdx). Configure a dedicated generic V2 route on loopback port 8644 in Hermes first. Restrict its tools and destination. Match the route name and unique 32-character or longer signing secret in Tuesday. Enabling the link does not initiate calls. An admin can explicitly send a summary containing type, eventId, awaitingApproval and needsReconciliation. No recipients, message bodies or CRM records are included. Check the gateway before retrying an unconfirmed delivery.

### Optional deployment defaults

Use the prefix `Integrations__Tenants__<tenant-guid>__<channel>__` for each environment variable. The UUID includes hyphens. Each channel accepts Account, Enabled, Token and the channel-specific fields below. Start with Enabled=false. An account and valid version format, where applicable, allow drafts. Enabled=true and a credential allow an administrator to attempt a real send. The tile reflects local configuration only.

| Channel key | Account | Permissions and version |
| --- | --- | --- |
| Gmail | Sending email address | [Gmail send](https://developers.google.com/workspace/gmail/api/reference/rest/v1/users.messages/send) with gmail.send |
| Outlook | Sending mailbox address | [Microsoft Graph sendMail](https://learn.microsoft.com/en-us/graph/api/user-sendmail?view=graph-rest-1.0) with Mail.Send |
| WhatsApp | Phone number ID | [WhatsApp Cloud API](https://www.postman.com/meta/whatsapp-business-platform/request/8gvd47s/send-text-message) with whatsapp_business_messaging and a supported Graph Version |
| Facebook | Page ID | [Page feed](https://developers.facebook.com/docs/graph-api/reference/page/feed/) with a Page token, pages_manage_posts and a supported Graph Version |
| Instagram | Professional account ID linked to a Facebook Page | [Instagram publishing with Facebook Login](https://developers.facebook.com/docs/instagram-platform/instagram-api-with-facebook-login/content-publishing/) with publishing access and a supported Graph Version |
| LinkedIn | urn:li:organization:123 or approved person URN | [Posts API](https://learn.microsoft.com/en-us/linkedin/marketing/community-management/shares/posts-api) with the appropriate w_organization_social or w_member_social grant and six-digit YYYYMM Version |

Set Version to the version enabled for your application, for example v25.0 for Graph. For LinkedIn use a [published API release](https://learn.microsoft.com/en-us/linkedin/marketing/integrations/migrations). Tuesday recommends `202611`. The calendar month `202612` was absent from the release list in December 2026.

If LinkedIn returns HTTP 426, open **Integrations → Setup guide → LinkedIn**. The delivery API month can be changed under the connected account without entering the token again. The app registration month applies at the next sign-in. Tuesday uses `202611` when reading an existing `202612` setting in either place. Saving persists the selected version. The rejected delivery stays in the outbox for history. After a rejected upload, open the original approved creative and select **Queue for LinkedIn** for a fresh admin review. Never repeat an uncertain delivery.

Confirm provider approval, account privileges and token expiry with your operator. For email, an operator can supply ClientId, ClientSecret and RefreshToken **instead of** Token. Tuesday exchanges that grant for an access token on each approval using the [Google token endpoint](https://developers.google.com/identity/protocols/oauth2/web-server) or [Microsoft common endpoint](https://learn.microsoft.com/en-us/entra/identity-platform/v2-oauth2-auth-code-flow). Static Token takes precedence. For manually supplied credentials, the operator handles rotation, including replacement refresh tokens.

## Website enquiries

Open **Setup guide → Lead capture**. Choose a current administrator as owner, provide a unique high-entropy secret of at least 32 characters and enable capture. The equivalent server defaults use the Leads prefix with Enabled, Owner and Key. Submit from a server over HTTPS to the endpoint shown under Automations. Use a separate secret per tenant. Keep the bearer key out of public forms and send no user cookies. In a reverse-proxy setup, ensure Tuesday receives the original HTTPS scheme from a trusted proxy.

```http
POST /integrations/leads/<tenant-guid>
Authorization: Bearer <server-side-key>
Content-Type: application/json

{"eventId":"web-3842","company":"Bay Studio","name":"Sam Jordan","email":"sam@example.com","note":"Workshop enquiry"}
```

Send a Content-Length of at most 16 KiB. The endpoint has a separate process-wide limit of 60 requests per minute. Use a stable eventId per form submission. An authenticated retry returns the original dealId, even if the body changes. A different eventId creates another deal. The importer reuses an exact company name and a case-insensitive email within that company when found. It records a CRM interaction and creates a Discovery deal valued at zero, with a placeholder close date in 30 days and follow-up on the next South African business day. Review these defaults with the sales team.

## Operating the queue

1. Enable **Deal follow-ups** in Automations, select Gmail or Outlook and edit the message. The rule runs on save and every five minutes while its owner remains an admin. It processes up to 100 eligible drafts per pass. A due or overdue open deal must have a valid linked contact. The template substitutes the contact's full name for {name}. A deal revision gets one automatic draft. A changed deal may qualify again. Pausing stops new drafts. Cancel existing requests separately.
2. For manual email, use **Prepare delivery**, the link on an open deal or a saved Sales expert draft. Remove internal analysis before queuing. Only one recipient is supported. For WhatsApp, verify opt-in and an active customer service window before sending a text reply. The confirmation is manual. Tuesday cannot check inbound timestamps and does not send templates. See [WhatsApp messaging policy](https://business.whatsapp.com/policy).
3. For public posts, approve the copy in Marketing first. Choose **Queue for LinkedIn** to send the saved copy and its optional image to the Tuesday outbox. Choose **Queue for Facebook** to include the approved caption and optional photo. For Instagram choose **Prepare delivery**. Instagram uses the approved caption and a public HTTPS JPEG URL provided separately. Use a stable URL with no query string and verify the exact image before approval. Instagram fetches the URL at send time. LinkedIn or Facebook receives the approved PNG or JPEG directly after admin confirmation.
4. Open **Outbox**, inspect the account, recipient and body, then approve or cancel. **Publish now** attempts immediate delivery. A change to the account, deal revision, contact email or approved creative can block sending. Create a fresh request after cancellation. Only the selected text, destination and applicable media URL are sent to the provider. Messages and review history persist in the tenant database.
5. **Accepted** means the provider confirmed the request. For social posts Tuesday records the returned post ID and marks the creative **Published**. For LinkedIn this requires HTTP 201 and a valid `x-restli-id`. A missing receipt leaves the result **Uncertain**. If a delivery stays in **Sending** for over ten minutes, the background worker marks it **Uncertain** and alerts administrators. This covers immediate sends and scheduled posts. Check the provider before making another request. There is no automatic retry. **Rejected** requires correction and a new approval. To stop new external deliveries, pause the channel under **Setup guide**.

## Verification

Run `./scripts/test-portal.ps1` with Docker and .NET 10. IntegrationHubTests uses simulated HTTP responses. Before a production rollout, exercise each enabled provider with a dedicated test mailbox, number or Page and a consenting recipient. Confirm the real destination, permissions and content, then test revocation and expiry. Keep production access disabled until those checks pass.

## Agent publishing

Admins can delegate social approval and delivery under **Integrations → Agent publishing**. See the [permissions and pause controls](MCP.md#delegate-social-publishing). Human approval remains the default.

## Scheduled publishing

Open an approved Facebook, LinkedIn or Instagram request in **Integrations → Outbox**. Check the destination, copy and image. Choose a future date and time in SAST, check the approval box and select **Approve & schedule**. Instagram needs a publicly reachable HTTPS JPEG. Use the upcoming list to pause, reschedule or cancel. Cancel before editing the creative. A portal approval runs independently of the agent pause.

Tuesday checks every 15 seconds on the server. After downtime it can catch up within one hour. Older jobs pause. Changed permissions, account or content can also pause delivery. Admins receive in-app alerts for blocked, rejected or uncertain jobs. Check the destination before taking action on an uncertain result. Tuesday does not automatically repeat it.

## Analytics permissions

[Configure daily reporting](marketing-hub.md#daily-collection) from Marketing → Intelligence. Analytics permissions are optional. Existing OAuth connections retain their previous scopes until an admin updates and reconnects them.

## Follow-up date automation

In **Integrations → Automations**, admins can enable email preparation and select **Let Sales Director fill missing follow-up dates**. This opt-in applies across the company. It skips deals with a previous delivery or no valid linked email. Existing dates stay intact. See [Sales Director](sales.md#sales-director) for the timing rules and review process.
