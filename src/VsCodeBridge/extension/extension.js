'use strict';

const vscode = require('vscode');
const fs = require('fs');
const path = require('path');
const crypto = require('crypto');

let stop;

function activate(context) {
    const root = process.env.CODEX_PROFILES_CONTROL_ROOT ||
        path.join(process.env.LOCALAPPDATA, 'CodexProfileSwitcher', 'vscode-control');
    const windows = path.join(root, 'windows');
    const requests = path.join(root, 'requests');
    const replies = path.join(root, 'replies');
    for (const directory of [windows, requests, replies]) fs.mkdirSync(directory, { recursive: true });

    // VS Code keeps its session ID when just the extension host restarts.
    const session = crypto.createHash('sha256').update(vscode.env.sessionId).digest('hex').slice(0, 32);
    const recordPath = path.join(windows, session + '.json');
    const home = realHome(process.env.CODEX_HOME || path.join(require('os').homedir(), '.codex'));
    let focusedAt = vscode.window.state.focused ? Date.now() : 0;
    let disposed = false;
    let scanning = false;

    const heartbeat = () => {
        if (disposed) return;
        try { write(recordPath, { version: 1, session, pid: process.pid, home, focusedAt, updatedAt: Date.now() }); } catch { }
    };

    async function scan() {
        if (scanning || disposed) return;
        scanning = true;
        try {
            for (const file of fs.readdirSync(requests)) {
                if (!/^[a-f0-9]{32}\.json$/.test(file)) continue;
                let request;
                try { request = read(path.join(requests, file)); } catch { continue; }
                if (request.version !== 1 || request.session !== session ||
                    request.nonce + '.json' !== file || realHome(request.home) !== home ||
                    !Number.isFinite(request.createdAt) || Date.now() - request.createdAt > 60000 ||
                    request.createdAt > Date.now() + 5000) continue;
                if (Number.isFinite(request.focusedAt)) focusedAt = Math.max(focusedAt, request.focusedAt);
                const replyPath = path.join(replies, request.nonce + '.json');
                let previous;
                try { previous = read(replyPath); } catch { }
                if (previous && (previous.status === 'restarting' || previous.status === 'failed') && request.beforePid !== process.pid &&
                    previous.session === session) {
                    try {
                        const codex = vscode.extensions.getExtension('openai.chatgpt');
                        if (!codex) throw new Error('Codex is not installed');
                        await codex.activate();
                        if (!codex.isActive) throw new Error('Codex did not activate');
                        heartbeat();
                        write(replyPath, { version: 1, nonce: request.nonce, session, status: 'restarted',
                            beforePid: request.beforePid, afterPid: process.pid, codexActive: true });
                    } catch {
                        write(replyPath, { version: 1, nonce: request.nonce, session, status: 'failed' });
                    }
                    continue;
                }
                if (previous || request.beforePid !== process.pid) continue;
                write(replyPath, { version: 1, nonce: request.nonce, session, status: 'restarting', beforePid: process.pid });
                // The command normally closes this host's RPC connection. That rejection
                // is expected; only the next host can confirm a completed restart.
                setTimeout(() => {
                    try {
                        const state = read(replyPath);
                        if (state.status === 'restarting' && state.beforePid === process.pid)
                            write(replyPath, { version: 1, nonce: request.nonce, session, status: 'failed' });
                    } catch { }
                }, 20000).unref();
                try { await vscode.commands.executeCommand('workbench.action.restartExtensionHost'); } catch { }
            }
        } finally { scanning = false; }
    }

    const watcher = fs.watch(requests, () => { scan().catch(() => {}); });
    const timer = setInterval(heartbeat, 5000);
    const focus = vscode.window.onDidChangeWindowState(state => {
        if (state.focused) focusedAt = Date.now();
        heartbeat();
    });
    stop = () => {
        disposed = true;
        watcher.close(); clearInterval(timer); focus.dispose();
        try { if (read(recordPath).pid === process.pid) fs.unlinkSync(recordPath); } catch { }
    };
    context.subscriptions.push({ dispose: stop });
    heartbeat();
    scan().catch(() => {});
}

function realHome(value) {
    if (typeof value !== 'string') return '';
    try { value = fs.realpathSync.native(value); } catch { value = path.resolve(value); }
    return value.replace(/[\\/]+$/, '').toLowerCase();
}

function read(file) { return JSON.parse(fs.readFileSync(file, 'utf8')); }
function write(file, value) {
    const temporary = file + '.' + process.pid + '.tmp';
    fs.writeFileSync(temporary, JSON.stringify(value));
    fs.renameSync(temporary, file);
}

function deactivate() { if (stop) stop(); }
module.exports = { activate, deactivate };
