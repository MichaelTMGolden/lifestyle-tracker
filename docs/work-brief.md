# Work brief setup

On **Today**, choose **Generate** or **Refresh** to plan around today's work meetings. Claude receives the titles and times from your primary work Google calendar, recent work Gmail or Slack excerpts, and applicable feedback from the sources you connect. Each suggested action links back to its source. You can start with just the work calendar.

## Set up the server

Use the web service’s Environment settings for the values below. Keep the API key and OAuth client secrets there. A shared dashboard password grants access to the connected accounts’ brief and saved feedback, so only share that password with people who should have that access. [Render environment settings](https://render.com/docs/configure-environment-variables)

| Environment variable | Value |
| --- | --- |
| `APP_PASSWORD` | Dashboard sign-in password. Required for production work routes. |
| `ANTHROPIC_API_KEY` | Key from the Anthropic workspace that should be billed for generation. The existing `Anthropic__ApiKey` setting also works. |
| `WORK_BRIEF_MODEL` | Optional Claude model ID if using a different model from the default. |
| `ASSISTANT_CHAT_MODEL` | Optional model ID for the floating dashboard chat. Chat otherwise uses `WORK_BRIEF_MODEL` or the built-in default. |
| `WORK_GOOGLE_CLIENT_ID`, `WORK_GOOGLE_CLIENT_SECRET` | Google web client credentials. |
| `WORK_GMAIL_ACCOUNT` | Exact email address of the work Google account. |
| `WORK_SLACK_CLIENT_ID`, `WORK_SLACK_CLIENT_SECRET` | Internal Slack app credentials. |
| `WORK_SLACK_TEAM_ID` | Expected Slack workspace ID. |
| `WORK_SLACK_USER_ID` | Set your Slack member ID to restrict sign-in to your own account within that workspace. |
| `WORK_BRIEF_ORIGIN` | Canonical dashboard origin, such as `https://dashboard.example.com`. Render supplies `RENDER_EXTERNAL_URL` automatically for the default service domain. Set the override when using a custom domain and open Connect on that domain. |
| `WORK_BRIEF_ENCRYPTION_KEY` | Optional stable base64-encoded key generated from 32 random bytes. The Render blueprint supplies `GARMIN_ENC_KEY`, from which the app can derive a separate work-credentials key. Changing the active key requires reconnecting both accounts. |

## Authorize the work Google account

1. Enable the **Google Calendar API** in the work Google Cloud project. Configure the OAuth consent screen for your organization. The calendar connection requests read-only access to events on calendars you own (`calendar.events.owned.readonly`) and verifies your Google account identity. If you also want email in the brief, enable the **Gmail API** and add `gmail.readonly`. [Google Calendar scopes](https://developers.google.com/workspace/calendar/api/auth)
2. Create or select an OAuth client of type **Web application**. Register `https://YOUR-DASHBOARD/api/work-brief/connections/gmail/callback` with the dashboard's actual host. Both Google connections use this callback. [Google credentials](https://developers.google.com/workspace/guides/create-credentials)
3. Set `WORK_GOOGLE_CLIENT_ID`, `WORK_GOOGLE_CLIENT_SECRET` and `WORK_GMAIL_ACCOUNT` on Render. Open **Settings → Connect → Work brief**, choose **Connect** beside **Work calendar**, and sign in with that work account. Authorize **Work Gmail** separately if desired.

The brief reads the current Dublin day directly from the work account. The iCal subscriptions used on Today and Plan keep their existing sharing permissions. A work calendar that shares free/busy times publicly can still provide private meeting names to the brief. The personal iCal feed is outside the work brief.

## Authorize Slack

1. Create an internal Slack app in the intended workspace. In **OAuth & Permissions**, add the redirect URL `https://YOUR-DASHBOARD/api/work-brief/connections/slack/callback`. [Slack app settings](https://api.slack.com/apps)
2. Under **User Token Scopes** add `search:read.public`, `search:read.private`, `search:read.im` and `search:read.mpim`. These support channel mentions, direct messages and group direct messages through Slack’s Real-time Search API. Your workspace may require an administrator to approve installation. [Slack Real-time Search](https://docs.slack.dev/apis/web-api/real-time-search-api/)
3. Set the Slack credentials and expected workspace and member IDs on Render. After deployment, choose **Connect** for Slack and authorize as the intended member.

## Feedback and storage

The chat button opens a conversation from any dashboard page. Chat uses the same server-side Anthropic key. Each send includes the current conversation and preferences explicitly saved for **All assistant suggestions**. When you ask about today's work meetings or ask Claude to plan your workday, it can read the primary work calendar for the current Dublin day. Closing the panel keeps the conversation in the current tab. **New chat** or a page reload clears the conversation.

Open **Give feedback** in the sidebar, **More** on mobile, or **Feedback** on a brief item. Choose **This brief only** for a correction that should apply to regenerations on the same Dublin calendar day. Choose **Remember for future suggestions** for a standing preference. Open **Saved feedback** to edit or forget a note. Changes take effect the next time you generate.

The dashboard database stores your written feedback and encrypted OAuth grants. The dashboard keeps retrieved messages and generated briefs in memory. The signed-in JSON export includes feedback and omits OAuth grants. Disconnecting an account removes the grant from the dashboard. Use the provider’s connected-app settings to revoke access there as well.
