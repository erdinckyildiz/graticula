/*
 * Graticula Forms — the embed API (ADR-362 §5.29).
 *
 * A site puts a form on its own page with a script tag and one call:
 *
 *   <script src="https://your-server/forms/api.js"></script>
 *   <div id="form"></div>
 *   <script>
 *     var form = new GraticulaForm({
 *       container: 'form',
 *       itemId: '0123456789abcdef0123456789abcdef',
 *       questionValue: { site_name: 'North gate' },
 *       hideElements: ['navbar'],
 *       onFormSubmitted: function (e) { console.log('sent', e.values); }
 *     });
 *   </script>
 *
 * The option, method and event names are Survey123's Survey123WebForm's, so a page written for it is moved by renaming
 * the class and its script. The form is drawn in a frame of this server's own page; the two talk by postMessage, each
 * to the other's window and origin only.
 *
 * Who is answered:
 * - The server lets a site frame the page only when its administrator names the site (Graticula:EmbedOrigins). A site
 *   not named hears formFailed with frameBlocked a few seconds after the frame loads.
 * - Another site is answered only for a form shared with everyone, a new answer, and nobody signed in on the page:
 *   formFailed says notPublic, notNew or signedIn otherwise, and the form stays usable in the frame. A form that is not
 *   shared with everyone is usually not even found from another site, as the visitor is not signed in there:
 *   formFailed says notFound, and the frame shows one neutral line.
 * - A page of this server's own origin is answered for any form it can open.
 *
 * formFailed's reasons: frameBlocked (the server does not let this site frame the page), notFound, viewOnly,
 * signInRequired, offline, notOpened, timeout (the page answered but the form was not drawn in a minute), notPublic,
 * notNew, signedIn. A call is refused with the failure's reason, or with notLoaded, unknownMethod, timeout (no answer
 * in 30 seconds) or destroyed. submitForm's and setQuestionValue's errors name each question with a sentence in the
 * page's language, to show; the error with no question ('') is a word to branch on: notPublished, refused, formNotOpen.
 *
 * Calls made before formLoaded wait for it; after formFailed they are refused with its reason. Every method returns a
 * Promise. setQuestionValue resolves with { errors: { question: why } } for the answers it could not use; submitForm
 * with { sent, queued, errors }: queued is a record kept on the visitor's device to send when they are back online,
 * which formSubmitted is not said for. questionValueChanged is said for what the visitor changes, not for what the
 * host page sets.
 */
(function () {
    'use strict';

    var here = document.currentScript && document.currentScript.src ? new URL(document.currentScript.src).origin : location.origin;
    var EVENTS = { onFormLoaded: 'formLoaded', onFormSubmitted: 'formSubmitted', onQuestionValueChanged: 'questionValueChanged', onFormFailed: 'formFailed', onFormResized: 'formResized' };
    var CONNECT_MS = 5000;     // from the frame's load to the page's hello back: past it, the server refused the frame
    var LOAD_MS = 60000;       // from the frame's address to the form drawn
    var CALL_MS = 30000;       // one call's answer

    /** light or dark, as the container is drawn; null for a page that takes either. */
    function schemeOf(node) {
        var cs = String(getComputedStyle(node).colorScheme || 'normal');
        if (cs === 'normal') {
            var meta = document.querySelector('meta[name="color-scheme"]');
            if (meta && meta.content) { cs = String(meta.content); }
        }
        var light = /light/.test(cs), dark = /dark/.test(cs);
        if (dark && !light) { return 'dark'; }
        if (light && dark) { return null; }
        return 'light';
    }

    function GraticulaForm(options) {
        if (!(this instanceof GraticulaForm)) { return new GraticulaForm(options); }
        options = options || {};
        var container = typeof options.container === 'string' ? document.getElementById(options.container) : options.container;
        if (!container || !container.appendChild) { throw new Error('GraticulaForm: no element to put the form in (container).'); }
        if (!/^[0-9a-f]{32}$/i.test(String(options.itemId || ''))) { throw new Error('GraticulaForm: itemId must be the form\'s 32-character item id.'); }

        this.options = options;
        this.container = container;
        this.itemId = String(options.itemId).toLowerCase();
        this.portalUrl = String(options.portalUrl || here).replace(/\/+$/, '');
        this.origin = new URL(this.portalUrl, location.href).origin;
        this.loaded = false;
        this.failure = null;
        this.questions = [];
        this._handlers = {};
        this._calls = {};
        this._waiting = [];
        this._seq = 0;
        this._connectTimer = null;
        this._loadTimer = null;
        this._connected = false;

        var self = this;
        Object.keys(EVENTS).forEach(function (option) {
            if (typeof options[option] === 'function') { self.on(EVENTS[option], options[option]); }
        });

        var frame = document.createElement('iframe');
        frame.title = options.title || 'Form';
        frame.setAttribute('allow', 'geolocation; camera; microphone');
        frame.style.border = '0';
        frame.style.width = '100%';
        frame.style.display = 'block';
        frame.style.height = options.height ? (typeof options.height === 'number' ? options.height + 'px' : String(options.height)) : '600px';
        this.iframe = frame;

        this._onMessage = function (event) {
            if (event.source !== frame.contentWindow || event.origin !== self.origin) { return; }
            var d = event.data || {};
            if (d.type !== 'graticula-embed') { return; }
            self._receive(d.event, d.data || {});
        };
        window.addEventListener('message', this._onMessage);
        frame.addEventListener('load', function () {
            if (!frame.contentWindow || self.loaded || (self.failure && self.failure !== 'frameBlocked')) { return; }
            frame.contentWindow.postMessage({ type: 'graticula-embed-hello' }, self.origin);
            // The page answers the hello at once. A frame the server refused (the site is not in Graticula:EmbedOrigins)
            // or could not serve never does.
            clearTimeout(self._connectTimer);
            self._connectTimer = setTimeout(function () {
                if (!self._connected) { self._fail('frameBlocked'); }
            }, CONNECT_MS);
        });
        // The address first: appended blank, the frame's about:blank load started the five seconds (ux review 63).
        this._open(options.mode, options.globalId || options.objectId ? { globalId: options.globalId, objectId: options.objectId } : null);
        container.appendChild(frame);
    }

    GraticulaForm.prototype._open = function (mode, record) {
        var o = this.options;
        var q = new URLSearchParams();
        var values = o.questionValue || o.defaultQuestionValue || {};
        Object.keys(values).forEach(function (name) { q.append('field:' + name, values[name] === null || values[name] === undefined ? '' : String(values[name])); });
        var hide = o.hideElements;
        if (typeof hide === 'string') { hide = hide.split(','); }
        if (Array.isArray(hide) && hide.length) { q.set('hide', hide.join(',')); }
        if (o.width) { q.set('width', String(o.width)); }
        if (o.autoRefresh !== undefined && o.autoRefresh !== null) { q.set('autoRefresh', String(o.autoRefresh)); }
        // The frame is drawn light or dark as the host's page is, not as the visitor's device is (ux review 62).
        var scheme = o.colorScheme === 'light' || o.colorScheme === 'dark' ? o.colorScheme : o.colorScheme === 'auto' ? null : schemeOf(this.container);
        if (scheme) { q.set('scheme', scheme); }
        if (mode && mode !== 'new') {
            q.set('mode', mode);
            if (record && record.globalId) { q.set('globalId', String(record.globalId)); }
            else if (record && record.objectId !== undefined && record.objectId !== null) { q.set('objectId', String(record.objectId)); }
        }
        var self = this;
        this.loaded = false;
        this.failure = null;
        this._connected = false;
        clearTimeout(this._loadTimer);
        this._loadTimer = setTimeout(function () {
            if (!self.loaded && !self.failure) { self._fail(self._connected ? 'timeout' : 'frameBlocked'); }
        }, LOAD_MS);
        this.iframe.src = this.portalUrl + '/forms/' + this.itemId + (String(q) ? '?' + q : '');
    };

    GraticulaForm.prototype._fail = function (reason) {
        if (this.failure) { return; }
        this.failure = reason;
        // The browser's error page is nothing to show a visitor: the frame folds away, and opens again if the page
        // answers after all (ux review 64).
        if (reason === 'frameBlocked' && !this.options.height) { this.iframe.style.height = '0px'; }
        clearTimeout(this._connectTimer);
        clearTimeout(this._loadTimer);
        var waiting = this._waiting;
        this._waiting = [];
        waiting.forEach(function (w) { w.reject(new Error(reason)); });
        var calls = this._calls;
        this._calls = {};
        Object.keys(calls).forEach(function (id) { clearTimeout(calls[id].timer); calls[id].reject(new Error(reason)); });
        this._emit('formFailed', { reason: reason });
    };

    GraticulaForm.prototype._receive = function (event, data) {
        if (event === 'connected') {
            this._connected = true;
            clearTimeout(this._connectTimer);
            // A page slower than five seconds is not blocked after all: the frame works, and so does the API again.
            if (this.failure === 'frameBlocked') {
                this.failure = null;
                if (!this.options.height) { this.iframe.style.height = '600px'; }
            }
            return;
        }
        if (event === 'reply') {
            var call = this._calls[data.id];
            if (!call) { return; }
            delete this._calls[data.id];
            clearTimeout(call.timer);
            if (data.error) { call.reject(new Error(data.error)); } else { call.resolve(data.result); }
            return;
        }
        if (event === 'formFailed') {
            this._connected = true;
            if (!this.options.height && data.contentHeight > 0) { this.iframe.style.height = data.contentHeight + 'px'; }
            if (this.failure === 'frameBlocked') { this.failure = null; }
            this._fail(data.reason || 'notOpened');
            return;
        }
        if (event === 'formLoaded') {
            if (this.failure === 'frameBlocked') { this.failure = null; }
            this.loaded = true;
            this._connected = true;
            clearTimeout(this._connectTimer);
            clearTimeout(this._loadTimer);
            this.questions = Array.isArray(data.questions) ? data.questions.slice() : [];
            // The frame is named for the form it holds, unless the site named it.
            if (!this.options.title && data.title) { this.iframe.title = data.title; }
            var waiting = this._waiting;
            this._waiting = [];
            var self = this;
            waiting.forEach(function (w) { self._send(w); });
        }
        if ((event === 'formLoaded' || event === 'formResized') && !this.options.height && data.contentHeight > 0) {
            this.iframe.style.height = data.contentHeight + 'px';
        }
        this._emit(event, data);
    };

    GraticulaForm.prototype._emit = function (event, data) {
        (this._handlers[event] || []).slice().forEach(function (fn) {
            try { fn(data); } catch (e) { setTimeout(function () { throw e; }); }
        });
    };

    GraticulaForm.prototype._send = function (w) {
        var self = this;
        var id = ++this._seq;
        w.timer = setTimeout(function () {
            if (self._calls[id]) { delete self._calls[id]; w.reject(new Error('timeout')); }
        }, CALL_MS);
        this._calls[id] = w;
        this.iframe.contentWindow.postMessage({ type: 'graticula-embed-call', id: id, method: w.method, args: w.args }, this.origin);
    };

    GraticulaForm.prototype._call = function (method, args) {
        var self = this;
        return new Promise(function (resolve, reject) {
            var w = { method: method, args: args, resolve: resolve, reject: reject, timer: null };
            if (self.failure) { reject(new Error(self.failure)); return; }
            // Before the form is drawn the call waits for it, as a page written top to bottom expects.
            if (!self.loaded || !self.iframe.contentWindow) { self._waiting.push(w); return; }
            self._send(w);
        });
    };

    /** Fills answers in: { question: answer }. Resolves with { errors: { question: why } } for those it could not use. */
    GraticulaForm.prototype.setQuestionValue = function (values) { return this._call('setQuestionValue', values || {}); };

    /** Resolves with the answers on the form's first level, { question: answer }; numbers as numbers. */
    GraticulaForm.prototype.getQuestionValue = function () { return this._call('getQuestionValue'); };

    /** Submits as the form's own Submit does: resolves with { sent, queued, errors }. */
    GraticulaForm.prototype.submitForm = function () { return this._call('submitForm'); };

    /** Opens the form again, as new, or a record sent before to change (edit) or read (view): { globalId } or { objectId }. */
    GraticulaForm.prototype.setMode = function (options) {
        options = options || {};
        this._open(options.mode || 'new', options);
    };

    /** The names of the questions on the form's first level, once formLoaded has been heard. */
    GraticulaForm.prototype.getQuestions = function () { return this.questions.slice(); };

    /** Listens for formLoaded, formSubmitted, questionValueChanged, formFailed or formResized. */
    GraticulaForm.prototype.on = function (event, fn) {
        (this._handlers[event] = this._handlers[event] || []).push(fn);
        return this;
    };

    GraticulaForm.prototype.off = function (event, fn) {
        var list = this._handlers[event] || [];
        this._handlers[event] = fn ? list.filter(function (f) { return f !== fn; }) : [];
        return this;
    };

    /** Takes the form off the page. */
    GraticulaForm.prototype.destroy = function () {
        clearTimeout(this._connectTimer);
        clearTimeout(this._loadTimer);
        window.removeEventListener('message', this._onMessage);
        if (this.iframe.parentNode) { this.iframe.parentNode.removeChild(this.iframe); }
        var calls = this._calls, waiting = this._waiting;
        this._calls = {};
        this._waiting = [];
        Object.keys(calls).forEach(function (id) { clearTimeout(calls[id].timer); calls[id].reject(new Error('destroyed')); });
        waiting.forEach(function (w) { w.reject(new Error('destroyed')); });
    };

    // Survey123's setters, setOnFormLoaded and the rest: each adds a listener, as the option of the same name does.
    Object.keys(EVENTS).forEach(function (option) {
        GraticulaForm.prototype['setO' + option.slice(1)] = function (fn) { return this.on(EVENTS[option], fn); };
    });

    window.GraticulaForm = GraticulaForm;
})();
