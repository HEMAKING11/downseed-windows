#!/usr/bin/env python3
"""Downseed end-to-end scenario suite.

Drives the console harness over the engine (`downseed-engine`) through the scenarios in README.md, owns its own local
servers, and reports one line per scenario plus scenario-out/suite-results.json.

    python suite.py --exe harness\\downseed-engine.exe --out scenario-out [--only S1,S4] [--small-volume D:\\]

Exit codes: 0 every automatic scenario passed (MANUAL and BLOCKED do not fail), 1 something FAILed.

Nothing here touches app code, and nothing here asserts on presentation strings: the checks are on `state`,
`reasonCode`, byte counts and file contents. `bytes` (what the row holds) and `bytesFromServer` (what this session took
from the server) are never treated as the same number.
"""

import argparse
import hashlib
import json
import os
import shutil
import socket
import subprocess
import sys
import threading
import time
from http.server import BaseHTTPRequestHandler, HTTPServer, ThreadingHTTPServer

PASS, FAIL, MANUAL, BLOCKED = "PASS", "FAIL", "MANUAL", "BLOCKED"
PATTERN = 251  # the server's body: byte i is (byte)(i % 251)

PATCH_NOTE = (
    "Downseed.Harness has no pause or cancel verb and no --pause-after-bytes on run: apply harness-pause-cancel.patch "
    "(see README.md). Without it the press cannot be made from the process that owns the row, which is the only place "
    "the answer is the one a person gets."
)


# --------------------------------------------------------------------------------------------------- small helpers

def pattern_hash(total):
    """The SHA-256 the finished file must have: byte i is (byte)(i % 251)."""
    block = bytes(i % PATTERN for i in range(PATTERN))
    h = hashlib.sha256()
    full, rem = divmod(total, PATTERN)
    for _ in range(full):
        h.update(block)
    if rem:
        h.update(block[:rem])
    return h.hexdigest()


def file_hash(path, chunk=1 << 20):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        while True:
            b = f.read(chunk)
            if not b:
                break
            h.update(b)
    return h.hexdigest()


def free_port():
    s = socket.socket()
    try:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]
    finally:
        s.close()


def port_open(port, timeout=0.4):
    s = socket.socket()
    s.settimeout(timeout)
    try:
        s.connect(("127.0.0.1", port))
        return True
    except OSError:
        return False
    finally:
        s.close()


def exit_state(lines):
    for line in reversed(lines):
        if line.startswith("EXIT "):
            parts = line.split()
            return parts[1] if len(parts) > 1 else ""
    return ""


def parse_rows(lines):
    rows = []
    for line in lines:
        line = line.strip()
        if not line.startswith("{"):
            continue
        try:
            rows.append(json.loads(line))
        except ValueError:
            continue
    return rows


def result(sid, title, status, proof, detail=""):
    return {"id": sid, "title": title, "status": status, "proof": proof, "detail": detail}


# -------------------------------------------------------------------------------------------------- processes

class Proc:
    """A child process whose stdout is read continuously, so a scenario can act on a line as it appears."""

    def __init__(self, popen):
        self.p = popen
        self.lines = []
        self.lock = threading.Lock()
        self.reader = threading.Thread(target=self._read, daemon=True)
        self.reader.start()

    def _read(self):
        try:
            for line in self.p.stdout:
                with self.lock:
                    self.lines.append(line.rstrip("\r\n"))
        except (ValueError, OSError):
            pass

    def snapshot(self):
        with self.lock:
            return list(self.lines)

    def wait_for(self, predicate, timeout):
        """The first line matching, or None. Also returns early (with one last sweep) when the process exits."""
        end = time.time() + timeout
        while time.time() < end:
            for line in self.snapshot():
                if predicate(line):
                    return line
            if self.p.poll() is not None:
                time.sleep(0.1)
                for line in self.snapshot():
                    if predicate(line):
                        return line
                return None
            time.sleep(0.05)
        return None

    def finish(self, timeout):
        try:
            return self.p.wait(timeout=timeout)
        except subprocess.TimeoutExpired:
            self.kill()
            return None

    def kill(self):
        if self.p.poll() is not None:
            return
        try:
            self.p.kill()
        except OSError:
            pass
        try:
            self.p.wait(timeout=15)
        except subprocess.TimeoutExpired:
            pass


class Ctx:
    def __init__(self, exe, out, small_volume, scale):
        self.exe = exe
        self.out = out
        self.small_volume = small_volume
        self.scale = scale
        os.makedirs(out, exist_ok=True)

    def deadline(self, seconds):
        return seconds * self.scale

    def path(self, *parts):
        return os.path.join(self.out, *parts)

    def folder(self, name):
        p = self.path("dl-" + name)
        shutil.rmtree(p, ignore_errors=True)
        os.makedirs(p, exist_ok=True)
        return p

    def queue(self, name):
        p = self.path("queue-" + name + ".json")
        for suffix in ("", ".tmp"):
            try:
                os.remove(p + suffix)
            except OSError:
                pass
        return p

    # ---- the harness's own commands

    def spawn(self, args):
        env = dict(os.environ)
        return Proc(subprocess.Popen(
            [self.exe] + args, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
            text=True, encoding="utf-8", errors="replace", bufsize=1, env=env))

    def engine(self, args, timeout):
        p = self.spawn(args)
        code = p.finish(self.deadline(timeout))
        return code, p.snapshot()

    # ---- the local server

    def serve(self, bytes_, port, rate_total=0, extra=()):
        args = ["serve", "--bytes", str(bytes_), "--port", str(port), "--seconds", "900"]
        if rate_total:
            args += ["--rate-total", str(rate_total)]
        args += list(extra)
        p = self.spawn(args)
        ready = p.wait_for(lambda l: l.startswith("serve: ready"), self.deadline(30))
        if ready is None:
            p.kill()
            raise RuntimeError("the local server did not come up: " + " / ".join(p.snapshot()[:3]))
        end = time.time() + self.deadline(15)
        while time.time() < end and not port_open(port):
            time.sleep(0.1)
        if not port_open(port):
            p.kill()
            raise RuntimeError("the local server said ready but nothing is listening on " + str(port))
        return p


# ----------------------------------------------------------------------------------------------- the scenarios

def s1_start(ctx):
    port = free_port()
    size = 8 << 20
    srv = ctx.serve(size, port)
    try:
        q, f = ctx.queue("s1"), ctx.folder("s1")
        code, lines = ctx.engine(["run", "http://127.0.0.1:%d/file.bin" % port, "--out", f, "--queue", q,
                                  "--json", "--timeout", "120"], 180)
        rows = parse_rows(lines)
        done = [r for r in rows if r.get("state") == "done"]
        if not done:
            last = rows[-1] if rows else {}
            return result("S1", "Start a download", FAIL,
                          "no row reached done (last state=%s reasonCode=%s)" % (last.get("state"), last.get("reasonCode")),
                          "\n".join(lines[-5:]))
        last = done[-1]
        if last.get("bytes") != size or last.get("total") != size:
            return result("S1", "Start a download", FAIL,
                          "done at bytes=%s total=%s, expected %d" % (last.get("bytes"), last.get("total"), size))
        path = last.get("finalPath") or ""
        if not path or not os.path.exists(path):
            return result("S1", "Start a download", FAIL, "finalPath %r is not on disk" % path)
        if os.path.getsize(path) != size:
            return result("S1", "Start a download", FAIL,
                          "the file is %d bytes, expected %d" % (os.path.getsize(path), size))
        if file_hash(path) != pattern_hash(size):
            return result("S1", "Start a download", FAIL, "the file's bytes are not the server's pattern")
        if code != 0:
            return result("S1", "Start a download", FAIL, "the harness exited %s, not 0" % code)
        return result("S1", "Start a download", PASS,
                      "state=done bytes=%d, hash matches the pattern, exit 0" % size)
    finally:
        srv.kill()


def _pause_or_cancel(ctx, sid, title, verb, expected_state, extra_flags):
    """Shared body for S2 and S5: the check is written, but it only runs when the harness has the verb."""
    code, lines = ctx.engine([verb], 30)
    joined = "\n".join(lines)
    if code == 64 or "unknown command" in joined:
        return result(sid, title, BLOCKED, "the harness has no `%s` command yet" % verb, PATCH_NOTE)
    port = free_port()
    size = 8 << 20
    srv = ctx.serve(size, port, rate_total=400000)
    run = None
    try:
        q, f = ctx.queue(sid.lower()), ctx.folder(sid.lower())
        run = ctx.spawn(["run", "http://127.0.0.1:%d/file.bin" % port, "--out", f, "--queue", q,
                         "--json", "--timeout", "300"])
        moved = run.wait_for(lambda l: _row_bytes(l) > 0, ctx.deadline(90))
        if moved is None:
            return result(sid, title, FAIL, "the row never moved, so there was nothing to " + verb)
        before = _row_bytes(moved)
        code, lines = ctx.engine([verb, _row_id(moved)] + extra_flags + ["--queue", q], 120)
        rows = parse_rows(lines)
        settled = [r for r in rows if r.get("state") == expected_state]
        if not settled:
            last = rows[-1] if rows else {}
            return result(sid, title, FAIL,
                          "`%s` left the row in state=%s, expected %s" % (verb, last.get("state"), expected_state))
        run.finish(ctx.deadline(30))
        return result(sid, title, PASS, "state=%s after `%s` at bytes=%s" % (expected_state, verb, before))
    finally:
        if run is not None:
            run.kill()
        srv.kill()


def s2_pause(ctx):
    """Two halves, because they are two different promises.

    S2a: a server that can continue. The press must pause the row, keep the bytes, and say it was the person's own
    press, and a resume must carry on from that byte.
    S2b: a server that cannot continue. There the pause would throw the bytes away, so the engine must refuse the
    press and leave the row running. A row that pauses here, promises to continue, and then starts from zero is the
    defect this half exists for.
    """
    # ---- S2a
    port = free_port()
    size = 8 << 20
    srv = ctx.serve(size, port, rate_total=400000)
    try:
        q, f = ctx.queue("s2a"), ctx.folder("s2a")
        code, lines = ctx.engine(["run", "http://127.0.0.1:%d/file.bin" % port, "--out", f, "--queue", q,
                                  "--json", "--timeout", "90", "--pause-after-bytes", "1000000"], 150)
        rows = parse_rows(lines)
        pressed = [l for l in lines if l.startswith("PRESS pause at ")]
        result_line = [l for l in lines if l.startswith("PRESS result pause ")]
        paused = [r for r in rows if r.get("state") == "paused"]
        if not pressed:
            return result("S2", "Pause", FAIL, "the press never fired (no PRESS pause line)",
                          "\n".join(lines[-6:]))
        if not paused:
            last = rows[-1] if rows else {}
            return result("S2", "Pause", FAIL,
                          "the press left the row in state=%s, not paused" % last.get("state"))
        row = paused[-1]
        if row.get("reasonCode") != "user_pause":
            return result("S2", "Pause", FAIL,
                          "the row paused with reasonCode=%s (%s): a pause the person pressed must say so"
                          % (row.get("reasonCode"), row.get("reasonArabic")))
        if not result_line or "affected=1" not in result_line[-1]:
            return result("S2", "Pause", FAIL, "the engine did not report the press as done",
                          " / ".join(result_line) or "(no PRESS result line)")
        held = row.get("bytes") or 0
        if held <= 0:
            return result("S2", "Pause", FAIL, "the paused row holds no bytes")
        code, lines = ctx.engine(["resume", row["id"], "--queue", q, "--json", "--timeout", "180"], 240)
        started = [l for l in lines if l.startswith("resume-from ")]
        done = [r for r in parse_rows(lines) if r.get("state") == "done"]
        if not started or int(started[-1].split()[1]) != held:
            return result("S2", "Pause", FAIL,
                          "the resume did not start from the paused row's %d bytes (%s)"
                          % (held, started[-1] if started else "no resume-from line"))
        if exit_state(lines) != "done" or not done:
            return result("S2", "Pause", FAIL, "the resume after a pause did not finish",
                          "\n".join(lines[-6:]))
    finally:
        srv.kill()

    # ---- S2b
    port = free_port()
    size = 4 << 20
    srv = start_no_range(port, size, 400000)
    try:
        q, f = ctx.queue("s2b"), ctx.folder("s2b")
        code, lines = ctx.engine(["run", "http://127.0.0.1:%d/file.bin" % port, "--out", f, "--queue", q,
                                  "--json", "--timeout", "120", "--pause-after-bytes", "1000000"], 180)
        rows = parse_rows(lines)
        result_line = [l for l in lines if l.startswith("PRESS result pause ")]
        paused = [r for r in rows if r.get("state") == "paused"]
        done = [r for r in rows if r.get("state") == "done"]
        if paused and paused[-1].get("reasonCode") == "user_pause":
            return result("S2", "Pause", FAIL,
                          "on a server that cannot continue, the press paused the row and told the person it would "
                          "carry on: the bytes are gone at the next resume (reasonCode=%s, %s)"
                          % (paused[-1].get("reasonCode"), paused[-1].get("reasonArabic")))
        if not result_line or "skipped=1" not in result_line[-1]:
            return result("S2", "Pause", FAIL,
                          "the press on a non-resumable row was neither refused nor reported",
                          " / ".join(result_line) or "(no PRESS result line)")
        if not done:
            last = rows[-1] if rows else {}
            return result("S2", "Pause", FAIL,
                          "the refused press left the row in state=%s instead of letting it run" % last.get("state"))
        return result("S2", "Pause", PASS,
                      "range server: paused at %d bytes as user_pause and resumed from %d; no-range server: press "
                      "refused (skipped=1) and the row finished, %d bytes kept"
                      % (held, held, done[-1].get("bytes") or 0))
    finally:
        srv.shutdown()


def s3_resume(ctx):
    port = free_port()
    size = 8 << 20
    srv = ctx.serve(size, port, rate_total=400000)  # about 21 s of transfer
    try:
        q, f = ctx.queue("s3"), ctx.folder("s3")
        url = "http://127.0.0.1:%d/file.bin" % port
        code, lines = ctx.engine(["run", url, "--out", f, "--queue", q, "--json", "--timeout", "6"], 120)
        if code not in (2, 4):
            return result("S3", "Resume continues from the same byte", FAIL,
                          "the interrupted run exited %s, expected 2 or 4" % code)
        code, lines = ctx.engine(["list", "--queue", q, "--json"], 60)
        rows = parse_rows(lines)
        if not rows:
            return result("S3", "Resume continues from the same byte", FAIL, "the queue holds no row after the stop")
        row = rows[0]
        held = row.get("bytes") or 0
        if held <= 0:
            return result("S3", "Resume continues from the same byte", FAIL,
                          "the row came back with bytes=0, so there was nothing to continue from")
        code, lines = ctx.engine(["resume", row["id"], "--queue", q, "--json", "--timeout", "180"], 240)
        resume_from = [l for l in lines if l.startswith("resume-from ")]
        rows = parse_rows(lines)
        done = [r for r in rows if r.get("state") == "done"]
        if not resume_from:
            return result("S3", "Resume continues from the same byte", FAIL, "the resume printed no resume-from line")
        started_at = int(resume_from[-1].split()[1])
        if started_at != held:
            return result("S3", "Resume continues from the same byte", FAIL,
                          "resume-from %d but the queue said bytes=%d" % (started_at, held))
        if exit_state(lines) != "done" or not done:
            return result("S3", "Resume continues from the same byte", FAIL,
                          "the resume did not finish (resume-from %d)" % started_at,
                          "\n".join(lines[-6:]))
        last = done[-1]
        from_server = last.get("bytesFromServer") or 0
        if from_server >= last.get("total", size):
            return result("S3", "Resume continues from the same byte", FAIL,
                          "bytesFromServer=%d of %d: the second session fetched the whole file again"
                          % (from_server, size))
        path = last.get("finalPath") or ""
        if not path or not os.path.exists(path) or file_hash(path) != pattern_hash(size):
            return result("S3", "Resume continues from the same byte", FAIL, "the finished file does not match")
        return result("S3", "Resume continues from the same byte", PASS,
                      "resume-from %d of %d, second session took %d bytes, hash matches"
                      % (started_at, size, from_server))
    finally:
        srv.kill()


def s4_connection_returns(ctx):
    port = free_port()
    size = 8 << 20
    srv = ctx.serve(size, port, rate_total=400000)
    run = None
    try:
        q, f = ctx.queue("s4"), ctx.folder("s4")
        url = "http://127.0.0.1:%d/file.bin" % port
        run = ctx.spawn(["run", url, "--out", f, "--queue", q, "--json", "--timeout", "240"])
        if run.wait_for(lambda l: _row_bytes(l) > 0, ctx.deadline(90)) is None:
            return result("S4", "The connection drops mid-transfer and comes back", FAIL, "the row never moved")
        srv.kill()
        stopped = run.wait_for(lambda l: _reason_in(l, ("dropped", "busy", "no_bytes")), ctx.deadline(90))
        time.sleep(4)
        srv = ctx.serve(size, port, rate_total=400000)
        code = run.finish(ctx.deadline(240))
        rows = parse_rows(run.snapshot())
        done = [r for r in rows if r.get("state") == "done"]
        if stopped is None:
            return result("S4", "The connection drops mid-transfer and comes back", FAIL,
                          "the row never said the connection was gone")
        if not done:
            last = rows[-1] if rows else {}
            return result("S4", "The connection drops mid-transfer and comes back", FAIL,
                          "the row did not recover after the server came back (state=%s reasonCode=%s, exit %s)"
                          % (last.get("state"), last.get("reasonCode"), code))
        last = done[-1]
        path = last.get("finalPath") or ""
        if not path or not os.path.exists(path) or file_hash(path) != pattern_hash(size):
            return result("S4", "The connection drops mid-transfer and comes back", FAIL,
                          "it finished but the file does not match the pattern")
        return result("S4", "The connection drops mid-transfer and comes back", PASS,
                      "said %s while the server was gone, then finished; bytesFromServer %d of %d"
                      % (_reason_of(stopped), last.get("bytesFromServer") or 0, size))
    finally:
        if run is not None:
            run.kill()
        srv.kill()


def s5_cancel(ctx):
    port = free_port()
    size = 8 << 20
    srv = ctx.serve(size, port, rate_total=400000)
    try:
        q, f = ctx.queue("s5"), ctx.folder("s5")
        code, lines = ctx.engine(["run", "http://127.0.0.1:%d/file.bin" % port, "--out", f, "--queue", q,
                                  "--json", "--timeout", "90", "--cancel-after-bytes", "1000000"], 150)
        rows = parse_rows(lines)
        pressed = [l for l in lines if l.startswith("PRESS cancel at ")]
        canceled = [r for r in rows if r.get("state") == "canceled"]
        if not pressed:
            return result("S5", "Cancel", FAIL, "the press never fired (no PRESS cancel line)",
                          "\n".join(lines[-6:]))
        if not canceled:
            last = rows[-1] if rows else {}
            return result("S5", "Cancel", FAIL, "the press left the row in state=%s" % last.get("state"))
        row = canceled[-1]
        held = row.get("bytes") or 0
        if held <= 0:
            return result("S5", "Cancel", FAIL, "the row was cancelled before any byte arrived")
        if code != 3:
            return result("S5", "Cancel", FAIL, "the harness exited %s, expected 3 (canceled)" % code)
        # The defect found on 2026-12-15: a cancelled row kept the sentence of the cut and promised another attempt
        # on a row that will never make one.
        sentence = row.get("reasonArabic") or ""
        if "بنحاول" in sentence or "هيحاول" in sentence:
            return result("S5", "Cancel", FAIL,
                          "the cancelled row still promises a retry: %s" % sentence)
        return result("S5", "Cancel", PASS,
                      "canceled at %d bytes, reasonCode=%s, sentence %s, exit 3"
                      % (held, row.get("reasonCode"), sentence))
    finally:
        srv.kill()


def s6_disk_full(ctx):
    if not ctx.small_volume:
        return result("S6", "Disk full", BLOCKED,
                      "no --small-volume given: the scenario needs a volume too small for the file",
                      "Create one in the workflow with diskpart (see README.md, S6) and pass its drive.")
    if not os.path.isdir(ctx.small_volume):
        return result("S6", "Disk full", BLOCKED,
                      "the volume %s is not there on this machine" % ctx.small_volume)
    port = free_port()
    size = 200 << 20
    srv = ctx.serve(size, port, rate_total=41943040)
    try:
        q = ctx.queue("s6")
        folder = os.path.join(ctx.small_volume, "dl-s6")
        shutil.rmtree(folder, ignore_errors=True)
        os.makedirs(folder, exist_ok=True)
        code, lines = ctx.engine(["run", "http://127.0.0.1:%d/file.bin" % port, "--out", folder, "--queue", q,
                                  "--json", "--timeout", "300"], 360)
        rows = parse_rows(lines)
        hits = [r for r in rows if r.get("reasonCode") == "no_space"]
        if not hits:
            last = rows[-1] if rows else {}
            return result("S6", "Disk full", FAIL,
                          "the row ended state=%s reasonCode=%s on a full volume"
                          % (last.get("state"), last.get("reasonCode")))
        claimed = max((r.get("bytes") or 0) for r in rows)
        held = 0
        for root, _, files in os.walk(folder):
            for name in files:
                try:
                    held += os.path.getsize(os.path.join(root, name))
                except OSError:
                    pass
        if claimed > held + (1 << 20):
            return result("S6", "Disk full", FAIL,
                          "the row claimed bytes=%d but only %d bytes exist on the volume" % (claimed, held))
        return result("S6", "Disk full", PASS,
                      "reasonCode=no_space at bytes=%d, %d bytes on the volume, exit %s" % (claimed, held, code))
    finally:
        srv.kill()


def s7_huge(ctx):
    port = free_port()
    size = 200 << 20
    srv = ctx.serve(size, port, rate_total=41943040)
    try:
        q, f = ctx.queue("s7"), ctx.folder("s7")
        code, lines = ctx.engine(["run", "http://127.0.0.1:%d/file.bin" % port, "--out", f, "--queue", q,
                                  "--json", "--alloc", "--timeout", "600"], 660)
        rows = parse_rows(lines)
        done = [r for r in rows if r.get("state") == "done"]
        if not done:
            last = rows[-1] if rows else {}
            return result("S7", "Huge file", FAIL,
                          "state=%s reasonCode=%s" % (last.get("state"), last.get("reasonCode")))
        last = done[-1]
        path = last.get("finalPath") or ""
        if not path or not os.path.exists(path) or os.path.getsize(path) != size:
            return result("S7", "Huge file", FAIL, "the file is not %d bytes on disk" % size)
        if file_hash(path) != pattern_hash(size):
            return result("S7", "Huge file", FAIL, "the file's bytes are not the server's pattern")
        held = None
        for line in lines:
            if line.startswith("ALLOC held "):
                try:
                    held = float(line.split()[2])
                except (IndexError, ValueError):
                    held = None
        if held is None:
            return result("S7", "Huge file", FAIL, "no ALLOC held line, so the footprint is unmeasured")
        if held >= 250:
            return result("S7", "Huge file", FAIL, "held %.1f MiB after a forced collection, expected under 250" % held)
        return result("S7", "Huge file", PASS,
                      "200 MB finished, hash matches, held %.1f MiB after a forced collection" % held)
    finally:
        srv.kill()


def s8_bad_link(ctx):
    q, f = ctx.queue("s8a"), ctx.folder("s8a")
    closed = free_port()  # nothing listens here
    # Nothing listening is a connection the engine keeps retrying on a ladder, so it does not settle inside a suite's
    # patience. What matters is what the row says while it is failing and that nothing is written: the harness's own
    # timeout ends the run, and that is the tool stopping, not the engine giving up.
    code, lines = ctx.engine(["run", "http://127.0.0.1:%d/file.bin" % closed, "--out", f, "--queue", q,
                              "--json", "--timeout", "20"], 90)
    rows = parse_rows(lines)
    last = rows[-1] if rows else {}
    if last.get("state") == "done":
        return result("S8", "Bad link", FAIL, "a row finished against a port with nothing listening")
    if not ({"dropped", "no_bytes", "busy", "no_file"} & {r.get("reasonCode") for r in rows}):
        return result("S8", "Bad link", FAIL,
                      "the row never said the connection failed (state=%s reasonCode=%s)"
                      % (last.get("state"), last.get("reasonCode")), "\n".join(lines[-6:]))
    if os.listdir(f):
        return result("S8", "Bad link", FAIL, "the failed row left files behind: %s" % os.listdir(f))
    dead_reason = last.get("reasonCode") or ""

    handler = _make_404()
    srv = HTTPServer(("127.0.0.1", 0), handler)
    thread = threading.Thread(target=srv.serve_forever, daemon=True)
    thread.start()
    try:
        q, f = ctx.queue("s8b"), ctx.folder("s8b")
        code, lines = ctx.engine(["run", "http://127.0.0.1:%d/file.bin" % srv.server_port, "--out", f, "--queue", q,
                                  "--json", "--timeout", "90"], 150)
        rows = parse_rows(lines)
        last = rows[-1] if rows else {}
        reasons = {r.get("reasonCode") for r in rows}
        if not ({"no_file", "file_gone_404"} & reasons):
            return result("S8", "Bad link", FAIL,
                          "a 404 ended as state=%s reasonCode=%s" % (last.get("state"), last.get("reasonCode")))
        if os.listdir(f):
            return result("S8", "Bad link", FAIL, "the 404 left files behind: %s" % os.listdir(f))
        return result("S8", "Bad link", PASS,
                      "nothing listening: %s (exit %s); 404: %s, nothing written"
                      % (dead_reason or "failed", code, sorted({"no_file", "file_gone_404"} & reasons)[0]))
    finally:
        srv.shutdown()


def s11_restart(ctx):
    port = free_port()
    size = 8 << 20
    srv = ctx.serve(size, port, rate_total=400000)
    run = None
    try:
        q, f = ctx.queue("s11"), ctx.folder("s11")
        url = "http://127.0.0.1:%d/file.bin" % port
        run = ctx.spawn(["run", url, "--out", f, "--queue", q, "--json", "--timeout", "300"])
        # The kill has to land after the row's record has saved something: a restart can only continue from what was
        # written down, and a kill in the first save interval legitimately leaves the record at zero.
        end = time.time() + ctx.deadline(90)
        saved = 0
        while time.time() < end:
            saved = queue_bytes(q)
            if saved > 0:
                break
            time.sleep(0.2)
        if saved <= 0:
            return result("S11", "Restart and recover the queue", FAIL,
                          "the row's record never saved a byte, so there is nothing to recover from")
        run.kill()  # no shutdown, no flush on the way out
        time.sleep(1)
        code, lines = ctx.engine(["list", "--queue", q, "--json"], 60)
        rows = parse_rows(lines)
        if not rows:
            return result("S11", "Restart and recover the queue", FAIL,
                          "the queue file holds no row after a hard kill (its record had %d bytes)" % saved)
        row = rows[0]
        if row.get("reasonCode") in ("restore_missing", "part_from_older_build", "stale_part"):
            return result("S11", "Restart and recover the queue", FAIL,
                          "the restore gave the bytes up: reasonCode=%s" % row.get("reasonCode"))
        held = row.get("bytes") or 0
        code, lines = ctx.engine(["resume", row["id"], "--queue", q, "--json", "--timeout", "180"], 240)
        resume_from = [l for l in lines if l.startswith("resume-from ")]
        rows = parse_rows(lines)
        done = [r for r in rows if r.get("state") == "done"]
        if not resume_from:
            return result("S11", "Restart and recover the queue", FAIL, "the resume printed no resume-from line",
                          "\n".join(lines[-6:]))
        started = int(resume_from[-1].split()[1])
        if started < held or started <= 0:
            return result("S11", "Restart and recover the queue", FAIL,
                          "the resume started at %d but the record held %d" % (started, held))
        if exit_state(lines) != "done" or not done:
            return result("S11", "Restart and recover the queue", FAIL, "the resume did not finish",
                          "\n".join(lines[-6:]))
        path = done[-1].get("finalPath") or ""
        if not path or not os.path.exists(path) or file_hash(path) != pattern_hash(size):
            return result("S11", "Restart and recover the queue", FAIL, "the finished file does not match")
        return result("S11", "Restart and recover the queue", PASS,
                      "the record survived the kill with %d bytes, the row came back, resume-from %d, finished, "
                      "hash matches" % (saved, started))
    finally:
        if run is not None:
            run.kill()
        srv.kill()


def _screen(ctx, sid, title, staged, path, want_state, want_reasons, want_press, timeout=120, extra=()):
    """One staged failure screen: the state, the sentence, and the press the row offers.

    The press comes from the row's own `canResume`/`canRetry`/`canCancel`, which the engine decides - a scenario that
    says "the person is offered Continue here" must read it from the thing that decides it, not infer it from the state.
    """
    port = free_port()
    srv = ctx.serve(1 << 20, port, extra=staged)
    try:
        q, f = ctx.queue(sid.lower()), ctx.folder(sid.lower())
        code, lines = ctx.engine(["run", "http://127.0.0.1:%d%s" % (port, path), "--out", f, "--queue", q,
                                  "--json", "--timeout", str(timeout)] + list(extra), timeout + 60)
        rows = parse_rows(lines)
        if not rows:
            return result(sid, title, FAIL, "the row never appeared", "\n".join(lines[-6:]))
        row = rows[-1]
        state, reason = row.get("state"), row.get("reasonCode") or ""
        sentence = row.get("reasonArabic") or row.get("statusLine") or ""
        press = "resume=%s retry=%s cancel=%s" % (row.get("canResume"), row.get("canRetry"), row.get("canCancel"))
        wrong = []
        if want_state and state != want_state:
            wrong.append("state=%s (wanted %s)" % (state, want_state))
        if want_reasons and reason not in want_reasons:
            wrong.append("reasonCode=%s (wanted %s)" % (reason, "/".join(want_reasons)))
        for name, expected in want_press.items():
            got = row.get("can" + name)
            if got != expected:
                wrong.append("can%s=%s (wanted %s)" % (name, got, expected))
        if wrong:
            return result(sid, title, FAIL,
                          "; ".join(wrong) + " | sentence: " + sentence + " | " + press,
                          "\n".join(lines[-6:]))
        return result(sid, title, PASS, "state=%s reasonCode=%s | %s | %s" % (state, reason or "-", sentence, press))
    finally:
        srv.kill()


def s12_not_found(ctx):
    return _screen(ctx, "S12", "A link that is not there (404)", ["--refuse", "/nope.bin:404"], "/nope.bin",
                   "failed", ("no_file",), {"Resume": True, "Retry": True, "Cancel": False})


def s13_gone(ctx):
    # A 410 on a plain row lands in the same screen as a 404: file_gone_410 is emitted only for a row with an episode
    # page, so "moved" needs a series row and cannot be staged from a bare link.
    return _screen(ctx, "S13", "A file that is gone (410)", ["--refuse", "/gone.bin:410"], "/gone.bin",
                   "failed", ("no_file",), {"Resume": True, "Retry": True, "Cancel": False})


def s14_refused(ctx):
    return _screen(ctx, "S14", "The site refusing the link (403)", ["--refuse", "/private.bin:403"], "/private.bin",
                   "failed", ("refused_pasted", "refused"), {"Resume": True, "Retry": True, "Cancel": False})


def s15_not_a_file(ctx):
    # The screen a person meets most on this site: the link answers 200 with a web page.
    return _screen(ctx, "S15", "A page instead of a file", ["--html", "/page.html"], "/page.html",
                   "paused", ("not_a_file", "html_page"), {"Resume": True, "Retry": True})


def s16_stall(ctx):
    # A server that sends its headers and then nothing. The engine's own guard is 120 s (StallTimeout), after which
    # the row must stop claiming it is downloading. Before that it is right to still be running: this scenario is the
    # only one in the suite that needs minutes, and it says so.
    port = free_port()
    srv = ctx.serve(1 << 20, port, extra=["--stall", "/slow.bin"])
    try:
        q, f = ctx.queue("s16"), ctx.folder("s16")
        code, lines = ctx.engine(["run", "http://127.0.0.1:%d/slow.bin" % port, "--out", f, "--queue", q,
                                  "--json", "--timeout", "170"], 240)
        rows = parse_rows(lines)
        if not rows:
            return result("S16", "A server that goes quiet after its headers", FAIL, "the row never appeared")
        row = rows[-1]
        state, reason = row.get("state"), row.get("reasonCode") or ""
        if state == "running" and (row.get("bytes") or 0) == 0:
            return result("S16", "A server that goes quiet after its headers", FAIL,
                          "170 s after the headers and nothing had come down, the row still says it is downloading "
                          "(the engine's guard is 120 s)")
        if state == "done":
            return result("S16", "A server that goes quiet after its headers", FAIL,
                          "a row finished against a server that sent no body")
        return result("S16", "A server that goes quiet after its headers", PASS,
                      "the row stopped saying it was downloading: state=%s reasonCode=%s | %s"
                      % (state, reason or "-", row.get("reasonArabic") or row.get("statusLine") or ""))
    finally:
        srv.kill()


def s17_folder_readonly(ctx):
    port = free_port()
    srv = ctx.serve(1 << 20, port)
    folder = None
    try:
        folder = ctx.folder("s17")
        os.chmod(folder, 0o500)
        q = ctx.queue("s17")
        code, lines = ctx.engine(["run", "http://127.0.0.1:%d/file.bin" % port, "--out", folder, "--queue", q,
                                  "--json", "--timeout", "90"], 150)
        rows = parse_rows(lines)
        if not rows:
            return result("S17", "A folder that cannot be written", FAIL, "the row never appeared")
        row = rows[-1]
        if row.get("reasonCode") not in ("folder_readonly", "save_path_blocked", "no_space"):
            return result("S17", "A folder that cannot be written", FAIL,
                          "reasonCode=%s | %s" % (row.get("reasonCode"), row.get("reasonArabic") or ""))
        return result("S17", "A folder that cannot be written", PASS,
                      "state=%s reasonCode=%s | %s | resume=%s"
                      % (row.get("state"), row.get("reasonCode"), row.get("reasonArabic") or "", row.get("canResume")))
    finally:
        if folder:
            os.chmod(folder, 0o700)
        srv.kill()


def s18_name_no_room(ctx):
    # A title far past what a file name can hold. Two answers are acceptable and the suite accepts both: the engine
    # says the name does not fit, or it fits the name and saves the file. What is not acceptable is a failure that
    # names neither.
    port = free_port()
    srv = ctx.serve(1 << 20, port)
    try:
        q, f = ctx.queue("s18"), ctx.folder("s18")
        long_title = "اسم طويل جدا " * 40
        code, lines = ctx.engine(["run", "http://127.0.0.1:%d/file.bin" % port, "--out", f, "--queue", q,
                                  "--json", "--title", long_title, "--timeout", "90"], 150)
        rows = parse_rows(lines)
        if not rows:
            return result("S18", "A name too long for the folder", FAIL, "the row never appeared")
        row = rows[-1]
        state, reason = row.get("state"), row.get("reasonCode") or ""
        if state == "done":
            name = os.path.basename(row.get("finalPath") or "")
            if not name or len(name.encode("utf-8")) > 255:
                return result("S18", "A name too long for the folder", FAIL,
                              "a row finished with a name of %d bytes" % len(name.encode("utf-8")))
            return result("S18", "A name too long for the folder", PASS,
                          "the engine fitted the name instead of failing: %d bytes, state=done" % len(name.encode("utf-8")))
        if reason == "name_no_room":
            return result("S18", "A name too long for the folder", PASS,
                          "state=%s reasonCode=name_no_room | %s" % (state, row.get("reasonArabic") or ""))
        return result("S18", "A name too long for the folder", FAIL,
                      "state=%s reasonCode=%s | %s" % (state, reason, row.get("reasonArabic") or ""))
    finally:
        srv.kill()


def s9_challenge(ctx):
    return result("S9", "Challenge window", MANUAL,
                  "needs the real site and the window: paste a challenged link, watch the card, read the log",
                  "A person must see the row stop at access_challenge with «الموقع طلب تحقق. جرّب تاني بعد شوية أو "
                  "افتح اللينك في المتصفح.» and not keep counting down to a retry, and must NOT see needs_the_person "
                  "(«مش بينزل من هنا») for a link the app can still take. "
                  "Proof line: row=<id> ... name=\"... الموقع طلب تحقق ...\".")


def s10_close_mid(ctx):
    return result("S10", "Close mid-download", MANUAL,
                  "needs the window: taskkill the app mid-transfer and relaunch it",
                  "Proof line after the relaunch: row=<id> state=paused bytes=<the bytes before the kill> "
                  "name=\"... اتوقف لما قفلت البرنامج ...\". The engine half of this is S11, which is automatic.")


def start_no_range(port, total, rate):
    """A server with no Accept-Ranges that ignores a Range header: the one where a pause costs the download."""

    class NoRange(BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1"

        def do_GET(self):
            self.send_response(200)
            self.send_header("Content-Type", "application/octet-stream")
            self.send_header("Content-Length", str(total))
            self.end_headers()
            at, began = 0, time.time()
            try:
                while at < total:
                    n = min(65536, total - at)
                    self.wfile.write(bytes((at + i) % PATTERN for i in range(n)))
                    at += n
                    ahead = at / rate - (time.time() - began)
                    if ahead > 0:
                        time.sleep(ahead)
            except (BrokenPipeError, ConnectionResetError):
                pass

        def log_message(self, *args):
            pass

    class Server(ThreadingHTTPServer):
        allow_reuse_address = True
        daemon_threads = True

    srv = Server(("127.0.0.1", port), NoRange)
    threading.Thread(target=srv.serve_forever, daemon=True).start()
    return srv


def _make_404():
    class NotFound(BaseHTTPRequestHandler):
        def do_GET(self):
            body = b"no file here"
            self.send_response(404)
            self.send_header("Content-Type", "text/plain")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

        def log_message(self, *args):
            pass

    return NotFound


def queue_bytes(path):
    """What the row's own record has saved, which is what a restart can resume from. The live byte count runs ahead
    of it: saves are periodic, so a hard kill loses whatever came down since the last one."""
    try:
        with open(path, encoding="utf-8") as fh:
            doc = json.load(fh)
        jobs = doc.get("jobs") or []
        return max((int(j.get("bytes") or 0) for j in jobs), default=0)
    except (OSError, ValueError):
        return 0


def _row_bytes(line):
    line = line.strip()
    if not line.startswith("{"):
        return -1
    try:
        return int(json.loads(line).get("bytes") or 0)
    except ValueError:
        return -1


def _row_id(line):
    try:
        return json.loads(line).get("id") or ""
    except ValueError:
        return ""


def _reason_in(line, wanted):
    line = line.strip()
    if not line.startswith("{"):
        return False
    try:
        return json.loads(line).get("reasonCode") in wanted
    except ValueError:
        return False


def _reason_of(line):
    try:
        return json.loads(line).get("reasonCode") or "?"
    except ValueError:
        return "?"


SCENARIOS = [
    ("S1", s1_start),
    ("S2", s2_pause),
    ("S3", s3_resume),
    ("S4", s4_connection_returns),
    ("S5", s5_cancel),
    ("S6", s6_disk_full),
    ("S7", s7_huge),
    ("S8", s8_bad_link),
    ("S9", s9_challenge),
    ("S12", s12_not_found),
    ("S13", s13_gone),
    ("S14", s14_refused),
    ("S15", s15_not_a_file),
    ("S16", s16_stall),
    ("S17", s17_folder_readonly),
    ("S18", s18_name_no_room),
    ("S10", s10_close_mid),
    ("S11", s11_restart),
]


def main(argv):
    ap = argparse.ArgumentParser(description="Downseed end-to-end scenario suite")
    ap.add_argument("--exe", required=True, help="path to downseed-engine.exe (or `dotnet Downseed.Harness.dll`)")
    ap.add_argument("--out", default="scenario-out")
    ap.add_argument("--only", default="", help="comma-separated ids, e.g. S1,S4")
    ap.add_argument("--small-volume", default="", help="a volume too small for the file, e.g. D:\\ (enables S6)")
    ap.add_argument("--timeout-scale", type=float, default=1.0, help="multiplier for every deadline")
    args = ap.parse_args(argv)

    if not os.path.exists(args.exe):
        print("suite: no harness at %s" % args.exe)
        return 2

    ctx = Ctx(args.exe, args.out, args.small_volume, args.timeout_scale)
    wanted = {s.strip().upper() for s in args.only.split(",") if s.strip()}
    results = []
    started = time.time()
    for sid, fn in SCENARIOS:
        if wanted and sid not in wanted:
            continue
        began = time.time()
        try:
            r = fn(ctx)
        except Exception as exc:  # a scenario that throws is a failed scenario, not a dead suite
            r = result(sid, sid, FAIL, "the scenario threw %s: %s" % (type(exc).__name__, exc))
        r["seconds"] = round(time.time() - began, 1)
        results.append(r)
        print("%-4s %-7s %s" % (r["id"], r["status"], r["proof"]))
        if r["status"] == FAIL and r.get("detail"):
            for line in r["detail"].splitlines():
                print("        " + line)
        sys.stdout.flush()

    summary = {
        "startedAt": time.strftime("%Y-%m-%dT%H:%M:%S"),
        "seconds": round(time.time() - started, 1),
        "results": results,
        "counts": {s: sum(1 for r in results if r["status"] == s) for s in (PASS, FAIL, MANUAL, BLOCKED)},
    }
    os.makedirs(args.out, exist_ok=True)
    with open(os.path.join(args.out, "suite-results.json"), "w", encoding="utf-8") as fh:
        json.dump(summary, fh, ensure_ascii=False, indent=2)

    print("\n%d passed, %d failed, %d manual, %d blocked (%.0f s)"
          % (summary["counts"][PASS], summary["counts"][FAIL], summary["counts"][MANUAL],
             summary["counts"][BLOCKED], summary["seconds"]))
    return 1 if summary["counts"][FAIL] else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
