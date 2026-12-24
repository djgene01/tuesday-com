# Sales workspace

Open /sales as a member or admin. Sales is shared within the tenant. Guests and viewers do not have access. Sales records are separate from general workspace boards, including the older Sales pipeline board template. Board rows are not imported or synchronized automatically.

Create the company and any contacts in CRM, then add a deal from its profile or the Sales page. Each deal belongs to one company, with an optional contact from that company. Enter the amount in ZAR. Dates and monthly totals use South African time.

Drag a card between open stages on desktop, or open it and use the stage selector on any device. Save the deal as Won or Lost to move it to Closed. Reopening removes it from closed totals. The history records saved updates and stage changes. If another user saved first, refresh and reapply the edit.

## Forecast

Open value is the sum of all active deals. Weighted forecast multiplies each value by the stage probability. Discovery uses 10%, Qualified 30%, Proposal 60% and Negotiation 80%. These are working assumptions rather than historically calibrated win rates. The dashboard covers all open dates. The chart groups the current month and next five months by expected close date. Monthly wins use the date a deal entered Won.

Follow-ups are in-app reminders. The count includes overdue and due-today open deals. Change or clear the follow-up date to reschedule or complete a reminder. No external messages are sent.

Sales coach opens a draft brief with stage counts, total values, weighted forecast and number due. Review before submitting. No contact details or deal names are copied into that brief. The normal expert history and guidance also apply when submitted.

The SalesPipeline migration adds Deal and DealEvent on startup. Back up production data before rolling out. Run scripts/test-portal.ps1 to run the suite against disposable PostgreSQL and Redis services.

## Sales Director

Open **Sales → Sales Director**. The dashboard ranks open opportunities by due status, stalled status, score and close date. Scores update from CRM data without changing deal stages. Expand the score to see how it was calculated.

| Signal | Points |
| --- | --- |
| Qualified, Proposal or Negotiation | 15, 25 or 35 |
| Linked contact with valid email | 20 |
| Positive deal value | 15 |
| Recorded next step | 10 |
| Contact activity within 14 days | 15 |
| Expected close today through 30 days ahead | 5 |

A missing contact takes precedence. Other scores below 45 suggest qualification, 45–69 suggest development and 70 or higher signal high priority. These are operating rules. Use stage weights for the forecast. A deal is stalled after its expected close date or 14 days without recorded activity. Activity includes interactions with the linked contact and accepted deal emails. The first deal event supplies a fallback date. An outbound message does not establish customer interest.

**Set follow-up date** adds a date to an undated open deal. Discovery and negotiation use one working day, proposals two and qualified deals three. Stalled or due-to-close deals use today when possible. Close dates can bring the suggestion forward. Tuesday skips weekends and [recurring South African public holidays](https://www.gov.za/about-sa/public-holidays). Adjust for exceptional holidays or company closures manually. New captured leads use the next working day. For automatic assignment use [Integrations → Automations](integrations.md#follow-up-date-automation).

**Draft email for approval** uses the Sales Director model in Hermes with the contact name, company, deal name and stage. Review the content in the outbox before sending. The five-minute automation uses your saved email template with the contact name. A pending or uncertain delivery needs review before another follow-up.

**Closing outlook** shows cumulative 30-, 60- and 90-day windows starting today. Overdue values are reported separately. **Campaign results** uses the source campaign assigned to each deal. Win rate divides wins by closed deals. Recorded campaign leads are aggregate counts, so they do not identify which individual leads converted.

**Daily briefing** previews a 07:30 SAST Sales Director plan with pipeline access. Review your mission and data sharing before saving. Campaign results require campaign context. Saving may resume a paused plan or change an existing plan. Find private reports under **Experts → Approvals**.
