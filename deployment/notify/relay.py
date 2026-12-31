"""APAP NEXT notification relay. Only the trusted adapter can supply an identity."""
import hashlib
import hmac
import json
import os
import re
import secrets
import sqlite3
import time
import uuid
from contextlib import closing
from datetime import datetime
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

PREFIX = '/api/notify/v1/'
CODE = '23456789ABCDEFGHJKLMNPQRSTUVWXYZ'
TTL = 300
SCHEMA = """
CREATE TABLE IF NOT EXISTS device(
 id TEXT PRIMARY KEY, code TEXT UNIQUE, expires INTEGER NOT NULL,
 bot TEXT, room TEXT, member TEXT, nick TEXT, challenge TEXT, enabled INTEGER DEFAULT 0,
 next_send INTEGER DEFAULT 0
);
CREATE UNIQUE INDEX IF NOT EXISTS account ON device(bot,room,member) WHERE expires=0;
CREATE TABLE IF NOT EXISTS seen(
 device TEXT REFERENCES device ON DELETE CASCADE, event TEXT, until INTEGER,
 PRIMARY KEY(device,event)
);
CREATE TABLE IF NOT EXISTS queue(
 id INTEGER PRIMARY KEY AUTOINCREMENT, device TEXT REFERENCES device ON DELETE CASCADE,
 area TEXT, action TEXT, count INTEGER, until INTEGER, lease TEXT, due INTEGER DEFAULT 0
);
CREATE INDEX IF NOT EXISTS by_device ON queue(device);
CREATE TABLE IF NOT EXISTS rooms(room TEXT PRIMARY KEY, until INTEGER);
CREATE TABLE IF NOT EXISTS limits(k TEXT PRIMARY KEY, n INTEGER, until INTEGER);
"""


class Reject(Exception):
    def __init__(self, status):
        self.status = status


def require(ok, status=400):
    if not ok:
        raise Reject(status)


def digest(s):
    return hashlib.sha256(s.encode()).hexdigest()


def text(body, key):
    value = body.get(key)
    require(isinstance(value, str))
    return value


def limit(db, key, n, now, span=60):
    # No IPs or device tokens in the counters.
    key = digest(key)
    row = db.execute('SELECT n FROM limits WHERE k=?', (key,)).fetchone()
    require(not row or row[0] < n, 429)
    db.execute('INSERT INTO limits VALUES(?,1,?) ON CONFLICT(k) DO UPDATE SET n=n+1', (key, now+span))


def status(device):
    if not device:
        return {'state': 'missing'}
    if not device['member']:
        return {'state': 'waiting'}
    uid = device['member']
    reply = dict(state='claimed' if device['expires'] else 'bound', enabled=bool(device['enabled']),
                 user=uid[:2]+'***'+uid[-2:], nick=device['nick'], group=device['room'])
    if device['expires']:
        reply['challenge'] = device['challenge']
    return reply


def validate(body, now):
    require(set(body) == {'version', 'event', 'eventId', 'time', 'data'})
    require(body['version'] == 1 and body['event'] == 'farm.special_found')
    event = uuid.UUID(text(body, 'eventId'))
    at = datetime.fromisoformat(text(body, 'time'))
    require(at.tzinfo and now-TTL < at.timestamp() <= now+30)
    data = body['data']
    require(isinstance(data, dict) and set(data) == {'map', 'action', 'evidence'})
    require(data['action'] in ('skip', 'pause') and data['evidence'] in ('minimap', 'screen'))
    require(re.fullmatch('[a-z0-9-]{1,40}', text(data, 'map')))
    return str(event), min(now, int(at.timestamp())) + TTL


def enqueue(db, device, body, now):
    event, until = validate(body, now)
    key = device['id']
    limit(db, 'send:'+key, 30, now)
    if not db.execute('INSERT OR IGNORE INTO seen VALUES(?,?,?)', (key, event, now+TTL+30)).rowcount:
        return {'state': 'duplicate'}
    if not device['enabled']:
        return {'state': 'muted'}
    data = body['data']
    # While throttled retain one pending summary. Never amend an in-flight delivery.
    pending = db.execute('SELECT * FROM queue WHERE device=? AND lease IS NULL', (key,)).fetchone()
    if pending:
        db.execute('UPDATE queue SET count=count+1,area=?,action=?,until=? WHERE id=?',
                   (data['map'], data['action'], until, pending['id']))
    else:
        db.execute('INSERT INTO queue(device,area,action,count,until) VALUES(?,?,?,1,?)',
                   (key, data['map'], data['action'], until))
    return {'state': 'queued'}


def control(db, body, rooms, now):
    bot, room, member = (text(body, k) for k in ('bot', 'group', 'user'))
    require(room in rooms and all(re.fullmatch('[1-9][0-9]{4,19}', s) for s in (bot, room, member)), 403)
    account = (bot, room, member)
    limit(db, 'command:'+room+':'+member, 12, now)
    op = text(body, 'op')
    found = db.execute('SELECT * FROM device WHERE bot=? AND room=? AND member=? ORDER BY expires LIMIT 1',
                       account).fetchone()
    if op == 'bind':
        if found and not found['expires']:
            return {'state': 'exists'}
        code = text(body, 'code').upper()
        nick = ''.join(c for c in text(body, 'nick') if c.isprintable())[:32]
        row = db.execute('SELECT id FROM device WHERE code=? AND expires>? AND member IS NULL',
                         (digest(code), now)).fetchone()
        if not row:
            return {'state': 'invalid'}
        if found:
            db.execute('DELETE FROM device WHERE id=?', (found['id'],))
        db.execute('UPDATE device SET code=NULL,bot=?,room=?,member=?,nick=?,challenge=? WHERE id=?',
                   (*account, nick, secrets.token_urlsafe(18), row['id']))
        return {'state': 'claimed'}
    if not found:
        return {'state': 'missing'}
    if op == 'unbind':
        db.execute('DELETE FROM device WHERE id=?', (found['id'],))
        return {'state': 'removed'}
    require(op in ('status', 'enable', 'disable'))
    if found['expires']:
        return {'state': 'claimed'}
    if op != 'status':
        db.execute('UPDATE device SET enabled=? WHERE id=?', (op == 'enable', found['id']))
        if op == 'disable':
            db.execute('DELETE FROM queue WHERE device=?', (found['id'],))
    return {'state': 'enabled' if (found['enabled'] if op == 'status' else op == 'enable') else 'disabled'}


def take(db, rooms, now):
    row = db.execute("""
        SELECT q.*, d.bot, d.room, d.member FROM queue q JOIN device d ON d.id=q.device
        LEFT JOIN rooms r ON r.room=d.room
        WHERE d.enabled=1 AND d.next_send<=? AND q.due<=? AND coalesce(r.until,0)<=?
        ORDER BY q.id LIMIT 1
    """, (now, now, now)).fetchone()
    if not row:
        return {'state': 'empty'}
    if row['room'] not in rooms:
        db.execute('DELETE FROM queue WHERE id=?', (row['id'],))
        return {'state': 'empty'}
    lease = secrets.token_urlsafe(18)
    db.execute('UPDATE queue SET lease=?,due=? WHERE id=?', (lease, now+45, row['id']))
    db.execute('UPDATE device SET next_send=? WHERE id=?', (now+30, row['device']))
    db.execute('INSERT OR REPLACE INTO rooms VALUES(?,?)', (row['room'], now+5))
    return dict(state='delivery', id=row['id'], lease=lease, bot=row['bot'], group=row['room'],
                user=row['member'], map=row['area'], action=row['action'], count=row['count'], expires=row['until'])


class Relay:
    def __init__(self, path, secret, rooms):
        self.path, self.secret, self.rooms = path, secret, rooms
        if len(secret) < 40 or not rooms:
            raise ValueError('adapter configuration')
        with closing(sqlite3.connect(path)) as db:
            db.executescript(SCHEMA)

    def call(self, op, body, auth='', address='local', now=None):
        now = int(time.time()) if now is None else now
        require(isinstance(body, dict))
        if op.startswith('bot/'):
            require(hmac.compare_digest(self.secret.encode(), auth.encode()), 401)
        with closing(sqlite3.connect(self.path, timeout=3)) as db, db:
            db.row_factory = sqlite3.Row
            db.execute('PRAGMA foreign_keys=ON')
            db.execute('BEGIN IMMEDIATE')
            for table in ('limits', 'seen', 'queue'):
                db.execute(f'DELETE FROM {table} WHERE until<=?', (now,))
            db.execute('DELETE FROM device WHERE expires>0 AND expires<=?', (now,))
            if op == 'bot/command':
                return control(db, body, self.rooms, now)
            if op == 'bot/take':
                return take(db, self.rooms, now)
            if op == 'bot/ack':
                require(type(body.get('id')) is int)
                db.execute('DELETE FROM queue WHERE id=? AND lease=?', (body['id'], text(body, 'lease')))
                return {'state': 'ok'}
            if op == 'start':
                limit(db, 'start:'+address, 8, now, 600)
                limit(db, 'global', 100, now)
                code = ''.join(secrets.choice(CODE) for _ in range(8))
                token = secrets.token_urlsafe(32)
                db.execute('INSERT INTO device(id,code,expires) VALUES(?,?,?)',
                           (digest(token), digest(code), now+TTL))
                return dict(state='waiting', token=token, code=code, expires=now+TTL)
            require(len(auth) == 43, 401)
            key = digest(auth)
            device = db.execute('SELECT * FROM device WHERE id=?', (key,)).fetchone()
            require(device, 401)
            if op == 'status':
                return status(device)
            if op == 'unbind':
                db.execute('DELETE FROM device WHERE id=?', (key,))
                return {'state': 'removed'}
            if op == 'confirm':
                if device['expires']:
                    require(device['member'] and device['challenge'] == text(body, 'challenge'), 409)
                    db.execute('UPDATE device SET expires=0,challenge=NULL,enabled=1 WHERE id=?', (key,))
                return status(db.execute('SELECT * FROM device WHERE id=?', (key,)).fetchone())
            require(not device['expires'], 403)
            if op == 'event':
                return enqueue(db, device, body, now)
            raise Reject(404)


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def respond(self, code, result):
        data = json.dumps(result, separators=(',', ':')).encode()
        self.send_response(code)
        self.send_header('Content-Type', 'application/json')
        self.send_header('Cache-Control', 'no-store')
        self.send_header('Content-Length', str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def do_GET(self):
        if self.path == PREFIX+'health':
            self.respond(200, {'ok': True})
        else:
            self.respond(404, {})

    def do_POST(self):
        try:
            self.connection.settimeout(5)
            require(self.path.startswith(PREFIX), 404)
            size = int(self.headers.get('Content-Length', '0'))
            require(0 < size <= 4096 and self.headers.get_content_type() == 'application/json', 413)
            raw = self.rfile.read(size)
            require(len(raw) == size)
            auth = self.headers.get('Authorization', '')
            result = self.server.relay.call(self.path[len(PREFIX):], json.loads(raw),
                                            auth[7:] if auth.startswith('Bearer ') else '',
                                            self.headers.get('X-Notify-Client') or self.client_address[0])
        except Reject as exc:
            return self.respond(exc.status, {})
        except (ValueError, TypeError, OverflowError, RecursionError):
            return self.respond(400, {})
        except (OSError, sqlite3.Error):
            return self.respond(503, {})
        self.respond(200, result)


if __name__ == '__main__':
    relay = Relay('/data/relay.sqlite', Path('/run/secrets/adapter').read_text().strip(),
                  set(os.environ['APAP_GROUPS'].split(',')))
    service = ThreadingHTTPServer(('0.0.0.0', 8080), Handler)
    service.relay = relay
    service.serve_forever()
