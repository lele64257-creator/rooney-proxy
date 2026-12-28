"""MIHOMO=/path/to/mihomo python3 tests/core-delay.py (local fixture only)."""
import concurrent.futures
import http.server
import json
import os
import socket
import subprocess
import tempfile
import threading
import time
import urllib.error
import urllib.parse
import urllib.request

hits = []
class Fixture(http.server.BaseHTTPRequestHandler):
    def do_CONNECT(self):
        self.send_response(200)
        self.end_headers()
        self.handle_one_request()
    def do_GET(self):
        hits.append(self.path)
        time.sleep(.04)
        self.send_response(204)
        self.end_headers()
    do_HEAD = do_GET
    def log_message(self, *_):
        pass

server = http.server.ThreadingHTTPServer(('127.0.0.1', 0), Fixture)
threading.Thread(target=server.serve_forever, daemon=True).start()
with socket.socket() as reservation:
    reservation.bind(('127.0.0.1', 0))
    controller = reservation.getsockname()[1]
secret = 'local-fixture-controller-secret'
config = {'mixed-port': 0, 'allow-lan': False, 'ipv6': False, 'mode': 'rule',
          'external-controller': '127.0.0.1:' + str(controller), 'secret': secret,
          'tun': {'enable': False}, 'dns': {'enable': False}, 'rules': ['MATCH,DIRECT'],
          'proxies': [
              {'name': 'probe-0', 'type': 'http', 'server': '127.0.0.1', 'port': server.server_port},
              {'name': 'probe-1', 'type': 'vless', 'server': '127.0.0.1', 'port': 1,
               'uuid': '11111111-1111-4111-8111-111111111111', 'network': 'tcp', 'tls': False}]}
opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
def request(path, authorized=True):
    req = urllib.request.Request('http://127.0.0.1:' + str(controller) + path,
                                 headers={'Authorization': 'Bearer ' + secret} if authorized else {})
    with opener.open(req, timeout=7) as response:
        return json.load(response)

try:
    with tempfile.TemporaryDirectory(prefix='rooney-delay-fixture-') as directory:
        path = os.path.join(directory, 'config.json')
        with open(path, 'w') as file:
            json.dump(config, file)
        with open(os.path.join(directory, 'core.log'), 'w') as log:
            core = subprocess.Popen([os.environ['MIHOMO'], '-d', directory, '-f', path], stdout=log, stderr=log)
            try:
                for _ in range(100):
                    try:
                        request('/version')
                        break
                    except (OSError, urllib.error.URLError):
                        if core.poll() is not None:
                            raise RuntimeError('core exited before readiness')
                        time.sleep(.1)
                else:
                    raise RuntimeError('controller readiness timed out')
                try:
                    request('/version', False)
                    raise AssertionError('controller accepted missing credentials')
                except urllib.error.HTTPError as error:
                    assert error.code == 401
                os.remove(path)  # The core must retain loaded node configuration.
                endpoint = '?timeout=5000&url=' + urllib.parse.quote('http://fixture.invalid/generate_204', safe='')
                def measure(index):
                    try:
                        return request('/proxies/probe-' + str(index) + '/delay' + endpoint)['delay']
                    except urllib.error.HTTPError as error:
                        print("fixture node", index, error.code, error.read().decode())
                        return -1
                with concurrent.futures.ThreadPoolExecutor(max_workers=4) as pool:
                    good, bad = list(pool.map(measure, [0, 1]))
                assert isinstance(good, int) and good >= 0, good
                assert bad == -1, bad
                assert hits and hits[0].endswith('/generate_204'), hits
                print('PASS authenticated loopback controller, loaded config deletion, concurrent delay, real proxy traversal and failed node')
            finally:
                core.terminate()
                core.wait(timeout=5)
finally:
    server.shutdown()
    server.server_close()
