// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

// Run with: node --test ci/hygiene.test.js
//
// Every string that the checks would flag is built from parts, so this file passes the
// checks it tests.
'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('fs');
const os = require('os');
const path = require('path');
const { execFileSync, spawnSync } = require('child_process');
const { runChecks } = require('./hygiene');

const HERE = __dirname;
const HEADER = fs.readFileSync(path.join(HERE, 'license-header.txt'), 'utf8').trim();
const PRIVATE_IP = ['10', '1', '2', '3'].join('.');
const COMPANY_EMAIL = 'someone' + '@' + 'corp.io';
const BACKSLASH = String.fromCharCode(92);

const ADDRESSES = 'no internal hostnames or addresses';

const created = [];
test.after(() => { for (const folder of created) fs.rmSync(folder, { recursive: true, force: true }); });

function tempFolder() {
  const folder = fs.mkdtempSync(path.join(os.tmpdir(), 'hygiene-'));
  created.push(folder);
  return folder;
}

function writeFiles(root, files) {
  for (const [file, content] of Object.entries(files)) {
    const target = path.join(root, file);
    fs.mkdirSync(path.dirname(target), { recursive: true });
    if (content === null) fs.rmSync(target, { recursive: true, force: true });
    else fs.writeFileSync(target, content);
  }
}

// A minimal tree that passes every check.
function cleanTree(files = {}) {
  const root = tempFolder();
  writeFiles(root, {
    'com.maxymum.mcp/package.json': JSON.stringify({
      name: 'com.maxymum.mcp', version: '1.0.0', displayName: 'Maxymum Unity MCP',
      description: 'A server.', unity: '6000.0', unityRelease: '85f2',
    }, null, 2) + '\n',
    'com.maxymum.mcp/package.json.meta': 'guid: 1\n',
    'com.maxymum.mcp/LICENSE.md': 'License text.\n',
    'com.maxymum.mcp/LICENSE.md.meta': 'guid: 2\n',
    'com.maxymum.mcp/Editor.meta': 'guid: 3\n',
    'com.maxymum.mcp/Editor/Tool.cs': HEADER + '\n\nnamespace Example {}\n',
    'com.maxymum.mcp/Editor/Tool.cs.meta': 'guid: 4\n',
    'LICENSE.md': 'License text.\n',
    'ci/hygiene.js': fs.readFileSync(path.join(HERE, 'hygiene.js')),
    'ci/license-headers.js': fs.readFileSync(path.join(HERE, 'license-headers.js')),
    'ci/license-header.txt': HEADER + '\n',
    ...files,
  });
  return root;
}

// The configuration side: the header, the skip list and the public exceptions.
function configFolder({ skip = '', exceptions = '' } = {}) {
  const root = tempFolder();
  writeFiles(root, {
    'ci/license-header.txt': HEADER + '\n',
    'ci/hygiene-skip.txt': skip,
    'ci/hygiene-allow.txt': exceptions,
  });
  return root;
}

function check(files, options = {}) {
  return runChecks({ root: cleanTree(files), configRoot: configFolder(options) });
}

function failuresOf(run, label) {
  const result = run.results.find((r) => r.label === label);
  assert.ok(result, 'no check labelled ' + label);
  return result.failures;
}

const allFailures = (run) => run.results.flatMap((r) => r.failures);

test('a clean tree passes', () => {
  assert.deepEqual(allFailures(runChecks({ root: cleanTree(), configRoot: configFolder() })), []);
});

// ── addresses ────────────────────────────────────────────────────────────────
for (const [name, line] of [
  ['a private IPv4 address', 'host = "' + PRIVATE_IP + '";'],
  ['a private IPv4 address ending a sentence', 'The build box is at ' + PRIVATE_IP + '.'],
  ['a private IPv6 address', 'dns = "' + 'fd' + 'aa::3";'],
  ['a mapped private IPv6 address in hex', 'peer ::' + 'ffff:a00:5'],
  ['an internal host name', 'url = "http://db.' + 'internal";'],
  ['an internal host in capitals in a URL', 'see https://Grafana.' + 'Internal/dash'],
  ['a .local host', 'open http://buildbox.' + 'local:8080/'],
  ['a user folder path', 'path = @"C:' + BACKSLASH + 'Users' + BACKSLASH + 'bob' + BACKSLASH + 'work";'],
  ['a workspace path', 'cd C:' + BACKSLASH + 'Projects' + BACKSLASH + 'git'],
  ['a file URL to a user folder', 'file:///C%3A/Use' + 'rs/bob/x'],
  ['a file URL to a Mac user folder', 'Open file:///Use' + 'rs/bob/Library/Logs/Editor.log'],
  ['a home folder after a path separator', 'export PATH=$PATH:/ho' + 'me/bob/.dotnet/tools'],
  ['a network share', 'copy to ' + BACKSLASH + BACKSLASH + 'fileserver' + BACKSLASH + 'builds'],
  ['a home folder', 'run /' + 'home/bob/projects/x'],
  ['a company email address', 'mail = "' + COMPANY_EMAIL + '";'],
  ['an encoded email address in a URL', 'https://bob' + '%40corp.io' + '@host.example.com/'],
  ['a named to-do', '// TO' + 'DO(bob) finish this'],
  ['a named fix-me', '// FIX' + 'ME(bob) finish this'],
  ['a Git Bash user path', 'Run: cd /c/' + 'Users/bob/Projects/game'],
  ['a Git Bash workspace path', 'cd /c/' + 'Projects/git/thing'],
  ['a WSL user path', 'Logs are in /mnt/c/' + 'Users/bob/AppData/Editor.log'],
  ['a settings path with a doubled slash', '"allow": ["Read(//c/' + 'Users/bob/**)"]'],
  ['a home folder at the end of a value', '{ "HOME": "/' + 'home/bob" }'],
  ['an address with host bits after a slash', 'http://' + ['192', '168', '1', '50'].join('.') + '/2/api'],
  ['an upper-case host in prose', 'Joined to the BUILD01.MAXYMUM.' + 'LOCAL domain controller.'],
  ['a GitHub noreply address without an id', 'bob' + '@' + 'users.noreply.github.com'],
  ['a URL-encoded user path', 'C:' + '%5CUsers%5Cbob'],
  ['an escaped email address', '"bob' + BACKSLASH + 'u0040corp.io"'],
  ['a WSL share', BACKSLASH + BACKSLASH + 'wsl$' + BACKSLASH + 'Ubuntu' + BACKSLASH + 'home'],
  ['a system-drive user path', '%SystemDrive%' + BACKSLASH + 'Users' + BACKSLASH + 'bob' + BACKSLASH + 'AppData'],
]) {
  test(name + ' fails', () => {
    assert.ok(failuresOf(check({ 'notes.txt': line + '\n' }), ADDRESSES).length >= 1);
  });
}

test('loopback, documentation addresses, ranges, public emails and code members pass', () => {
  const lines = [
    'http://127.0.0.1:3100/mcp', ['192', '0', '2', '1'].join('.'), ['8', '8', '8', '8'].join('.'),
    'Unity blocks ' + ['10', '0', '0', '0'].join('.') + '/8 by default.',
    'user' + '@' + 'example.com', 'noreply' + '@' + 'github.com', 'git' + '@' + 'github.com:Example/repo.git',
    'Use Icon' + '@' + '2x.png for high-DPI screens.',
    'Visibility.Internal', 'PackageSource.Local', '~/.local/share', 'version 10.0.19041.0',
    'C:' + BACKSLASH + 'Users' + BACKSLASH + 'you' + BACKSLASH + 'AppData', 'C:' + BACKSLASH + 'proj' + BACKSLASH + 'Assets',
    'val x = TO' + 'DO()', 'Assets' + BACKSLASH + BACKSLASH + 'Existing.cs', 'line one' + BACKSLASH + BACKSLASH + 'r' + BACKSLASH + BACKSLASH + 'n',
    '`.claude/settings.' + 'local.json`', 'appsettings.' + 'local.json', 'http://host.docker.' + 'internal:3100/mcp',
    'HA' + 'CK (Unity bug UUM-1234)', 'TO' + 'DO(UUM-12345)', 'to' + 'do (one line)',
    'C:' + BACKSLASH + 'Users' + BACKSLASH + 'YourName', '/' + 'home/runner/work', 'Hero' + '@' + 'Run.fbx',
    'fd' + '00::/8', 'Version=' + ['10', '0', '0', '0'].join('.'),
    '[assembly: AssemblyVersion("' + ['10', '0', '0', '0'].join('.') + '")]', 'git' + '@' + 'bitbucket.org:example/repo.git',
    'C:' + BACKSLASH + 'Users' + BACKSLASH + 'runneradmin' + BACKSLASH + 'x', 'C:' + BACKSLASH + 'Users' + BACKSLASH + 'YOUR_USERNAME',
    '/' + 'home/{user}/x', 'you' + '@' + 'yourcompany.com', 'name' + '@' + 'domain.com',
    'unity-mcp.default.svc.cluster.' + 'local', 'com.maxymum.mcp.editor.' + 'internal',
    '// TO' + 'DO(perf): cache', 'var item = new To' + 'do(title);', 'Tool' + '@' + '2x.png.meta',
    'GET /' + 'home/index', 'GET /' + 'users/active',
  ];
  assert.deepEqual(failuresOf(check({ 'notes.txt': lines.join('\n') + '\n' }), ADDRESSES), []);
});

test('a GitHub noreply address with an id names a person and fails', () => {
  const run = check({ 'notes.txt': '12345+bob' + '@' + 'users.noreply.github.com\n' });
  assert.equal(failuresOf(run, ADDRESSES).length, 1);
});

test('file and folder names are checked as well as contents', () => {
  const run = check({ ['notes/' + PRIVATE_IP + '/readme.md']: 'clean\n' });
  assert.equal(failuresOf(run, ADDRESSES).length, 1);
});

test('a very long line is checked quickly', () => {
  const started = Date.now();
  check({ 'blob.txt': 'a'.repeat(200000) + '\n' });
  assert.ok(Date.now() - started < 5000);
});

// ── exceptions ────────────────────────────────────────────────────────────────
test('a public exception excuses only hits of its check, in its file, within its text', () => {
  const exceptions = 'notes.txt | internal-address | ' + COMPANY_EMAIL + ' | a test address\n';
  const run = check({
    'notes.txt': COMPANY_EMAIL + ' and ' + PRIVATE_IP + '\n',
    'other.txt': COMPANY_EMAIL + '\n',
  }, { exceptions });
  const found = failuresOf(run, ADDRESSES);
  assert.equal(found.length, 2);
  assert.ok(found.every((f) => !f.includes('email address  ' + COMPANY_EMAIL) || f.includes('other.txt')));
});

test('an exception whose text is shorter than the hit excuses nothing', () => {
  const run = check({ 'notes.txt': 'host = "' + PRIVATE_IP + '";\n' }, { exceptions: 'notes.txt | internal-address | ; | every statement\n' });
  assert.equal(failuresOf(run, ADDRESSES).length, 1);
  assert.equal(failuresOf(run, 'every exception is used').length, 1);
});

test('an exception that excuses nothing fails the run', () => {
  const run = check({}, { exceptions: 'gone.cs | internal-address | ' + PRIVATE_IP + ' | a file that was deleted\n' });
  assert.equal(failuresOf(run, 'every exception is used').length, 1);
});

test('an exception without four columns is refused', () => {
  const run = check({}, { exceptions: 'notes.txt | ' + PRIVATE_IP + ' | no check named\n' });
  assert.equal(failuresOf(run, 'exceptions are well formed').length, 1);
});

test('an icon and its .meta file pass, and UTF-16 text inside an image is still checked', () => {
  const author = Buffer.concat([Buffer.from([0xff, 0xd8, 0, 0]), Buffer.from('author ' + PRIVATE_IP, 'utf16le')]);
  const run = check({ 'Icons/Tool@2x.png': Buffer.from([0x89, 0x50, 0x4e, 0x47, 0, 0]), 'Icons/Tool@2x.png.meta': 'guid: 9\n', 'shot.jpg': author });
  assert.equal(failuresOf(run, ADDRESSES).length, 1);
});

test('an installed package and a lock file fail, because the secret scan skips them', () => {
  assert.equal(failuresOf(check({ 'tools/node_modules/x/index.js': 'x\n', 'ci/package-lock.json': '{}\n' }), 'only text files and allowed binaries').length, 2);
});

test('a Unity license file fails by name and by content', () => {
  const license = '<License><' + 'DeveloperData Value="abc"/></License>\n';
  assert.equal(failuresOf(check({ 'Unity_v6000.x.ulf': license, 'notes/seat.xml': license }), 'only text files and allowed binaries').length, 2);
});

test('random bytes in a font or image are not read as addresses or short names', () => {
  const noise = Buffer.concat([Buffer.from([0, 1, 0, 0]), Buffer.from('xx I' + '@6.MFH yy +W' + '@J.XBQQ TiMxxxxx IaNxxxxx'), Buffer.from([0, 0])]);
  const run = check({ 'Fonts/arial.ttf': noise, 'bg.png': noise });
  assert.deepEqual(failuresOf(run, ADDRESSES), []);
});

test('a to-do tagged with a platform or engine passes', () => {
  const run = check({ 'notes.txt': '// TO' + 'DO(windows): long paths\n// FIX' + 'ME(Unity): bug\n' });
  assert.deepEqual(failuresOf(run, ADDRESSES), []);
});

test('a real name starting with "your", a real mail provider and an escaped JSON path fail', () => {
  const lines = ['C:' + BACKSLASH + 'Users' + BACKSLASH + 'Youri' + BACKSLASH + 'AppData', 'jan' + '@' + 'mail.com',
    '{"log": "' + BACKSLASH + '/Use' + 'rs' + BACKSLASH + '/bob' + BACKSLASH + '/x"}'];
  assert.equal(failuresOf(check({ 'notes.txt': lines.join('\n') + '\n' }), ADDRESSES).length, 3);
});

test('a version element does not trip the address check', () => {
  assert.deepEqual(failuresOf(check({ 'x.csproj': '<Version>' + ['10', '0', '0', '0'].join('.') + '</Version>\n' }), ADDRESSES), []);
});

test('a README that installs another version fails, and one that installs this version passes', () => {
  const PIN = 'the README installs the current version';
  const installLine = (version) => 'https://example.com/repo.git?path=/com.maxymum.mcp#v' + version + '\n';
  assert.equal(failuresOf(check({ 'README.md': installLine('0.9.0') }), PIN).length, 1);
  assert.deepEqual(failuresOf(check({ 'README.md': installLine('1.0.0') }), PIN), []);
  assert.deepEqual(failuresOf(check({ 'README.md': 'No install line here.\n' }), PIN), []);
});

test('a malformed package.json is reported, not a crash', () => {
  for (const content of ['null', '{"samples": {}}', '{"samples": [{}]}']) {
    assert.ok(failuresOf(check({ 'com.maxymum.mcp/package.json': content }), 'package.json shape').length >= 1, content);
  }
});

test('an image is allowed, but text in its metadata is still checked', () => {
  const png = Buffer.concat([Buffer.from([0x89, 0x50, 0x4e, 0x47, 0, 0]), Buffer.from('tEXtComment exported on ' + PRIVATE_IP + ' today')]);
  const run = check({ 'shot.png': png });
  assert.deepEqual(failuresOf(run, 'only text files and allowed binaries'), []);
  assert.equal(failuresOf(run, ADDRESSES).length, 1);
});

test('a gitleaks settings file fails, because it could switch the secret scan off', () => {
  const run = check({ '.gitleaks.toml': '[allowlist]\npaths = []\n', 'sub/.gitleaksignore': 'x\n' });
  assert.equal(failuresOf(run, 'only text files and allowed binaries').length, 2);
});

test('an exception written with %40 excuses the hit it names', () => {
  const encoded = 'bob' + '%40corp.io';
  const run = check({ 'notes.txt': 'see ' + encoded + '\n' }, { exceptions: 'notes.txt | internal-address | ' + encoded + ' | a quoted URL\n' });
  assert.deepEqual(allFailures(run), []);
});

test('a tree without the package folder, or with a dangling link, is reported, not a crash', () => {
  const root = cleanTree({ 'com.maxymum.mcp': null });
  assert.ok(failuresOf(runChecks({ root, configRoot: configFolder() }), 'package.json shape').length >= 1);
  const linked = cleanTree();
  fs.symlinkSync(path.join(linked, 'gone'), path.join(linked, 'com.maxymum.mcp', 'Notes'), 'junction');
  assert.equal(failuresOf(runChecks({ root: linked, configRoot: configFolder() }), 'only text files and allowed binaries').length, 1);
});

// ── file kinds ────────────────────────────────────────────────────────────────
test('UTF-16 text, archives and debug symbols fail; an image passes', () => {
  const utf16 = Buffer.concat([Buffer.from([0xff, 0xfe]), Buffer.from('Ask bob', 'utf16le')]);
  const run = check({
    'notes.txt': utf16, 'bundle.zip': Buffer.from('PK\u0003\u0004\u0000\u0000rest'),
    'Tool.pdb': Buffer.from('MSF\u0000\u0000'), 'icon.png': Buffer.from([0x89, 0x50, 0x4e, 0x47, 0, 0]),
  });
  assert.equal(failuresOf(run, 'only text files and allowed binaries').length, 3);
});

test('a link fails, and what it points at is not read', () => {
  const outside = tempFolder();
  writeFiles(outside, { 'creds.txt': COMPANY_EMAIL + '\n' });
  const root = cleanTree();
  fs.symlinkSync(outside, path.join(root, 'extras'), 'junction');
  const run = runChecks({ root, configRoot: configFolder() });
  assert.deepEqual(failuresOf(run, 'only text files and allowed binaries'), ['file-kind: extras is a link; copy what it points at instead']);
  assert.deepEqual(failuresOf(run, ADDRESSES), []);
});

test('an export-ignore attribute fails, because git archive would leave the file out', () => {
  const run = check({ '.gitattributes': '*.cs text\ncreds.cs export-ignore\n' });
  assert.equal(failuresOf(run, 'git archive exports every file').length, 1);
});

// ── headers and skipped paths ─────────────────────────────────────────────────
test('a source file with no header fails, wherever it sits and however its extension is cased', () => {
  const run = check({ 'tools/run.ps1': 'param()\n', 'Upper.CS': 'class A {}\n', '.github/scripts/release.js': 'run();\n', 'tools/build.sh': 'echo\n' });
  assert.equal(failuresOf(run, 'license header on every source file').length, 4);
});

// ── how files are listed, and how the command is called ───────────────────────
test('a git checkout is read through git, so untracked files are not scanned', () => {
  const root = cleanTree();
  execFileSync('git', ['init', '-q'], { cwd: root });
  execFileSync('git', ['-c', 'core.autocrlf=false', 'add', '-A'], { cwd: root });
  writeFiles(root, { 'scratch.txt': COMPANY_EMAIL + '\n' });
  assert.deepEqual(failuresOf(runChecks({ root, configRoot: configFolder() }), ADDRESSES), []);
});

test('a tree inside an unrelated git checkout is still read from disk', () => {
  const outer = tempFolder();
  execFileSync('git', ['init', '-q'], { cwd: outer });
  const root = path.join(outer, 'tree');
  fs.cpSync(cleanTree({ 'notes.txt': COMPANY_EMAIL + '\n' }), root, { recursive: true });
  assert.equal(failuresOf(runChecks({ root, configRoot: configFolder() }), ADDRESSES).length, 1);
});

test('the command refuses arguments it does not know, and a file given as the tree', () => {
  const script = path.join(HERE, 'hygiene.js');
  const root = cleanTree();
  for (const args of [[root], ['--all'], [root, root]]) {
    assert.equal(spawnSync(process.execPath, [script, ...args], { encoding: 'utf8' }).status, 2, args.join(' '));
  }
});

test('a path in the skip list is not read, in any case, until every path is asked for', () => {
  const files = { 'Notes.md': COMPANY_EMAIL + '\n', 'private/readme.md': COMPANY_EMAIL + '\n', 'public.md': COMPANY_EMAIL + '\n' };
  const skip = '# left out\nnotes.md\nPrivate/\n';
  const run = check(files, { skip });
  assert.equal(failuresOf(run, ADDRESSES).length, 1);
  const root = cleanTree(files);
  const everything = runChecks({ root, configRoot: configFolder({ skip }), scanEverything: true });
  assert.equal(failuresOf(everything, ADDRESSES).length, 3);
});

test('a display name other than the product name fails', () => {
  const json = { name: 'com.maxymum.mcp', version: '1.0.0', displayName: 'Something Else', description: 'A server.', unity: '6000.0', unityRelease: '85f2' };
  const run = check({ 'com.maxymum.mcp/package.json': JSON.stringify(json) });
  assert.equal(failuresOf(run, 'package.json shape').length, 1);
});

test('a check added by the caller runs, and so do the exceptions it brings', () => {
  const { toolkit } = require('./hygiene');
  const extension = {
    exceptions: () => [{ source: 'extra', file: 'x.txt', check: 'extra', text: 'ok', used: false }],
    checks: [['an extra check', () => toolkit.fail('extra', 'found')]],
  };
  const run = runChecks({ root: cleanTree(), configRoot: configFolder(), extension });
  assert.equal(failuresOf(run, 'an extra check').length, 1);
  assert.equal(failuresOf(run, 'every exception is used').length, 1);
});
