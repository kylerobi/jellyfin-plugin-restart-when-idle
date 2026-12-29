// Shared by client.js and offline.html. Resolves to 'up' once Jellyfin is fully started, 'down' when something in
// front of it or its own start-up page answers, or 'unreachable' when nothing answers at all.
function rwiProbe(base) {
    function get(path) {
        var stop = new AbortController();
        var timer = setTimeout(function () { stop.abort(); }, 5000);
        return fetch(base + path, { cache: 'no-store', credentials: 'omit', signal: stop.signal }).finally(function () { clearTimeout(timer); });
    }

    return get('/System/Info/Public').then(function (info) {
        if (!info.ok) { return info.status >= 500 ? 'down' : 'up'; }

        // Jellyfin answers a little before it's ready, and says so here. A proxy may not pass this address on.
        return get('/health').then(function (health) {
            return health.ok ? health.text().then(function (text) { return text.trim() === 'Degraded' ? 'down' : 'up'; }) : health.status >= 500 ? 'down' : 'up';
        });
    }).catch(function () { return 'unreachable'; });
}
