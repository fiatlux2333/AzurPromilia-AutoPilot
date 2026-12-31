"""Optional, fixed-destination bridge. No workshop sessions, cookies or redirects."""
import asyncio
import http.client
import ipaddress

from fastapi import Request
from fastapi.responses import Response

PREFIX = '/api/notify/v1/'
ALLOWED = {'start', 'status', 'confirm', 'unbind', 'event', 'bot/command', 'bot/take', 'bot/ack'}
slots = asyncio.Semaphore(12)


def forward(method, op, body, auth, address):
    conn = http.client.HTTPConnection('apap-notify', 8080, timeout=5)
    try:
        conn.request(method, PREFIX+op, body, {'Content-Type': 'application/json',
                     'Authorization': auth, 'X-Notify-Client': address})
        upstream = conn.getresponse()
        payload = upstream.read(4097)
        if len(payload) <= 4096 and upstream.status in (200, 400, 401, 403, 404, 409, 413, 429, 503):
            return Response(payload, upstream.status, media_type='application/json')
    except (OSError, http.client.HTTPException):
        pass
    finally:
        conn.close()
    return Response(status_code=503)


async def notify(request: Request):
    op = request.url.path[len(PREFIX):]
    if request.method == 'GET' and op == 'health':
        body = b''
    elif request.method == 'POST' and op in ALLOWED:
        size = request.headers.get('content-length', '')
        if not size.isdigit() or len(size)>4 or not 0<int(size)<=4096:
            return Response(status_code=413)
        if request.headers.get('content-type', '').split(';')[0] != 'application/json':
            return Response(status_code=415)
        body = await request.body()
        if len(body) != int(size):
            return Response(status_code=400)
    else:
        return Response(status_code=404)
    auth = request.headers.get('authorization', '')
    if len(auth)>128:
        return Response(status_code=400)
    try:
        address = str(ipaddress.ip_address(request.headers.get('cf-connecting-ip') or request.client.host))
    except (ValueError, AttributeError):
        address = 'local'
    if slots.locked():
        return Response(status_code=503)
    async with slots:
        response = await asyncio.to_thread(forward, request.method, op, body, auth, address)
    response.headers['Cache-Control'] = 'private, no-store'
    return response
