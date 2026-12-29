// Restart When Idle: when the site is opened while Jellyfin is down, shows a page that waits for it to come back.
// Added to the web client's own service worker (for /web/), and used alone for the site's front address.
(function () {
    'use strict';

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

    self.addEventListener('install', function () { self.skipWaiting(); });
    self.addEventListener('activate', function (event) { event.waitUntil(self.clients.claim()); });
    self.addEventListener('fetch', function (event) {
        var path = new URL(event.request.url).pathname;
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
