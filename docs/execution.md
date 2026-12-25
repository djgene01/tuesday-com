# Autonomous Execution Engine

Open **Command centre → Execution engine** as an administrator. Each administrator has a private plan in each company. Roles identify responsibility in that plan. Assigning one does not invite another user or run a Hermes agent.

1. Run a review in the [AI Business Orchestrator](orchestrator.md). Choose **Import review** to use the latest completed review once.
2. For recurring work, set the review schedule in the Orchestrator and **Enable automatic import** in Execution. The worker checks every minute and skips reviews already completed when you enabled it. Pausing imports keeps current tasks and reminders.
3. Expand **Director handoff** to read the evidence. Use **Change owner or deadline** to adjust the plan. The default deadlines use South African business dates from import.
4. Use **Start**, **Complete** or **Cancel task** to record progress. Reopen closed tasks from **History**. Closing, reopening or rescheduling leaves existing drafts and CRM dates unchanged.

| Handoff | Default deadline | What to do |
|---|---|---|
| Executive Assistant | Current business day | Resolve blockers and open approvals for decisions. |
| Sales Director | +1 business day | Pick an open deal without a follow-up. Set its follow-up to the task deadline. |
| Marketing Director | +2 business days | Select a campaign and LinkedIn, Facebook or Email. Hermes uses the campaign brief to create an editable Marketing draft. |
| Growth Director | +3 business days | Check channel findings and record completion after review. |

A linked draft or follow-up moves the task to **In progress**. The engine never publishes or contacts a customer. Review draft copy in Marketing. The campaign date is kept within the campaign window. Draft attempts count toward CEO cost estimates, including failed calls.

Overdue tasks trigger a grouped in-app reminder for the plan owner. CEO pauses for plans or briefings suspend imports and reminders. Pauses for plans or follow-ups suspend CRM scheduling and campaign drafting. Closed tasks from reviews older than 90 days leave history on a subsequent import. Open work remains.

## Department managers

Open **Command centre → Department managers** before importing your next review. The preview shows the strongest eligible record now. Managers select again at execution time. Enable a draft channel or allow CRM dates independently, then save. Permissions belong to the current administrator in this company. Only grant them if any eligible company campaign or deal can be used.

* Sales ranks unblocked open opportunities without follow-ups by sales score, then nearest close date. It sets the task deadline as the follow-up date.
* Marketing ranks active campaigns with a brief by leads per click, then total leads and nearest end date. Zero clicks score zero. Campaigns with stale product information, unfinished content or a post in the last seven days on the selected channel are skipped. Hermes prepares an internal draft using the campaign brief.
* Each manager checks once per minute for untouched, newly imported tasks with the matching director and a deadline today or later. Starting, editing or reopening a task keeps it manual. If no target qualifies the manager checks again while the task remains eligible.
* Each administrator has one attempt per department per South African calendar day, including failed attempts. Review the latest 60 decisions and handle failures manually. A reserved entry without a result means execution may have been interrupted. Check the linked record before retrying.
* CEO holds for plans, follow-ups or briefings pause both managers. The existing estimated monthly budget applies to drafting. Disabling a manager leaves existing outputs intact. No messages are sent and tasks remain open for human completion.

![Department manager previews and permissions](assets/managers.jpg)

## Execution dashboard

[Connect an MCP agent](MCP.md) to track progress. The screenshot below shows sample data.

![Execution dashboard with an open CEO decision and linked sales follow-up](assets/execution.jpg)
