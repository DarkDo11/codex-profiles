'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const crypto = require('node:crypto');
const vm = require('node:vm');
const source = fs.readFileSync(path.resolve(__dirname, '../../src/VsCodeBridge/extension/extension.js'), 'utf8');

function fixture(t) {
    const root = fs.mkdtempSync(path.join(os.tmpdir(), 'cps-bridge-unit-'));
    const home = path.join(root, 'home'); fs.mkdirSync(home);
    const hosts = [];
    t.after(() => {
        hosts.forEach(host => host.dispose());
        const parent = fs.realpathSync(os.tmpdir()) + path.sep;
        assert.ok(fs.realpathSync(root).startsWith(parent));
        fs.rmSync(root, { recursive: true });
    });
    function host(pid, sessionId = 'window-one', activationFails = false) {
        let commands = 0;
        const timers = [];
        const context = { subscriptions: [] };
        const codex = { isActive: false, async activate() {
            if (activationFails) throw new Error('sensitive');
            this.isActive = true;
        } };
        const api = {
            env: { sessionId },
            window: { state: { focused: true }, onDidChangeWindowState() { return { dispose() {} }; } },
            extensions: { getExtension(id) { assert.equal(id, 'openai.chatgpt'); return codex; } },
            commands: { async executeCommand(command) {
                assert.equal(command, 'workbench.action.restartExtensionHost'); commands++;
                throw new Error('RPC closed during host shutdown');
            } }
        };
        const sandbox = {
            require: id => id === 'vscode' ? api : require(id),
            process: { pid, env: { CODEX_HOME: home, CODEX_PROFILES_CONTROL_ROOT: root } },
            module: { exports: {} },
            setInterval() { return 1; }, clearInterval() {},
            setTimeout(callback) { timers.push(callback); return { unref() {} }; }
        };
        vm.runInNewContext(source, sandbox, { filename: 'extension.js' });
        sandbox.module.exports.activate(context);
        let disposed = false;
        const result = { get commands() { return commands; }, timers, codex,
            dispose() { if (!disposed) { disposed = true; sandbox.module.exports.deactivate(); } } };
        hosts.push(result); return result;
    }
    const session = crypto.createHash('sha256').update('window-one').digest('hex').slice(0, 32);
    const nonce = crypto.randomBytes(16).toString('hex');
    const replyPath = path.join(root, 'replies', nonce + '.json');
    function request(overrides = {}) {
        const data = { version: 1, session, nonce, home, beforePid: 1001, createdAt: Date.now(), focusedAt: Date.now(), ...overrides };
        fs.writeFileSync(path.join(root, 'requests', nonce + '.json'), JSON.stringify(data));
        return data;
    }
    const reply = () => { try { return JSON.parse(fs.readFileSync(replyPath, 'utf8')); } catch { return null; } };
    return { root, home, host, session, nonce, request, reply, replyPath };
}

async function until(predicate) {
    const deadline = Date.now() + 2000;
    while (!predicate() && Date.now() < deadline) await new Promise(resolve => setTimeout(resolve, 10));
    assert.ok(predicate(), 'bridge did not reach the expected state');
}

test('a new host acknowledges the restart only after Codex activates', async t => {
    const f = fixture(t), old = f.host(1001);
    f.request();
    await until(() => old.commands === 1);
    assert.equal(f.reply().status, 'restarting');
    old.dispose();
    const current = f.host(1002);
    await until(() => f.reply()?.status === 'restarted');
    assert.equal(f.reply().beforePid, 1001); assert.equal(f.reply().afterPid, 1002);
    assert.equal(f.reply().codexActive, true); assert.equal(current.codex.isActive, true);
    assert.equal(current.commands, 0);
});

test('requests for another window or profile do not restart this host', async t => {
    const f = fixture(t), host = f.host(1001);
    f.request({ session: 'a'.repeat(32) });
    await new Promise(resolve => setTimeout(resolve, 50));
    assert.equal(host.commands, 0);
    f.request({ home: path.join(f.root, 'other-home') });
    await new Promise(resolve => setTimeout(resolve, 50));
    assert.equal(host.commands, 0); assert.equal(f.reply(), null);
});

test('stale or incorrectly named requests are ignored', async t => {
    const f = fixture(t), host = f.host(1001);
    f.request({ createdAt: Date.now() - 61000 });
    await new Promise(resolve => setTimeout(resolve, 50));
    f.request({ nonce: 'b'.repeat(32) });
    await new Promise(resolve => setTimeout(resolve, 50));
    assert.equal(host.commands, 0);
});

test('a closed RPC reply from an older helper can be confirmed by its replacement', async t => {
    const f = fixture(t), old = f.host(1001);
    f.request(); await until(() => old.commands === 1); old.dispose();
    fs.writeFileSync(f.replyPath, JSON.stringify({ version: 1, nonce: f.nonce, session: f.session, status: 'failed' }));
    f.host(1002);
    await until(() => f.reply()?.status === 'restarted');
    assert.equal(f.reply().beforePid, 1001);
});

test('a host that never restarts cannot report success', async t => {
    const f = fixture(t), host = f.host(1001);
    f.request(); await until(() => host.commands === 1);
    assert.equal(f.reply().status, 'restarting');
    host.timers.forEach(callback => callback());
    assert.equal(f.reply().status, 'failed');
});

test('Codex activation failure is reported without leaking exception text', async t => {
    const f = fixture(t), old = f.host(1001);
    f.request(); await until(() => old.commands === 1); old.dispose();
    f.host(1002, 'window-one', true);
    await until(() => f.reply()?.status === 'failed');
    assert.equal(JSON.stringify(f.reply()).includes('sensitive'), false);
});
