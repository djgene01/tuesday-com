# Sales workspace

Open /sales as a member or admin. Sales is shared within the tenant. Guests and viewers do not have access. Sales records are separate from general workspace boards, including the older Sales pipeline board template. Board rows are not imported or synchronized automatically.

Create the company and any contacts in CRM, then add a deal from its profile or the Sales page. Each deal belongs to one company, with an optional contact from that company. Enter the amount in ZAR. Dates and monthly totals use South African time.

Drag a card between open stages on desktop, or open it and use the stage selector on any device. Save the deal as Won or Lost to move it to Closed. Reopening removes it from closed totals. The history records saved updates and stage changes. If another user saved first, refresh and reapply the edit.

## Forecast

Open value is the sum of all active deals. Weighted forecast multiplies each value by the stage probability. Discovery uses 10%, Qualified 30%, Proposal 60% and Negotiation 80%. These are working assumptions rather than historically calibrated win rates. The dashboard covers all open dates. The chart groups the current month and next five months by expected close date. Monthly wins use the date a deal entered Won.

Follow-ups are in-app reminders. The count includes overdue and due-today open deals. Change or clear the follow-up date to reschedule or complete a reminder. No external messages are sent.

Sales coach opens a draft brief with stage counts, total values, weighted forecast and number due. Review before submitting. No contact details or deal names are copied into that brief. The normal expert history and guidance also apply when submitted.

The SalesPipeline migration adds Deal and DealEvent on startup. Back up production data before rolling out. Run scripts/test-portal.ps1 to run the suite against disposable PostgreSQL and Redis services.
