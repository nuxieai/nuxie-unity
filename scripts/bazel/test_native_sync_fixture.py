import copy
import gzip
import json
from pathlib import Path
import socket
import tempfile
import threading
import time
import unittest
from unittest import mock
from urllib.error import HTTPError
from urllib.request import Request, urlopen

from native_sync_fixture import NativeSyncFixture, native_sync_fixture

ROOT = Path(__file__).resolve().parents[2]
FIXTURES = ROOT / 'Native~/iOS/Tests/NuxieUnityBridgeTests/native-sync'


class NativeSyncFixtureTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.output = Path(self.temporary.name)
        self.fixture = NativeSyncFixture(ROOT, FIXTURES, self.output)
        self.server = self.fixture.server()
        self.thread = threading.Thread(target=self.server.serve_forever, daemon=True)
        self.thread.start()
        self.addCleanup(self.close_server)
        self.endpoint = 'http://127.0.0.1:' + str(self.server.server_port)
        self.key = 'pk_test_wrapper_regression'
        self.install = '00000000-0000-4000-8000-000000000001'
        self.post('/sync-test/register', {
            'vector': 'accepted',
            'apiKey': self.key,
            'customerId': 'wrapper-sync-regression',
            'processId': 8615,
        })

    def close_server(self):
        self.fixture.stop_event.set()
        self.server.shutdown()
        self.server.server_close()
        self.thread.join(timeout=5)

    def post(self, path, body, compressed=False):
        raw = json.dumps(body).encode()
        headers = {'Content-Type': 'application/json'}
        if compressed:
            raw = gzip.compress(raw)
            headers['Content-Encoding'] = 'gzip'
        return urlopen(Request(self.endpoint + path, raw, headers), timeout=3)

    def rejects(self, action):
        with self.assertRaises(HTTPError) as failure:
            action()
        failure.exception.close()

    def test_sync_spend_and_gzipped_events_round_trip(self):
        with self.post('/v1/sync', {
            'key': self.key, 'install': self.install, 'person': {'id': '$anon_initial'},
            'items': [], 'open': True,
        }) as response:
            payload = json.load(response)
            self.assertEqual(payload['taken'], 0)
            self.assertEqual(payload['id'], '$anon_initial')
            self.assertEqual(payload['published']['tag'], 'pub-sync-accepted-v1')
            self.assertEqual(payload['facts']['access']['energy']['balance'], 10)
        with self.post('/v1/sync', {
            'key': self.key, 'install': self.install, 'person': {'id': '$anon_initial'},
            'items': [
                {'n': 1, 'kind': 'identify', 'id': 'wrapper-sync-regression'},
                {'n': 2, 'kind': 'event', 'name': 'wrapper_sync_counted_probe',
                 'at': '2026-12-16T01:00:00.000Z', 'properties': self.fixture.manifest['probeProperties']},
            ],
            'open': True, 'published': 'pub-sync-accepted-v1',
        }) as response:
            payload = json.load(response)
            self.assertEqual(payload['taken'], 2)
            self.assertEqual(payload['id'], 'wrapper-sync-regression')
            self.assertNotIn('published', payload)
        with self.post('/v1/spend', {
            'key': self.key, 'install': self.install, 'feature': 'energy', 'amount': 3, 'operation': 'op-1',
        }) as response:
            spend = json.load(response)
            self.assertTrue(spend['spent'])
            self.assertEqual(spend['balance'], 7)
        with self.post('/v1/spend', {
            'key': self.key, 'install': self.install, 'feature': 'energy', 'amount': 3, 'operation': 'op-1',
        }) as response:
            replay = json.load(response)
            self.assertTrue(replay['spent'])
            self.assertEqual(replay['balance'], 7)
        with self.post('/v1/spend', {
            'key': self.key, 'install': self.install, 'feature': 'energy', 'amount': 50, 'operation': 'op-2',
        }) as response:
            refused = json.load(response)
            self.assertFalse(refused['spent'])
            self.assertEqual(refused['reason'], 'not_enough')
            self.assertEqual(refused['balance'], 7)
        events = [
            {'id': 'ev-1', 'event': 'wrapper_sync_edge_probe', 'distinct_id': 'wrapper-sync-regression',
             'at': '2026-12-16T01:00:00.000Z', 'properties': self.fixture.manifest['probeProperties']},
        ]
        with self.post('/v1/events', {'key': self.key, 'install': self.install, 'events': events}, compressed=True) as response:
            self.assertEqual(json.load(response)['accepted'], 1)

    def test_uncompressed_events_and_wrong_key_fail(self):
        self.rejects(lambda: self.post('/v1/events', {'key': self.key, 'install': self.install, 'events': []}))
        self.rejects(lambda: self.post('/v1/sync', {'key': 'pk_test_wrong', 'install': self.install,
                                                    'person': {'id': 'x'}, 'items': [], 'open': True}))
        self.assertEqual(len(self.fixture.ledger['violations']), 2)

    def test_aborted_post_eof_is_ignored_while_empty_or_corrupt_posts_fail(self):
        with socket.create_connection(('127.0.0.1', self.server.server_port)) as sock:
            sock.sendall(b'POST /v1/sync HTTP/1.1\r\nHost: 127.0.0.1\r\nContent-Length: 100\r\n\r\n')
            sock.shutdown(socket.SHUT_WR)
            sock.recv(1024)
        self.assertEqual(self.fixture.ledger['violations'], [])

        self.rejects(lambda: urlopen(Request(self.endpoint + '/v1/sync', b'', {'Content-Type': 'application/json'}), timeout=3))
        self.rejects(lambda: urlopen(Request(
            self.endpoint + '/v1/events',
            b'\x1f\x8b\x08\x00\x00\x00\x00\x00',
            {'Content-Type': 'application/json', 'Content-Encoding': 'gzip'},
        ), timeout=3))
        self.assertEqual(len(self.fixture.ledger['violations']), 2)

    def test_chunked_post_is_decoded(self):
        payload = json.dumps({
            'key': self.key, 'install': self.install, 'person': {'id': '$anon_initial'},
            'items': [], 'open': True,
        }).encode()
        chunked = f'{len(payload):x}\r\n'.encode() + payload + b'\r\n0\r\n\r\n'
        with socket.create_connection(('127.0.0.1', self.server.server_port)) as sock:
            sock.sendall(
                b'POST /v1/sync HTTP/1.1\r\nHost: 127.0.0.1\r\n'
                b'Content-Type: application/json\r\nTransfer-Encoding: chunked\r\n\r\n' + chunked
            )
            sock.shutdown(socket.SHUT_WR)
            response = b''
            while True:
                data = sock.recv(4096)
                if not data:
                    break
                response += data
        self.assertIn(b'HTTP/1.0 200 OK', response)
        self.assertEqual(self.fixture.ledger['violations'], [])

    def reference_ledger(self):
        cases = []
        probe = copy.deepcopy(self.fixture.manifest['probeProperties'])
        for row in self.fixture.manifest['cases']:
            admitted = row['admitted']
            case = {
                'vector': row['name'],
                'apiKey': 'pk_test_wrapper_' + row['name'],
                'processId': 8615,
                'customerId': 'wrapper-sync-' + row['name'],
                'registeredAt': time.time() - 1,
                'finishedAt': time.time(),
                'teardownCompleted': True,
                'failure': None,
                'balance': 7 if admitted else 10,
                'syncs': [
                    {'install': self.install, 'personId': 'anon', 'itemCount': 0, 'taken': 0, 'publishedTag': None},
                    {'install': self.install, 'personId': 'wrapper-sync-' + row['name'], 'itemCount': 1, 'taken': 1,
                     'publishedTag': row['tag'] if admitted else None},
                    {'install': self.install, 'personId': 'wrapper-sync-' + row['name'], 'itemCount': 1, 'taken': 2,
                     'publishedTag': row['tag'] if admitted else None},
                ],
                'syncItems': [
                    {'n': 2, 'kind': 'event', 'name': self.fixture.manifest['countedEvent'], 'properties': copy.deepcopy(probe)},
                ],
                'spends': [
                    {'operation': 'op-1', 'feature': 'energy', 'amount': 3, 'spent': True, 'reason': None, 'balance': 7},
                    {'operation': 'op-1', 'feature': 'energy', 'amount': 3, 'spent': True, 'reason': None, 'balance': 7},
                    {'operation': 'op-2', 'feature': 'energy', 'amount': 100, 'spent': False, 'reason': 'not_enough', 'balance': 7},
                ] if admitted else [],
                'edgeEvents': [
                    {'id': '1', 'event': self.fixture.manifest['edgeEvent'], 'distinct_id': 'wrapper-sync-' + row['name'],
                     'at': '2026-12-16T01:00:00.000Z', 'properties': copy.deepcopy(probe)},
                    {'id': '2', 'event': self.fixture.manifest['countedEvent'], 'distinct_id': 'wrapper-sync-' + row['name'],
                     'at': '2026-12-16T01:00:00.000Z', 'properties': copy.deepcopy(probe)},
                ],
                'observation': {'nativeVersion': '0.14.0', 'finalFeatureState': 'ready'},
            }
            cases.append(case)
        self.fixture.ledger['cases'] = cases
        self.fixture.active = None
        return cases

    def test_verifier_detects_missing_tag_cache_and_leaked_rejected_tag(self):
        cases = self.reference_ledger()
        self.assertEqual(len(self.fixture.verify()), 4)
        missing_accepted = copy.deepcopy(cases)
        for row in missing_accepted[0]['syncs']:
            row['publishedTag'] = None
        self.fixture.ledger['cases'] = missing_accepted
        with self.assertRaisesRegex(ValueError, 'Admitted signed publication'):
            self.fixture.verify()
        leaked_rejected = copy.deepcopy(cases)
        leaked_rejected[1]['syncs'][-1]['publishedTag'] = 'pub-sync-unsigned-v1'
        self.fixture.ledger['cases'] = leaked_rejected
        with self.assertRaisesRegex(ValueError, 'Rejected publication'):
            self.fixture.verify()

    def test_thread_start_failure_closes_server(self):
        server, thread = mock.Mock(), mock.Mock()
        thread.start.side_effect = RuntimeError('thread startup failed')
        thread.is_alive.return_value = False
        with tempfile.TemporaryDirectory() as directory, \
             mock.patch.object(NativeSyncFixture, 'server', return_value=server), \
             mock.patch('native_sync_fixture.threading.Thread', return_value=thread):
            root = Path(directory)
            (root / 'NATIVE-PINS.json').write_bytes((ROOT / 'NATIVE-PINS.json').read_bytes())
            with self.assertRaisesRegex(RuntimeError, 'thread startup failed'):
                with native_sync_fixture(root, 'unity', FIXTURES, 'owned-simulator'):
                    self.fail('Failed thread startup must not yield')
        server.shutdown.assert_not_called()
        server.server_close.assert_called_once()


if __name__ == '__main__':
    unittest.main()
