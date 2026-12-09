'use strict';
// Execute production functions with controlled page/editor/HTTP boundaries; no live MOVEit server.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const root = path.resolve(__dirname, '../..');
const tasks = fs.readFileSync(path.join(root, 'wwwroot/js/tasks.js'), 'utf8').replace(/\r\n/g, '\n');
function production(name) {
    const start = new RegExp('    (?:async )?function ' + name + '\\(').exec(tasks)?.index;
    assert.notEqual(start, undefined, name);
    return tasks.slice(start, tasks.indexOf('\n    }\n', start) + 7);
}
const deferred = () => { let resolve; const promise = new Promise(done => { resolve = done; }); return { promise, resolve }; };
const settle = () => new Promise(resolve => setImmediate(resolve));
function fixture() {
    const events = [], requests = [], errors = [];
    const context = {
        URL, Promise, Boolean, String, CustomEvent: class { constructor(type) { this.type = type; } },
        console: { warn() {} }, queueMicrotask,
        editorOpen: false, taskEditorOpening: false, taskRefreshPending: false, taskRefreshPendingForce: false,
        taskRefreshInFlight: false, taskRefreshPromise: Promise.resolve(), cloneTaskBusy: false, cloneTaskCreationUncertain: false,
        cloneTaskSource: { taskId: '100', taskName: 'Original', taskType: 'Traditional' },
        cloneTaskName: { value: 'Original Clone' }, cloneTaskError: {}, cloneTaskSubmit: {}, cloneTaskCancel: {}, cloneTaskClose: {},
        cloneTaskSpinner: {}, cloneTaskSubmitLabel: {},
        taskGrid: { dispatchEvent() {} },
        document: { querySelector: () => context.editorOpen ? {} : null },
        window: { location: { href: 'https://maui.test/Tasks' }, MauiMoveItGridConnection: { isHandled: () => false } },
        endpoint: name => '/Tasks/' + name,
        showNativeEditorStatus: message => errors.push(message), showCloneTaskError: message => errors.push(message),
        hideCloneTaskError() {}, updateCloneTaskAction() {}, closeReservedPopup() {},
        clearTaskRefreshTimer() {}, scheduleTaskGridRefresh() {}, closeTaskRowActionMenu() {},
        setRefreshBusy: busy => { context.taskRefreshInFlight = busy; },
        buildTaskGridRequestUrl: () => new URL('https://maui.test/Tasks/RefreshGrid'),
        applyTaskGridPayload: payload => events.push('rows:' + payload.marker),
        fetchJson: async (url, options) => {
            requests.push({ url, options });
            if (options.method === 'POST') return { success: true, taskId: '101', taskName: 'Original Clone' };
            return { rows: [], marker: 'fresh' };
        },
        shouldUseMauiTaskEditor: () => true,
        traditionalTaskEditor: { open: async id => { events.push('open:' + id); context.editorOpen = true; return true; } },
        launchNativeTaskEditor: async () => { events.push('native'); return true; }
    };
    context.cloneTaskDialog = { classList: { toggle() {} }, close() { context.resetCloneTaskDialog(); } };
    vm.createContext(context);
    for (const name of ['isTaskEditorActive', 'finishTaskGridRefresh', 'refreshTaskGrid', 'runTaskGridRefresh', 'launchTaskEditor',
        'resetCloneTaskDialog', 'setCloneTaskBusy', 'submitCloneTask']) vm.runInContext(production(name), context);
    return { context, events, requests, errors };
}
(async () => {
    {
        const { context: c, requests } = fixture();
        c.editorOpen = true;
        await c.refreshTaskGrid(true); await c.refreshTaskGrid(false);
        assert.equal(requests.length, 0);
        assert.equal(c.taskRefreshPendingForce, true);
        c.editorOpen = false;
        await c.refreshTaskGrid(false); await settle();
        assert.equal(requests.length, 1);
        assert.equal(new URL(requests[0].url).searchParams.get('forceRefresh'), 'true');
    }
    {
        const { context: c, requests } = fixture(); const gate = deferred();
        c.fetchJson = async (url, options) => { requests.push({ url, options }); if (requests.length === 1) await gate.promise; return { marker: 'fresh' }; };
        const first = c.refreshTaskGrid(false);
        const second = c.refreshTaskGrid(true);
        assert.equal(first, second);
        gate.resolve(); await first; await settle();
        assert.equal(requests.length, 2);
        assert.equal(new URL(requests[1].url).searchParams.get('forceRefresh'), 'true');
        assert.equal(c.taskRefreshInFlight, false);
    }
    {
        const { context: c, events, requests } = fixture(); const gate = deferred();
        c.fetchJson = async (url, options) => { requests.push({ url, options }); await gate.promise; throw new Error('Missing RepCode value in command response'); };
        const read = c.refreshTaskGrid(false);
        const opening = c.launchTaskEditor('101', 'Clone', 'Traditional');
        assert.equal(c.taskEditorOpening, true);
        assert.deepEqual(events, []);
        await c.refreshTaskGrid(true);
        gate.resolve(); await read; await opening; await settle();
        assert.equal(c.editorOpen, true);
        assert.deepEqual(events, ['open:101']);
        assert.equal(requests.length, 1);
        assert.equal(c.taskRefreshPendingForce, true);
    }
    {
        const { context: c, requests } = fixture();
        await c.submitCloneTask(); await settle();
        assert.equal(requests.length, 1);
        assert.equal(requests[0].options.method, 'POST');
        assert.equal(JSON.parse(requests[0].options.body).taskId, '100');
        assert.equal(c.editorOpen, true);
        assert.equal(c.taskRefreshPendingForce, true);
        c.editorOpen = false;
        await c.refreshTaskGrid(false); await settle();
        assert.equal(requests.length, 2);
        assert.equal(requests[1].options.method, 'GET');
    }
    for (const status of [undefined, 500, 408, 429]) {
        const { context: c } = fixture(); let posts = 0;
        c.fetchJson = async (_url, options) => { if (options.method === 'GET') return {}; posts++; const error = new Error('Unknown clone outcome'); error.status = status; throw error; };
        await c.submitCloneTask(); await c.submitCloneTask();
        assert.equal(posts, 1);
        assert.equal(c.cloneTaskCreationUncertain, true);
    }
    {
        const { context: c } = fixture(); let posts = 0;
        c.fetchJson = async (_url, options) => { if (options.method === 'GET') return {}; posts++; return { success: true }; };
        await c.submitCloneTask(); await c.submitCloneTask();
        assert.equal(posts, 1);
        assert.equal(c.cloneTaskCreationUncertain, true);
    }
    {
        const { context: c } = fixture(); let posts = 0;
        c.fetchJson = async () => { posts++; const error = new Error('Name already exists'); error.status = 409; throw error; };
        await c.submitCloneTask(); await c.submitCloneTask();
        assert.equal(posts, 2);
        assert.equal(c.cloneTaskCreationUncertain, false);
    }
    {
        const { context: c } = fixture(); let scheduled = 0;
        c.traditionalTaskEditor.open = async () => false;
        c.scheduleTaskGridRefresh = () => scheduled++;
        await c.launchTaskEditor('101', 'Clone', 'Traditional');
        assert.equal(scheduled, 1, 'a cancelled opening resumes page polling');
        assert.equal(c.taskEditorOpening, false);
    }
    {
        const { context: c, errors, requests } = fixture();
        c.traditionalTaskEditor.open = async () => { throw new Error('Editor unavailable'); };
        await c.submitCloneTask(); await settle();
        assert.equal(requests.filter(request => request.options.method === 'POST').length, 1);
        assert.ok(errors.some(error => error.includes('Cloned Task 101 was created')));
    }
    {
        const { context: c, events } = fixture();
        c.shouldUseMauiTaskEditor = () => false;
        await c.launchTaskEditor('101', 'Clone', 'Traditional');
        assert.deepEqual(events, ['native']);
        assert.equal(c.taskEditorOpening, false);
    }
    // Execute the actual close handler, including delayed checkout cleanup and rapid reopening.
    const editor = fs.readFileSync(path.join(root, 'wwwroot/js/editors/traditional-task-editor.js'), 'utf8').replace(/\r\n/g, '\n');
    const start = editor.indexOf("        dialog.addEventListener('close', () => {");
    assert.ok(start > 0);
    const handler = editor.slice(start, editor.indexOf('\n        });', start) + 12);
    for (const reopen of [false, true]) {
        const gate = deferred(); let closed = 0, callback;
        const c = { Promise, console, editingHost: false, loadingShell: false, activeTaskId: '101', activeTaskName: 'Clone',
            dialog: { open: false, addEventListener(_event, action) { callback = action; } },
            checkout: { close: () => gate.promise }, window: { clearTimeout() {} }, autoSaveTimer: 0, logsRequest: null, logsGeneration: 0,
            onClosed: id => { assert.equal(id, '101'); closed++; } };
        vm.createContext(c); vm.runInContext(handler, c); callback(); await settle();
        assert.equal(closed, 0);
        if (reopen) { c.loadingShell = true; c.activeTaskId = '102'; }
        gate.resolve(); await settle(); assert.equal(closed, reopen ? 0 : 1);
    }
    console.log('PASS clone/editor/page-refresh ordering, retained forced refreshes, bounded queued reads, ambiguous clone protection, native routing, and checkout cleanup/reopen ownership.');
})().catch(error => { console.error(error); process.exitCode = 1; });
