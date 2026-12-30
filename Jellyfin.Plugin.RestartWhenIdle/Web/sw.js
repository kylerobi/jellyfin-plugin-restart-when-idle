// Restart When Idle: when the site is opened while Jellyfin is down, shows a page that waits for it to come back.
// Added to the web client's own service worker (for /web/), and used alone for the site's front address.
// Also holds a playing video's requests while Jellyfin restarts, because the web player stops at the first error.
(function () {
    'use strict';

    /*PROBE*/

    var config = /*CONFIG*/null;
    var html = /*PAGE*/'';

    function page(state) {
        // A function, so "$" in the server's name isn't read as a replacement pattern.
        var body = html.replace('/*STATE*/null', function () {
            return JSON.stringify({ base: config.base, name: config.name, state: state }).replace(/</g, '\\u003c');
        });
        return new Response(body, { status: 503, headers: { 'Content-Type': 'text/html; charset=utf-8', 'Cache-Control': 'no-store' } });
    }

    // 502-504 come from a proxy or Jellyfin's own start-up page, 520-530 from Cloudflare.
    function isDown(status) {
        return (status >= 502 && status <= 504) || (status >= 520 && status <= 530);
    }

    // Playlists and pieces of a converted video.
    var MEDIA = /^\/(videos|audio)\/[^/]+\/(hls\d?\/.+\.\w+|\w+\.m3u8)$/i;
    var TYPES = { m3u8: 'application/vnd.apple.mpegurl', ts: 'video/mp2t', vtt: 'text/vtt' };

    // Resolves to true once Jellyfin has been fully up for two checks in a row, or false after three minutes.
    function whenUp(signal) {
        var end = Date.now() + 180000;
        var ups = 0;
        return new Promise(function (resolve) {
            (function check() {
                rwiProbe(config.base).then(function (state) {
                    ups = state === 'up' ? ups + 1 : 0;
                    if (ups >= 2 || signal.aborted || Date.now() > end) { resolve(ups >= 2 && !signal.aborted); return; }
                    setTimeout(check, 1000);
                });
            })();
        });
    }

    function stream(request, path) {
        return fetch(request).then(function (response) {
            return isDown(response.status) ? hold(request, path) : response;
        }, function (error) {
            if (request.signal.aborted) { throw error; }
            return hold(request, path);
        });
    }

    function hold(request, path) {
        function again() {
            return whenUp(request.signal).then(function (up) {
                if (up) { return fetch(request); }
                throw new TypeError('Jellyfin is unreachable');
            });
        }

        // The player counts ten seconds without a first byte as a failure and stops after a few of those, so send
        // some padding now (an empty MP4 box or MPEG-TS packet, which players skip) and the contents later.
        var reader = null;
        var kind = path.split('.').pop().toLowerCase();
        var padding = /^(mp4|m4s)$/.test(kind) ? new Uint8Array([0, 0, 0, 8, 0x66, 0x72, 0x65, 0x65])
            : kind === 'ts' ? new Uint8Array(188).fill(0xff).fill(0x47, 0, 1).fill(0x1f, 1, 2).fill(0x10, 3, 4) : null;
        var type = TYPES[kind] || 'video/mp4';
        return new Response(new ReadableStream({
            start: function (controller) {
                if (padding) { controller.enqueue(padding); }

                // Not returned: the browser would wait for it before asking for the contents.
                again().then(function (response) {
                    if (!response.ok) { throw new TypeError('Status ' + response.status); }
                    reader = response.body.getReader();
                    return (function next() {
                        return reader.read().then(function (part) {
                            if (part.done) { controller.close(); return; }
                            controller.enqueue(part.value);
                            return next();
                        });
                    })();
                }).catch(function (error) { try { controller.error(error); } catch (e) { /* Already cancelled. */ } });
            },
            cancel: function () { if (reader) { reader.cancel(); } }
        }), { status: 200, headers: { 'Content-Type': type, 'Cache-Control': 'no-store' } });
    }

    self.addEventListener('install', function () { self.skipWaiting(); });
    self.addEventListener('activate', function (event) { event.waitUntil(self.clients.claim()); });
    self.addEventListener('fetch', function (event) {
        var url = new URL(event.request.url);
        var path = url.pathname;

        // Only what the player's script asks for. A video sent as it is belongs to the browser's own player, which copes.
        if (event.request.method === 'GET' && !event.request.destination && url.origin === self.location.origin && MEDIA.test(path.slice(config.base.length))) {
            event.respondWith(stream(event.request, path));
            return;
        }

        var ours = [config.base + '/', config.base + '/web', config.base + '/web/', config.base + '/web/index.html'];
        if (event.request.mode !== 'navigate' || event.request.method !== 'GET' || ours.indexOf(path) < 0) { return; }

        event.respondWith(fetch(event.request).then(function (response) {
            return isDown(response.status) ? page('down') : response;
        }, function () { return page('unreachable'); }));

        // The front address's worker is this plugin's own: it removes itself once the plugin is gone.
        if (/\/RestartWhenIdle\/sw\.js$/i.test(self.location.pathname)) {
            event.waitUntil(fetch(self.location.href, { cache: 'no-store' }).then(function (response) {
                if (response.status === 404) { return self.registration.unregister(); }
            }, function () { }));
        }
    });
})();
