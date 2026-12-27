// Shows who is still watching when an administrator presses Restart, with a way to restart anyway.
(function () {
    'use strict';

    // Tells the server this page shows the popup, so it doesn't also send its short message.
    var HEADER = 'X-Restart-When-Idle';
    var dialog = null;
    var timer = null;
    var restarting = false;

    function isRestart(method, url) {
        try {
            var target = new URL(url, location.href);
            return String(method).toUpperCase() === 'POST' && target.origin === location.origin && /\/System\/Restart\/?$/i.test(target.pathname);
        } catch (e) {
            return false;
        }
    }

    // The Dashboard sends its restart with XMLHttpRequest, other pages with fetch.
    var open = XMLHttpRequest.prototype.open;
    var send = XMLHttpRequest.prototype.send;
    XMLHttpRequest.prototype.open = function (method, url) {
        this.rwiRestart = isRestart(method, url);
        return open.apply(this, arguments);
    };
    XMLHttpRequest.prototype.send = function () {
        if (this.rwiRestart) {
            this.setRequestHeader(HEADER, '1');
            this.addEventListener('load', function () { if (this.status < 300) { check(); } });
        }

        return send.apply(this, arguments);
    };

    var fetchOriginal = window.fetch;
    window.fetch = function (input, init) {
        var isRequest = input instanceof Request;
        var method = (init && init.method) || (isRequest ? input.method : 'GET');
        if (!isRestart(method, isRequest ? input.url : input)) {
            return fetchOriginal.apply(this, arguments);
        }

        var request = new Request(input, init);
        request.headers.set(HEADER, '1');
        return fetchOriginal.call(this, request).then(function (response) {
            if (response.ok) { check(); }
            return response;
        });
    };

    function call(method, path) {
        return window.ApiClient.ajax({ type: method, url: window.ApiClient.getUrl('RestartWhenIdle' + (path || '')), dataType: 'json' });
    }

    function check() {
        call('GET').then(function (status) {
            if (status.Pending) { show(status); }
        }, function () { /* Already restarting. */ });
    }

    function element(tag, text, css) {
        var node = document.createElement(tag);
        if (text) { node.textContent = text; }
        if (css) { node.style.cssText = css; }
        return node;
    }

    function close() {
        clearInterval(timer);
        restarting = false;
        if (dialog) {
            dialog.remove();
            dialog = null;
        }
    }

    // Going to another page counts as waiting, but keep the popup up while Jellyfin restarts.
    window.addEventListener('hashchange', function () { if (!restarting) { close(); } });

    function show(status) {
        close();
        dialog = element('dialog', '', 'box-sizing:border-box;width:min(30em,calc(100vw - 2em));max-height:80vh;overflow:auto;padding:1.5em;border:0;border-radius:.8em;background:#202020;color:#fff;font:inherit;box-shadow:0 1em 3em rgba(0,0,0,.6)');
        dialog.id = 'rwiDialog';
        dialog.setAttribute('aria-labelledby', 'rwiTitle');
        var title = element('h2', '', 'margin:0 0 .6em;font-size:1.3em');
        title.id = 'rwiTitle';
        var text = element('p', '', 'margin:0 0 1em;line-height:1.4');
        text.setAttribute('role', 'status');
        var list = element('ul', '', 'margin:0 0 1.2em;padding-left:1.2em;line-height:1.5;overflow-wrap:anywhere');
        var buttons = element('div', '', 'display:flex;flex-direction:column;gap:.6em');

        function button(label, colour, action) {
            var node = element('button', label, 'padding:.8em 1em;border:0;border-radius:.4em;font:inherit;font-weight:600;cursor:pointer;color:#fff;background:' + colour);
            node.type = 'button';
            node.addEventListener('click', action);
            buttons.appendChild(node);
        }

        function failed() {
            text.textContent = "That didn't work. Try again.";
        }

        // Names come from users and their apps, so they are only ever set as text.
        function render(now) {
            var count = now.Streams.length;
            title.textContent = count ? (count === 1 ? '1 stream is' : count + ' streams are') + ' still active' : 'Restarting soon';
            text.textContent = count ? 'Jellyfin will restart once nobody has been streaming for a minute.' : 'Nobody is streaming now. Jellyfin restarts within about a minute.';
            list.textContent = '';
            now.Streams.forEach(function (stream) {
                list.appendChild(element('li', stream.User + ' on ' + stream.Device + ': ' + stream.Item + (stream.Paused ? ' (paused)' : '')));
            });
        }

        button('Wait for them', '#3f6f5a', close);
        button('Restart anyway', '#b3261e', function () {
            call('POST', '/Now').then(function () {
                restarting = true;
                title.textContent = 'Restarting…';
                text.textContent = 'This closes when Jellyfin is back.';
                list.remove();
                buttons.remove();
            }, failed);
        });
        button("Don't restart", '#4a4a4a', function () { call('DELETE').then(close, failed); });

        render(status);
        [title, text, list, buttons].forEach(function (node) { dialog.appendChild(node); });
        dialog.addEventListener('close', close);
        document.body.appendChild(dialog);
        dialog.showModal();

        timer = setInterval(function () {
            call('GET').then(function (now) {
                if (!dialog || now.Restarting) { return; }
                if (now.Pending && !restarting) { render(now); } else { close(); }
            }, function () { restarting = true; });
        }, 3000);
    }
})();
