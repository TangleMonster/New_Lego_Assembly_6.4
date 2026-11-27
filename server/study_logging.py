"""
study_logging.py — user-study session + event logging for server.py

One study session at a time. Each session gets its own directory under
server/study_logs/ containing an append-only events.jsonl (one JSON object per
line, flushed per line), a verify/ dir (exact crops sent to the VLM), an audio/
dir (voice clips, when record_audio) and session.json (the full session record).
The active session is mirrored to study_logs/active_session.json so a server
restart mid-session reattaches instead of losing the run.

Event lines:
  server: {"side":"server","ts":<epoch>,"eid":<int per server run>,"ev":"...","sid":...,"data":{...}}
  client: {"side":"client","recv_ts":<epoch>, ...client event object verbatim}

Everything here is FAIL-SAFE: study_log / archive_* / append_client_events never
raise, so an exception inside study logging can never break a request path.
"""

import asyncio
import json
import os
import threading
import time
import uuid
from typing import Callable, Optional

from fastapi import APIRouter
from fastapi.responses import JSONResponse
from pydantic import BaseModel

LOG_ROOT            = os.path.join(os.path.dirname(__file__), "study_logs")
ACTIVE_SESSION_PATH = os.path.join(LOG_ROOT, "active_session.json")
UNSESSIONED_DIR     = os.path.join(LOG_ROOT, "_unsessioned")

os.makedirs(LOG_ROOT, exist_ok=True)

# ─────────────────────── State ───────────────────────

_lock = threading.Lock()          # guards the counters + file handles below

_eid_counter    = 0               # server-side event id, monotonic per server run
_session: Optional[dict] = None   # full session record, or None
_session_dir: Optional[str] = None
_events_fh      = None            # open append handle on <session>/events.jsonl
_unsessioned_fh = None            # lazy append handle on _unsessioned/events.jsonl
_event_count    = 0               # lines appended to the ACTIVE session's file
_timer_task: Optional[asyncio.Task] = None

# server.py registers a callable returning the full config-provenance dict that
# goes into the session/start event (git SHA, model config, coords md5, …).
_provenance_provider: Optional[Callable[[], dict]] = None


def set_provenance_provider(fn: Callable[[], dict]) -> None:
    global _provenance_provider
    _provenance_provider = fn


# ─────────────────────── Low-level append ───────────────────────

def next_eid() -> int:
    """Allocate a server event id (also used to key verify/ + audio/ archive files)."""
    global _eid_counter
    with _lock:
        _eid_counter += 1
        return _eid_counter


def _open_unsessioned():
    # called with _lock held
    global _unsessioned_fh
    if _unsessioned_fh is None:
        os.makedirs(UNSESSIONED_DIR, exist_ok=True)
        _unsessioned_fh = open(os.path.join(UNSESSIONED_DIR, "events.jsonl"),
                               "a", encoding="utf-8")
    return _unsessioned_fh


def _append(obj: dict) -> None:
    """Append one event line to the active session's file, or to the _unsessioned
    log when no session is active — data is never dropped. default=str tolerates
    non-JSON values (numpy ints in crop meta etc.) instead of losing the event."""
    global _event_count
    line = json.dumps(obj, ensure_ascii=False, default=str)
    with _lock:
        if _events_fh is not None:
            _events_fh.write(line + "\n")
            _events_fh.flush()
            _event_count += 1
        else:
            fh = _open_unsessioned()
            fh.write(line + "\n")
            fh.flush()


def study_log(ev: str, **data) -> None:
    """Fail-safe server-side event logger — NEVER raises (a logging failure must
    never break a request path). Importable from server.py."""
    try:
        _append({
            "side": "server",
            "ts":   time.time(),
            "eid":  next_eid(),
            "ev":   ev,
            "sid":  _session["session_id"] if _session else None,
            "data": data,
        })
    except Exception as e:
        try:
            print(f"[Study] log failed ({ev}): {e}")
        except Exception:
            pass


def append_client_events(events, session_id: Optional[str]) -> int:
    """Append client-uploaded events (opaque objects) wrapped with side/recv_ts.
    Appends to the active session if one is active — even when the client's
    session_id is null or mismatched — else to the _unsessioned log. Never rejects
    data; a line that can't be written is skipped, the rest still land."""
    accepted = 0
    for ev in (events or []):
        try:
            if not isinstance(ev, dict):
                ev = {"raw": ev}
            _append({"side": "client", "recv_ts": time.time(), **ev})
            accepted += 1
        except Exception as e:
            try:
                print(f"[Study] client event dropped: {e}")
            except Exception:
                pass
    return accepted


# ─────────────────────── Archive helpers ───────────────────────

def archive_verify_bytes(eid: int, data: Optional[bytes]) -> Optional[str]:
    """Copy the EXACT bytes sent to the VLM into <session>/verify/<eid>_crop.jpg
    (uploads/_last_crop.jpg is a mutable slot — it gets overwritten by later
    verifies and /crop-test, so the copy happens at send time). Returns the path,
    or None when no session is active / on any failure. Never raises."""
    try:
        if _session_dir is None or not data:
            return None
        path = os.path.join(_session_dir, "verify", f"{eid}_crop.jpg")
        with open(path, "wb") as f:
            f.write(data)
        return path
    except Exception as e:
        try:
            print(f"[Study] verify archive failed: {e}")
        except Exception:
            pass
        return None


def archive_audio_bytes(eid: int, data: Optional[bytes], suffix: str = ".wav") -> Optional[str]:
    """Copy a received voice clip into <session>/audio/<eid><suffix>. Only when a
    session is active AND it was started with record_audio. Never raises."""
    try:
        if (_session_dir is None or _session is None
                or not _session.get("record_audio") or not data):
            return None
        path = os.path.join(_session_dir, "audio", f"{eid}{suffix or '.wav'}")
        with open(path, "wb") as f:
            f.write(data)
        return path
    except Exception as e:
        try:
            print(f"[Study] audio archive failed: {e}")
        except Exception:
            pass
        return None


# ─────────────────────── Session lifecycle ───────────────────────

def session_record() -> dict:
    """The /session/current response shape (also returned by /session/start)."""
    s = _session
    return {
        "active":         s is not None,
        "session_id":     s["session_id"]     if s else None,
        "participant_id": s["participant_id"] if s else None,
        "condition":      s["condition"]      if s else None,
        "sequence":       s.get("sequence")   if s else None,
        "segment":        s.get("segment")    if s else None,
        "task":           s.get("task")       if s else None,
        "started_at":     s["started_at"]     if s else None,
        "record_audio":   bool(s.get("record_audio")) if s else False,
    }


def _persist_session() -> None:
    """Mirror the full session record to <session>/session.json AND to
    active_session.json (the restart-reattach pointer). Never raises."""
    if _session is None or _session_dir is None:
        return
    try:
        blob = json.dumps(_session, ensure_ascii=False, indent=2, default=str)
        with open(os.path.join(_session_dir, "session.json"), "w", encoding="utf-8") as f:
            f.write(blob)
        with open(ACTIVE_SESSION_PATH, "w", encoding="utf-8") as f:
            f.write(blob)
    except Exception as e:
        print(f"[Study] session persist failed: {e}")


async def _timer_expiry(sid: str, delay: float) -> None:
    """Append session/timer_expiry after duration_min elapses. Does NOT end the
    session — the operator ends it explicitly (session/start doubles as timer_start)."""
    try:
        await asyncio.sleep(delay)
    except asyncio.CancelledError:
        return
    if _session is not None and _session.get("session_id") == sid:
        _session["timer_expired"] = True
        _persist_session()
        study_log("session/timer_expiry", session_id=sid,
                  duration_min=_session.get("duration_min"))


def _schedule_timer(sid: str, delay: float) -> None:
    global _timer_task
    try:
        _timer_task = asyncio.get_running_loop().create_task(_timer_expiry(sid, delay))
    except RuntimeError:
        _timer_task = None  # no loop yet (import-time) — on_startup reschedules


def start_session(participant_id: str, condition: str, *,
                  sequence: Optional[str] = None, segment: Optional[str] = None,
                  task: Optional[str] = None, record_audio: bool = True,
                  duration_min: float = 20.0, force: bool = False) -> Optional[dict]:
    """Start a session (ends the current one first when force). Returns the
    session record, or None when a session is already active and force is false."""
    global _session, _session_dir, _events_fh, _event_count
    if _session is not None:
        if not force:
            return None
        end_session("forced_by_new_start")

    sid     = uuid.uuid4().hex
    started = time.time()
    stamp   = time.strftime("%Y%m%d_%H%M%S", time.localtime(started))
    safe_pid = "".join(c if c.isalnum() or c in "-_" else "_"
                       for c in str(participant_id))[:40] or "anon"
    sdir = os.path.join(LOG_ROOT, f"{stamp}_{safe_pid}_{sid[:8]}")
    os.makedirs(os.path.join(sdir, "verify"), exist_ok=True)
    os.makedirs(os.path.join(sdir, "audio"),  exist_ok=True)

    record = {
        "session_id":     sid,
        "participant_id": participant_id,
        "condition":      condition,
        "sequence":       sequence,
        "segment":        segment,
        "task":           task,
        "record_audio":   bool(record_audio),
        "duration_min":   float(duration_min),
        "started_at":     started,
        "dir":            sdir,
        "timer_expired":  False,
    }
    with _lock:
        _session      = record
        _session_dir  = sdir
        _events_fh    = open(os.path.join(sdir, "events.jsonl"), "a", encoding="utf-8")
        _event_count  = 0
    _persist_session()

    provenance: dict = {}
    if _provenance_provider is not None:
        try:
            provenance = _provenance_provider() or {}
        except Exception as e:
            provenance = {"error": str(e)}
    study_log("session/start", participant_id=participant_id, condition=condition,
              sequence=sequence, segment=segment, task=task,
              record_audio=bool(record_audio), duration_min=float(duration_min),
              provenance=provenance)
    _schedule_timer(sid, float(duration_min) * 60.0)
    print(f"[Study] session started: {os.path.basename(sdir)} "
          f"(participant={participant_id}, condition={condition})")
    return session_record()


def end_session(reason: Optional[str] = None) -> Optional[dict]:
    """End the active session. Returns {'ended','session_id','event_count'}, or
    None when no session is active."""
    global _session, _session_dir, _events_fh, _event_count, _timer_task
    if _session is None:
        return None
    sid = _session["session_id"]
    if _timer_task is not None:
        try:
            _timer_task.cancel()
        except Exception:
            pass
        _timer_task = None
    study_log("session/end", session_id=sid, reason=reason)

    record = dict(_session)
    with _lock:
        n            = _event_count
        fh           = _events_fh
        sdir         = _session_dir
        _session     = None
        _session_dir = None
        _events_fh   = None
        _event_count = 0
    record.update({"ended_at": time.time(), "end_reason": reason, "event_count": n})
    try:
        if fh is not None:
            fh.close()
    except Exception:
        pass
    try:
        with open(os.path.join(sdir, "session.json"), "w", encoding="utf-8") as f:
            json.dump(record, f, ensure_ascii=False, indent=2, default=str)
    except Exception as e:
        print(f"[Study] final session.json write failed: {e}")
    try:
        os.remove(ACTIVE_SESSION_PATH)
    except OSError:
        pass
    print(f"[Study] session ended: {sid[:8]} ({n} events, reason={reason})")
    return {"ended": True, "session_id": sid, "event_count": n}


def on_startup() -> None:
    """Reattach a session left active by a mid-session server restart (call once
    from an app startup handler so the event loop is available for the timer)."""
    global _session, _session_dir, _events_fh, _event_count
    if _session is not None:
        return
    try:
        with open(ACTIVE_SESSION_PATH, "r", encoding="utf-8") as f:
            record = json.load(f)
    except FileNotFoundError:
        return
    except Exception as e:
        print(f"[Study] active_session.json unreadable ({e}) — starting without a session")
        return
    sdir = record.get("dir")
    if not sdir or not os.path.isdir(sdir):
        try:
            os.remove(ACTIVE_SESSION_PATH)
        except OSError:
            pass
        return
    try:
        events_path = os.path.join(sdir, "events.jsonl")
        count = 0
        if os.path.isfile(events_path):
            with open(events_path, "r", encoding="utf-8", errors="replace") as f:
                count = sum(1 for _ in f)
        with _lock:
            _session      = record
            _session_dir  = sdir
            _events_fh    = open(events_path, "a", encoding="utf-8")
            _event_count  = count
    except Exception as e:
        print(f"[Study] session reattach failed: {e}")
        return
    study_log("session/server_restart", session_id=record.get("session_id"))
    print(f"[Study] reattached session {record.get('session_id', '')[:8]} "
          f"({count} events so far)")
    if not record.get("timer_expired"):
        remaining = (record.get("started_at", 0.0)
                     + float(record.get("duration_min", 20.0)) * 60.0 - time.time())
        if remaining > 0:
            _schedule_timer(record.get("session_id"), remaining)
        else:
            # expired while the server was down — record it now (late=True)
            record["timer_expired"] = True
            _persist_session()
            study_log("session/timer_expiry", session_id=record.get("session_id"),
                      duration_min=record.get("duration_min"), late=True)


# ─────────────────────── HTTP endpoints ───────────────────────

router = APIRouter()


class SessionStartRequest(BaseModel):
    participant_id: str
    condition:      str
    sequence:       Optional[str] = None
    segment:        Optional[str] = None
    task:           Optional[str] = None
    record_audio:   bool  = True
    duration_min:   float = 20.0
    force:          bool  = False


class SessionEndRequest(BaseModel):
    reason: Optional[str] = None


class SessionEventsRequest(BaseModel):
    session_id: Optional[str] = None
    events:     list = []


@router.get("/session/current")
async def session_current():
    return session_record()


@router.post("/session/start")
async def session_start(req: SessionStartRequest):
    rec = start_session(req.participant_id, req.condition,
                        sequence=req.sequence, segment=req.segment, task=req.task,
                        record_audio=req.record_audio, duration_min=req.duration_min,
                        force=req.force)
    if rec is None:
        return JSONResponse(status_code=409, content={
            "error": "a session is already active — end it first or pass force=true",
            **session_record()})
    return rec


@router.post("/session/end")
async def session_end(req: Optional[SessionEndRequest] = None):
    result = end_session(req.reason if req else None)
    if result is None:
        return JSONResponse(status_code=409, content={"error": "no active session"})
    return result


@router.post("/session/events")
async def session_events(req: SessionEventsRequest):
    return {"accepted": append_client_events(req.events, req.session_id)}
