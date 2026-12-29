"""Synchronize one daily Obsidian work log with the personal dashboard."""
import argparse
import calendar
import contextlib
import ctypes
import gzip
import hashlib
import http.client
import io
import json
import os
from pathlib import Path
import re
import secrets
import sqlite3
import sys
import tempfile
import time
import unicodedata
import zlib
from datetime import datetime, timedelta, timezone
from urllib import error, parse, request
from uuid import UUID, uuid4
from zoneinfo import ZoneInfo, ZoneInfoNotFoundError


def state_path():
    if os.environ.get("AGENT_LOG_STATE"):
        return Path(os.environ["AGENT_LOG_STATE"]).expanduser()
    if os.name == "nt":
        return Path(os.environ["LOCALAPPDATA"]) / "PersonalDashboard" / "AgentLog"
    return Path(os.environ.get("XDG_STATE_HOME", Path.home() / ".local/state")) / "PersonalDashboard" / "AgentLog"


def protect(data, decrypt=False):
    """Use current-user Windows DPAPI. Other platforms use a private state directory."""
    if os.name != "nt":
        return data

    class Blob(ctypes.Structure):
        _fields_ = [("size", ctypes.c_uint32), ("data", ctypes.c_void_p)]

    buf = ctypes.create_string_buffer(data)
    source = Blob(len(data), ctypes.cast(buf, ctypes.c_void_p))
    dest = Blob()
    crypto = ctypes.WinDLL("crypt32", use_last_error=True)
    fn = crypto.CryptUnprotectData if decrypt else crypto.CryptProtectData
    if not fn(ctypes.byref(source), None, None, None, None, 1, ctypes.byref(dest)):
        raise OSError("Windows could not unlock the writer credential for this user.")
    try:
        return ctypes.string_at(dest.data, dest.size)
    finally:
        ctypes.windll.kernel32.LocalFree(ctypes.c_void_p(dest.data))


def timestamp():
    return datetime.now(timezone.utc).isoformat(timespec="microseconds")


def instant(text):
    value = datetime.fromisoformat(text.replace("Z", "+00:00"))
    if value.tzinfo is None:
        raise ValueError("A status timestamp must include its UTC offset.")
    return value.astimezone(timezone.utc)


def dublin(value):
    try:
        return value.astimezone(ZoneInfo("Europe/Dublin"))
    except ZoneInfoNotFoundError:
        # Windows does not bundle an IANA database. Dublin summer time starts and
        # ends at 01:00 UTC on the last Sundays of March and October.
        utc = value.astimezone(timezone.utc)
        def change(month):
            day = datetime(utc.year, month, 31, 1, tzinfo=timezone.utc)
            return day - timedelta(days=(day.weekday() - calendar.SUNDAY) % 7)
        offset = 1 if change(3) <= utc < change(10) else 0
        return utc.astimezone(timezone(timedelta(hours=offset)))


@contextlib.contextmanager
def writing(db):
    db.execute("BEGIN IMMEDIATE")
    try:
        yield
        db.execute("COMMIT")
    except BaseException:
        db.execute("ROLLBACK")
        raise


def open_db(folder):
    folder = folder.resolve()
    if any((p / ".obsidian").is_dir() for p in (folder, *folder.parents)):
        raise ValueError("Place AGENT_LOG_STATE outside the Obsidian vault.")
    folder.mkdir(mode=0o700, parents=True, exist_ok=True)
    if os.name != "nt":
        folder.chmod(0o700)
    path = folder / "writer.sqlite3"
    os.close(os.open(path, os.O_CREAT | os.O_RDWR, 0o600))
    db = sqlite3.connect(path, timeout=30, isolation_level=None)
    db.row_factory = sqlite3.Row
    if db.execute("PRAGMA auto_vacuum").fetchone()[0] != 1:
        db.execute("PRAGMA auto_vacuum=FULL")
        if db.execute("PRAGMA auto_vacuum").fetchone()[0] != 1:
            # Existing databases change auto-vacuum layout only when rebuilt.
            db.execute("VACUUM")
    db.executescript("""
        CREATE TABLE IF NOT EXISTS config (
            id INTEGER PRIMARY KEY CHECK(id=1), folder TEXT NOT NULL, origin TEXT NOT NULL, credential BLOB NOT NULL
        );
        CREATE TABLE IF NOT EXISTS tasks (
            id TEXT PRIMARY KEY, title TEXT NOT NULL, agent TEXT NOT NULL, ticket TEXT,
            started TEXT NOT NULL, finished TEXT, updated TEXT NOT NULL, note TEXT, actor TEXT
        );
        CREATE TABLE IF NOT EXISTS pending (
            seq INTEGER PRIMARY KEY, event_id TEXT NOT NULL UNIQUE, task_id TEXT NOT NULL,
            status TEXT NOT NULL, occurred_at TEXT NOT NULL, note TEXT, actor TEXT, sent INTEGER NOT NULL DEFAULT 0
        );
        CREATE TABLE IF NOT EXISTS feed (
            id INTEGER PRIMARY KEY CHECK(id=1), read_at TEXT NOT NULL, truncated INTEGER NOT NULL, problem TEXT
        );
        CREATE TABLE IF NOT EXISTS feed_validator (
            id INTEGER PRIMARY KEY CHECK(id=1), day TEXT NOT NULL, etag TEXT NOT NULL
        );
    """)
    if db.execute("PRAGMA user_version").fetchone()[0] == 0:
        with writing(db):
            # Preserve the protected credential, task IDs and pending events on
            # installations initialized before the daily writer was updated.
            for table, columns in (
                ("tasks", {"updated": "TEXT", "note": "TEXT", "actor": "TEXT"}),
                ("pending", {"sent": "INTEGER NOT NULL DEFAULT 0", "note": "TEXT", "actor": "TEXT"}),
                ("feed", {"problem": "TEXT"})
            ):
                existing = {row["name"] for row in db.execute(f"PRAGMA table_info({table})")}
                for name, sql_type in columns.items():
                    if name not in existing:
                        db.execute(f"ALTER TABLE {table} ADD COLUMN {name} {sql_type}")
            db.execute("UPDATE tasks SET updated=COALESCE(finished,started) WHERE updated IS NULL")
            db.execute("PRAGMA user_version=1")
    return db


def normalize_origin(origin):
    u = parse.urlsplit(origin)
    local = u.scheme == "http" and u.hostname in ("127.0.0.1", "::1", "localhost")
    if (u.scheme != "https" and not local) or not u.hostname or u.username or u.password or u.path not in ("", "/") or u.query or u.fragment:
        raise ValueError("Provide the dashboard HTTPS origin (HTTP is allowed for localhost tests).")
    return u.scheme + "://" + u.netloc


def report(message, stream):
    if stream is not None:  # Hidden Windows scheduled tasks have no console handles.
        print(message, file=stream, flush=True)


def init(db, folder, origin):
    folder = folder.expanduser().resolve()
    origin = normalize_origin(origin)
    if state_path().resolve().is_relative_to(folder):
        raise ValueError("Place AGENT_LOG_STATE outside the Obsidian vault.")
    with writing(db):
        config = db.execute("SELECT * FROM config").fetchone()
        if config:
            if (config["folder"], config["origin"]) != (str(folder), origin):
                raise ValueError("This writer already uses a different folder or dashboard. Choose a separate AGENT_LOG_STATE.")
            token = protect(config["credential"], decrypt=True)
        else:
            token = secrets.token_urlsafe(32).encode()
            folder.mkdir(parents=True, exist_ok=True)
            db.execute("INSERT INTO config VALUES(1,?,?,?)", (str(folder), origin, protect(token)))
    report(hashlib.sha256(token).hexdigest(), sys.stdout)


def short_text(value, name, maximum):
    value = value.strip()
    if not value or len(value.encode("utf-16-le")) // 2 > maximum or any(unicodedata.category(c) == "Cc" for c in value):
        raise ValueError(f"{name} must be a single line of 1–{maximum} characters.")
    return value


def new_event(db, task, status, when, note, actor):
    db.execute("""INSERT INTO pending(event_id,task_id,status,occurred_at,note,actor)
        VALUES(?,?,?,?,?,?)""", (str(uuid4()), task, status, when, note, actor))


def start(db, task, title, agent, ticket=None, note=None):
    if UUID(task).int == 0:
        raise ValueError("Provide a nonzero task UUID.")
    title = short_text(title, "Title", 160)
    agent = short_text(agent, "Agent", 60)
    ticket = ticket.strip().upper() if ticket else None
    note = short_text(note, "Handoff", 300) if note is not None else None
    if ticket and (len(ticket) > 48 or not re.fullmatch(r"[A-Z][A-Z0-9_]*-[1-9][0-9]*", ticket)):
        raise ValueError("Enter a Jira issue key such as BAE-123.")
    with writing(db):
        row = db.execute("SELECT * FROM tasks WHERE id=?", (task,)).fetchone()
        if row:
            if (title, agent, ticket) != (row["title"], row["agent"], row["ticket"]):
                raise ValueError("This task ID already belongs to a different task.")
            return
        when = timestamp()
        db.execute("""INSERT INTO tasks(id,title,agent,ticket,started,updated,note,actor)
            VALUES(?,?,?,?,?,?,?,?)""", (task, title, agent, ticket, when, when, note, agent))
        new_event(db, task, "started", when, note, agent)


def transition(db, task, status, note=None, actor=None):
    note = short_text(note, "Handoff", 300) if note is not None else None
    if status == "update" and not note:
        raise ValueError("An update needs a short handoff.")
    with writing(db):
        row = db.execute("SELECT * FROM tasks WHERE id=?", (task,)).fetchone()
        if not row:
            raise ValueError("Unknown task ID. Sync with the dashboard or use the ID in today's log.")
        actor = short_text(actor, "Actor", 60) if actor is not None else row["agent"]
        if row["finished"]:
            if status == "finished":
                return
            raise ValueError("This task has finished. Start a new task for additional work.")
        when = max(timestamp(), row["updated"] or row["started"])
        db.execute("UPDATE tasks SET updated=?,note=COALESCE(?,note),actor=?,finished=? WHERE id=?",
                   (when, note, actor, when if status == "finished" else None, task))
        new_event(db, task, status, when, note, actor)


def markdown_text(value):
    # Encode Markdown and Obsidian syntax before rendering untrusted text.
    syntax = r"\`[]!()<>*_#~|^%&:=$"
    return "".join(f"&#{ord(c)};" if c in syntax or c in "\r\n" else c for c in value)


HEADER = "<!-- dashboard-agent-log:daily:"
END = "<!-- dashboard-agent-log:end -->"
FILE = re.compile(r"Agent Log (\d{4}-\d{2}-\d{2})\.md")


def render(db, folder, now=None):
    day = dublin(now or datetime.now(timezone.utc)).date().isoformat()
    path = folder / f"Agent Log {day}.md"
    header = HEADER + day + " -->"
    with writing(db):
        rows = db.execute("SELECT * FROM tasks WHERE finished IS NULL ORDER BY COALESCE(updated,started) DESC,id").fetchall()
        feed = db.execute("SELECT * FROM feed").fetchone()
        lines = [header, f"# Agent Log · {day}", ""]
        if feed:
            if feed["problem"]:
                checked = dublin(instant(feed["read_at"])).strftime("%Y-%m-%d %H:%M")
                lines.append(f"Dashboard sync pending. Last successful check: {checked} Dublin time.")
            if feed["truncated"]:
                lines.append("The dashboard returned a limited view of recent activity.")
        else:
            lines.append("Awaiting the first dashboard check.")
        count = db.execute("SELECT COUNT(*) FROM pending WHERE sent=0").fetchone()[0]
        if count:
            lines.append(f"Local events awaiting delivery: {count}.")
        lines.extend(["", "## In progress", ""])
        for task in rows:
            ticket = f" · {markdown_text(task['ticket'])}" if task["ticket"] else ""
            owner = markdown_text(task["agent"])
            lines.append(f"- **{markdown_text(task['title'])}** · {owner}{ticket}")
            lines.append(f"  - Task ID: {task['id']}")
            if task["note"]:
                lines.append(f"  - {markdown_text(task['note'])}")
        if not rows:
            lines.append("No active tasks.")
        lines.extend(["", "## Today's updates", ""])
        history = db.execute("""SELECT p.*,t.title,t.agent,t.ticket FROM pending p JOIN tasks t ON t.id=p.task_id
            ORDER BY p.occurred_at,p.seq""")
        found = False
        for event in history:
            at = dublin(instant(event["occurred_at"]))
            if at.date().isoformat() != day:
                continue
            found = True
            action = {"started": "Started", "update": "Updated", "finished": "Finished"}[event["status"]]
            actor = markdown_text(event["actor"] or event["agent"])
            ticket = f" · {markdown_text(event['ticket'])}" if event["ticket"] else ""
            lines.append(f"- {at:%H:%M} · {actor} · {action} **{markdown_text(event['title'])}**{ticket}")
            if event["note"]:
                lines.append(f"  - {markdown_text(event['note'])}")
        if not found:
            lines.append("No status changes today.")
        lines.append(END)
        body = "\n".join(lines)
        if path.exists():
            old = path.read_text(encoding="utf-8")
            if not old.startswith(header + "\n") or old.count(END) != 1:
                raise ValueError(f"Cannot safely update {path.name}. Restore the generated markers or rename this file.")
            body += old.split(END, 1)[1]
            unchanged = old == body
        else:
            body += "\n"
            unchanged = False
        if not unchanged:
            fd, temp = tempfile.mkstemp(prefix=".agent-log-", suffix=".tmp", dir=folder)
            try:
                with os.fdopen(fd, "w", encoding="utf-8", newline="\n") as out:
                    out.write(body)
                    out.flush()
                    os.fsync(out.fileno())
                os.replace(temp, path)
            finally:
                Path(temp).unlink(missing_ok=True)
        # Only remove files produced by this writer with their matching date marker.
        for other in folder.glob("Agent Log ????-??-??.md"):
            match = FILE.fullmatch(other.name)
            if match and match[1] < day and not other.is_symlink() and other.is_file():
                with other.open("rb") as stream:
                    marker = stream.readline(120).rstrip(b"\r\n")
                if marker == (HEADER + match[1] + " -->").encode():
                    other.unlink()
    return path


class NoRedirect(request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


class NetworkFailure(Exception):
    pass


class NotificationsUnsupported(NetworkFailure):
    pass


MAX_FEED = 2_000_000


def api(origin, token, payload=None, etag=None):
    url = origin + "/api/ingest/agent-log" + ("/today" if payload is None else "")
    req = request.Request(url, headers={"Authorization": "Bearer " + token, "Accept": "application/json"})
    if payload is not None:
        req.add_header("Content-Type", "application/json")
        req.data = json.dumps(payload).encode()
    else:
        req.add_header("Accept-Encoding", "gzip")
        if etag:
            req.add_header("If-None-Match", etag)
    try:
        with request.build_opener(NoRedirect()).open(req, timeout=8) as response:
            if payload is not None and response.status == 204:
                return None
            if payload is None and response.status == 200:
                data = response.read(MAX_FEED + 1)
                if len(data) > MAX_FEED:
                    raise NetworkFailure("oversized dashboard response")
                encoding = response.headers.get("Content-Encoding", "identity").lower()
                if encoding == "gzip":
                    with gzip.GzipFile(fileobj=io.BytesIO(data)) as decoded:
                        data = decoded.read(MAX_FEED + 1)
                elif encoding != "identity":
                    raise NetworkFailure("unexpected dashboard encoding")
                if len(data) > MAX_FEED:
                    raise NetworkFailure("oversized dashboard response")
                snapshot = json.loads(data)
                if not isinstance(snapshot, dict):
                    raise NetworkFailure("invalid dashboard response")
                tag = response.headers.get("ETag", "")
                return snapshot, tag if re.fullmatch(r'(?:W/)?"[!#-~]{1,128}"', tag) else None
            raise NetworkFailure(f"unexpected HTTP {response.status} or response size")
    except error.HTTPError as ex:
        ex.close()
        if ex.code == 304 and payload is None and etag:
            return None, etag
        raise NetworkFailure(f"HTTP {ex.code}") from None
    except (gzip.BadGzipFile, EOFError, zlib.error):
        raise NetworkFailure("invalid compressed dashboard response") from None
    except (OSError, http.client.HTTPException):
        raise NetworkFailure("network unavailable") from None


def save_feed(db, response, etag=None):
    tasks = response["tasks"]
    events = response["events"]
    if not isinstance(tasks, list) or not isinstance(events, list) or len(tasks) > 250 or len(events) > 500:
        raise ValueError("Invalid daily log response.")
    known = set()
    now = timestamp()
    day = dublin(instant(now)).date().isoformat()
    with writing(db):
        for event in events:
            task = str(UUID(event["taskId"]))
            event_id = str(UUID(event["eventId"]))
            when = instant(event["occurredAt"]).isoformat(timespec="microseconds")
            if event["status"] not in ("started", "update", "finished"):
                raise ValueError("Unknown remote event status.")
            db.execute("""INSERT INTO tasks(id,title,agent,ticket,started,updated,finished,note,actor)
                VALUES(?,?,?,?,?,?,?,?,?) ON CONFLICT(id) DO UPDATE SET
                finished=COALESCE(tasks.finished,excluded.finished),
                note=CASE WHEN excluded.updated>=tasks.updated THEN COALESCE(excluded.note,tasks.note) ELSE tasks.note END,
                actor=CASE WHEN excluded.updated>=tasks.updated THEN excluded.actor ELSE tasks.actor END,
                updated=MAX(tasks.updated,excluded.updated)""",
                (task,event["title"],event["agent"],event.get("ticket"),when,when,
                 when if event["status"] == "finished" else None,event.get("note"),event.get("actor")))
            db.execute("""INSERT INTO pending(event_id,task_id,status,occurred_at,note,actor,sent)
                VALUES(?,?,?,?,?,?,1) ON CONFLICT(event_id) DO UPDATE SET sent=1""",
                (event_id, task, event["status"], when, event.get("note"), event.get("actor")))
            known.add(task)
        for t in tasks:
            task = str(UUID(t["taskId"]))
            known.add(task)
            when = instant(t["occurredAt"]).isoformat(timespec="microseconds")
            started = instant(t.get("startedAt") or t["occurredAt"]).isoformat(timespec="microseconds")
            if t["status"] not in ("started", "finished"):
                raise ValueError("Unknown remote task status.")
            finished = when if t["status"] == "finished" else None
            db.execute("""INSERT INTO tasks(id,title,agent,ticket,started,finished,updated,note,actor)
                VALUES(?,?,?,?,?,?,?,?,?) ON CONFLICT(id) DO UPDATE SET
                started=excluded.started, finished=COALESCE(tasks.finished,excluded.finished),
                note=CASE WHEN excluded.updated>=COALESCE(tasks.updated,tasks.started) THEN excluded.note ELSE tasks.note END,
                actor=CASE WHEN excluded.updated>=COALESCE(tasks.updated,tasks.started) THEN excluded.actor ELSE tasks.actor END,
                updated=MAX(COALESCE(tasks.updated,tasks.started),excluded.updated)""",
                (task,t["title"],t["agent"],t.get("ticket"),started,finished,when,t.get("note"),t.get("actor")))
        # An untruncated authoritative feed covers active tasks and today's finishes.
        # Keep locally queued transitions even if the server hasn't seen them yet.
        if not response["truncated"] and response["day"] == day:
            candidates = db.execute("""SELECT id FROM tasks WHERE id NOT IN
                (SELECT task_id FROM pending WHERE sent=0)""").fetchall()
            for row in candidates:
                if row["id"] not in known:
                    db.execute("DELETE FROM pending WHERE task_id=?", (row["id"],))
                    db.execute("DELETE FROM tasks WHERE id=?", (row["id"],))
        db.execute("INSERT OR REPLACE INTO feed VALUES(1,?,?,NULL)", (now, bool(response["truncated"])))
        # A validator is usable only after the matching snapshot was fully applied.
        db.execute("DELETE FROM feed_validator")
        if etag and response["day"] == day:
            db.execute("INSERT INTO feed_validator VALUES(1,?,?)", (day, etag))


def prune(db, day):
    with writing(db):
        # UTC midnight in Dublin is either 00:00 or 23:00 the previous day.
        midnight_utc = datetime.fromisoformat(day + "T00:00:00+00:00")
        boundary = (midnight_utc - dublin(midnight_utc).utcoffset()).isoformat(timespec="microseconds")
        db.execute("DELETE FROM pending WHERE sent=1 AND occurred_at<?", (boundary,))
        db.execute("""DELETE FROM tasks WHERE finished<? AND id NOT IN
            (SELECT task_id FROM pending)""", (boundary,))


@contextlib.contextmanager
def try_lock(folder, name):
    # Process-owned OS locks release on crash. The lock protects only network
    # exchanges; start/finish can still record and render while a peer uploads.
    with (folder / name).open("a+b") as lock:
        if os.name == "nt":
            import msvcrt
            if lock.seek(0, os.SEEK_END) == 0:
                lock.write(b"0")
                lock.flush()
            lock.seek(0)
            try:
                msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
            except OSError:
                yield False
                return
        else:
            import fcntl
            try:
                fcntl.flock(lock.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
            except BlockingIOError:
                yield False
                return
        yield True


@contextlib.contextmanager
def sync_lock(folder, timeout=15):
    # A peer may already have read its outgoing queue before we appended to it.
    # Wait outside any SQLite transaction, after publishing to the local note.
    until = time.monotonic() + timeout
    while True:
        with try_lock(folder, "sync.lock") as acquired:
            if acquired:
                yield True
                return
        if time.monotonic() >= until:
            yield False
            return
        time.sleep(0.1)


def sync(db, config):
    folder = Path(config["folder"])
    prune(db, dublin(datetime.now(timezone.utc)).date().isoformat())
    def update_note():
        try:
            render(db, folder)
        except (ValueError, OSError) as exc:
            # A locked vault or a manually authored filename collision must not
            # prevent the private dashboard from receiving an agent's update.
            return f"Obsidian file update pending: {exc}"
        return None

    note_error = update_note()
    token = protect(config["credential"], decrypt=True).decode("ascii")
    problem = None
    with sync_lock(state_path()) as acquired:
        if not acquired:
            return note_error or "another sync is in progress"
        rows = db.execute("""SELECT p.*,t.title,t.agent,t.ticket FROM pending p JOIN tasks t ON t.id=p.task_id
            WHERE sent=0 ORDER BY seq""").fetchall()
        for row in rows:
            payload = {"eventId": row["event_id"], "taskId": row["task_id"], "title": row["title"], "agent": row["agent"],
                       "ticket": row["ticket"], "status": row["status"], "occurredAt": row["occurred_at"],
                       "note": row["note"], "actor": row["actor"]}
            try:
                api(config["origin"], token, payload)
            except NetworkFailure as exc:
                problem = f"{exc}, event {row['event_id']}"
                if str(exc) not in ("HTTP 400", "HTTP 409", "HTTP 413", "HTTP 422"):
                    db.execute("UPDATE feed SET problem=?", (str(exc),))
                    update_note()
                    return problem
            else:
                db.execute("UPDATE pending SET sent=1 WHERE event_id=?", (row["event_id"],))
        try:
            day = dublin(datetime.now(timezone.utc)).date().isoformat()
            cached = db.execute("""SELECT etag FROM feed_validator JOIN feed USING(id)
                WHERE day=?""", (day,)).fetchone()
            snapshot, etag = api(config["origin"], token, etag=cached["etag"] if cached else None)
            if snapshot is None:
                db.execute("UPDATE feed SET read_at=?,problem=NULL", (timestamp(),))
            else:
                save_feed(db, snapshot, etag)
        except NetworkFailure as exc:
            problem = problem or str(exc)
        except (KeyError, TypeError, ValueError):
            problem = problem or "invalid dashboard response"
        if problem:
            db.execute("UPDATE feed SET problem=?", (problem,))
        note_error = update_note()
    return problem or note_error


def notifications(config):
    """Receive change hints only. Reconcile from the authenticated feed on connect."""
    token = protect(config["credential"], decrypt=True).decode("ascii")
    req = request.Request(config["origin"] + "/api/ingest/agent-log/today",
                          headers={"Authorization": "Bearer " + token, "Accept": "text/event-stream"})
    with request.build_opener(NoRedirect()).open(req, timeout=45) as response:
        if response.status != 200 or response.headers.get_content_type() != "text/event-stream":
            raise NotificationsUnsupported("dashboard notifications unsupported")
        # The server sends a heartbeat every 20s. A stalled stream times out
        # without holding either the database or the writers' network lock.
        while True:
            line = response.readline(1025)
            if not line:
                return
            if len(line) > 1024:
                raise NetworkFailure("invalid notification")
            line = line.strip()
            if line:
                yield line in (b"data: ready", b"data: changed")


def watch(db, config):
    """One listener per machine. Explicit sync and local writes never wait on this timer."""
    with try_lock(state_path(), "watch.lock") as acquired:
        if not acquired:
            return
        due, last_day, backoff = 0, None, 1

        def refresh(changed):
            nonlocal due, last_day
            day = dublin(datetime.now(timezone.utc)).date()
            if changed or day != last_day or time.monotonic() >= due:
                problem = sync(db, config)
                last_day = day
                due = time.monotonic() + (20 if problem else 600)
                if problem:
                    report(f"Sync pending ({problem}).", sys.stderr)

        while True:
            connected = time.monotonic()
            try:
                with contextlib.closing(notifications(config)) as stream:
                    for changed in stream:
                        refresh(changed)
            except NotificationsUnsupported:
                # An older server may return a full snapshot for the stream
                # request. Avoid a tight reconnect loop during a rollback.
                refresh(False)
                time.sleep(600)
                continue
            except error.HTTPError as ex:
                ex.close()
            except (NetworkFailure, OSError, http.client.HTTPException):
                pass
            # Also run the fallback if the stream is unavailable. Reconnecting
            # includes a fresh read to cover any changes made while disconnected.
            refresh(False)
            if time.monotonic() - connected >= 30:
                backoff = 1
            time.sleep(backoff)
            backoff = min(backoff * 2, 60)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    setup = commands.add_parser("init", help="Configure this writer and print its non-secret SHA-256 digest")
    setup.add_argument("--folder", required=True, type=Path)
    setup.add_argument("--origin", required=True)
    begin = commands.add_parser("start", help="Record a start and print the task UUID")
    begin.add_argument("--title", required=True)
    begin.add_argument("--agent", required=True)
    begin.add_argument("--ticket")
    begin.add_argument("--task-id", type=UUID)
    begin.add_argument("--note")
    for action in ("finish", "update"):
        sub = commands.add_parser(action)
        sub.add_argument("task_id", type=UUID)
        sub.add_argument("--note", required=action == "update")
        sub.add_argument("--actor", help="Agent recording this change (defaults to the original owner)")
    commands.add_parser("sync", help="Send queued events, fetch the shared log, and roll over the daily file")
    commands.add_parser("watch", help="Listen for committed changes with a 10-minute fallback sync")
    args = parser.parse_args()
    with contextlib.closing(open_db(state_path())) as db:
        if args.command == "init":
            init(db, args.folder, args.origin)
            return 0
        config = db.execute("SELECT * FROM config").fetchone()
        if not config:
            raise ValueError("Run init to configure this writer first.")
        if args.command == "watch":
            watch(db, config)
            return 0
        if args.command == "start":
            task = str(args.task_id or uuid4())
            start(db, task, args.title, args.agent, args.ticket, args.note)
            report(task, sys.stdout)
        if args.command in ("finish", "update"):
            task = str(args.task_id)
            if not db.execute("SELECT 1 FROM tasks WHERE id=?", (task,)).fetchone():
                problem = sync(db, config)
                if problem and not db.execute("SELECT 1 FROM tasks WHERE id=?", (task,)).fetchone():
                    raise ValueError(f"Task is not saved locally; dashboard sync pending ({problem}).")
            transition(db, task, "finished" if args.command == "finish" else "update", args.note, args.actor)
        problem = sync(db, config)
        if problem:
            report(f"Sync pending ({problem}).", sys.stderr)
            return 1 if args.command == "sync" else 0
        return 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (ValueError, sqlite3.Error, OSError) as exc:
        report(str(exc), sys.stderr)
        sys.exit(1)
