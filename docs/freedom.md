# Financial freedom

Open **CEO overview → Financial freedom** or **Customer success → Financial freedom**. The dashboard is available to workspace administrators. Your monthly assumptions are stored separately for your account in each workspace. They are excluded from MCP tools and agent prompts.

1. Record subscriptions under Customer success. Enter actual cumulative campaign spend in Marketing.
2. Enter your monthly income target before tax, other staff costs, software and hosting, marketing and sales, other expenses, and a reserve in rand. Avoid double counting. Use zero for an expense that does not apply.
3. Enter the net rand increase in recurring revenue you expect to add each month after cancellations and downgrades. Enter zero to test flat revenue.
4. Choose **Preview** to test the scenario. **Save plan** persists the assumptions. Revenue and campaign amounts refresh from Tuesday when you reopen the dashboard.

## How to read the results

Monthly recurring revenue includes current active subscriptions. Annual plans contribute one twelfth of their full cycle value. The annual run rate uses the original amounts before monthly rounding. These are subscription estimates, not cash receipts.

Available income is monthly recurring revenue less operating costs and the reserve. Coverage compares that amount with the income target. The target month is the current South African month plus the monthly shortfall divided by net growth, rounded up to whole months. With zero growth and a shortfall there is no projected target date. The model assumes renewals and flat costs. It does not model taxes, investments, inflation or retirement needs.

At-risk revenue comes from current plans flagged by Customer success. The stress scenario subtracts the entire exposed amount once.

The campaign acquisition estimate divides all recorded campaign spend, including spend on campaigns with no conversions, by distinct companies attributed to a campaign on their first recorded started subscription. Later cancellations and renewals do not remove the original acquisition. Ties use subscription ID. Check missing campaign links and incomplete spend before using this estimate. It excludes sales payroll and other acquisition costs outside Marketing.

[Sample dashboard using fictional data](assets/freedom.jpg)

## Financial Director

Open **Financial freedom → Financial Director** as a workspace admin. Save your income plan first. [See a fictional example](assets/financial-director.jpg).

1. Select a future target month within ten years. The default is twelve months ahead. If paying companies exist, the initial price uses the current monthly revenue per company. Adjust it to the expected price for a new customer.
2. Enter the incremental monthly cost of serving one additional customer. Exclude fixed costs already in Financial freedom. Enter the monthly recurring contribution you expect to lose to cancellations or downgrades.
3. Enter the percentage of leads that become qualified opportunities and the percentage of qualified opportunities that become paying companies. Use comparable sales cohorts. Preview the result before saving.
4. Optionally allow expert access to the calculated counts. Save, then select **Load weekly template**. Review the proposed Monday 08:00 South African schedule and model. Saving the template replaces that expert’s existing mission, schedule and data selections. Agent runs consume model allowance.

The director subtracts current recurring revenue from the saved monthly requirement and adds expected recurring losses for the remaining months. It divides the resulting shortfall by the contribution per new customer. Monthly wins, opportunities and leads are rounded up at each stage. The model assumes constant pricing and conversion rates, immediate revenue from new customers and no sales cycle delay. It replaces the dashboard’s assumed growth with a required pace. Compare projected acquisition spend with the marketing allowance before committing to a campaign.

The calculation refreshes with revenue and time remaining. After the target month arrives, set another deadline for a new projection. Without permission, expert runs receive no calculated targets. With permission, they receive months remaining and four counts only from the private scenario. Separate agent data scopes and user-entered guidance still apply. Clear the checkbox and save to stop future sharing. This does not retract past drafts or stop an existing schedule. Pause the expert under **Experts** to stop runs.
