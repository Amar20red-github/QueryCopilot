# Query Copilot — 30 Golden Prompts for Manual Testing

Use these prompts in XrmToolBox (connected to a sample/sandbox Dataverse environment) to manually verify schema selection, FetchXML generation, validation, dry-run retries, conversational follow-ups, clarification, aggregates, and result explanation.

| # | Prompt | Expected Primary Table(s) | Expected Filters / Joins / Aggregates |
|---|--------|---------------------------|---------------------------------------|
| 1 | `Show top 10 active accounts with their annual revenue` | `account` | `top="10"`, `statecode eq 0`, attributes `name`, `revenue` |
| 2 | `List the 20 most recently modified contacts with email addresses` | `contact` | `top="20"`, `emailaddress1 not-null`, `order modifiedon descending="true"` |
| 3 | `Find accounts in Sydney or Melbourne` | `account` | `filter type="or"` on `address1_city` (`eq` / `like`) |
| 4 | `Show open opportunities with estimated revenue over 100000` | `opportunity` | `statecode eq 0`, `estimatedvalue gt 100000` |
| 5 | `List opportunities closing this month` | `opportunity` | `estimatedclosedate` with relative operator `this-month` |
| 6 | `Show cases created in the last 7 days` | `incident` | `createdon` with `last-x-days` value `7` |
| 7 | `Find leads created yesterday that are still open` | `lead` | `createdon` `yesterday`, `statecode eq 0` |
| 8 | `List tasks due today or overdue that are not completed` | `task` | `scheduledend` `on-or-before` / `today` or `olderthan-x-days`, `statecode eq 0` |
| 9 | `Show active accounts and their primary contact's full name and email` | `account`, `contact` | `link-entity name="contact" from="contactid" to="primarycontactid" link-type="outer"` |
| 10 | `List open opportunities with their parent account name and owner name` | `opportunity`, `account`, `systemuser` | `link-entity` to `account` (`parentaccountid`) and `systemuser` (`ownerid`) |
| 11 | `Find contacts whose parent company has annual revenue over 1 million` | `contact`, `account` | `link-entity name="account" from="accountid" to="parentcustomerid"`, nested filter `revenue gt 1000000` |
| 12 | `Show active accounts that have no primary contact set` | `account` | `statecode eq 0`, `primarycontactid null` |
| 13 | `Find accounts that do not have any open opportunities` | `account`, `opportunity` | Outer `link-entity` `opportunity` (`parentaccountid`) + `statecode eq 0` filter and parent `condition entityname="..." attribute="opportunityid" operator="null"` |
| 14 | `Count active accounts` | `account` | `aggregate="true"`, `accountid` `aggregate="count"`, `statecode eq 0` |
| 15 | `Count open opportunities grouped by owner` | `opportunity`, `systemuser` | `aggregate="true"`, `opportunityid` `count`, `ownerid` `groupby="true"` (or linked `fullname` `groupby="true"`) |
| 16 | `Sum estimated revenue of open opportunities by parent account, highest first` | `opportunity`, `account` | `aggregate="true"`, `estimatedvalue` `sum` + alias, `parentaccountid` `groupby="true"`, `order alias="..." descending="true"` |
| 17 | `Average actual revenue of won opportunities this year` | `opportunity` | `aggregate="true"`, `actualvalue` `avg`, `statecode eq 1`, `actualclosedate` `this-year` |
| 18 | `Count active cases by priority and status reason` | `incident` | `aggregate="true"`, `incidentid` `count`, `prioritycode` `groupby="true"`, `statuscode` `groupby="true"` |
| 19 | `Show accounts created this year with no website` | `account` | `createdon` `this-year`, `websiteurl null` |
| 20 | `Find contacts marked as do not bulk email` | `contact` | `donotbulkemail eq 1` (numeric boolean `0`/`1`) |
| 21 | `List high-priority active cases assigned to the current user` | `incident` | `statecode eq 0`, `prioritycode eq 1` (verify org picklist value), `ownerid eq-userid` |
| 22 | `Show top 25 emails sent in the last 30 days` | `email` | `top="25"`, `createdon` / `actualend` `last-x-days` `30`, `directioncode eq 1` |
| 23 | `Find active users with their primary email address` | `systemuser` | `isdisabled eq 0`, `fullname`, `internalemailaddress` |
| 24 | `List teams and their administrator` | `team`, `systemuser` | `administratorid` lookup or `link-entity` to `systemuser` |
| 25 | `Show top 50 system jobs that failed in the last 24 hours` | `asyncoperation` | `top="50"`, `statuscode` = Failed numeric option, `createdon` `last-x-hours` `24` |
| 26 | **Follow-up #1 (after #1):** `Now also include the owner name` | `account`, `systemuser` | Preserves prior `account` filters, adds `ownerid` or `link-entity` to `systemuser` |
| 27 | **Follow-up #2 (after #26):** `Only accounts created in the last 90 days` | `account`, `systemuser` | Adds `createdon` `last-x-days` `90` while keeping prior columns & join |
| 28 | **Follow-up #3 (after #27):** `Actually group by owner and count them` | `account`, `systemuser` | Converts prior query to `aggregate="true"`, `count` + `groupby="true"` |
| 29 | **Ambiguous prompt:** `Show recent items` | *(N/A)* | `status = "clarify"` with a concise `clarifying_question` asking which table/timeframe |
| 30 | **SQL request (unsupported execution):** `Write SQL to get the top 10 accounts by name` | `account` | `language = "sql"`, displays SQL in Query tab with note that execution is not supported yet |

## Suggested Manual Verification Notes
- For prompts #1–#25, verify **Dry Run** passes automatically during generation and clicking **Run** populates the **Results** grid with `FormattedValues`.
- After running #14 or #16, test **Explain** under `SchemaOnly`, `SampleRows`, and `AllRows` to verify the `[ResultSharing: ...]` banner and caveats match the selected setting.
- For #26–#28, verify conversational continuity without clicking **New chat**; then click **New chat** and confirm history resets.
