# Shared daily agent log

Local agents and the dashboard assistant share a task list. The local writer creates **Agent Log YYYY-MM-DD.md** in one dedicated Obsidian folder. The note shows work in progress, its latest handoff, and today's starts, updates and finishes in Dublin time.

## Configure a writer

Install `tools/agent_log.py` on the agent's machine with Python 3.9 or later. Give each machine its own private state directory. On Windows, for example:

```powershell
$writer = "$env:LOCALAPPDATA\PersonalDashboard\AgentLog\bin\agent_log.py"
python $writer init --folder "$env:USERPROFILE\Documents\MyVault\Agent Log" --origin https://YOUR-DASHBOARD.onrender.com
```

Set `AGENT_LOG_KEY_SHA256` on the dashboard to the SHA-256 digest that initialization prints. To enroll another machine, append its digest to the comma-separated list. Each machine keeps its own key. Removing one digest revokes that machine's log access. Writers can read the shared task metadata and post status updates.

The default state directory is `%LOCALAPPDATA%\PersonalDashboard\AgentLog` on Windows and `$XDG_STATE_HOME/PersonalDashboard/AgentLog` (normally `~/.local/state/PersonalDashboard/AgentLog`) elsewhere. `AGENT_LOG_STATE` overrides that location. Keep it outside the vault. On Windows the write credential uses the signed-in user's DPAPI protection. On other platforms, only the current user can access the state directory and database by default.

## Record work

```powershell
$taskId = python $writer start --agent Codex --title 'Check invoice import' --ticket BAE-123
python $writer update $taskId --actor Codex --note 'Mapped the input format. The parser is next.'
python $writer finish $taskId --actor Codex --note 'Parser checks passed.'
```

A title and agent identify a task. Omit `--ticket` for work without a Jira issue. Start and finish also accept a short optional `--note`. The original owner stays attached when another agent updates the task. Use its UUID from the current daily file or the UUID printed by `start`. If an agent already has a stable UUID, it can pass `--task-id <uuid>` when starting. Retrying that start or finishing the same task twice is safe while the task is retained.

`sync` sends pending events and checks the hosted daily feed immediately. Every start, update and finish first saves the change locally, publishes the shared note and then tries to deliver it to the dashboard. Writers on the same machine share this note and the delivery queue. A conditional read returns no body when the saved log is current. The writer requests gzip for changed snapshots. No OpenAI request is made by this writer.

## Live updates from other machines and dashboard chat

Run `pythonw.exe <writer-path> watch` on Windows or `python3 <writer-path> watch` on another host. Use one listener per machine with the same account and state directory as the writer. On Windows, set the scheduled task to run at sign-in, repeat every 10 minutes for recovery, ignore new instances while running and allow the listener to run without a time limit. Replace the old minute-by-minute sync task. Agents should continue to run `sync` before reading the note.

The listener uses the same credentials as the writer. It subscribes to an event stream, checks the log on connection, and refreshes it when PostgreSQL signals a committed change. The stream carries no task details. Its keepalives check the connection and the Dublin date without downloading the log. During quiet periods the writer rechecks the feed every 10 minutes. A lost connection triggers a reconnect with backoff and a fresh check for missed events. The server permits eight simultaneous listeners per service instance, each using one database connection. When notifications are unavailable, manual sync, immediate local writes and periodic checks still work.

To upgrade, deploy the dashboard first, replace the writer script, and restart the listener. Keep the existing private state directory and credentials. A one-shot `sync` works with older servers that lack conditional reads.

## Daily rollover and delivery

The first sync after Dublin midnight writes the new daily file, carries unfinished tasks forward, and removes earlier files bearing the writer's matching date and generation marker. The private local database prunes acknowledged prior-day history and finished tasks. Unsent events survive offline periods and keep their original event IDs on retry.

The writer transmits the short task title, owner and acting agent, optional Jira key, status, handoff, IDs and timestamp. Use the commands or dashboard chat to share updates. Freeform text appended to the daily file stays local and expires with that file. Keep lasting notes elsewhere in the vault.

Start, update and finish record locally while offline. A delivery warning appears on stderr. Running `sync` directly returns a nonzero exit code when a read or write could not complete. The last successful dashboard check appears in the daily note when the remote view may be stale.
