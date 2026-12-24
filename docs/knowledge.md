# Business Knowledge Hub

Open **Knowledge Hub** from Tuesday’s sidebar or visit `/knowledge`. Search by title, product or details and filter by category. The [sample library](assets/knowledge.jpg) uses fictional data.

## Build a useful reference

1. Choose **New entry** and select Company, Product, Feature, Pricing, Persona, Brand, Asset, Competitor or Lesson. Use one entry per topic.
2. Use the same product name across entries and expert briefs, for example **HR For I.T**. Leave it blank for guidance that applies to every product. Include a source and an effective date where useful. Verify competitor claims independently.
3. For Pricing record an amount in rand, billing unit, tax treatment and relevant conditions. Upload PNG or JPEG brand images up to 3 MB. Record usage rights in Details.
4. Save an internal draft. Admins can approve the entry, opt it into Hermes, or share the entire approved entry with one named partner company. Keep credentials, confidential information and customer details out of shared references.

## Permissions and reuse

Members and admins can read internal entries. Members can create drafts and edit their own drafts. Only admins can approve, archive, choose a partner or activate Hermes use. A guest needs membership in the chosen partner company to read the entry or fetch its image. Viewers have no library access. Returning an entry to draft or archiving it removes active sharing and Hermes use. Existing copies, prior conversations and downloaded assets remain.

The Hermes option controls automatic text references for eligible expert drafts. Product-specific references match a complete product name in the brief or input context. Product matches precede general guidance. Tuesday considers the ten most recent matching entries in that order and includes complete entries within a limited text budget. Executive Assistant, Academy coach and delegated handoffs bypass automatic references. MCP tokens have their own admin-level read permissions. [MCP instructions](MCP.md#knowledge-hub)

In **Creative studio**, select an approved library image to copy it into the draft. Admins can also open approved Brand or Asset text in **Image studio** to preview and edit a visual brief before choosing to generate. The uploaded image itself is not sent as an image-generation reference.

## Campaign memory

In **Marketing → Intelligence** select a campaign and choose **Capture campaign lesson**. Review the seven-day comparison, missing days, linked wins and revenue. Add what changed, the evidence, and what you want to test next. Assign the product name. Save for review and enable Hermes use only after checking the conclusions. This creates a dated reference. It does not retrain the model or alter campaigns.

## Import & monitor

Open **Knowledge Hub → Import & monitor** as a workspace admin. [See the review screen](assets/knowledge-import.jpg).

1. Select **Check now** for HR For I.T features or plan pricing. **Start daily checks** repeats a successful check every 24 hours while the enabling admin retains access. The server polls every 15 minutes. Use **Check & pause** to stop. These two fixed HTTPS pages are the only remote sources.
2. For other products, paste public copy or upload a text, Markdown or HTML file up to 100 KB. Keep each label stable and submit the full source on each refresh. Up to 60 headings are supported. Use an HTML h3 immediately followed by a paragraph or these single-line Markdown examples.

    ```text
    ## Attendance
    Track hours and overtime.
    - **Faster payroll** Review exceptions before processing.
    Core | R175 | per user per month
    ```

3. Expand the source facts. Verify every claim and billing condition. Extraction uses patterns and can miss layout changes. Empty scans retain the previous findings. Changed or missing evidence flags the old entry and withholds it from Hermes prompts. Archive obsolete versions manually, especially if already shared. Existing partner access stays unchanged until you edit or archive the entry.
4. Review feature campaign ideas separately. Confirm release dates and availability. After approval choose **Use as campaign brief** to open an editable campaign. Saving, scheduling and delivery are separate steps.

### Local HR For I.T changes

Run `./scripts/sync-hr-knowledge.ps1 -Root "path/to/Hr For I.T" | Format-List` on the development machine to inspect the excerpts. Only public feature cards in Landing.razor and bold bullets in the customer-facing Academy overview are selected. Review the text before sending. Run again with `-Sync` and the management token in `TUESDAY_MCP_TOKEN` to send the excerpts to Tuesday at tuesday.adminsoftware.co.za after a release. This script runs on demand. The web server cannot read the local checkout.

## Product launches

Open **Marketing → Product launches**. [Sample review screen](assets/product-launch.jpg) uses a simulated strategist response.

1. Review the feature, confirm the release is available and check the product name. Enable Hermes references and **Prepare a launch on approval**. Alternatively choose a previously approved feature in Marketing. Each feature revision supports one launch.
2. Optionally request a private square Codex image. Both services use the connected model allowance. Use approved Brand, Persona, Benefit and Lesson entries to guide the strategist. If no brand instructions are available, check the proposed art direction carefully.
3. Refresh launch history to check the job. The worker checks every 15 seconds. Three drafts appear on separate working days at 09:00 SAST. Edit dates and copy in Marketing. Preview and save any chosen image before requesting review. The email title is the subject. Email delivery and recipient selection are separate.
4. Approve the exact social revision. Check the sending account and confirm public delivery in Product launches. Use the outbox to manage the schedule. A changed source revision, revoked Hermes access or outdated feature blocks scheduling and pauses automatic delivery at dispatch. Prepare a fresh launch from current evidence.
5. Connect daily collection per campaign or record verified metrics. HR For I.T drafts include homepage links with a shared campaign tag and distinct channel parameters. Use the displayed campaign tag in website collection. Link CRM deals to the campaign. The next launch for this product uses the previous measured campaign's recommendations, subject to data coverage. Channel results can include other posts.

A failed job requires an explicit retry. If the worker is interrupted for 15 minutes, check model usage before retrying. A failed image can be replaced in Image studio without regenerating the campaign.

## Deployment

Apply the BusinessKnowledge migration on PostgreSQL. Single-host SQLite adds the table and index during startup. No sample entries or partner grants are created.

## Files and delegation

Admins can attach up to five documents to an entry, 5 MiB each and 10 MiB combined. Supported types include PDF, DOCX, XLSX, PPTX and UTF-8 TXT, CSV or Markdown. Use trusted files. Type validation does not include malware scanning. Files inherit entry visibility. Approving an entry for a partner exposes the attachments to that partner. Files are excluded from Hermes prompts. `tuesday_knowledge_files` lists metadata and signed-in portal download links.

In **Account → Tokens → Knowledge approval**, choose one management token. Leave approval disabled, allow internal text only or allow text and Hermes references. A delegated agent may approve its own proposals. Inspect the exact draft and source before calling `tuesday_approve_knowledge` with id, revision and confirm set to true. Enabling agent_use also requires the References grant. Stale sources, files, images and partner access require a human decision. Revocation stops future approvals. Archive existing entries to withdraw them.
