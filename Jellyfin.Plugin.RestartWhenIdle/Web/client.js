// Shows who is still watching when an administrator presses Restart, with a way to restart anyway.
// While Jellyfin restarts, shows everyone a notice and refreshes the page once it's back.
(function () {
    'use strict';

    // Tells the server this page shows the popup, so it doesn't also send its short message.
    var HEADER = 'X-Restart-When-Idle';
    var tag = document.currentScript;
    var base = tag.getAttribute('data-base') || '';
    var serverName = tag.getAttribute('data-name') || 'Jellyfin';
    var noticeOn = tag.getAttribute('data-notice') === '1';
    var dialog = null;
    var timer = null;

    function isRestart(method, url) {
        try {
            var target = new URL(url, location.href);
            return String(method).toUpperCase() === 'POST' && target.origin === location.origin && /\/System\/Restart\/?$/i.test(target.pathname);
        } catch (e) {
            return false;
        }
    }

    var lastTitle = null;  // the title whose video was last asked for

    function title(url) {
        var found = /\/(?:videos|audio)\/([0-9a-f]{8}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{12})\//i.exec(url);
        return found && found[1].replace(/-/g, '');
    }

    function isOurs(url) {
        try {
            return new URL(url, location.href).origin === location.origin;
        } catch (e) {
            return false;
        }
    }

    // 502-504 come from a proxy or Jellyfin's own start-up page, 520-530 from Cloudflare.
    function isDown(status) {
        return (status >= 502 && status <= 504) || (status >= 520 && status <= 530);
    }

    // The Dashboard sends its restart with XMLHttpRequest, other pages with fetch.
    var open = XMLHttpRequest.prototype.open;
    var send = XMLHttpRequest.prototype.send;
    XMLHttpRequest.prototype.open = function (method, url) {
        this.rwiRestart = isRestart(method, url);
        this.rwiOurs = isOurs(url);
        if (this.rwiOurs) { lastTitle = title(url) || lastTitle; }
        return open.apply(this, arguments);
    };
    XMLHttpRequest.prototype.send = function () {
        if (this.rwiOurs) {
            this.addEventListener('error', suspect);
            this.addEventListener('load', function () { if (isDown(this.status)) { suspect(); } });
        }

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
            var result = fetchOriginal.apply(this, arguments);
            if (isOurs(isRequest ? input.url : input)) {
                result.then(function (response) { if (isDown(response.status)) { suspect(); } }, function (error) {
                    if (!error || error.name !== 'AbortError') { suspect(); }
                });
            }

            return result;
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

    function minutes(count) { return count === 1 ? 'a minute' : count + ' minutes'; }

    function close() {
        clearInterval(timer);
        if (dialog) {
            dialog.remove();
            dialog = null;
        }
    }

    // Going to another page counts as waiting.
    window.addEventListener('hashchange', close);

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

        var anyway = false;

        // Names come from users and their apps, so they are only ever set as text.
        function render(now) {
            var count = now.Streams.length;
            buttons.children[0].textContent = now.Updating || !count ? 'Close' : 'Wait for them';
            buttons.children[1].textContent = count ? 'Restart anyway' : 'Restart now';
            buttons.children[1].style.display = now.Updating && (anyway || !count) ? 'none' : '';
            if (now.Updating) {
                title.textContent = 'Installing plugin updates';
                text.textContent = count && !anyway ? 'Someone is streaming, so Jellyfin restarts once they stop.' : "Jellyfin restarts when that's done.";
                list.textContent = '';
                return;
            }

            title.textContent = count ? (count === 1 ? '1 stream is' : count + ' streams are') + ' still active' : 'Restarting soon';
            text.textContent = count ? 'Jellyfin will restart once nobody has been streaming for ' + minutes(now.IdleMinutes) + '.' : 'Nobody is streaming now. Jellyfin restarts ' + (now.RestartsIn > 60 ? 'in about ' + minutes(Math.ceil(now.RestartsIn / 60)) : 'within about a minute') + '.';
            list.textContent = '';
            now.Streams.forEach(function (stream) {
                list.appendChild(element('li', stream.User + ' on ' + stream.Device + ': ' + stream.Item + (stream.Paused ? ' (paused)' : '')));
            });
        }

        button('Wait for them', '#3f6f5a', close);
        button('Restart anyway', '#b3261e', function () {
            call('POST', '/Now').then(function (now) {
                if (now.Updating) {
                    anyway = true;
                    render(now);
                    return;
                }

                close();
                expect();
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
                if (now.Pending) { render(now); } else { close(); }
            }, close);
        }, 3000);
    }

    // --- The notice while Jellyfin restarts ---

    var notice = null;
    var watching = false;
    var told = false;      // Jellyfin said it's restarting
    var sawDown = false;   // an answer showed Jellyfin itself is down, not this device's connection
    var lost = 0;          // checks in a row without an answer
    var ups = 0;
    var started = 0;
    var field = null;      // the last text box typed in

    document.addEventListener('input', function (event) {
        // Searching is not unsaved work.
        if (event.isTrusted && !/search/i.test(event.target.type + event.target.className + event.target.id)) { field = event.target; }
    }, true);

    // Still on screen with something in it: the web client changes pages without loading a new one.
    function edited() {
        return !!field && field.isConnected && field.getClientRects().length > 0 && !!(field.value || field.isContentEditable);
    }

    function media() {
        var found = Array.prototype.filter.call(document.querySelectorAll('video, audio'), function (item) {
            return !item.ended && item.currentSrc && item.duration && !(item.muted && item.loop);
        })[0] || null;
        if (found) { lastTitle = title(found.currentSrc) || lastTitle; }
        return found;
    }

    // Called when Jellyfin announces a restart.
    function expect() {
        told = true;
        watch();
    }

    // Called when a request failed or the live connection closed: find out why before showing anything.
    function suspect() {
        if (!watching) { watch(); }
    }

    function watch() {
        if (!noticeOn) { return; }
        started = Date.now();
        if (!watching) {
            watching = true;
            lost = 0;
            ups = 0;
            poll();
        }
    }

    function stop() {
        watching = told = sawDown = false;
        lost = 0;
        if (notice) {
            notice.remove();
            notice = null;
        }
    }

    function poll() {
        rwiProbe(base).then(function (state) {
            if (state === 'up') {
                ups++;
                if (notice || sawDown) {
                    if (ups >= 2) { back(); return; }
                } else if (!told || Date.now() - started > 30000) {
                    // Only a hiccup, or the restart never came.
                    stop();
                    return;
                }
            } else {
                ups = 0;
                if (state === 'down') { sawDown = true; } else { lost++; }

                // One missed answer can be this device waking up or changing network.
                if (told || sawDown || lost >= 3) { tell(); }
            }

            setTimeout(poll, notice ? 1500 : 500);
        });
    }

    function tell() {
        var restart = told || sawDown;
        var small = !!media();
        if (notice && notice.rwiSmall !== small) {
            notice.remove();
            notice = null;
        }

        if (!notice) {
            // A video that is still playing from its buffer isn't covered.
            notice = element(small ? 'div' : 'dialog', '', small
                ? 'position:fixed;z-index:2147483647;top:calc(1em + env(safe-area-inset-top));left:50%;transform:translateX(-50%);box-sizing:border-box;max-width:calc(100vw - 2em);padding:.7em 1.2em;border-radius:2em;background:rgba(20,20,20,.92);color:#fff;text-align:center;pointer-events:none'
                : 'box-sizing:border-box;width:min(26em,calc(100vw - 2em));padding:2em 1.5em;border:0;border-radius:.8em;background:#202020;color:#fff;font:inherit;text-align:center;box-shadow:0 1em 3em rgba(0,0,0,.6)');
            notice.id = 'rwiNotice';
            notice.rwiSmall = small;
            notice.setAttribute('role', 'status');
            if (!small) {
                notice.appendChild(element('style', '#rwiNotice::backdrop{background:rgba(0,0,0,.6);backdrop-filter:blur(6px)}@keyframes rwiSpin{to{transform:rotate(1turn)}}'));
                notice.appendChild(element('div', '', 'box-sizing:border-box;width:2.6em;height:2.6em;margin:0 auto 1.2em;border:.28em solid #4a4a4a;border-top-color:#fff;border-radius:50%;animation:rwiSpin 1s linear infinite'));
                notice.addEventListener('cancel', function (event) { event.preventDefault(); });
            }

            notice.appendChild(element('div', '', small ? '' : 'font-size:1.3em;font-weight:600;overflow-wrap:anywhere'));
            notice.appendChild(element('div', '', small ? 'font-size:.9em;opacity:.8' : 'margin-top:.6em;line-height:1.5;opacity:.85'));

            // In full screen only the full-screen element's own contents are visible.
            (small && document.fullscreenElement && document.fullscreenElement.tagName !== 'VIDEO' ? document.fullscreenElement : document.body).appendChild(notice);
            if (!small) { notice.showModal(); }
        }

        write(restart ? serverName + ' is restarting' : "Can't reach " + serverName + ' right now',
            small ? 'Your video may pause for a moment.'
                : restart ? "It's usually back within a minute. This page refreshes by itself when it's ready."
                    : "It may be restarting. This page carries on by itself as soon as it's back.");
    }

    function write(title, text) {
        notice.lastChild.previousSibling.textContent = title;
        notice.lastChild.textContent = text;
    }

    function back() {
        var restarted = told || sawDown;
        var player = media();
        if (!restarted) {
            stop();
        } else if (player || edited()) {
            // Refreshing would stop the video or lose what was typed, so leave that to the person.
            stop();
            offer(player ? 'If your video has stopped, refresh the page.' : 'Refresh the page when you have finished here.');
        } else {
            // Spread people out a little, so they don't all load the site in the same moment.
            write(serverName + ' is back', 'Refreshing…');

            // The player gave up during the restart: go back to that title, where Resume is one press away.
            if (/^#\/video/.test(location.hash) && lastTitle) { history.replaceState(null, '', '#/details?id=' + lastTitle); }
            setTimeout(function () { location.reload(); }, Math.random() * 1500);
        }
    }

    function offer(text) {
        var bar = element('div', '', 'position:fixed;z-index:2147483647;top:calc(1em + env(safe-area-inset-top));left:50%;transform:translateX(-50%);box-sizing:border-box;width:max-content;max-width:calc(100vw - 2em);display:flex;align-items:center;gap:1em;padding:.7em 1.2em;border-radius:1.4em;background:rgba(20,20,20,.92);color:#fff');
        bar.id = 'rwiBack';
        bar.setAttribute('role', 'status');
        bar.appendChild(element('span', serverName + ' is back. ' + text));
        var refresh = element('button', 'Refresh', 'padding:.5em 1em;border:0;border-radius:.4em;font:inherit;font-weight:600;cursor:pointer;color:#fff;background:#3f6f5a');
        refresh.type = 'button';
        refresh.addEventListener('click', function () { location.reload(); });
        bar.appendChild(refresh);
        (document.fullscreenElement && document.fullscreenElement.tagName !== 'VIDEO' ? document.fullscreenElement : document.body).appendChild(bar);
        setTimeout(function () { bar.remove(); }, 15000);
    }

    // Jellyfin announces a restart on its live connection, and that connection closes when it goes down.
    if (noticeOn && window.WebSocket && window.Proxy) {
        window.WebSocket = new Proxy(window.WebSocket, {
            construct: function (target, args, newTarget) {
                var socket = Reflect.construct(target, args, newTarget);
                if (/\/socket\b/i.test(socket.url) && new URL(socket.url).host === location.host) {
                    socket.addEventListener('message', function (event) {
                        if (typeof event.data === 'string' && /"MessageType":\s*"ServerRestarting"/.test(event.data)) { expect(); }
                    });
                    socket.addEventListener('close', suspect);
                }

                return socket;
            }
        });
    }

    // Phones and other apps' web views may not have service workers; they still get the notice above.
    if (navigator.serviceWorker) {
        if (noticeOn) {
            navigator.serviceWorker.register(base + '/RestartWhenIdle/sw.js', { scope: base + '/' }).catch(function () { });
        } else {
            navigator.serviceWorker.getRegistration(base + '/').then(function (registration) {
                var worker = registration && (registration.active || registration.waiting || registration.installing);
                if (worker && /\/RestartWhenIdle\/sw\.js$/i.test(new URL(worker.scriptURL).pathname)) { registration.unregister(); }
            }).catch(function () { });
        }
    }
})();
