# Phase 7 · Autonomous AI experts

Choose **Experts** in the sidebar to open `/agents`. Admins and members each have a private team per tenant. Partners using guest accounts and viewers cannot access the control centre. **Ask an expert** opens the existing one-off conversation desk.

## Managed Hermes on the hosting server

Open **Experts → Hermes agents & models** at `/agents/hermes`. Create a private agent with a name, instructions and a model. Select **Open** to give it a brief. Use **Edit** to change its model or instructions. Choose a built-in expert to give it its own model. Profiles are private to the current user and company. Changing a profile affects subsequent runs, including previously scheduled briefs that have not started. Custom agents can receive one-off and scheduled conversation briefs. Recurring plans and the campaign, pipeline and creative permissions remain on the six built-in specialists.

The green connection indicator means the private service answered. Provisioning profiles is independent of inference billing. To enable company drafts, an administrator opens **Integrations → Setup guide → Hermes**, enters a [dedicated Nous inference key](https://portal.nousresearch.com/docs/models-and-api), chooses a test model and selects **Test and save key**. This sends one short request to the provider. Use a key with a spending limit.

For personal use an admin can [connect a ChatGPT subscription](integrations.md#personal-chatgpt-subscription). Open **Edit** or **Choose model**, select a model in the **ChatGPT subscription** group and save. Run a short synthetic brief to verify access. Unassigned experts continue to use the default Nous model. Your plan can restrict individual models.

For the managed installation see the [service runbook](runbooks/hermes-profiles.md). The following instructions cover the original standalone gateway.

## First run

1. Apply the `AutonomousExperts` database migration with the existing deployment process. Set up the [dedicated Hermes profile](phase-3.md) for this tenant. The badge reports configuration only. Each generation checks the gateway's tool inventory before transmitting the prompt.
2. Choose **Set up** for a role. Review its mission, add company knowledge, and opt in to the relevant read permissions. Start with synthetic records. All data permissions and automatic handoffs default to off.
3. Choose **Manual**, **Daily** or **Weekly**. Recurring schedules use South African time (UTC+2). Choose **Save & run now** for an immediate queued test. **Save settings** activates the schedule without an immediate run.
4. Refresh **Run history** for status. A successful draft creates a private inbox notification and appears under **Approvals**. Check source records, edit the text, and either dismiss or approve it for a writable internal board with a group and no guest grants. Approval creates one item and an update. Marketing drafts can also be copied into Creative studio for its existing review process.

| Expert | Suggested input | Expected draft |
| --- | --- | --- |
| Marketing Director | Campaigns and a launch objective | Priorities, risks and a brief for an optional specialist |
| Financial Director | Optional [monthly objectives](freedom.md#financial-director) | Weekly actions toward lead, opportunity and new customer targets |
| Sales Director | Pipeline | Overdue opportunities and proposed follow-ups |
| Social Media Manager | Campaigns and channel preferences | Seven days of captions and calls to action |
| Brand Guardian | Unpublished copy and written brand rules | Copy issues and suggested edits |
| Executive Assistant | Campaigns and pipeline | Daily priorities, with a weekly report on Mondays or on the selected weekly day |

## Scope and limits

- The campaign snapshot includes up to 12 campaigns ending no earlier than seven days ago, ordered by end date. It includes names, dates, budget, spend, impressions, clicks and leads. Pipeline covers up to 20 open deals ordered by follow-up date or close date, with names, stages, values and due dates. Copy covers the latest six unpublished creatives by planned date, with up to 1,000 characters each. Names and copy may themselves contain personal information. Contact records, interaction notes, file attachments and images are excluded.
- Each agent gets its own mission and knowledge. Chat history is separate. The director can delegate once to a Content editor, SEO specialist, Social strategist or Campaign strategist. The selected specialist receives the director's response, which can include business facts, before human review. It receives no additional data permissions and cannot delegate further. Dismissing a parent prevents an unstarted follow-up from using it. Already generated drafts require separate decisions.
- The worker polls configured tenants every 30 seconds. Runs can start later under load. Missed slots coalesce and schedules advance past the current time. An outstanding run for the same revision skips that slot. Changing settings or pausing invalidates queued work from older revisions. A request already sent to Hermes cannot be recalled. Pause uses the schedule button on the team row.
- Each job checks current tenant membership. A lost editor role disables the due schedule. Claims, schedule changes and approvals use optimistic concurrency. Runs interrupted for more than ten minutes are marked failed when next polled. Review failures in history, resolve the cause, and use **Run now** to retry.
- Outputs are proposals. The service rejects common foreign currency markers in campaign and deal results. This check can reject legitimate foreign references and cannot verify amounts, dates, claims or strategy. Review each draft. The agent has no tools to send mail, publish social posts, change CRM records or grant partner access.
- Plans, runs and reviews persist in PostgreSQL. Keep secrets out of knowledge and prompts. Review your organisation's retention policy for Tuesday, backups and the Hermes gateway before sending live customer information.

## Verification

Run `./scripts/test-portal.ps1` with Docker and .NET 10. AgentControlTests exercises scheduling and concurrent dispatch, opt-in context, delegation boundaries, tenant and owner separation, loss of membership, paused and changed plans, overdue deals and currency rejection. For an end-to-end check, use a disposable tenant with a private board, enable a handoff and verify two drafts, two notifications and no board changes until approval.
