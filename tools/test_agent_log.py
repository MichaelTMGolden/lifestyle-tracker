"""Run with: python -m unittest discover -s tools -p test_agent_log.py"""
from concurrent.futures import ThreadPoolExecutor
from contextlib import closing, contextmanager, redirect_stdout
from datetime import datetime, timedelta, timezone
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import gzip
import io
import json
import os
from pathlib import Path
import sqlite3
import tempfile
import threading
import unittest
from unittest.mock import patch
from uuid import uuid4

import agent_log as log


def feed(events):
    tasks = {}
    for e in events:
        t = tasks.setdefault(e["taskId"], dict(taskId=e["taskId"], title=e["title"], agent=e["agent"],
                             ticket=e["ticket"], startedAt=e["occurredAt"], status="started", note=None))
        t.update(occurredAt=e["occurredAt"], actor=e.get("actor"))
        if e.get("note"):
            t["note"] = e["note"]
        if e["status"] == "finished":
            t["status"] = "finished"
    return dict(day=log.dublin(datetime.now(timezone.utc)).date().isoformat(),
                tasks=list(tasks.values()), events=events, truncated=False)


@contextmanager
def receiver():
    class Handler(BaseHTTPRequestHandler):
        def do_POST(self):
            payload = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
            self.server.received.append((self.path, payload, self.headers.get("Authorization")))
            if self.server.code == 204:
                self.server.events[payload["eventId"]] = payload
            self.send_response(self.server.code)
            if self.server.code == 302:
                self.send_header("Location", "/elsewhere")
            self.end_headers()

        def do_GET(self):
            if self.headers.get("Accept") == "text/event-stream":
                self.send_response(200)
                self.send_header("Content-Type","text/event-stream")
                self.end_headers()
                self.wfile.write(b"data: ready\n\n: keepalive\n\ndata: changed\n\n")
                return
            self.server.fetched.append(self.path)
            self.server.headers_seen.append((self.headers.get("If-None-Match"), self.headers.get("Accept-Encoding")))
            if self.server.tag and self.headers.get("If-None-Match") == self.server.tag:
                self.send_response(304)
                self.send_header("ETag", self.server.tag)
                self.end_headers()
                return
            self.send_response(200)
            self.send_header("Content-Type","application/json")
            data = json.dumps(feed(list(self.server.events.values()))).encode()
            if self.server.tag:
                self.send_header("ETag", self.server.tag)
                self.send_header("Content-Encoding","gzip")
                data = self.server.override or gzip.compress(data)
            self.end_headers()
            self.wfile.write(data)

        def log_message(self, *args):
            pass

    with ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server:
        server.code = 204
        server.headers_seen, server.tag, server.override = [], None, None
        server.received, server.fetched, server.events = [], [], {}
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        try:
            yield server
        finally:
            server.shutdown()
            thread.join()


class WriterTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        root = Path(temp.name)
        self.folder = root / "vault" / "Agent Log"
        self.state = root / "private"
        self.enterContext(patch.dict(os.environ, {"AGENT_LOG_STATE": str(self.state)}))
        self.server = self.enterContext(receiver())
        self.origin = f"http://127.0.0.1:{self.server.server_port}"
        self.db = log.open_db(self.state)
        self.addCleanup(self.db.close)
        stdout = io.StringIO()
        with redirect_stdout(stdout):
            log.init(self.db, self.folder, self.origin)
        self.assertRegex(stdout.getvalue().strip(), r"^[a-f0-9]{64}$")
        self.config = self.db.execute("SELECT * FROM config").fetchone()
        self.task = str(uuid4())

    def sync(self):
        return log.sync(self.db, self.config)

    def test_compressed_handoff_and_bodyless_304_preserve_the_log_across_processes(self):
        self.server.tag = 'W/"one"'
        log.start(self.db, self.task, "First task", "Agent A")
        self.assertIsNone(self.sync())
        note, = self.folder.glob("*.md")
        previous = note.read_bytes()
        self.db.execute("UPDATE feed SET problem='offline', read_at='2025-01-01T00:00:00Z'")
        with closing(log.open_db(self.state)) as peer:
            with patch.object(log, "save_feed", side_effect=AssertionError("unexpected body")):
                self.assertIsNone(log.sync(peer, self.config))
            self.assertEqual(previous, note.read_bytes())
            self.assertIsNone(peer.execute("SELECT problem FROM feed").fetchone()[0])
            self.assertEqual(self.server.headers_seen, [(None, "gzip"), ('W/"one"', "gzip")])
            log.transition(peer, self.task, "update", "Ready now", "Agent B")
            self.server.tag = 'W/"two"'
            self.assertIsNone(log.sync(peer, self.config))
        self.assertIn("Ready now", note.read_text(encoding="utf-8"))
        self.assertEqual(self.db.execute("SELECT etag FROM feed_validator").fetchone()[0], 'W/"two"')
        self.db.execute("UPDATE feed_validator SET day='1999-12-31'")
        self.assertIsNone(self.sync())
        self.assertEqual(self.server.headers_seen[-1], (None, "gzip"))

    def test_corrupt_or_oversized_gzip_and_bad_snapshots_cannot_advance_validator(self):
        self.server.tag = '"good"'
        self.assertIsNone(self.sync())
        self.server.tag = '"bad"'
        for data in (b"not gzip", gzip.compress(b"{}")[:-3], gzip.compress(b"x" * (log.MAX_FEED + 1)),
                     gzip.compress(b'{"events":[],"tasks":[{}],"day":"x"}'), gzip.compress(b'null')):
            self.server.override = data
            self.assertIsNotNone(self.sync())
            self.assertEqual(self.db.execute("SELECT etag FROM feed_validator").fetchone()[0], '"good"')

    def test_watch_receives_a_remote_change_without_waiting_for_the_timer(self):
        self.assertEqual(list(log.notifications(self.config)), [True, False, True])
        class StopWatch(Exception):
            pass

        def changes(config):
            self.server.tag = '"initial"'
            yield True
            yield False
            self.assertEqual(len(self.server.fetched), 1)
            event = dict(eventId=str(uuid4()), taskId=self.task, title="Remote task", agent="Dashboard",
                         status="started", ticket=None, note="See this now", occurredAt=log.timestamp())
            self.server.events[event["eventId"]] = event
            self.server.tag = '"changed"'
            yield True
            note, = self.folder.glob("*.md")
            self.assertIn("See this now", note.read_text(encoding="utf-8"))
            self.assertEqual(self.server.headers_seen[-1], ('"initial"', "gzip"))
            raise StopWatch
        with patch.object(log, "notifications", changes), self.assertRaises(StopWatch):
            log.watch(self.db, self.config)

    def test_watch_heartbeats_do_not_poll_the_feed_until_ten_minutes(self):
        def heartbeats(config):
            yield True
            clock.return_value += 599
            yield False
            self.assertEqual(len(self.server.fetched), 1)
            clock.return_value += 1
            yield False
            self.assertEqual(len(self.server.fetched), 2)
            raise KeyboardInterrupt
        with patch.object(log.time, "monotonic", return_value=0) as clock, \
                patch.object(log, "notifications", heartbeats), self.assertRaises(KeyboardInterrupt):
            log.watch(self.db, self.config)

    def test_watch_rechecks_on_reconnect_and_backs_off_on_legacy_servers(self):
        def disconnected(config):
            yield True
            raise ConnectionResetError
        def reconnected(config):
            yield True
            raise log.NotificationsUnsupported
        def wait(seconds):
            if seconds == 600:
                raise KeyboardInterrupt
        with patch.object(log, "notifications", side_effect=[disconnected(self.config), reconnected(self.config)]), \
                patch.object(log.time, "sleep", side_effect=wait) as sleep, self.assertRaises(KeyboardInterrupt):
            log.watch(self.db, self.config)
        self.assertEqual(len(self.server.fetched), 2)
        self.assertEqual([call.args[0] for call in sleep.call_args_list], [1, 600])

    def test_racing_writer_renders_before_lock_and_delivers_after_peer_releases(self):
        waiting = threading.Event()
        real_lock = log.sync_lock
        def observe_lock(folder):
            waiting.set()
            return real_lock(folder)
        def write():
            with closing(log.open_db(self.state)) as other:
                log.start(other, self.task, "See live handoff", "Second agent")
                return log.sync(other, self.config)
        with ThreadPoolExecutor(max_workers=1) as pool:
            with real_lock(self.state) as acquired, patch.object(log, "sync_lock", observe_lock):
                self.assertTrue(acquired)
                result = pool.submit(write)
                self.assertTrue(waiting.wait(5))
                note, = self.folder.glob("*.md")
                self.assertIn("See live handoff", note.read_text(encoding="utf-8"))
                self.assertFalse(self.server.received)
            self.assertIsNone(result.result(timeout=5))
        self.assertEqual(len(self.server.received), 1)

    def test_offline_start_update_finish_preserve_human_text_and_retry_stable_events(self):
        self.server.code = 503
        log.start(self.db, self.task, "Inspect calendar", "Codex", "bae-123")
        self.assertIn("HTTP 503", self.sync())
        note, = self.folder.glob("*.md")
        self.assertIn("## In progress\n\n- **Inspect calendar**", note.read_text(encoding="utf-8"))
        with note.open("a", encoding="utf-8") as f:
            f.write("Private freeform note only for Obsidian.")
        log.transition(self.db, self.task, "update", "Passed smoke test", "Claude")
        log.transition(self.db, self.task, "finished", actor="Claude")
        self.server.code = 204
        self.assertIsNone(self.sync())
        failed, started, updated, finished = self.server.received
        self.assertEqual(failed, started)
        for endpoint, payload, bearer in [started, updated, finished]:
            self.assertEqual(endpoint, "/api/ingest/agent-log")
            self.assertEqual(payload["ticket"], "BAE-123")
            self.assertEqual(payload["taskId"], self.task)
            self.assertEqual(set(payload), {"eventId","taskId","title","agent","ticket","status","occurredAt","actor","note"})
            self.assertTrue(bearer.startswith("Bearer "))
            self.assertNotIn("Private freeform", json.dumps(payload))
        self.assertEqual([x[1]["status"] for x in (started, updated, finished)], ["started","update","finished"])
        self.assertEqual(updated[1]["actor"], "Claude")
        self.assertEqual(len({x[1]["eventId"] for x in (started,updated,finished)}), 3)
        text = note.read_text(encoding="utf-8")
        self.assertIn("No active tasks.", text)
        self.assertEqual(text.count("Updated **Inspect calendar**"), 1)
        self.assertIn("Finished **Inspect calendar**", text)
        self.assertIn("Private freeform note only for Obsidian.", text)
        self.assertNotIn(started[2][7:], text)
        log.start(self.db, self.task, "Inspect calendar", "Codex", "BAE-123")
        log.transition(self.db, self.task, "finished")
        self.sync()
        self.assertEqual(len(self.server.received), 4)
        self.assertEqual(self.server.fetched, ["/api/ingest/agent-log/today"] * 2)
        with self.assertRaises(ValueError):
            log.start(self.db, self.task, "Different task", "Codex")

    def test_can_finish_a_task_started_by_hosted_agent(self):
        hosted = dict(eventId=str(uuid4()),taskId=self.task,title="Follow up",agent="Dashboard",actor="Dashboard",
                      status="started",ticket=None,note="Waiting for QA",occurredAt=log.timestamp())
        self.server.events[hosted["eventId"]] = hosted
        self.sync()
        self.assertIn("Waiting for QA", next(self.folder.glob("*.md")).read_text(encoding="utf-8"))
        log.transition(self.db,self.task,"finished","QA complete","Codex")
        self.sync()
        payload = self.server.received[0][1]
        self.assertEqual((payload["taskId"],payload["agent"],payload["actor"]), (self.task,"Dashboard","Codex"))
        self.assertIn("Finished **Follow up**", next(self.folder.glob("*.md")).read_text(encoding="utf-8"))

    def test_rollover_only_deletes_older_generated_file_and_keeps_unfinished_tasks(self):
        first = datetime(2026,6,6,22,55,tzinfo=timezone.utc)
        second = first + timedelta(minutes=10)  # Midnight in Dublin
        with patch.object(log, "timestamp", return_value=first.isoformat(timespec="microseconds")):
            log.start(self.db,self.task,"Still working","Codex")
        old_path = log.render(self.db,self.folder,first)
        self.assertEqual(old_path.name,"Agent Log 2026-06-06.md")
        other = self.folder / "Agent Log 2026-06-01.md"
        other.write_text("Manually authored",encoding="utf-8")
        new_path = log.render(self.db,self.folder,second)
        self.assertFalse(old_path.exists())
        self.assertTrue(other.exists())
        self.assertEqual(new_path.name,"Agent Log 2026-06-07.md")
        self.assertIn("Still working",new_path.read_text(encoding="utf-8"))
        self.assertIn("No status changes today.",new_path.read_text(encoding="utf-8"))
        # Prune acknowledged history but retain pending events and open tasks.
        log.prune(self.db,"2026-06-07")
        self.assertEqual(self.db.execute("select count(*) from pending").fetchone()[0],1)
        self.db.execute("UPDATE pending SET sent=1")
        log.prune(self.db,"2026-06-07")
        self.assertEqual(self.db.execute("select count(*) from pending").fetchone()[0],0)
        self.assertEqual(self.db.execute("select count(*) from tasks").fetchone()[0],1)

    def test_concurrent_writers_share_one_atomic_log_and_dont_duplicate_events(self):
        def run(_):
            db = log.open_db(self.state)
            try:
                log.start(db,self.task,"A shared task","Claude")
                log.render(db,self.folder)
                log.transition(db,self.task,"finished")
                log.render(db,self.folder)
            finally:
                db.close()
        with ThreadPoolExecutor(max_workers=8) as pool:
            list(pool.map(run,range(16)))
        self.assertIsNone(self.sync())
        self.assertEqual(len(self.server.received),2)
        note, = self.folder.glob("*.md")
        self.assertIn("No active tasks.",note.read_text(encoding="utf-8"))

    def test_spring_and_autumn_rollover_in_windows_fallback(self):
        test_cases = [
            ("2026-03-29T00:55:00+00:00", "2026-03-29 00:55"),
            ("2026-03-29T01:05:00+00:00", "2026-03-29 02:05"),
            ("2026-03-29T23:05:00+00:00", "2026-03-30 00:05"),
            ("2026-10-24T23:05:00+00:00", "2026-10-25 00:05"),
            ("2026-10-25T01:05:00+00:00", "2026-10-25 01:05"),
            ("2026-10-25T23:05:00+00:00", "2026-10-25 23:05"),
        ]
        with patch.object(log, "ZoneInfo", side_effect=log.ZoneInfoNotFoundError):
            for value, local_expected in test_cases:
                self.assertEqual(log.dublin(log.instant(value)).strftime("%Y-%m-%d %H:%M"), local_expected)

    def test_prior_days_finished_acked_data_releases_database_pages(self):
        when = "2026-05-01T10:00:00.000000+00:00"
        with log.writing(self.db):
            for i in range(500):
                task = str(uuid4())
                self.db.execute("""INSERT INTO tasks(id,title,agent,started,updated,finished)
                    VALUES(?,?, 'Codex',?,?,?)""",(task, f"Closed {i}",when,when,when))
                self.db.execute("""INSERT INTO pending(event_id,task_id,status,occurred_at,note,sent)
                    VALUES(?,?,'finished',?,?,1)""",(str(uuid4()),task,when,"x"*300))
        page_count=lambda: self.db.execute("PRAGMA page_count").fetchone()[0]
        peak=page_count()
        log.prune(self.db,"2026-05-02")
        self.assertEqual(self.db.execute("SELECT COUNT(*) FROM pending").fetchone()[0],0)
        self.assertEqual(self.db.execute("SELECT COUNT(*) FROM tasks").fetchone()[0],0)
        self.assertLess(page_count(),peak)

    def test_upgrade_preserves_existing_key_and_queued_event(self):
        old=self.state.parent/"before-upgrade"
        old.mkdir()
        previous=sqlite3.connect(old/"writer.sqlite3")
        previous.executescript("""
            CREATE TABLE config(id INTEGER PRIMARY KEY,folder TEXT,origin TEXT,credential BLOB);
            CREATE TABLE tasks(id TEXT PRIMARY KEY,title TEXT,agent TEXT,ticket TEXT,started TEXT,finished TEXT,dirty INTEGER DEFAULT 1,
                               updated TEXT,note TEXT,actor TEXT);
            CREATE TABLE pending(seq INTEGER PRIMARY KEY,event_id TEXT UNIQUE,task_id TEXT,status TEXT,occurred_at TEXT,
                                 lease_until REAL DEFAULT 0,note TEXT,actor TEXT,sent INTEGER DEFAULT 0);
            CREATE TABLE feed(id INTEGER PRIMARY KEY,read_at TEXT,truncated INTEGER);
        """)
        event_id=str(uuid4())
        when=log.timestamp()
        credential=log.protect(b"test-only-writer-token")
        with previous:
            previous.execute("INSERT INTO config VALUES(1,?,?,?)",(str(self.folder),self.origin,credential))
            previous.execute("INSERT INTO tasks(id,title,agent,started,updated) VALUES(?,'Test','Local',?,?)",
                             (self.task,when,when))
            previous.execute("INSERT INTO pending(event_id,task_id,status,occurred_at) VALUES(?,?,'started',?)",
                             (event_id,self.task,when))
        previous.close()
        upgraded=log.open_db(old)
        try:
            self.assertEqual(upgraded.execute("PRAGMA auto_vacuum").fetchone()[0],1)
            self.assertEqual(upgraded.execute("SELECT credential FROM config").fetchone()[0],credential)
            self.assertEqual(upgraded.execute("SELECT event_id FROM pending WHERE sent=0").fetchone()[0],event_id)
            self.assertIsNone(upgraded.execute("SELECT problem FROM feed").fetchone())
        finally:
            upgraded.close()

    def test_rejects_redirect_without_disclosing_token(self):
        self.server.code=302
        log.start(self.db,self.task,"Review tasks","Codex")
        self.assertIn("HTTP 302",self.sync())
        self.assertEqual([r[0] for r in self.server.received],["/api/ingest/agent-log"])
        self.assertEqual(self.server.fetched,[])

    def test_user_owned_filename_is_preserved_and_does_not_block_status_delivery(self):
        day=log.dublin(datetime.now(timezone.utc)).date().isoformat()
        other=self.folder / f"Agent Log {day}.md"
        other.write_text("Personal note",encoding="utf-8")
        log.start(self.db,self.task,"Check import","Codex")
        self.assertIn("Obsidian file update pending",self.sync())
        self.assertEqual(other.read_text(encoding="utf-8"),"Personal note")
        self.assertEqual(len(self.server.events),1)

    def test_rejected_event_does_not_block_unrelated_tasks(self):
        log.start(self.db,self.task,"Conflicting task","Codex")
        second = str(uuid4())
        log.start(self.db,second,"Separate task","Codex")
        with patch.object(log,"api",side_effect=[log.NetworkFailure("HTTP 409"),None,(feed([]), None)]):
            self.assertIn("HTTP 409",self.sync())
        unsent=self.db.execute("SELECT task_id FROM pending WHERE sent=0").fetchall()
        self.assertEqual([r[0] for r in unsent],[self.task])

    def test_init_idempotent_and_note_fields_render_as_plain_text(self):
        expected=self.config["credential"]
        with redirect_stdout(io.StringIO()):
            log.init(self.db,self.folder,self.origin)
        self.assertEqual(expected,self.db.execute("SELECT credential FROM config").fetchone()[0])
        with self.assertRaises(ValueError):
            log.init(self.db,self.folder,"https://different.invalid")
        for bad in ("http://different.invalid","https://user:pass@example.invalid/?private"):
            with self.assertRaises(ValueError):
                log.normalize_origin(bad)
        with self.assertRaises(ValueError):
            log.start(self.db,self.task,"Multiple\nlines","Codex")
        log.start(self.db,self.task,"Check ![map](https://example.invalid/x) & ![[file]]","<img src=x>",note="![[embed]]")
        self.sync()
        rendered=next(self.folder.glob("*.md")).read_text(encoding="utf-8")
        self.assertNotIn("![",rendered)
        self.assertNotIn("https:",rendered)
        self.assertNotIn("<img",rendered)
        self.assertIn("&#33;&#91;",rendered)


if __name__ == "__main__":
    unittest.main()
