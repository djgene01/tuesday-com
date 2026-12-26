<div align="center">

# Tuesday.com

**A self-hosted marketing, CRM and work management portal for teams and their partners.**

[![CI](https://github.com/djgene01/tuesday-com/actions/workflows/ci.yml/badge.svg)](https://github.com/djgene01/tuesday-com/actions/workflows/ci.yml)
[![.NET](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)](global.json)
[![Blazor](https://img.shields.io/badge/UI-Blazor-6245C5)](#architecture)
[![Storage](https://img.shields.io/badge/storage-PostgreSQL%20%7C%20SQLite-4169E1)](#deployment)
[![Licence](https://img.shields.io/badge/licence-MIT-168664)](LICENSE)

**[Screenshots](docs/screenshots.md) · [Quick start](#quick-start) · [AI experts](#hermes-ai-experts) · [Deployment](#deployment) · [Developer guide](#architecture)**

</div>

[![Command centre showing 90 days of won revenue, weighted pipeline, approvals and business health](docs/assets/dashboard.png)](docs/screenshots.md#command-centre)

Plan a campaign, review copy with a partner, record a customer enquiry and track the deal through to a win. The **Command centre** brings revenue, forecast, campaign returns and pending approvals together for administrators.

The screenshots use fictional accounts and sample figures from an HR for I.T walkthrough. The example company and deals are separate from the standard development seed. [See all 27 screenshots, including mobile views →](docs/screenshots.md)

## Product tour

| Marketing Hub | Sales pipeline |
| --- | --- |
| [![January content calendar with channel and review labels](docs/assets/marketing.png)](docs/assets/marketing.png) | [![Open opportunities organised by sales stage](docs/assets/sales.png)](docs/assets/sales.png) |
| [Plan content](docs/marketing-hub.md) by date and channel, assign a reviewer and track campaign spend. | [Manage deals](docs/sales.md) by stage, next action and close date. Compare the open pipeline with the weighted forecast. |
| **Partner workspace** | **Tuesday Academy** |
| [![Partner workspace with two shared campaigns, reviews and file access](docs/assets/partners.png)](docs/assets/partners.png) | [![Academy training video with a chapter list and practice task](docs/assets/lesson.png)](docs/assets/lesson.png) |
| [Invite guests](docs/partners.md) to a company space. Share selected campaigns, discussions and files while keeping internal budgets and CRM data private. | Start the 6-minute, 25-second walkthrough under **Academy → From enquiry to follow-up**. Jump to a chapter, search the transcript or try the practice task. |

Under **Academy → Practical series**, follow an enquiry into a campaign. Administrators can also explore Hermes, Google reporting, financial results and autonomous execution. Six captioned videos include 48 chapters across three paths. Complete both practice checks and quizzes in a path for a printable certificate. [Preview the learning paths](docs/assets/academy-paths.jpg).

[Watch the training video (MP4)](src/Tuesday.Web/TrainingMedia/welcome.mp4) · [English captions](src/Tuesday.Web/TrainingMedia/english.vtt) · [Academy guide](docs/academy.md)

### Follow a lead through Tuesday

1. **Plan the work.** Create a campaign in **Marketing**. Use a [workspace board](docs/screenshots.md#workspace-and-boards) to assign tasks, add dependencies and discuss blockers. Switch between table, Kanban, calendar, timeline and Gantt views.
2. **Review the creative.** Save a post in **Creative studio**. Request feedback from the team or a named partner guest. Calendar dates help with planning. For automatic publication, open the approved delivery in **Integrations → Outbox**, choose a South African time and select **Approve & schedule**. [Schedule a campaign via MCP](docs/MCP.md#schedule-social-posts)
3. **Capture the enquiry.** Add a company and contact in **CRM** and log the conversation. A configured [website lead form](docs/integrations.md#website-enquiries) can create the contact, interaction and Discovery deal together.
4. **Follow up.** Open **Sales**, set a value in rand, choose a follow-up date and link the source campaign or referring partner. A board row and a CRM deal are independent records.
5. **Measure the result.** Mark the deal won or lost. In the [Command centre](docs/executive.md), compare the selected reporting window with the upcoming forecast. Campaign ROI uses lifetime figures and needs attributed wins, direct costs and spend.

### Who sees what?

| Role | Typical access |
| --- | --- |
| Admin | Manage the company, partner access and integrations. Customise the Command centre and schedule briefings. |
| Member | Work on permitted boards, CRM, sales and marketing. Prepare delivery requests and run private experts. |
| Guest | Use assigned partner spaces, explicitly shared boards and individual creative reviews. |
| Viewer | Read permitted team boards. Choose **Guest** for external partners who need limited access. |

Sharing a campaign, granting access to a board and assigning a review are separate actions. [Partner access guide](docs/partners.md)

## Hermes AI experts

[![Private agent control centre with specialists, draft approvals and run history](docs/assets/experts.png)](docs/agents.md)

Choose **Experts** to configure a Marketing Director, Sales Director, Social Media Manager, Brand Guardian or Executive Assistant. Give each a mission, choose the information it can read and run it manually, daily or weekly. Scheduled work uses South African time. Review drafts before adding them to an internal board or adapting them in Creative studio.

- **Company provider** — on a managed installation, an admin can test a Nous key under **Integrations → Setup guide → Hermes**.
- **Personal ChatGPT subscription** — an admin can open **Integrations → ChatGPT subscription**, approve the device code on OpenAI’s site and return to **Check connection**. Under **Agents & models**, choose a subscription model for each agent that should use it. Other users cannot use that connection. Model access and usage limits depend on the account.
- **Data access** — the managed bridge checks that tools are disabled. Selected briefs and permitted context are sent to the configured provider. Use synthetic data for a first run.

[Expert setup and schedules](docs/agents.md) · [ChatGPT sign-in](docs/integrations.md#personal-chatgpt-subscription) · [Private Hermes service](docs/runbooks/hermes-profiles.md) · [Local model setup](docs/phase-3.md)

### Create campaign artwork

Admins with a linked ChatGPT subscription can select **Companion image** on an immediate marketing brief or open **Marketing → Image studio**. Choose a square post, landscape banner or portrait cover. Preview the image privately, attach it to a draft for review or download it for a document. Each request uses the connected account’s allowance. [Image studio guide](docs/marketing-hub.md#image-studio)

[![Image studio with a sample brief for a small business campaign](docs/assets/image-studio.png)](docs/marketing-hub.md#image-studio)

## Connect your main agent

Open **Integrations → Connect MCP**. An admin can create a read-only or management token and copy the hosted Streamable HTTP URL or a configuration for Codex or Hermes. MCP and REST tokens have separate creation forms. Start with **“Run tuesday_overview and list my agents. What needs attention?”**

**Marketing → Intelligence** compares two weeks of social engagement, organic search, website conversions and linked CRM wins. [Configure daily collection and decline alerts](docs/marketing-hub.md#daily-collection). [See the sample dashboard](docs/assets/intelligence.jpg) and [import daily performance](docs/MCP.md#campaign-intelligence).

**[Marketing Director](docs/marketing-hub.md#marketing-director)** highlights channel declines, proposes available test slots and drafts follow-ups with optional companion images. Review the weekly executive report template before scheduling. [Sample director screen](docs/assets/director.jpg) · [MCP workflow](docs/MCP.md#marketing-director)

**[Sales Director](docs/sales.md#sales-director)** ranks opportunities, flags stalled deals, recommends business-day follow-ups and prepares personalised email drafts for approval. [Sample dashboard](docs/assets/sales-director.jpg) · [Sales MCP workflow](docs/MCP.md#sales-director)

**[Operations](docs/executive.md#operations)** shows the company queue, estimated monthly costs, integration alerts and server polling. Each administrator gets a 07:00 SAST in-app briefing and incident alerts by default. Configure [live checks, renewal reminders and automatic draft recovery](docs/executive.md#monitoring-settings) under Monitoring settings. Open **Command centre → Operations** as an administrator. [Sample dashboard](docs/assets/operations.jpg)

**[CEO overview](docs/executive.md#ceo-overview)** brings monthly targets, approval links, risks, operating estimates and automation pauses together for administrators. Use the Marketing to Sales template to coordinate private drafts. [Example dashboard](docs/assets/ceo.jpg) · [MCP guide for executives](docs/MCP.md#ceo-overview)

**[Department managers](docs/execution.md#department-managers)** can select an eligible campaign and deal for new review tasks, prepare a Hermes draft and set a CRM follow-up date. Each permission starts off. [Sample dashboard](docs/assets/managers.jpg)

**[Autonomous Execution Engine](docs/execution.md)** turns completed reviews into tasks, tracks deadlines and links your campaign drafts and sales follow-ups. [Sample dashboard](docs/assets/execution.jpg)

**[AI Business Orchestrator](docs/orchestrator.md)** combines director handoffs, live growth findings and an executive briefing. Choose a private manual, daily or Monday review. [Sample briefing](docs/assets/orchestrator.jpg)

**[Financial Director](docs/freedom.md#financial-director)** turns a saved plan into monthly lead, opportunity and customer targets. Optionally share those counts with your private Hermes expert for a weekly action plan. [Sample targets](docs/assets/financial-director.jpg)

**[Financial freedom](docs/freedom.md)** compares subscription revenue against operating costs, reserves and a private income target. Preview growth scenarios and review campaign acquisition costs. [Sample dashboard](docs/assets/freedom.jpg)

**[Customer success](docs/customers.md)** tracks recurring revenue, at-risk accounts, renewals, customer interactions and campaign attribution. [Sample dashboard](docs/assets/customers.jpg)

**[Knowledge files and approval](docs/knowledge.md#files-and-delegation)** adds controlled downloads and per-token approval rights for text. [Example attachment](docs/assets/knowledge-files.jpg)

**[Google reporting](docs/growth.md#google-reporting)** lets each administrator connect Google once and select GA4 and Search Console properties across campaigns. [Setup screenshot](docs/assets/google.jpg)

**[Growth & SEO Director](docs/growth.md#growth--seo-director)** ranks daily website and organic search priorities, identifies keyword opportunities and tracks competitor mentions in your Search Console queries. [Sample dashboard](docs/assets/seo.jpg)

**[Growth Director](docs/growth.md)** brings sales follow-ups, campaign performance, search and website conversion trends together in the CEO overview. Enable a daily briefing or capped Hermes drafts. [Sample dashboard](docs/assets/growth.jpg)

**[Product launches](docs/knowledge.md#product-launches)** turns an approved feature into a campaign brief, LinkedIn and Facebook posts, and an email draft. Review optional Codex artwork, confirm social delivery in Tuesday and track performance. [Sample launch](docs/assets/product-launch.jpg)

**[Knowledge Hub](docs/knowledge.md)** keeps company facts, pricing, product features, personas, competitor research, brand assets and campaign lessons in one searchable library. Admins control Hermes references and partner sharing separately. Use [Import & monitor](docs/knowledge.md#import--monitor) to track product updates, check pricing and review campaign ideas. [Import screen](docs/assets/knowledge-import.jpg) · [Example library](docs/assets/knowledge.jpg)

The [MCP guide](docs/MCP.md) covers all 66 tools, including private agent profiles, schedules, run history, board tasks, CRM, sales and marketing. Under [Agent publishing](docs/MCP.md#delegate-social-publishing), admins can delegate internal approval and social publishing per management token and channel. Existing REST tokens retain their original permissions.

## Integrations and automation

Admins can choose from 11 services in [**Integrations → Setup guide**](docs/screenshots.md#connections-and-delivery). Open a service for setup instructions, permission requirements and next steps. An admin registers a provider app once per channel, then signs in and confirms the sending account. [OAuth setup](docs/integrations.md#sign-in-with-a-provider) covers Gmail, Outlook, Facebook Pages, Instagram professional accounts, existing WhatsApp Business numbers and LinkedIn profiles or organisations. Manual credentials remain available. Linking an account leaves delivery off until an admin enables it.

| Workflow | How it works |
| --- | --- |
| Email and WhatsApp | Prepare messages for Google Workspace, Microsoft 365 or WhatsApp Business. Deal follow-up rules can queue email drafts. |
| Social publishing | Queue approved copy and an optional image for LinkedIn or Facebook or a caption and public JPEG for Instagram. An admin or a delegated agent confirms publication through the outbox. Tuesday records the returned post ID in Marketing. |
| Incoming leads | Submit an authenticated website enquiry with a stable event ID to avoid duplicate deals on retries. |
| Hermes webhook | Send an outbox summary to a configured private Hermes gateway. |
| Board automation | React to cell changes, dates and updates with conditions, status changes, dates, notifications and signed webhooks. |

[Channel setup, approval and recovery](docs/integrations.md) · [REST API](docs/API.md) · [MCP tools](docs/MCP.md)

## Quick start

For local development, install the .NET 10 SDK specified in [global.json](global.json) and Docker with Compose. Run these commands from a terminal with Docker running.

```bash
git clone https://github.com/djgene01/tuesday-com.git
cd tuesday-com
docker compose -f docker/compose.yaml up -d --wait postgres redis
dotnet restore Tuesday.slnx
dotnet run --project src/Tuesday.Web --launch-profile http
```

Open <http://localhost:5205> and sign in with `admin@tuesday.local` and `Tuesday!Demo1`. These credentials are for the local Development seed only. Open **Academy** for the walkthrough or **Workspace** for the sample boards. Hermes and external channel credentials are optional.

The development dependencies listen on `127.0.0.1:5433` and `127.0.0.1:6379`. Check [readiness](http://localhost:5205/health/ready) if the app cannot reach them. To stop the dependencies while retaining their data, run `docker compose -f docker/compose.yaml down`.

## Deployment

| Profile | Setup |
| --- | --- |
| Docker Compose | [Production first run](docs/runbooks/production-first-run.md) with PostgreSQL 17, Redis and persistent storage. |
| Single managed .NET host | [Single-host guide](docs/runbooks/single-host.md) with SQLite, process-local SignalR and a private data directory. Use one app process. |
| Multiple instances | [Replica guide](docs/runbooks/multi-instance.md) with a shared key ring, PostgreSQL and a Redis backplane. |

For a **production Docker installation**, copy [the environment template](docker/.env.example) to `docker/.env`. Set the image tag, database password, client secret, signing certificate path and password. [Generate the signing certificate](docs/runbooks/signing-certificate.md) and supply `BOOTSTRAP_ADMIN_EMAIL` and `BOOTSTRAP_ADMIN_PASSWORD` for the first tenant.

```bash
docker compose -f docker/compose.release.yaml --env-file docker/.env up -d --build
```

Put the loopback listener on port 8080 behind an HTTPS reverse proxy with WebSocket support. Sign in with the bootstrap account, remove both bootstrap values and recreate the app container. Check `/health/live`, `/health/ready` and an interactive board. Keep secrets and backups outside source control.

[Backup and restore](docs/runbooks/backup-restore.md) · [Restore drill](docs/runbooks/restore-drill.md) · [Rollback](docs/runbooks/rollback.md)

## Architecture

```mermaid
flowchart LR
    UI["Blazor pages and boards"] --> Web["Tuesday.Web"]
    MCP["Main agent or Tuesday.Mcp"] --> Web
    API["REST /api/v1"]
    API --> Web
    Web --> Data["Tenant-scoped services and EF Core"]
    Worker["Tuesday.Worker"] --> Data
    Data --> PG[("PostgreSQL or single-host SQLite")]
    Web --> Cache[("Redis in PostgreSQL deployments")]
    Web --> Files["File storage"]
    Web --> Hermes["Optional private Hermes bridge"]
    Web --> Channels["Approved outbound deliveries"]
```

- **Web** combines server-rendered pages, interactive Blazor boards and SignalR updates. ASP.NET Core Identity handles sign-in and TOTP. OpenIddict and scoped API tokens protect API access.
- **Domain, Application and Contracts** define entities, permissions, projections and API types. **Infrastructure** provides EF Core persistence, tenant filters, queries, caching and storage.
- **Automation** uses the standalone worker for scheduled board sweeps. The web host also runs background services for expert drafts and deal follow-ups.
- **Developer tools** include the [hosted MCP endpoint and optional stdio bridge](docs/MCP.md). The bridge also supports the original four board tools for standard API tokens.

[Design system](docs/DESIGN.md) · [API reference](docs/API.md) · [Dependency review](docs/licenses/README.md) · [Clean-room protocol](Development-Plans/11-Clean-Room-Protocol.md)

## Testing

Run the full suite with the development services running. On Windows, [the portal test script](scripts/test-portal.ps1) can instead start disposable PostgreSQL and Redis containers on separate ports.

```bash
dotnet build Tuesday.slnx -c Release
dotnet test Tuesday.slnx -c Release --no-build
```

| Suite | Tests in 0.10.7 | Coverage |
| --- | ---: | --- |
| Unit | 107 | Permissions, projections, sanitising and automation rules |
| Isolation | 39 | Cross-tenant access and data boundaries |
| Integration | 231 | Authentication, boards, CRM, marketing, partners, experts, channels, reporting and Academy |
| **Total** | **377** | [Latest CI runs](https://github.com/djgene01/tuesday-com/actions/workflows/ci.yml) |

## Contributing

Add a regression test for behaviour changes. Use invariant formatting for numbers in machine-readable markup. For UI changes, run `npm ci` and `npm run css` with Node.js 24, then include any regenerated stylesheet. Refresh affected [screenshots](docs/screenshots.md) using a local account with fictional data. CI treats build warnings as errors and checks the stylesheet, dependency list, tests and code for secrets.

## Licence

[MIT](LICENSE) © 2026 djgene01
