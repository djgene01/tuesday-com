# Executive command centre

Phase 9 adds `/executive`. Apply the ExecutiveCentre migration through the existing deployment process. It creates private report settings and briefing history and adds three nullable deal fields. Existing deals remain unattributed until someone updates them.

## Access and daily use

Tenant administrators can open **Command centre** from the navigation sidebar, Workspace or the mobile account menu. Each admin has their own layout, target, notifications, briefing history and schedule. Team members can update deal attribution in Sales. Dashboard access does not extend to members, viewers or partner guests.

1. Open **Sales** and edit a deal. In **Campaign, referral & costs**, choose one source campaign and one referring partner if applicable. These tags do not share a deal or grant partner access. Enter direct delivery costs excluding advertising spend. Zero is a known cost, while an empty field means unknown.
2. Open **Command centre** and choose 30, 90 or 365 days. **Customise** sets the default rolling window and optional personal won-revenue target for that window. Select and reorder the eight available widgets, then save. Changing the window from the dashboard temporarily hides a target set for a different window.
3. **Review all** brings together outbound requests, creative work awaiting internal review, and the current admin’s AI drafts. The page lists up to 20 per category per page. Open the original workspace to act on a request. Reviews assigned to partners remain in their own workflow. Notifications show the eight newest unread items and link to the full inbox. Mark all read applies to the user's entire tenant inbox.
4. **Generate briefing** runs the Executive Assistant on demand. Use **Customise** to opt in to a daily briefing in South African time. Clear the time to stop it. Reset restores the default layout and clears the schedule and target. Daily results appear in notifications and the dashboard. History shows the latest 15 for the selected window. Older entries remain in the database.

## Reading the numbers

- Won revenue and win rate use the current deal stage and recorded close date over the trailing window, including today. The change compares the previous equal-length window. A missing baseline or a period with no closed deals shows a dash. This represents booked deals, not collected cash. Reopening a deal changes the historical totals.
- The forecast covers open deals due today through the end of the next window, using 10% discovery, 30% qualified, 60% proposal and 80% negotiation. The chart divides each window into five date buckets. Expand it for exact figures. Overdue open closes appear in business health and are excluded from the forecast.
- Campaigns overlap the trailing window. Their CTR, cost per lead, spend and linked revenue use lifetime totals, because Marketing stores cumulative counters. ROI equals (won revenue minus direct costs minus marketing spend) divided by marketing spend. Portfolio ROI uses totals across the selected campaigns. A campaign without linked wins contributes spend but no revenue to the portfolio. ROI is unavailable if total spend is zero, there are no attributed wins or any linked win lacks direct costs.
- Partner wins and losses use the trailing window. Open referral value and shared campaign counts are current totals. Sharing a campaign does not attribute revenue. A sale can appear in both partner and campaign views and must not be added again to sales totals.
- Business health flags overdue follow-ups, missed close dates, overspent campaigns and uncertain or unconfirmed external sends older than five minutes. No flags means none of these conditions were detected. It does not guarantee that all records are complete.

## Management briefings

Use the [dedicated Hermes profile](phase-3.md). Tuesday calculates and stores the financial summary with its source figures. Only qualitative business conditions such as whether the target was reached or a follow-up is overdue are sent to Hermes. Hiding a widget changes presentation only. Numeric and currency checks reject suspect model responses. Recommendations are suggestions for review and can still be wrong. No briefing triggers an external message or changes a business record.

The existing 30-second worker checks configured tenants and rechecks admin membership before scheduled generation. It claims a due occurrence by advancing the next run using optimistic concurrency. Missed days coalesce. An interruption after claiming can skip a briefing. Use the manual button to retry. A role downgrade disables the schedule on the next due check.

Run `./scripts/test-portal.ps1` for the automated suite. The browser pilot uses temporary PostgreSQL and Redis, synthetic records and a local Hermes gateway with toolsets disabled.

## Operations

Open **Command centre → Operations** as an administrator. [Example with fictional data](assets/operations.jpg). Refresh to take another snapshot. Company numbers cover all users in this workspace. The automation roster, execution tasks, reviews and recovery queue belong to the signed-in administrator.

- **Company queue** groups waiting and running drafts and images by role. Custom expert names stay private. A job counts as delayed after ten minutes past its due or start time. For scheduled images the queue clock starts at creation.
- **Company costs** reuse the CEO overview’s month-to-date counts and estimated rates. Expand expert costs for a role breakdown. A missing rate means a total may be unavailable. The estimate excludes provider billing adjustments and does not reserve budget across concurrent jobs.
- **Draft recovery** lists the latest 20 failed drafts from the last 30 days. Review the failure and original brief, fix the cause, confirm model usage and choose **Retry once**. This queues a private draft using current context. A configured handoff may also run. Pauses, stale plans, newer plan runs, delegated drafts and repeated recovery attempts can block the action. Recovery checks admin access, Hermes settings, CEO holds and the estimated budget again at dispatch. Open Experts to review the result. Image jobs and outbound deliveries require separate review.
- **Integration health** checks local configuration for Hermes, Google reporting and six delivery channels. It flags expired or locked credentials, expirations within seven days, rejected last decisions, paused and uncertain sends. Check the outbox before taking action. A configured provider can still refuse a request.
- **Worker activity** shows when each loop last started polling on the current server. A restart clears these times. Starting is normal until the first poll. Delayed means no poll for three intervals or three minutes, whichever is longer. Inspect service logs and long-running jobs before intervening. This page cannot detect a completely offline host.

### Monitoring settings

Open **Command centre → Operations → Monitoring settings**. Each administrator has separate preferences. The monitor runs every two minutes. It starts with alerts, a 07:00 SAST briefing, six-hourly checks and one automatic draft retry per day. You can switch these off independently.

**Delivery.** The daily briefing appears in **Tuesday Notifications** and on Operations. It lists delayed jobs, worker and integration problems, reviews, overdue tasks and the estimated cost. The preview uses current records until your first scheduled briefing arrives. The latest seven delivered briefings are kept on the page. A CEO briefing hold delays delivery. If a run is missed, the monitor catches up on the same SAST day. Changing the time after delivery does not generate a second copy that day. Briefings do not require a model or an external email service.

**Alerts.** The inbox flags newly observed failures, delayed workers, stalled queues, delivery issues and budget limits. Unchanged issues are suppressed across restarts. Check the outbox yourself before any new delivery. Credentials with an expiry date trigger reminders at 14 days, 7 days, 24 hours and expiry. Follow the service link to renew or reconnect. Some providers supply no expiry. A missing date does not guarantee continuing access.

**Checks.** Scheduled checks cover enabled services. A temporary network or server failure gets one early follow-up after two minutes, then the normal six-hour interval resumes. A Facebook Page ID match without category confirmation is marked Limited. Choose **Check now** for a single manual check. A green result confirms the tested identity or Hermes gateway policy only. Limited indicates partial verification. Skipped means a prerequisite is missing. For example, mail that needs a token refresh requires a manual check, which may save a rotated refresh token. Google checks sign-in, leaving property access to the reporting tools. LinkedIn organisation access may need separate verification. The monitor never posts test content. Results are private to the checking administrator and reset when saved connection settings change.

**Recovery.** Only a new, unchanged daily or weekly plan with an explicit HTTP 429 rate-limit rejection qualifies. One retry is possible after five minutes and within two hours, subject to the daily limit of zero to three per administrator. A retry consumes model allowance if accepted. Retries honour administrator access, CEO pauses, budget settings and the current plan, with another check before dispatch. A disabled policy blocks pending automatic retries. No automatic replay of ambiguous timeouts, manual drafts, retries, handoffs, image jobs or outbound deliveries. Review the resulting draft in Experts. The original job and its retry remain in the audit history.

## CEO overview

Open **Command centre → CEO overview** as a tenant administrator. [Example with simulated data](assets/ceo.jpg). The first five inbox links open requests in their source workspaces. The full inbox includes outbound requests, internal creative reviews and the current admin’s private expert drafts. Partner assignments remain separate.

**Targets & controls** saves shared calendar-month targets in SAST. The dashboard counts booked won revenue by close date and accepted Facebook, Instagram and LinkedIn deliveries by decision date. Reopening a deal changes its contribution. A pace warning appears when progress is below the proportion of fully elapsed days this month. Personal rolling targets remain under Customise.

**Agent activity** aggregates expert and image jobs by start date, with custom expert names grouped together. Saved executive briefings count by creation date. The estimate uses completed text drafts plus saved briefings at the text rate, and ready images at the image rate. A missing applicable rate leaves the total unknown. Setting zero explicitly means no unit charge. Direct caption and email generation, failed calls, subscriptions and hosting are excluded. The budget is an alert threshold. Check provider invoices for actual charges.

**Automation controls** apply across the tenant. Pausing recurring plans or scheduled executive briefings skips occurrences during worker checks. Pausing automatic sales follow-ups stops date assignment and template drafting. Due sales work is reconsidered on resume. Manual work and previously queued jobs can still run. Manage delegated publishing separately in Agent publishing. Portal schedules and collection feeds retain their own controls.

**Daily briefing** uses each admin’s saved schedule and personal window. The written summary adds company results and priorities. Only status flags are sent to the executive model. Approval still takes place in the original workspace.

**Marketing to Sales** previews a manual Marketing Director template. Saving replaces the current Marketing Director mission and cadence. Check the selected context and cadence before saving. The Sales Director receives the resulting draft before approval and prepares a separate private response. The original context is not passed separately. The draft itself may include details from that context. Neither expert sends customer messages.
