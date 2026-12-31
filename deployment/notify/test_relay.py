import json
import tempfile
import threading
import unittest
import uuid
from datetime import datetime, timezone
from http.client import HTTPConnection
from pathlib import Path

from relay import Handler, PREFIX, Reject, Relay, ThreadingHTTPServer

KEY = 'test-only.' * 5
ACCOUNT = dict(bot='10001', group='20001', user='123456789', nick='Tester')
NOW = 1800000000


def event(now=NOW):
    return dict(version=1, event='farm.special_found', eventId=str(uuid.uuid4()),
                time=datetime.fromtimestamp(now, timezone.utc).isoformat(),
                data=dict(map='felis', evidence='screen', action='skip'))


class Case(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.relay = Relay(Path(tmp.name)/'test.sqlite', KEY, {ACCOUNT['group']})
        self.start = self.relay.call('start', {}, now=NOW)
        self.key = self.start['token']

    def call(self, path, body=None, seconds=0, key=None):
        return self.relay.call(path, body or {}, key or (KEY if path.startswith('bot/') else self.key), now=NOW+seconds)

    def command(self, op, **kw):
        return self.call('bot/command', {**ACCOUNT, 'op': op, **kw})['state']

    def bind(self):
        self.assertEqual(self.command('bind', code=self.start['code']), 'claimed')
        info = self.call('status')
        self.assertEqual(info['user'], '12***89')
        self.assertEqual(self.call('confirm', dict(challenge=info['challenge']))['state'], 'bound')

    def test_proof_of_both_sides(self):
        with self.assertRaises(Reject):
            self.call('event', event())
        with self.assertRaises(Reject):
            self.call('bot/take', key=self.key)
        with self.assertRaises(Reject):
            self.command('bind', group='99999', code=self.start['code'])
        self.assertEqual(self.command('bind', code=self.start['code']), 'claimed')
        self.assertEqual(self.command('bind', user='11111', code=self.start['code']), 'invalid')
        with self.assertRaises(Reject):
            self.call('confirm', dict(challenge='wrong'))
        with self.assertRaises(Reject):
            self.call('event', event())
        self.assertEqual(self.call('status')['state'], 'claimed')

    def test_expiry(self):
        with self.assertRaises(Reject):
            self.call('status', seconds=300)
        result = self.call('bot/command', dict(**ACCOUNT, op='bind', code=self.start['code']), seconds=301)
        self.assertEqual(result['state'], 'invalid')

    def test_payload(self):
        self.bind()
        for msg in (dict(event(), event='patrol.special_found'), dict(event(), event='discovery.egg'),
                    dict(event(), user='someone'), dict(event(), data=dict(event()['data'], text='@all')),
                    dict(event(), data=dict(event()['data'], evidence='preview')), event(NOW-301), event(NOW+90)):
            with self.assertRaises(Reject):
                self.call('event', msg)
        self.assertEqual(self.call('bot/take')['state'], 'empty')

    def test_disable_and_revoke(self):
        self.bind()
        self.assertEqual(self.command('status'), 'enabled')
        self.call('event', event())
        self.assertEqual(self.command('disable'), 'disabled')
        self.assertEqual(self.call('event', event())['state'], 'muted')
        self.assertEqual(self.command('enable'), 'enabled')
        self.assertEqual(self.call('bot/take')['state'], 'empty')
        self.call('event', event())
        self.assertEqual(self.command('unbind'), 'removed')
        with self.assertRaises(Reject):
            self.call('status')
        self.assertEqual(self.call('bot/take')['state'], 'empty')

    def test_delivery(self):
        self.bind()
        msg = event()
        self.assertEqual(self.call('event', msg)['state'], 'queued')
        self.assertEqual(self.call('event', msg)['state'], 'duplicate')
        one = self.call('bot/take')
        self.assertEqual((one['group'], one['user'], one['count']), (ACCOUNT['group'], ACCOUNT['user'], 1))
        self.call('bot/ack', dict(id=one['id'], lease='stale'))
        self.assertEqual(self.call('bot/take', seconds=44)['state'], 'empty')
        again = self.call('bot/take', seconds=45)
        self.assertEqual(one['id'], again['id'])
        self.assertNotEqual(one['lease'], again['lease'])
        self.call('bot/ack', again, 45)
        for _ in range(3):
            self.call('event', event(), 46)
        self.assertEqual(self.call('bot/take', seconds=74)['state'], 'empty')
        self.assertEqual(self.call('bot/take', seconds=75)['count'], 3)
        self.assertEqual(self.call('bot/take', seconds=301)['state'], 'empty')

    def test_group_rate(self):
        self.bind()
        self.call('event', event())
        self.assertEqual(self.call('bot/take')['state'], 'delivery')
        another = self.call('start')
        self.command('bind', code=another['code'], user='10002')
        key = another['token']
        claim = self.call('status', key=key)
        self.call('confirm', claim, key=key)
        self.call('event', event(), key=key)
        self.assertEqual(self.call('bot/take', seconds=4)['state'], 'empty')
        self.assertEqual(self.call('bot/take', seconds=5)['user'], '10002')

    def test_http(self):
        with ThreadingHTTPServer(('127.0.0.1', 0), Handler) as server:
            server.relay = self.relay
            thread = threading.Thread(target=server.serve_forever)
            thread.start()
            try:
                def post(path, body, token=''):
                    with connection() as c:
                        c.request('POST', PREFIX+path, json.dumps(body), {'Content-Type': 'application/json',
                                  'Authorization': 'Bearer '+token})
                        response = c.getresponse()
                        return response.status, json.loads(response.read())

                from contextlib import closing
                def connection():
                    return closing(HTTPConnection(*server.server_address, timeout=2))

                status, start = post('start', {})
                self.assertEqual(status, 200)
                self.assertEqual(post('bot/take', {}, start['token'])[0], 401)
                self.assertEqual(post('bot/command', dict(**ACCOUNT, op='bind', code=start['code']), KEY)[0], 200)
                info = post('status', {}, start['token'])[1]
                self.assertEqual(post('confirm', info, start['token'])[1]['state'], 'bound')
                self.assertEqual(post('unbind', {}, start['token'])[1]['state'], 'removed')
                self.assertEqual(post('status', {}, start['token'])[0], 401)
                self.assertEqual(post('start', {'extra': 'a'*5000})[0], 413)
            finally:
                server.shutdown()
                thread.join()


if __name__ == '__main__':
    unittest.main()
