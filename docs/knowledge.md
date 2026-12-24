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

## Deployment

Apply the BusinessKnowledge migration on PostgreSQL. Single-host SQLite adds the table and index during startup. No sample entries or partner grants are created.
