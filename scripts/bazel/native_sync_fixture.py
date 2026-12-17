#!/usr/bin/env python3
"""An owned loopback Sync API fixture for native Unity bridge integration tests."""

from contextlib import contextmanager
from datetime import datetime, timezone
import gzip
import hashlib
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
from pathlib import Path
import subprocess
import threading
import time
from urllib.parse import parse_qs, urlsplit
import uuid


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def rfc3339_now():
    return datetime.now(timezone.utc).strftime('%Y-%m-%dT%H:%M:%S.%f')[:-3] + 'Z'


def require(condition, message):
    if not condition:
        raise ValueError(message)


def typed_equal(actual, expected):
    if type(expected) in (int, float):
        return type(actual) in (int, float) and actual == expected
    if isinstance(expected, dict):
        return (isinstance(actual, dict) and actual.keys() == expected.keys()
                and all(typed_equal(actual[key], value) for key, value in expected.items()))
    if isinstance(expected, list):
        return (isinstance(actual, list) and len(actual) == len(expected)
                and all(typed_equal(left, right) for left, right in zip(actual, expected)))
    return type(actual) is type(expected) and actual == expected


class NativeSyncFixture:
    """Serve Sync API v1 endpoints with real Ed25519 publication fixtures."""

    def __init__(self, root, fixture_directory, output):
        self.root = Path(root)
        self.output = Path(output)
        directory = Path(fixture_directory)
        manifest_bytes = (directory / 'manifest.json').read_bytes()
        self.manifest = json.loads(manifest_bytes)
        pins = json.loads((self.root / 'NATIVE-PINS.json').read_bytes())
        for platform, key in [('ios', 'nativeIOSRevision'), ('android', 'nativeAndroidRevision')]:
            if self.manifest[key] != pins[platform]['revision']:
                raise ValueError('Fixture native source differs from NATIVE-PINS.json')
        self.publications = {}
        for row in self.manifest['cases']:
            body = (directory / row['file']).read_bytes()
            if sha256(body) != row['sha256']:
                raise ValueError('Signed publication fixture bytes differ from the manifest')
            self.publications[row['name']] = json.loads(body)
        self.lock = threading.RLock()
        self.stop_event = threading.Event()
        self.ledger = {
            'nativePins': pins,
            'manifestSha256': sha256(manifest_bytes),
            'cases': [],
            'requests': [],
            'violations': [],
        }
        self.active = None

    def save(self):
        temporary = self.output / 'ledger.tmp'
        temporary.write_text(json.dumps(self.ledger, indent=2) + '\n')
        temporary.replace(self.output / 'ledger.json')

    def register(self, body):
        if self.active is not None:
            raise ValueError('Finish native shutdown before registering another vector')
        vector, api_key, process_id = body['vector'], body['apiKey'], body['processId']
        customer = body['customerId']
        if vector not in self.publications or not isinstance(api_key, str) or not api_key.startswith('pk_test_wrapper_'):
            raise ValueError('Unknown signed vector or case API key')
        if type(process_id) is not int or process_id <= 0:
            raise ValueError('The native XCTest PID is required')
        if not isinstance(customer, str) or not customer.startswith('wrapper-sync-'):
            raise ValueError('The fresh identified native customer is required')
        if any(case['apiKey'] == api_key for case in self.ledger['cases']):
            raise ValueError('Every vector must use a fresh API key')
        case = {
            'vector': vector,
            'apiKey': api_key,
            'processId': process_id,
            'customerId': customer,
            'registeredAt': time.time(),
            'takenByInstall': {},
            'personByInstall': {},
            'revision': 1,
            'factsRevision': 1,
            'balance': int(self.manifest['initialBalance']),
            'spendsByOperation': {},
            'syncs': [],
            'syncItems': [],
            'spends': [],
            'edgeEvents': [],
            'publishedFetches': 0,
            'waits': 0,
            'finishedAt': None,
            'teardownCompleted': False,
        }
        self.ledger['cases'].append(case)
        self.active = case
        self.save()
        return {'status': 'registered'}

    def current_facts(self, case):
        changed = '2026-12-14T12:00:00.000Z'
        return {
            'revision': case['factsRevision'],
            'properties': {},
            'access': {
                'pro': {'ends': None, 'changed': changed},
                'energy': {'ends': None, 'changed': changed, 'balance': case['balance'], 'unlimited': False},
            },
            'assignments': {},
        }

    def snapshot(self, api_key):
        case = next(case for case in self.ledger['cases'] if case['apiKey'] == api_key)
        return {
            'syncs': case['syncs'],
            'spends': case['spends'],
            'edgeEvents': case['edgeEvents'],
            'violations': self.ledger['violations'],
        }

    def verify(self):
        """Independently check native Sync wire observations after XCTest teardown."""
        require(not self.ledger['violations'], 'Fixture transport violations were recorded: ' + str(self.ledger['violations']))
        require(self.active is None, 'An adapter session did not finish')
        cases = self.ledger['cases']
        require(len(cases) == len(self.publications) and {case['vector'] for case in cases} == set(self.publications),
                'Every Sync fixture vector must execute exactly once; cached tests do not qualify')
        verdicts = []
        probe_props = self.manifest['probeProperties']
        counted_name = self.manifest['countedEvent']
        edge_name = self.manifest['edgeEvent']
        for case in cases:
            vector = next(row for row in self.manifest['cases'] if row['name'] == case['vector'])
            require(case['teardownCompleted'] is True and case['failure'] is None,
                    'Native adapter test or shutdown failed: ' + str(case.get('failure')))
            observation = case['observation']
            require(isinstance(observation.get('nativeVersion'), str) and observation['nativeVersion'],
                    'Native version must be returned by the actual adapter')
            require(observation.get('finalFeatureState') == 'ready', 'Sync features did not reach ready state')
            identified_syncs = [row for row in case['syncs'] if row['personId'] == case['customerId']]
            require(len(identified_syncs) >= 2, 'Expected multiple identified /v1/sync rounds for ' + case['vector'])
            if vector['admitted']:
                require(any(row.get('publishedTag') == vector['tag'] for row in identified_syncs),
                        'Admitted signed publication must be cached and echoed in subsequent /v1/sync requests')
                require(len(case['spends']) == 3, 'Expected initial, replay, and refused /v1/spend calls')
                require(case['balance'] == int(self.manifest['initialBalance']) - 3,
                        'Idempotent spend must deduct exactly once')
                require(case['spends'][0]['spent'] is True and case['spends'][1]['spent'] is True
                        and case['spends'][2]['spent'] is False and case['spends'][2]['reason'] == 'not_enough',
                        'Spend responses did not preserve authoritative outcomes')
            else:
                require(all(row.get('publishedTag') is None for row in case['syncs']),
                        'Rejected publication must never cache its tag across /v1/sync requests: ' + case['vector'])
            edge_matches = [ev for ev in case['edgeEvents'] if ev.get('distinct_id') == case['customerId']]
            require(any(ev.get('event') == edge_name
                        and all(typed_equal(ev.get('properties', {}).get(k), v) for k, v in probe_props.items())
                        for ev in edge_matches),
                    'Gzipped /v1/events did not receive typed edge probe for ' + case['vector'])
            require(any(ev.get('event') == counted_name
                        and all(typed_equal(ev.get('properties', {}).get(k), v) for k, v in probe_props.items())
                        for ev in edge_matches),
                    'Gzipped /v1/events did not receive typed counted probe for ' + case['vector'])
            counted_sync_items = [item for item in case['syncItems']
                                  if item.get('kind') == 'event' and item.get('name') == counted_name]
            require(any(all(typed_equal(item.get('properties', {}).get(k), v) for k, v in probe_props.items())
                        for item in counted_sync_items),
                    'Counted event did not arrive in /v1/sync items with typed properties for ' + case['vector'])
            verdicts.append({
                'vector': case['vector'],
                'status': 'PASS',
                'admitted': vector['admitted'],
                'syncRounds': len(case['syncs']),
                'spends': len(case['spends']),
                'edgeEvents': len(case['edgeEvents']),
                'teardownCompleted': True,
            })
        return verdicts

    def handle_post(self, path, raw, encoding):
        if path == '/v1/events':
            if encoding != 'gzip':
                raise ValueError('/v1/events must use gzip Content-Encoding')
            decoded = gzip.decompress(raw)
        else:
            if encoding not in (None, ''):
                raise ValueError('Unexpected Content-Encoding for ' + path)
            decoded = raw
        body = json.loads(decoded)
        if not isinstance(body, dict):
            raise ValueError('Expected JSON object')
        if path == '/sync-test/register':
            return 200, self.register(body), {}
        case = self.active
        api_key = body.get('key') if path.startswith('/v1/') else body.get('apiKey')
        if case is None or api_key != case['apiKey']:
            raise ValueError('Native request must carry the active fresh case API key for ' + path)
        now = rfc3339_now()
        request_record = {
            'path': path,
            'receivedAt': time.time(),
            'contentEncoding': encoding,
            'wireSha256': sha256(raw),
            'decodedSha256': sha256(decoded),
        }
        if path == '/v1/sync':
            install = body.get('install')
            person = body.get('person')
            items = body.get('items')
            if not isinstance(install, str) or not install or not isinstance(person, dict) or not isinstance(person.get('id'), str) or not person['id']:
                raise ValueError('Invalid /v1/sync install or person')
            if not isinstance(items, list):
                raise ValueError('/v1/sync items must be a list')
            previous_taken = case['takenByInstall'].get(install, 0)
            taken = previous_taken
            effective_person = case['personByInstall'].get(install, person['id'])
            for item in items:
                n = item.get('n')
                if type(n) is not int or n <= 0:
                    raise ValueError('/v1/sync item must carry positive integer n')
                if n > taken:
                    taken = n
                if item.get('kind') in ('identify', 'reset'):
                    target_id = item.get('id')
                    if not isinstance(target_id, str) or not target_id:
                        raise ValueError('/v1/sync identity item must carry non-empty id')
                    if target_id != effective_person:
                        effective_person = target_id
                        case['revision'] += 1
                        case['factsRevision'] += 1
                case['syncItems'].append(item)
            case['takenByInstall'][install] = taken
            case['personByInstall'][install] = effective_person
            published_tag = body.get('published')
            publication = self.publications[case['vector']]
            case['syncs'].append({
                'install': install,
                'personId': effective_person,
                'itemCount': len(items),
                'taken': taken,
                'publishedTag': published_tag,
                'factsRevision': body.get('facts'),
            })
            response = {
                'taken': taken,
                'now': now,
                'id': effective_person,
                'heard': now,
                'revision': case['revision'],
                'records': [],
                'answers': {},
                'facts': self.current_facts(case),
            }
            if published_tag != publication['tag']:
                response['published'] = publication
            headers = {}
        elif path == '/v1/spend':
            install = body.get('install')
            feature = body.get('feature')
            amount = body.get('amount')
            operation = body.get('operation')
            if (not isinstance(install, str) or not install or not isinstance(feature, str) or not feature
                    or type(amount) is not int or amount < 1 or not isinstance(operation, str) or not operation):
                raise ValueError('Invalid /v1/spend payload')
            existing = case['spendsByOperation'].get(operation)
            if existing is not None:
                if existing['feature'] != feature or existing['amount'] != amount:
                    raise ValueError('Conflicting spend replay for operation ' + operation)
                spend_result = dict(existing)
            else:
                if case['balance'] >= amount:
                    case['balance'] -= amount
                    case['factsRevision'] += 1
                    case['revision'] += 1
                    spend_result = {
                        'operation': operation,
                        'feature': feature,
                        'amount': amount,
                        'spent': True,
                        'reason': None,
                        'balance': case['balance'],
                        'unlimited': False,
                    }
                else:
                    spend_result = {
                        'operation': operation,
                        'feature': feature,
                        'amount': amount,
                        'spent': False,
                        'reason': 'not_enough',
                        'balance': case['balance'],
                        'unlimited': False,
                    }
                case['spendsByOperation'][operation] = dict(spend_result)
            case['spends'].append(dict(spend_result))
            response = dict(spend_result, now=now, facts=self.current_facts(case))
            headers = {}
        elif path == '/v1/events':
            install = body.get('install')
            events = body.get('events')
            if not isinstance(install, str) or not install or not isinstance(events, list) or not events:
                raise ValueError('Invalid /v1/events batch')
            for event in events:
                if not isinstance(event, dict) or not all(isinstance(event.get(k), str) and event[k] for k in ('id', 'event', 'distinct_id', 'at')):
                    raise ValueError('Invalid /v1/events item')
            case['edgeEvents'].extend(events)
            response = {'accepted': len(events), 'now': now}
            headers = {}
        elif path == '/sync-test/finish':
            if type(body.get('teardownCompleted')) is not bool:
                raise ValueError('Report an explicit Boolean native teardown result')
            case.update(
                finishedAt=time.time(),
                teardownCompleted=body['teardownCompleted'],
                observation=body.get('observation'),
                failure=body.get('failure'),
            )
            self.active = None
            response, headers = {'status': 'retained'}, {}
        else:
            raise ValueError('Unexpected native Sync API route: ' + path)
        self.ledger['requests'].append(request_record)
        self.save()
        return 200, response, headers

    def handle_get(self, path, query, headers):
        if path == '/sync-test/status':
            return 200, self.snapshot(query['apiKey'][0]), {}
        if path == '/v1/wait':
            with self.lock:
                case = self.active
                if case is not None:
                    case['waits'] += 1
            self.stop_event.wait(0.25)
            return 200, {'changed': False}, {}
        if path == '/v1/published':
            with self.lock:
                case = self.active
                if case is None:
                    raise ValueError('No active case for /v1/published')
                auth = headers.get('Authorization', '')
                if auth != 'Bearer ' + case['apiKey']:
                    raise ValueError('Missing Bearer API key on /v1/published')
                case['publishedFetches'] += 1
                publication = self.publications[case['vector']]
                return 200, publication, {'ETag': '"' + publication['tag'] + '"'}
        raise ValueError('Unknown GET route: ' + path)

    def server(self):
        fixture = self

        class Handler(BaseHTTPRequestHandler):
            def log_message(self, *unused):
                pass

            def answer(self, status, body, headers=None):
                data = body if isinstance(body, bytes) else json.dumps(body).encode()
                self.send_response(status)
                self.send_header('Content-Type', 'application/json')
                self.send_header('Content-Length', str(len(data)))
                for key, value in (headers or {}).items():
                    self.send_header(key, value)
                self.end_headers()
                try:
                    self.wfile.write(data)
                    self.wfile.flush()
                except (BrokenPipeError, ConnectionResetError):
                    pass

            def do_GET(self):
                url = urlsplit(self.path)
                query = parse_qs(url.query)
                if url.path == '/v1/wait':
                    status, body, headers = fixture.handle_get(url.path, query, self.headers)
                    self.answer(status, body, headers)
                    return
                with fixture.lock:
                    try:
                        status, body, headers = fixture.handle_get(url.path, query, self.headers)
                        self.answer(status, body, headers)
                    except (ValueError, KeyError, StopIteration) as error:
                        self.answer(400, {'error': str(error)})

            def read_body(self):
                transfer_encoding = (self.headers.get('Transfer-Encoding') or '').lower()
                if 'chunked' in transfer_encoding:
                    chunks = []
                    while True:
                        line = self.rfile.readline(65536)
                        if not line:
                            raise EOFError('Aborted chunked request body')
                        size = int(line.split(b';', 1)[0].strip(), 16)
                        if size == 0:
                            while self.rfile.readline(65536) not in (b'', b'\r\n', b'\n'):
                                pass
                            return b''.join(chunks)
                        chunk = self.rfile.read(size)
                        if len(chunk) < size or len(self.rfile.read(2)) < 2:
                            raise EOFError('Aborted chunked request body')
                        chunks.append(chunk)
                raw_length = self.headers.get('Content-Length')
                if raw_length is None:
                    return b''
                length = int(raw_length)
                if length < 0:
                    raise ValueError('Negative Content-Length')
                if length == 0:
                    return b''
                raw = self.rfile.read(length)
                if len(raw) < length:
                    raise EOFError('Aborted request body')
                return raw

            def do_POST(self):
                path = urlsplit(self.path).path
                try:
                    raw = self.read_body()
                except (EOFError, BrokenPipeError, ConnectionResetError):
                    self.close_connection = True
                    return
                except ValueError as error:
                    with fixture.lock:
                        fixture.ledger['violations'].append(f'{path}: {error}')
                        fixture.save()
                    self.answer(400, {'error': str(error)})
                    return
                with fixture.lock:
                    try:
                        status, body, headers = fixture.handle_post(
                            path,
                            raw,
                            self.headers.get('Content-Encoding'),
                        )
                        self.answer(status, body, headers)
                    except (ValueError, KeyError, OSError, EOFError) as error:
                        fixture.ledger['violations'].append(f'{path}: {error}')
                        fixture.save()
                        self.answer(400, {'error': str(error)})

        return ThreadingHTTPServer(('127.0.0.1', 0), Handler)


@contextmanager
def native_sync_fixture(root, sdk, fixture_directory, simulator_id, artifact_manifest=None):
    """Serve Sync API v1 over loopback and retain evidence under .native/test-evidence/."""
    root = Path(root)
    output = root / '.native/test-evidence/ios-sync' / uuid.uuid4().hex
    output.mkdir(parents=True, exist_ok=False)
    fixture = NativeSyncFixture(root, fixture_directory, output)
    retained = output / 'fixtures'
    retained.mkdir()
    for name in ['manifest.json', *(row['file'] for row in fixture.manifest['cases'])]:
        (retained / name).write_bytes((Path(fixture_directory) / name).read_bytes())
    if artifact_manifest is not None:
        receipt = Path(artifact_manifest).read_bytes()
        (output / 'native-ios-sdk-artifacts.json').write_bytes(receipt)
        fixture.ledger.update(nativeArtifactManifest=str(artifact_manifest), nativeArtifactReceiptSha256=sha256(receipt))
    if (root / '.git').exists():
        fixture.ledger['consumerSourceRevision'] = subprocess.check_output(
            ['git', 'rev-parse', 'HEAD'], cwd=root, text=True).strip()
        fixture.ledger['consumerSourceStatus'] = subprocess.check_output(
            ['git', 'status', '--porcelain'], cwd=root, text=True)
    server = thread = None
    try:
        server = fixture.server()
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        endpoint = 'http://127.0.0.1:' + str(server.server_port)
        fixture.ledger.update(endpoint=endpoint, simulatorId=simulator_id)
        fixture.save()
        print('Native Sync loopback fixture evidence: ' + str(output), flush=True)
        yield [
            '--test_env=NUXIE_' + sdk.upper() + '_API_ENDPOINT=' + endpoint,
            '--test_env=NUXIE_NATIVE_SYNC_FIXTURE_ENDPOINT=' + endpoint,
        ]
        (output / 'verdict.json').write_text(json.dumps(fixture.verify(), indent=2) + '\n')
    finally:
        fixture.stop_event.set()
        if server is not None:
            if thread is not None and thread.is_alive():
                server.shutdown()
                thread.join(timeout=5)
            server.server_close()
        fixture.ledger.update(closedAt=time.time())
        fixture.save()
