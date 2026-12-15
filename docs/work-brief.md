# Daily brief setup

Open **Today** to see your daily brief. The dashboard prepares it at **8 am Europe/Dublin every day**, including weekends, and follows Dublin daylight saving time. Opening Today shows the saved result. Use **Refresh brief** when you want the dashboard to check again.

The personal section includes today's personal calendar, due or planned to-dos, open checklist entries, focused goals, and habit activity over the past seven Dublin dates. On each refresh the dashboard checks connected personal iCal feeds. A warning identifies when it uses previously synced events because a feed could not be read. Personal items are prepared directly on the dashboard server.

**First work block** and **You owe** highlight an unanswered human question, a decision requested from you, or a deliverable you owe. Each action needs a source showing that it is yours. An open, assigned Jira design deliverable can also qualify. The brief shows the requester or identifies your own commitment. When nothing qualifies, it leaves the action list empty. Upcoming work meetings show their actual titles and Dublin start times in a separate section. **In progress** shows work already underway. Use the source links to open the original requests.

Opening today's saved brief also checks the current status of tickets and pull requests linked to suggested actions. This check can move work into **In progress** or remove a finished item without a full refresh or OpenAI call. For this to catch an agent starting a task, have the agent mark its ticket **In Progress** when it starts.

The first search for older unanswered questions covers the previous 90 days of work Gmail and Slack. Each morning or manual refresh checks another batch and checks saved questions for replies. Gmail includes archived mail addressed or copied to you. Slack checks direct messages and channel mentions within your existing access. Each question shows who asked, when, and a link back to its source.

A saved question stays in **You owe** across days, including after it passes the 90-day discovery window. A verified reply closes it on refresh. Tick the box next to an item in **First work block** or **You owe** when you have handled it, or in **Waiting on** once you have followed up. The confirmation offers **Undo**. The tick records the work in the dashboard. A new question in the same conversation can appear separately. If a conversation cannot be checked, its existing question stays open.

For Slack, the brief looks for replies you posted in the same channel or DM, including ordinary messages and thread replies. When you circle back days later, the brief can compare your message with the specific open question. Ambiguous follow-ups stay open. You can ask dashboard chat who you followed up with. For a tracked question it matched, chat can show the date and link to your reply. A promise in that reply can still be a separate action.

Open **Source details** for scan counts, search limits and incomplete reply checks. When a source fails, the summary flags the problem. **In progress → Finished by agents** shows recent handoffs.

**Refresh brief** checks the connected sources again. The dashboard reuses the work suggestions when the same day's evidence, saved feedback and relevant time context still match. If the work refresh fails and an earlier work brief is available from today, a warning shows when that work section was last checked.

## Agent activity from Obsidian

Each agent uses the writer to record a start, update or finish. Agents on the PC and the hosted dashboard assistant share one Markdown note per Dublin day. The writer sends structured events and reads the shared day back. A handoff can include a short outcome, blocker or next step. The writer only manages its generated daily files in the chosen folder. On rollover it removes earlier generated notes and carries forward open tasks. A PC that was asleep catches up on the next sync.

Use the same task ID for the start and finish. Include the Jira key as soon as it is known at the start. In-progress claims and recent finishes appear on Today. A finish describes the agent's task; a linked Jira issue or pull request can still be open. The brief filters out automated alerts and GitHub review requests when choosing your next action.

Dashboard chat can read the shared log on request and preview a start, update or finish by task ID, exact title or unique Jira key. Confirmed dashboard actions post a short activity description. The daily brief applies activity directly without a model call. When the owner asks the chat assistant about agent activity, selected log entries are sent to its configured model so it can answer.

Configure `AGENT_LOG_KEY_SHA256` on the server with the SHA-256 digest printed by the writer during setup. The secret itself stays with the writer. The key permits reading the current agent log and sending agent events. Removing its digest revokes that writer. The dashboard assistant uses its existing authenticated server session.

See the [shared log writer commands](../tools/agent-log.md) for setup, handoffs and sync.

## Set up the server

Create a project API key in the OpenAI account that should pay for dashboard chat and work briefs. Check that the project has API billing or credits available. OpenAI bills API requests separately from a ChatGPT subscription. [OpenAI API keys](https://platform.openai.com/api-keys) · [API and ChatGPT billing](https://help.openai.com/en/articles/9039756-managing-billing-for-chatgpt-and-the-api-platform)

In Render, open the dashboard web service, select **Environment → Edit → Add variable**, enter the values for the features you want and choose **Save and deploy**. Enter secret values directly in Render. The dashboard password grants access to chat, the connected accounts’ brief and saved feedback. [Render environment settings](https://render.com/docs/configure-environment-variables)

| Environment variable | Value |
| --- | --- |
| `APP_PASSWORD` | Dashboard sign-in password. Required for production work routes. |
| `OPENAI_API_KEY` | Server-side OpenAI project key used for dashboard chat and work briefs. |
| `OPENAI_MODEL` | Optional model ID for both features. Defaults to `gpt-5.4-mini`. Choose a model available to your API project that supports Chat Completions, function calls and Structured Outputs. |
| `PERSONAL_GOOGLE_CLIENT_ID`, `PERSONAL_GOOGLE_CLIENT_SECRET` | Google web client credentials from your personal project for the shared work calendar and optional personal Gmail. |
| `PERSONAL_GOOGLE_ACCOUNT` | Exact personal Google address for these connections. Personal Gmail requires a separate address from the work mailbox. |
| `SHARED_WORK_CALENDAR_ID` | Exact Google Calendar ID of the shared work calendar. For a primary work calendar this is usually its owner's work email address. |
| `WORK_GOOGLE_CLIENT_ID`, `WORK_GOOGLE_CLIENT_SECRET` | Google web client credentials for optional work Gmail or direct work-calendar access. The project can be personally owned. |
| `WORK_GMAIL_ACCOUNT` | Exact email address of the work account authorizing Gmail or direct work-calendar access. |
| `WORK_SLACK_CLIENT_ID`, `WORK_SLACK_CLIENT_SECRET` | Credentials for the dashboard's authorized Slack integration. |
| `WORK_SLACK_TEAM_ID` | Expected Slack workspace ID. |
| `WORK_SLACK_USER_ID` | Set your Slack member ID to restrict sign-in to your own account within that workspace. |
| `WORK_GITHUB_REPOS` | Comma-separated list of exact GitHub repositories in `owner/repo` format. |
| `WORK_GITHUB_TOKEN` | Fine-grained personal access token for the selected repositories with **Issues: Read-only** and **Pull requests: Read-only**. |
| `WORK_JIRA_SITE`, `WORK_JIRA_CLOUD_ID` | Jira Cloud hostname (for example, `example.atlassian.net`) and its cloud ID (UUID). |
| `WORK_JIRA_PROJECTS` | Comma-separated list of Jira project keys to check. |
| `WORK_JIRA_EMAIL`, `WORK_JIRA_TOKEN` | Atlassian account email and scoped API token with `read:jira-work`. |
| `WORK_BRIEF_ORIGIN` | Canonical dashboard origin, such as `https://dashboard.example.com`. Render supplies `RENDER_EXTERNAL_URL` automatically for the default service domain. Set the override when using a custom domain and open Connect on that domain. |
| `WORK_BRIEF_ENCRYPTION_KEY` | Optional stable base64-encoded key generated from 32 random bytes. The Render blueprint supplies `GARMIN_ENC_KEY`, from which the app can derive a separate work-credentials key. Changing the active key requires reconnecting both accounts. |

## Read a shared work calendar through your personal account

1. In Google Calendar, share the work calendar with your personal address using **See event details**. Accept the subscription in your personal account and verify you can see an ordinary meeting title. [Google calendar sharing](https://support.google.com/calendar/answer/37082)
2. In your **personal Google Cloud project**, enable the Google Calendar API. Configure Google Auth Platform with an external audience and create a **Web application** OAuth client. Register `https://YOUR-DASHBOARD/api/work-brief/connections/gmail/callback`, replacing `YOUR-DASHBOARD` with the dashboard host. The Google connections share this callback. An app with an external audience in Testing issues refresh tokens that normally expire after seven days with these scopes. For ongoing use, configure the app's production publishing status and check the Google verification requirements that apply to your deployment. [Google web OAuth](https://developers.google.com/identity/protocols/oauth2/web-server) · [Google token expiration](https://developers.google.com/identity/protocols/oauth2#expiration)
3. Set all four personal-calendar variables above. On the dashboard, go to **Settings → Connect → Work brief → Work calendar** and sign in with the personal address. Google grants read-only access to events on calendars visible to that account. The dashboard limits lookups to the calendar ID you configured and the current Dublin day. [Google Calendar scopes](https://developers.google.com/workspace/calendar/api/auth)

The iCal subscriptions on Today and Plan have their own permissions. To use the older direct work-account connection, leave the four personal-calendar variables unset and configure the `WORK_GOOGLE_*` credentials and `WORK_GMAIL_ACCOUNT` for the work calendar owner.

## Personal Gmail in chat

Enable the Gmail API in the personal project and use the same callback and three `PERSONAL_GOOGLE_*` settings above. Choose **Settings → Connect → Personal Gmail**. Archiving requires the [Gmail modify permission](https://developers.google.com/workspace/gmail/api/auth/scopes). This is a separate connection from work Gmail and Calendar. The daily brief does not check this mailbox.

- **Clean up my personal email** previews up to 15 read promotions older than 30 days. To change the cutoff, ask **Archive promotions older than 60 days**. The dashboard screens for mailing lists and skips starred or important messages, attachments, replies and likely receipts. Review the list, untick any messages you want to keep and choose **Archive selected** within 15 minutes. The dashboard checks each message again before removing its Inbox label. Use **Move to Inbox** in Gmail to restore it.
- **Find subscriptions I should unsubscribe from** groups repeat promotional senders over the last 90 days. Follow a link to review the message and unsubscribe yourself.
- **Show me important emails I’ve missed** checks for unread inbox messages marked important or starred over the last 30 days.

These are limited checks. Each starts with up to 30 matches. Cleanup checks up to 30 more if the first batch has no eligible messages. The dashboard reads headers and Gmail metadata for these commands. Message bodies, attachments and preview rows stay out of the model conversation.

## Optional work Gmail

The Gmail connection can use a web client in a personally owned Google Cloud project. Enable the Gmail API, register the same callback above, and set `WORK_GOOGLE_CLIENT_ID`, `WORK_GOOGLE_CLIENT_SECRET` and `WORK_GMAIL_ACCOUNT` on Render. Choose **Work Gmail → Connect** and authorize the **work mailbox**. Workspace app-access policies apply to that sign-in. Calendar sharing grants no mailbox access. [Gmail API scopes](https://developers.google.com/workspace/gmail/api/auth/scopes)

The Gmail grant can read the mailbox. In addition to older-question discovery and reply checks, each refresh reads up to 20 recent threads from the last seven days in Inbox and Sent. It excludes spam, trash, drafts, promotions and social messages and selects short excerpts for the work brief.

## Optional Slack

Slack requires a dashboard-compatible app authorized in the intended workspace. A Slack connection in another AI client belongs to that client. If the workspace has no approved app for the dashboard, leave Slack disconnected. Calendar and Gmail can each supply a brief independently. [Slack Real-time Search](https://docs.slack.dev/apis/web-api/real-time-search-api/)

For an approved integration, configure `https://YOUR-DASHBOARD/api/work-brief/connections/slack/callback` as its redirect URL. Set the client credentials and expected workspace and member IDs on Render. Choose **Slack → Connect** and sign in as the intended member. The integration uses the user scopes `search:read.public`, `search:read.private`, `search:read.im` and `search:read.mpim` to read recent channel mentions and direct messages. Access to private conversations also depends on the member's Slack consent. [Slack app settings](https://api.slack.com/apps) · [Slack search scopes](https://docs.slack.dev/apis/web-api/real-time-search-api/#required-scopes)

## Optional GitHub and Jira

For GitHub, create a fine-grained personal access token under your work GitHub identity, select the repository owner and choose **Only select repositories**. Grant read access to Issues and Pull requests. Add the token and the same exact repository names in Render. For Jira, create a scoped API token for your Atlassian account, then add your site hostname, cloud ID, project keys, email and token in Render. You can find your site's cloud ID by opening `https://YOUR-SITE.atlassian.net/_edge/tenant_info`. The app limits Jira requests to your selected projects. The Jira token's provider permissions can be broader than that list. [GitHub token settings](https://docs.github.com/en/authentication/keeping-your-account-and-data-secure/managing-your-personal-access-tokens) · [Atlassian scoped API tokens](https://support.atlassian.com/atlassian-account/docs/manage-api-tokens-for-your-atlassian-account/)

After you save and deploy in Render, **Settings → Connect → Work brief** shows each tracker’s configuration status. Scheduled and manual refreshes search within the selected repositories and projects, taking the most recently updated items in each group.

| Source | Active work checked per refresh |
| --- | --- |
| GitHub | Up to 20 open issues assigned to you, 20 open pull requests you authored and 20 pull requests awaiting your review. |
| Jira | Up to 50 issues assigned to you in the In Progress status category and 20 assigned issues in To Do. In Review is included when your Jira workflow maps it to In Progress. |

The brief also checks references to individual issues and pull requests in its other sources. Completed work is omitted. If a tracker cannot be read, the brief reports the gap.

OpenAI receives the selected item’s title, reference, state and how the owner is involved. Tracker file contents, diffs, descriptions and comment bodies are excluded from the model input. To stop using a tracker, remove its token from the Render environment and deploy. You can also revoke the token in the provider's account settings.

## Chat and actions

Ask “What should I do next?” for the suggestion on Today. Ask “What can I fit in right now?” for something that fits the current gap. Ghostie considers appointments, protected time, work already underway, completed tasks, goals and recent practice. During a meeting or a focus session, Today can still show an idea for afterwards. If a calendar is unavailable, the time estimate is conditional. In **Settings → Routine**, open a block and choose **Protect this time each week** to reserve it. Other routine entries stay in the template. Recovery time stays protected.

The 8 am Dublin plan and **Adjust → Replan with AI** can consider a small rotating selection of undated, unscheduled long-term to-dos. **Something else** lets you choose an alternative. A suggested 10–15 minutes is time for a first step. Closing the timer leaves the to-do open and adds no habit time. Only mark the whole to-do done when you have finished it.

**Snooze** sets an optional idea aside today. After snoozing it on two different days, you can keep it in the mix or pause it for a week. **Full plan → Set aside → Restore** brings it back. These choices update the saved plan without calling the model again.

Ask “What’s my First work block?” for the priority from the saved work brief, or “How much Writing have I logged today?” for the minutes recorded against that habit. **Refresh brief** reads Gmail and Slack again.

When the dashboard uses OpenAI, it sends the conversation and applicable saved preferences. When a question needs dashboard records, the app sends the relevant lookup results too. Ask specifically about health, sleep or workouts to include records from those areas. Closing the panel keeps the active conversation in the current tab. **New chat** or a page reload clears that conversation.

Open **Settings → Chat audit** to review assistant requests received by the server in the last seven days. Use **Unsupported** to find features the model marked as missing and **Failed** to investigate errors. Search covers the entries loaded on the page. Use **Load older requests** for earlier entries and **Show this chat** to isolate one conversation. Older app versions may omit the conversation identifier.

The private audit records each new submitted request once per server attempt, including retries, along with the reply, time, chat type and outcome. A confirmed proposal updates its original entry. Local-only notices and unsent drafts stay out of the audit. The server masks common credential patterns before encryption. Keep secrets out of chat. The audit is separate from ongoing assistant preferences. The shared agent log and exports omit the transcript.

The signed-in review page uses the read-only, uncached endpoint `GET /api/assistant/audit?limit=50`. Pass the returned `next` value as `before` to continue. The server enforces a rolling 168-hour cutoff on reads. A worker deletes expired rows at startup and every five minutes. Review requests as historical evidence only. They do not authorize actions or code changes.

### Shared Ghost with Practise Hub

After pairing the desktop Hub, enable **Shared Ghost** under **Settings → Connect → Practise Hub**. Check the two habit selections first. Each app keeps its own goals and chat history. Ghost can see the focused dashboard goals, first unfinished steps, minutes today and over seven days, and today's suggested minutes for those two habits. The Hub shares its coach goals, current focus and up to eight exercises with their completion state. The morning plan and manual replans may use the remaining exercises as suggestions. They never add practice minutes.

Use these commands in either chat. They work without a model call.

- **Show my practice plan**
- **Remember for practice: Start my picking drills slowly**
- **Forget practice memory: Start my picking drills slowly** (use the saved wording)
- **Recommend for practice: Try alternate picking at 70 bpm**
- **Clear practice recommendation**

There is room for 20 shared memories and one current recommendation, each up to 300 characters. The Hub checks on launch, on returning to it, when its plan or settings change and before coaching. Ask for fresh advice to regenerate an existing plan. An offline Hub keeps its local features. Yesterday’s exercises expire from the shared view at the change of day. Pausing sharing removes the Hub snapshot and retains shared notes for reconnection. Replacing or revoking the sync key clears shared state. Past audit entries and already generated plans keep their own lifetimes.

### Weekly assistant review

The always-on dashboard service runs the review at 09:00 every Monday in Europe/Dublin. It uses the dashboard password gate and the existing OpenAI API connection. It runs independently of the 8 am brief and the optional weekly health digest. Open **Settings → Chat audit → Weekly chat review** or follow the link on the full daily brief. The brief requests only the report status and counts. Opening either page never starts an analysis.

Type **Review my chats** in the assistant to check the past seven days at any time. The reply links to the full result in Chat audit. An unchanged sample reuses the latest analysis. A confirmation that changes a request’s outcome counts as a change. The latest on-demand report is stored separately alongside the encrypted weekly report and checkpoint. The next successful Monday review replaces the weekly report and clears the preceding on-demand result. A manual run leaves the weekly schedule and retries intact.

The weekly review covers the period since the previous Monday cutoff, subject to the 168-hour audit window. Both reviews use up to 150 of the most recent eligible entries and skip labelled audit tests and review commands. The server masks common identifiers and sends short request and reply excerpts, outcomes, action types and temporary conversation labels to OpenAI. Masking is best effort. The model has no tools and returns up to three suggested improvements. An empty period needs no model request.

On restart the worker checks the saved deadline. It marks incomplete periods as partial, including the first report, significant delays and weeks that exceed the input cap. If an analysis fails it retries after 10 minutes and then after another 30 minutes. A subsequent failure leaves the last successful report available with a warning until the following week.

## Chat shortcuts

| What to ask | What happens |
| --- | --- |
| “Add clean email to my to-do list.” | Adds the task directly to the Plan inbox. |
| “Add 15 to guitar.” | Adds 15 minutes to today's total and credits the focused goal if Guitar tracks time. Chat asks before interpreting a number as minutes for a check-off habit. |
| “Actually, that was 10 minutes.” | Replaces the duration of the session you just logged in chat. Earlier sessions stay intact. The original goal gets the difference, even if you have switched focus. |
| “Undo that.” | After a new log, removes that session and restores the previous daily total and completion status. After a correction, restores the session’s previous duration. |
| “Log 10 minutes of writing.” | Records the time immediately when the habit is clear. |
| “I’m sick today. Lighten my schedule.” | The individual dashboard tasks to defer and routine blocks to use for recovery. Meetings keep their original times. |
| “Remember to put blocked colleagues first.” | The wording of the preference before saving it for future chats and briefs. |
| “Remember that I prefer a lighter plan on Fridays.” | Saves the preference for future chat replies and work briefs. Edit or forget it under **Give feedback → Saved feedback and settings**. |

Clear commands return a receipt. If several habits match, give the full habit name. When chat shows a preview, confirm it to save the change.

Use the correction or undo as your next message in the same chat on the same day. The server verifies the preceding request against one encrypted receipt for the latest practice change. If another session was saved, the day was edited, or the chat was reset, it leaves your time alone. These shortcuts apply only to practice logged through chat.

## Feedback and storage

Open **Give feedback** in the sidebar or under **More** on mobile. Write what should change, choose **Save feedback**, then refresh the brief. By default the note applies to that Dublin calendar day. For a standing preference, open **Saved feedback and settings** and choose **This and future work briefs** or **Chat and future work briefs** before saving. You can also edit or forget an existing note there.

The dashboard database keeps an encrypted copy of the latest brief so you can reopen it after leaving Today or restarting the service. Saved work items include titles, summaries and source links. The dashboard processes raw message excerpts in memory. It also stores your written feedback and encrypted OAuth grants. The signed-in JSON export includes feedback and omits the saved brief and OAuth grants. Disconnecting a Work brief account clears the saved brief and removes that account’s grant. Use the provider’s connected-app settings to revoke access there as well.
