#!/usr/bin/env node
// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

/*
 * Repo hygiene checks that need neither Unity nor an editor seat, so CI can run them
 * on every push. They are also the release gate for the public tree.
 *
 *   node ci/hygiene.js                    checks this repository, as CI does
 *   node ci/hygiene.js --release <tree>   checks a built public tree before it is pushed
 *
 * Exits 1 when any check fails and prints every failure; exits 2 on a usage error.
 */
'use strict';
const fs = require('fs');
const path = require('path');
const { spawnSync } = require('child_process');
const headerRules = require('./license-headers');

const REPO = path.resolve(__dirname, '..');
const PACKAGE = 'com.maxymum.mcp';
const PRODUCT_NAME = 'Maxymum Unity MCP';
const SEP = path.sep;
const BS = String.fromCharCode(92);

// Paths that hold internal notes or the internal patterns themselves. The public tree
// must never contain them, and the content checks skip them in this repository.
// Compared without case, because Windows and macOS file systems ignore it.
const NEVER_SHIP = ['.claude/', 'releasing.md', 'ci/internal-terms.txt', PACKAGE + '/documentation~/'];
const INTERNAL_TERMS = 'ci/internal-terms.txt';
const PUBLIC_EXCEPTIONS = 'ci/hygiene-allow.txt';

// The only binary files that may ship. Anything else holding a NUL byte fails, because
// no content check can read it: UTF-16 text, archives and debug symbols included.
// The element a Unity licence file holds, spelled in parts so this file passes, as is
// and base64-encoded at each of the three byte alignments, since CI secrets carry the
// file that way.
const UNITY_LICENCE_MARK = '<Developer' + 'Data';
const UNITY_LICENCE_MARKS = [UNITY_LICENCE_MARK, ...[0, 1, 2].map((offset) => {
  const encoded = Buffer.from('x'.repeat(offset) + UNITY_LICENCE_MARK).toString('base64');
  // Drop the characters that depend on the bytes around the mark.
  return encoded.slice(Math.ceil(offset * 4 / 3) + 1, Math.floor((offset + UNITY_LICENCE_MARK.length) * 4 / 3) - 1);
})];
// The paths gitleaks 8.30.1 leaves out of its scan by default, from the [allowlist] in its
// config/gitleaks.toml, less images and fonts, which this script reads itself. A file on
// one of these paths would ship with no secret scan, so none may ship.
const SCAN_SKIPPED_PATHS = [
  /gitleaks\.toml/,
  /\.(?:docx?|xlsx?|pdf|bin|socket|vsidx|v2|suo|wsuo|dll|pdb|exe|gltf)$/i,
  /go\.(?:mod|sum|work(?:\.sum)?)$/,
  /(?:^|\/)vendor\/(?:modules\.txt$|github\.com|golang\.org\/x|google\.golang\.org|gopkg\.in|istio\.io|k8s\.io|sigs\.k8s\.io|bundle|ruby)/,
  /(?:^|\/)gradlew(?:\.bat)?$/, /(?:^|\/)gradle\.lockfile$/, /(?:^|\/)mvnw(?:\.cmd)?$/, /(?:^|\/)\.mvn\/wrapper\//,
  /(?:^|\/)node_modules(?:\/|$)/, /(?:^|\/)bower_components(?:\/|$)/,
  /(?:^|\/)(?:deno\.lock|npm-shrinkwrap\.json|package-lock\.json|pnpm-lock\.yaml|yarn\.lock)$/i,
  /(?:^|\/)(?:angular|bootstrap|jquery(?:-?ui)?|plotly|swagger-?ui)[a-zA-Z0-9.-]*(?:\.min)?\.js(?:\.map)?$/,
  /(?:^|\/)javascript\.json$/, /(?:^|\/)(?:Pipfile|poetry)\.lock$/,
  /(?:^|\/)(?:v?env|virtualenv)\/lib(?:64)?(?:\/|$)/i,
  /(?:^|\/)(?:lib(?:64)?\/python[23](?:\.\d{1,2})+|python\/[23](?:\.\d{1,2})+\/lib(?:64)?)(?:\/|$)/i,
  /(?:^|\/)[a-z0-9_.]+-[0-9.]+\.dist-info(?:\/|$)/i, /\.gem$/, /verification-metadata\.xml/, /Database\.refactorlog/,
];
const ALLOWED_BINARY = new Set(['.png', '.jpg', '.jpeg', '.gif', '.bmp', '.tif', '.tiff', '.tga', '.psd', '.exr', '.hdr',
  '.ttf', '.otf', '.woff', '.woff2', '.wav', '.ogg', '.mp3', '.aif', '.aiff']);

// The run being checked: which folder, read from where, in which mode.
let ctx;
let failures;
function fail(check, detail) { failures.push(check + ': ' + detail); }

// File walking
// Unity imports no folder whose name ends in ~ or starts with a dot, so neither gets .meta files.
function isHidden(name) { return name.startsWith('.'); }
function isTilde(name) { return name.endsWith('~'); }

// Links are skipped: the file-kind check fails them, and a dangling one cannot be read.
function walk(dir, onFile, onDir) {
  if (!fs.existsSync(dir)) return;
  for (const e of fs.readdirSync(dir, { withFileTypes: true })) {
    if (isHidden(e.name) || e.isSymbolicLink()) continue;
    const p = path.join(dir, e.name);
    if (e.isDirectory()) {
      if (isTilde(e.name)) continue;
      if (onDir) onDir(p, e.name);
      walk(p, onFile, onDir);
    } else {
      onFile(p, e.name);
    }
  }
}

const rel = (p) => path.relative(ctx.root, p).split(SEP).join('/');

function isNeverShip(file) {
  const normalised = file.split(BS).join('/').toLowerCase();
  return NEVER_SHIP.some((entry) => (entry.endsWith('/') ? normalised.startsWith(entry) : normalised === entry));
}

// The paths the content checks look at: all of them in a release tree, and in this
// repository all but the internal-only ones.
const scannedPaths = () => ctx.files.filter((file) => ctx.release || !isNeverShip(file));

const isRegularFile = (file) => fs.lstatSync(path.join(ctx.root, file)).isFile();

// Every file the content checks read, with its lines. A file holding a NUL byte is not
// text: the file-kind check fails it, unless it is an allowed binary, whose readable
// runs are checked instead, because image tools write paths and hosts into metadata.
function textFiles() {
  if (!ctx.textFiles) {
    ctx.textFiles = [];
    for (const file of scannedPaths()) {
      if (!isRegularFile(file)) continue;
      const buf = fs.readFileSync(path.join(ctx.root, file));
      if (!buf.includes(0)) ctx.textFiles.push({ file, lines: buf.toString('utf8').split(/\r?\n/), binary: false });
      else if (isAllowedBinary(file)) ctx.textFiles.push({ file, lines: readableRuns(buf), binary: true });
    }
  }
  return ctx.textFiles;
}

const isAllowedBinary = (file) => ALLOWED_BINARY.has(path.posix.extname(file).toLowerCase());

// The printable runs of eight or more characters in a binary, read as single bytes and
// as UTF-16 (Windows writes an image's author and comment tags that way), at both byte
// alignments. Shorter runs are mostly chance.
function readableRuns(buf) {
  return [...runsOf(buf.toString('latin1')), ...runsOf(buf.toString('utf16le')), ...runsOf(buf.subarray(1).toString('utf16le'))];
}

// A loop, not a regular expression: a flat-coloured image holds printable runs of
// millions of bytes, which overflow the stack of String.match.
function runsOf(text) {
  const runs = [];
  let start = -1;
  for (let i = 0; i <= text.length; i++) {
    const code = i < text.length ? text.charCodeAt(i) : 0;
    const printable = code >= 0x20 && code <= 0x7e;
    if (printable && start < 0) start = i;
    if (!printable && start >= 0) {
      if (i - start >= 8) runs.push(text.slice(start, i));
      start = -1;
    }
  }
  return runs;
}

// 1. Line endings
// Mixed endings make a literal patch over several lines miss text that grep shows.
function checkLineEndings() {
  walk(ctx.pkg, (p, name) => {
    if (!/\.(cs|uss|uxml|json|md|asmdef)$/.test(name)) return;
    const s = fs.readFileSync(p, 'utf8');
    let crlf = 0, lf = 0;
    for (let i = 0; i < s.length; i++) {
      if (s[i] === '\n') { if (i > 0 && s[i - 1] === '\r') crlf++; else lf++; }
    }
    if (crlf > 0 && lf > 0) fail('mixed-line-endings', rel(p) + ' (crlf=' + crlf + ' lf=' + lf + ')');
  });
}

// 2. Trailing whitespace
// Trailing space inside an @"..." literal is real content, so it is skipped.
function verbatimEndState(src) {
  const out = [];
  let inVerb = false, inStr = false, inBlock = false, inChr = false;
  for (const raw of src.split('\n')) {
    const line = raw.replace(/\r$/, '');
    let i = 0;
    while (i < line.length) {
      const c = line[i], c2 = line.substr(i, 2);
      if (inVerb) {
        if (c2 === '""') { i += 2; continue; }
        if (c === '"') { inVerb = false; }
        i++; continue;
      }
      if (inBlock) { if (c2 === '*/') { inBlock = false; i += 2; continue; } i++; continue; }
      if (inStr) { if (c === BS) { i += 2; continue; } if (c === '"') inStr = false; i++; continue; }
      if (inChr) { if (c === BS) { i += 2; continue; } if (c === "'") inChr = false; i++; continue; }
      if (c2 === '//') break;
      if (c2 === '/*') { inBlock = true; i += 2; continue; }
      if (c2 === '@"' || c2 === '$@' || c2 === '@$') {
        const q = line.indexOf('"', i);
        if (q >= 0 && q <= i + 2) { inVerb = true; i = q + 1; continue; }
        i++; continue;
      }
      if (c === '"') { inStr = true; i++; continue; }
      if (c === "'") { inChr = true; i++; continue; }
      i++;
    }
    inStr = false; inChr = false;
    out.push(inVerb);
  }
  return out;
}

function checkTrailingWhitespace() {
  walk(ctx.pkg, (p, name) => {
    if (!/\.(cs|uss|uxml)$/.test(name)) return;
    const src = fs.readFileSync(p, 'utf8');
    const state = verbatimEndState(src);
    src.split('\n').forEach((line, k) => {
      if (!/[ \t]+$/.test(line.replace(/\r$/, ''))) return;
      if (state[k]) return;
      fail('trailing-whitespace', rel(p) + ':' + (k + 1));
    });
  });
}

// 3. Tabs in C#
function checkNoTabIndent() {
  walk(ctx.pkg, (p, name) => {
    if (!name.endsWith('.cs')) return;
    const src = fs.readFileSync(p, 'utf8');
    src.split('\n').forEach((line, k) => {
      if (/^\t/.test(line)) fail('tab-indent', rel(p) + ':' + (k + 1));
    });
  });
}

// 4. Unity .meta coverage
// An asset with no .meta gets a new GUID in every consuming project, which breaks each reference
// to it. Unity also needs a .meta for each directory, and never deletes a .meta whose asset is gone.
function checkMetaCoverage() {
  walk(ctx.pkg,
    (p, name) => {
      if (name.endsWith('.meta')) return;
      if (!fs.existsSync(p + '.meta')) fail('missing-meta', rel(p));
    },
    (p) => {
      if (!fs.existsSync(p + '.meta')) fail('missing-meta', rel(p) + ' (directory)');
    });
  // package root itself needs no .meta; orphan check:
  walk(ctx.pkg, (p, name) => {
    if (!name.endsWith('.meta')) return;
    const asset = p.slice(0, -'.meta'.length);
    if (!fs.existsSync(asset)) fail('orphan-meta', rel(p));
  });
}

// 5. package.json shape
function checkPackageJson() {
  const p = path.join(ctx.pkg, 'package.json');
  let json;
  try { json = JSON.parse(fs.readFileSync(p, 'utf8')); }
  catch (e) { fail('package-json', 'does not parse: ' + e.message); return; }
  if (!json || typeof json !== 'object' || Array.isArray(json)) { fail('package-json', 'is not a JSON object'); return; }
  for (const key of ['name', 'version', 'displayName', 'description', 'unity', 'unityRelease']) {
    if (!json[key]) fail('package-json', 'missing required field: ' + key);
  }
  if (json.name !== PACKAGE) fail('package-json', 'unexpected name: ' + json.name);
  if (!/^\d+\.\d+\.\d+/.test(json.version || '')) fail('package-json', 'version not semver: ' + json.version);
  // Every registered sample must exist, or Package Manager shows a broken entry.
  if (json.samples !== undefined && !Array.isArray(json.samples)) { fail('package-json', 'samples is not a list'); return; }
  for (const s of json.samples || []) {
    if (!s || typeof s.path !== 'string') fail('package-json', 'a sample has no path: ' + JSON.stringify(s));
    else if (!fs.existsSync(path.join(ctx.pkg, s.path))) fail('package-json', 'sample path missing: ' + s.path);
  }
}

// ── 6. license headers ────────────────────────────────────────────────────────
// Every source file carries the header in ci/license-header.txt. The rules, and the
// fixer, live in ci/license-headers.js; this only reports, so CI never rewrites anything.
function checkLicenseHeaders() {
  let headers;
  try { headers = headerRules.loadHeaders(ctx.configRoot); }
  catch (e) { fail('license-header', e.message); return; }
  const excluded = headerRules.loadExcludes(ctx.configRoot);
  for (const file of ctx.files) {
    if (!headerRules.isSourceFile(file) || excluded(file) || !isRegularFile(file)) continue;
    const r = headerRules.classifyFile(ctx.root, file, headers);
    if (r.state === 'ok') continue;
    fail('license-header', file + (r.line ? ':' + r.line : '') + ' (' + headerRules.LABELS[r.state][0]
      + '; fix with: node ci/license-headers.js)');
  }
}

// 7. No NUL bytes in text files
// Git treats a file holding a raw NUL as binary, so none of its diffs show. This walk also enters
// tilde folders, because Skills~ is text we ship.
function checkNoNulBytes() {
  if (!fs.existsSync(ctx.pkg)) return; // checkPackageJson reports a missing package
  (function scan(dir) {
    for (const e of fs.readdirSync(dir, { withFileTypes: true })) {
      if (isHidden(e.name) || e.isSymbolicLink()) continue;
      const p = path.join(dir, e.name);
      if (e.isDirectory()) { scan(p); continue; }
      if (!/\.(cs|uss|uxml|json|md|asmdef|txt|toml|yml|yaml)$/.test(e.name)) continue;
      const b = fs.readFileSync(p);
      for (let i = b.indexOf(0); i >= 0; i = b.indexOf(0, i + 1)) {
        const line = b.subarray(0, i).toString('latin1').split('\n').length;
        fail('nul-byte', rel(p) + ':' + line + ' (write "\\0" in source instead)');
      }
    }
  })(ctx.pkg);
}

// ── 8. the README installs the current version ──────────────────────────────
// The install line pins a release tag, and nothing else ties a version bump to it. A stale
// pin installs an older release, or fails outright when no tag of that name exists.
const README_PIN = new RegExp('\\.git\\?path=/' + PACKAGE.replace(/\./g, '\\.') + '#v([0-9A-Za-z.+-]+)', 'g');
function checkReadmePin() {
  const readme = path.join(ctx.root, 'README.md');
  if (!fs.existsSync(readme) || !fs.statSync(readme).isFile()) return;
  let version;
  try { version = JSON.parse(fs.readFileSync(path.join(ctx.pkg, 'package.json'), 'utf8')).version; }
  catch { return; } // checkPackageJson reports that
  for (const [index, line] of fs.readFileSync(readme, 'utf8').split(/\r?\n/).entries()) {
    for (const pin of line.matchAll(README_PIN)) {
      if (pin[1] !== version) fail('readme-pin', 'README.md:' + (index + 1) + ' installs v' + pin[1] + ', but package.json is ' + version);
    }
  }
}

// ── 9. only text files and allowed binaries ─────────────────────────────────
// A link is never followed by these checks or by the secret scanner, but copying the
// tree into the public clone turns it into the file it points at. A git submodule
// entry is a folder, not a file.
function checkFileKinds() {
  for (const file of ctx.files) {
    const stat = fs.lstatSync(path.join(ctx.root, file));
    if (stat.isSymbolicLink()) { fail('file-kind', file + ' is a link; copy what it points at instead'); continue; }
    if (!stat.isFile()) { fail('file-kind', file + ' is not a file (a submodule?)'); continue; }
    // gitleaks reads these from the folder it scans, so one could switch the scan off.
    if (/^\.gitleaks/i.test(path.posix.basename(file))) { fail('file-kind', file + ' changes the secret scan; excuse a line with gitleaks:allow instead'); continue; }
    if (SCAN_SKIPPED_PATHS.some((skipped) => skipped.test(file))) { fail('file-kind', file + ' is a path the secret scan skips'); continue; }
    // A Unity licence or activation file carries the seat's serial and signature.
    if (/\.(ulf|alf)$/i.test(file)) { fail('file-kind', file + ' is a Unity licence file'); continue; }
    if (isAllowedBinary(file)) continue;
    const buf = fs.readFileSync(path.join(ctx.root, file));
    if (buf.includes(0)) fail('file-kind', file + ' holds a NUL byte: a binary of a type that may not ship (see ALLOWED_BINARY), or text not saved as UTF-8');
    else if (UNITY_LICENCE_MARKS.some((mark) => buf.includes(mark))) fail('file-kind', file + ' holds Unity licence data');
  }
}

// ── 10. git archive exports every file ────────────────────────────────────────
// RELEASING.md exports the public clone with git archive, which leaves out any path a
// .gitattributes marks export-ignore. Such a path would ship without being checked.
function checkArchiveAttributes() {
  for (const { file, lines } of textFiles()) {
    if (path.posix.basename(file) !== '.gitattributes') continue;
    lines.forEach((line, k) => {
      if (/\bexport-(ignore|subst)\b/.test(line)) fail('archive', file + ':' + (k + 1) + '  ' + line.trim());
    });
  }
}

// ── exceptions ────────────────────────────────────────────────────────────────
// An exception excuses one hit of one check: its file is that path, the line holds the
// exception's text, and the matched text lies within it. An exception that excuses
// nothing fails the run, so a stale one cannot carry unchecked text.
function parsePublicExceptions(lines) {
  const out = [];
  lines.forEach((line, k) => {
    const trimmed = line.trim();
    if (!trimmed || trimmed.startsWith('#')) return;
    const parts = trimmed.split('|').map((part) => part.trim());
    if (parts.length !== 4 || parts.some((part) => !part)) {
      fail('exceptions', PUBLIC_EXCEPTIONS + ':' + (k + 1) + ' is not "path | check | text | reason"');
      return;
    }
    out.push({ source: PUBLIC_EXCEPTIONS + ':' + (k + 1), file: parts[0], check: parts[1], text: parts[2], used: false });
  });
  return out;
}

function parsePrivateExceptions(lines) {
  const out = [];
  lines.forEach((line, k) => {
    const trimmed = line.trim();
    if (!trimmed.startsWith('!')) return;
    const parts = trimmed.slice(1).split('|').map((part) => part.trim());
    if (parts.length !== 3 || parts.some((part) => !part)) {
      fail('exceptions', INTERNAL_TERMS + ':' + (k + 1) + ' is not "!path | text | reason"');
      return;
    }
    out.push({ source: INTERNAL_TERMS + ':' + (k + 1), file: parts[0], check: 'internal-names', text: parts[1], used: false });
  });
  return out;
}

function readConfigLines(file) {
  const p = path.join(ctx.configRoot, file);
  return fs.existsSync(p) ? fs.readFileSync(p, 'utf8').split(/\r?\n/) : null;
}

// The line is the text as read and, where it held escapes, decoded as well, so an
// exception written either way matches.
function findException(check, file, line, matched) {
  const exception = ctx.exceptions.find((e) => e.check === check && e.file === file && line.includes(e.text)
    && (e.text.includes(matched) || decodedText(e.text).includes(matched)));
  if (exception) exception.used = true;
  return exception;
}

const decodedText = (text) => text.replace(/%40/gi, '@').replace(/%5c/gi, BS).replace(/%2f/gi, '/').replace(/%3a/gi, ':')
  .replace(/\\\//g, '/').replace(/\\u([0-9a-fA-F]{4})/g, (_, hex) => String.fromCharCode(parseInt(hex, 16)));

// Reports every match of each pattern in every scanned path and text line, unless an
// exception covers it. The public exceptions file is read only in its reason column,
// because its text column holds exactly what the public checks would flag.
//
// Compressed pixels and font tables hold random printable bytes, so in a binary a
// pattern marked notInBinary is skipped, and a match shorter than four characters
// counts as chance.
function scan(check, patterns, { wholeExceptionsFile = false, decode = (line) => line } = {}) {
  const report = (file, where, text, binary) => {
    const reported = new Set();
    for (const { name, regex, accept, applies, notInBinary } of patterns) {
      if ((applies && !applies(text)) || (binary && notInBinary)) continue;
      for (const match of text.matchAll(regex)) {
        if (accept && accept(match)) continue;
        if (binary && match[0].length < 4) continue;
        if (findException(check, file, text, match[0])) continue;
        const hit = name + '  ' + match[0];
        if (!reported.has(hit)) fail(check, where + '  ' + hit);
        reported.add(hit);
      }
    }
  };
  for (const file of scannedPaths()) report(file, file + ' (path)', decode(file), false);
  for (const { file, lines, binary } of textFiles()) {
    lines.forEach((line, k) => {
      const text = !wholeExceptionsFile && file === PUBLIC_EXCEPTIONS ? reasonColumn(line) : decode(line);
      report(file, file + ':' + (k + 1), text, binary);
    });
  }
}

function reasonColumn(line) {
  if (line.trim().startsWith('#')) return line;
  const parts = line.split('|');
  return parts.length === 4 ? parts[3] : line;
}

function checkExceptionsUsed() {
  for (const e of ctx.exceptions) if (!e.used) fail('exceptions', e.source + ' excuses nothing; remove it');
}

// ── 11. no internal hostnames or addresses ───────────────────────────────────
// Private and link-local ranges (RFC 1918, 6598, 3927, 4193, 4291). Loopback and the
// documentation ranges stay allowed: the server listens on loopback.
const PRIVATE_IPV4 = [[10, 0, 8], [172, 16, 12], [192, 168, 16], [100, 64, 10], [169, 254, 16]];
const INTERNAL_HOST_SUFFIXES = ['internal', 'flycast', 'fly.dev', 'home.arpa', 'local', 'localdomain', 'lan', 'corp', 'intranet'];
const RESERVED_EMAIL_DOMAIN = /(^|\.)(example\.(com|net|org)|example|test|invalid|localhost)$/i;
// Domains people write in an example address.
const PLACEHOLDER_EMAIL_DOMAIN = /^(domain|company|yourcompany|yourdomain)\.com$/i;
// "Icon@2x.png" and Mecanim's "Hero@Run.fbx" are file names, not addresses.
const FILE_EXTENSIONS = new Set(['png', 'jpg', 'jpeg', 'gif', 'svg', 'psd', 'tga', 'webp', 'cs', 'js', 'json', 'md', 'txt',
  'asset', 'prefab', 'unity', 'mat', 'fbx', 'obj', 'blend', 'anim', 'controller', 'wav', 'ogg', 'mp3']);
// Host names that Docker and similar tools define the same way on every machine.
const PUBLIC_INTERNAL_HOSTS = new Set(['host.docker.internal', 'gateway.docker.internal']);
// Folder names that stand for "some user" in an example path.
const PLACEHOLDER_USERS = new Set(['you', 'user', 'username', 'name', 'me', 'example', 'public', 'default', 'shared',
  'runner', 'runneradmin', 'ubuntu', 'vscode', 'node', '%username%', '$user', '${user}', '$env:username']);
// Topics a to-do is often tagged with, which name no person.
const TODO_TOPICS = new Set(['perf', 'performance', 'refactor', 'cleanup', 'security', 'test', 'tests', 'bug', 'ux', 'ui',
  'docs', 'api', 'compat', 'later', 'next', 'future', 'release', 'windows', 'macos', 'mac', 'linux', 'ios', 'android',
  'webgl', 'mobile', 'console', 'unity', 'urp', 'hdrp', 'editor', 'runtime', 'ci', 'physics', 'netcode', 'network',
  'input', 'audio', 'rendering', 'graphics', 'animation', 'ai', 'optional', 'someday', 'workaround', 'hack', 'temp']);
// The second folder of a web route ("/home/index", "/users/active"), not a person.
const ROUTE_WORDS = new Set(['index', 'active', 'list', 'new', 'edit', 'search', 'login', 'logout', 'profile', 'settings',
  'about', 'page', 'view', 'details', 'create', 'delete', 'update', 'all', 'me', 'self', 'current']);
// The first folder of a drive path that holds someone's own work.
const WORKSPACE_ROOTS = 'github|gitlab|projects|repos|source|src|dev|work|workspace|code';

function isPrivateIpv4(octets) {
  if (octets.some((o) => o > 255)) return false;
  const value = ((octets[0] << 24) >>> 0) + (octets[1] << 16) + (octets[2] << 8) + octets[3];
  return PRIVATE_IPV4.some(([a, b, bits]) => {
    const base = ((a << 24) >>> 0) + (b << 16);
    const mask = (~0 << (32 - bits)) >>> 0;
    return ((value & mask) >>> 0) === base;
  });
}

// A path into a user folder or a workspace folder. Windows writes it "C:\Users\you" (or
// "C%3A/…" in a file URL); Git Bash "/c/Users/you"; WSL "/mnt/c/Users/you". Group 1 is
// the user folder's name, so a placeholder such as "you" can pass.
function drivePathPattern() {
  const slash = '[' + BS + BS + '/]+';
  const name = '([^' + BS + BS + '/' + BS + 's"\'<>`*|]+)';
  const drive = '(?:(?<![a-z])[a-z](?::|%3a)|%systemdrive%|(?<![' + BS + 'w.~])(?:/mnt)?/[a-z](?=/))';
  return new RegExp(drive + slash + '(?:users' + slash + name + '|(?:' + WORKSPACE_ROOTS + ')(?![' + BS + 'w-]))', 'gi');
}

// "you", "YOUR_USERNAME", "your.name", "<name>", "{user}", "[username]" and the like.
// A real name may start with "your" (Youri), so only "your" plus a separator, "name" or
// "user" counts.
const isPlaceholderUser = (name) => PLACEHOLDER_USERS.has(name.toLowerCase()) || /^(your([._-]|name|user)|[<{[])/i.test(name);

// A range written as a network address and its prefix ("10.0.0.0/8") names a class, not
// a host: every bit after the prefix is zero.
function isRange(match, octets) {
  const prefix = /^\/(\d{1,2})(?!\d)/.exec(match.input.slice(match.index + match[0].length));
  if (!prefix || Number(prefix[1]) > 32) return false;
  const value = ((octets[0] << 24) >>> 0) + (octets[1] << 16) + (octets[2] << 8) + octets[3];
  const hostBits = Number(prefix[1]) === 0 ? value : (value << Number(prefix[1])) >>> 0;
  return hostBits === 0;
}

// An assembly version such as "Version=10.0.0.0" or AssemblyVersion("10.0.0.0") looks
// like an address.
const isVersion = (match) => /version\s*[=:(>]?\s*["']?$/i.test(match.input.slice(0, match.index));

function isPublicEmail(local, domain) {
  if (RESERVED_EMAIL_DOMAIN.test(domain) || PLACEHOLDER_EMAIL_DOMAIN.test(domain)) return true;
  // "Tool@2x.png.meta" is the .meta file beside an icon.
  if (FILE_EXTENSIONS.has(domain.replace(/\.meta$/i, '').split('.').pop().toLowerCase())) return true;
  if (/^(git|noreply)$/i.test(local) && /^(github\.com|gitlab\.com|bitbucket\.org)$/i.test(domain)) return true;
  // Every users.noreply.github.com address names a GitHub account.
  return /(^|\.)noreply\.github\.com$/i.test(domain) && !/users\.noreply/i.test(domain);
}

// An upper-case host suffix in code is usually a member ("Visibility.Internal"), so it
// counts only where a host is written: after "//" or "@", before ":port" or "/", or in
// a name written all in capitals. A suffix followed by a file extension
// ("settings.local.json") names a file.
function isNotHost(match) {
  const after = match.input.slice(match.index + match[0].length);
  if (/^\.[a-z]/i.test(after)) return true;
  const host = match[0].toLowerCase();
  if (PUBLIC_INTERNAL_HOSTS.has(host) || host.endsWith('.svc.cluster.local')) return true;
  // A reverse-domain name such as an assembly ("com.vendor.tool.internal") is no host.
  if (/^(com|org|net|unity)\./.test(host)) return true;
  if (match[2] === match[2].toLowerCase() || match[0] === match[0].toUpperCase()) return false;
  const before = match.input.slice(0, match.index);
  return !(/(\/\/|@)$/.test(before) || /^(:\d|\/)/.test(after));
}

function addressPatterns() {
  const label = '[\\p{L}\\p{N}_][\\p{L}\\p{N}_-]*';
  const suffixes = INTERNAL_HOST_SUFFIXES.map((s) => s.replace('.', '\\.')).join('|');
  const todo = ['TO' + 'DO', 'FIX' + 'ME', 'XXX', 'HACK'].join('|');
  return [
    { name: 'private IPv4 address', regex: /(?<![\d.])(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})(?!\d|\.\d)/g,
      accept: (m) => {
        const octets = m.slice(1, 5).map(Number);
        return !isPrivateIpv4(octets) || isRange(m, octets) || isVersion(m);
      } },
    { name: 'private IPv6 address', regex: /(?<![0-9a-f:])(f[cd][0-9a-f]{2}|fe[89ab][0-9a-f]):[0-9a-f]{0,4}:(?!\/\d)/gi },
    { name: 'private IPv6 address', regex: /::ffff:([0-9a-f]{1,4}):([0-9a-f]{1,4})(?![0-9a-f:])/gi,
      accept: (m) => {
        const high = parseInt(m[1], 16), low = parseInt(m[2], 16);
        return !isPrivateIpv4([high >> 8, high & 255, low >> 8, low & 255]);
      } },
    { name: 'internal host', regex: new RegExp('(?<![\\p{L}\\p{N}_.-])(' + label + '(?:\\.' + label + ')*)\\.(' + suffixes + ')(?![\\p{L}\\p{N}_-])', 'giu'),
      accept: isNotHost },
    { name: 'local path', regex: drivePathPattern(), accept: (m) => m[1] !== undefined && isPlaceholderUser(m[1]) },
    // A network share, written plain or with its backslashes escaped in a string,
    // WSL's "\\wsl$\" included.
    { name: 'local path', regex: /(?<![\w\\])(?:\\\\([a-z][\w.$-]+)\\(?!\\)|\\\\\\\\([a-z][\w.$-]+)\\\\(?!\\))[\w$][\w$.-]+/gi },
    // A home folder, also in "file:///Users/you" or after "$PATH:". Directly after a drive
    // ("C:/Users", "/c/Users") the drive pattern reports it instead.
    { name: 'local path', regex: /(?<![\w.~]|(?<!\w)[a-z]:|(?<!\w)\/[a-z])\/(home|users)\/([^\/\s"'<>`*|)\]},;]+)(?=[\/\s"'`)\]},;:]|$)/gi,
      accept: (m) => isPlaceholderUser(m[2]) || ROUTE_WORDS.has(m[2].toLowerCase()) },
    { name: 'email address', regex: /(?<![\w.%+-])([A-Za-z0-9._%+-]{1,64})@((?:[A-Za-z0-9-]+\.)+[A-Za-z]{2,})\b/g,
      applies: (text) => text.includes('@'), accept: (m) => isPublicEmail(m[1], m[2]), notInBinary: true },
    // A to-do that names a person: the marker in capitals, then one word of two or more
    // letters, no digits, so an issue key ("UUM-1234"), a "new Todo(title)" call, plain
    // words in brackets and a topic such as "(perf)" pass.
    { name: 'named to-do', regex: new RegExp('\\b(' + todo + ')\\s*\\(\\s*@?([A-Za-z][A-Za-z._-]+)\\s*\\)', 'g'),
      accept: (m) => TODO_TOPICS.has(m[2].toLowerCase()), notInBinary: true },
  ];
}

// URL encoding ("%40", "%5C"), \u escapes and JSON's "\/" hide the characters the
// patterns look for, so each line is also read decoded.
function decodeEscapes(line) {
  if (!/%(40|5c|2f|3a)|\\u[0-9a-f]{4}|\\\//i.test(line)) return line;
  const decoded = decodedText(line);
  return decoded === line ? line : line + '\n' + decoded;
}

function checkInternalAddresses() {
  scan('internal-address', addressPatterns(), { decode: decodeEscapes });
}

// ── 12. no secrets the secret scanner misses ──────────────────────────────────
// gitleaks finds tokens with a known shape. A Unity seat serial, a password on a command
// line, credentials in a URL and a bearer token have none, and it misses them.
// A value written as a variable, a secret reference or a placeholder passes.
const isPlaceholderValue = (value) => /^["']?([$%<{[*]|\.\.\.|x{3,}|your|password|secret|token|changeme)/i.test(value);

function secretPatterns() {
  return [
    { name: 'Unity serial', regex: /\b[A-Z0-9]{2}(?:-[A-Z0-9]{4}){5}\b/g,
      accept: (m) => (m[0].match(/-X{4}/g) || []).length >= 3 },
    { name: 'password on a command line', regex: /(?<![\w-])-{1,2}(?:password|passwd|pwd)[\s=]+("[^"]*"|'[^']*'|[^\s"'`]+)/gi,
      accept: (m) => isPlaceholderValue(m[1]) },
    { name: 'credentials in a URL', regex: /\b[a-z][a-z0-9+.-]*:\/\/[^\/\s:@"']+:([^\/\s@"']+)@/gi,
      accept: (m) => isPlaceholderValue(m[1]) },
    { name: 'bearer token', regex: /\bBearer\s+([A-Za-z0-9._~+\/-]{20,}=*)/g },
  ].map((pattern) => ({ ...pattern, notInBinary: true }));
}

function checkSecrets() {
  scan('secret', secretPatterns(), { decode: decodeEscapes });
}

// ── 13. no internal names ─────────────────────────────────────────────────────
// The names live in ci/internal-terms.txt, which never ships, because publishing them
// would publish the names they guard. Its "!path | text | reason" lines excuse a hit
// for the same reason. The public repository has no such file and skips this check.
function loadInternalTerms(lines) {
  const patterns = [];
  lines.forEach((line, k) => {
    const term = line.trim();
    if (!term || term.startsWith('#') || term.startsWith('!')) return;
    // "name   # note" would compile, and then never match.
    if (/\s#/.test(term)) { fail('internal-names', INTERNAL_TERMS + ':' + (k + 1) + ' holds a comment after the pattern; put it on its own line'); return; }
    let regex;
    try { regex = new RegExp(term, 'gi'); }
    catch (e) { fail('internal-names', INTERNAL_TERMS + ':' + (k + 1) + ' is not a valid pattern: ' + e.message); return; }
    if (new RegExp(term, 'i').test('')) { fail('internal-names', INTERNAL_TERMS + ':' + (k + 1) + ' matches empty text'); return; }
    patterns.push({ name: 'internal name', regex });
  });
  return patterns;
}

function checkInternalNames() {
  const lines = readConfigLines(INTERNAL_TERMS);
  const patterns = loadInternalTerms(lines || []);
  if (!patterns.length) {
    const internalRepository = ctx.files.some(isNeverShip);
    if (ctx.release || internalRepository) fail('internal-names', INTERNAL_TERMS + ' is missing or holds no pattern');
    else ctx.notes.push('internal names skipped: no ' + INTERNAL_TERMS + ' here');
    return;
  }
  scan('internal-names', patterns, { wholeExceptionsFile: true, decode: decodeEscapes });
}

// ── 14. the chosen product name throughout ───────────────────────────────────
// The retired name is spelled in parts, so this file does not match itself.
// - Joined and starting with a capital, it is caught inside longer names, acronyms
//   included: "GetAny…", "IAny…Tool", "MCPAny…Server", "…Bridge.cs", all capitals. Not
//   where a lower-case letter carries the word on ("…pad", "…play", "…r"), not before
//   "Object", and not as the tail of "COMPANY" or "MANY".
// - Starting lower-case at the start of a word or after an escape such as "\n", it is
//   caught all lower-case, joined to more ("__any…verify", "any…mcp"), unless a word
//   carries it on ("…pad", "…play", "…object"); and as lower-case "any" joined to "Game"
//   standing alone. With a capital after it ("anyGameObject", "anyGameView") it reads as
//   "any" plus a Unity name and passes.
// - Spaced, only as the old product name followed by "MCP", since "Any Game" is a
//   heading people write.
const RETIRED = ['Any', 'Game'];
// Case is spelled out letter by letter, so the look-behind can still tell "I" from "m".
const anyCase = (word) => word.split('').map((c) => '[' + c.toUpperCase() + c.toLowerCase() + ']').join('');
const WORD_START = '(?<=^|[^A-Za-z]|' + BS + BS + '[nrt])';
const RETIRED_LOWER = RETIRED[0].toLowerCase() + '[_-]?' + RETIRED[1].toLowerCase();
const RETIRED_NAMES = [
  new RegExp('(?<!COMP|M)A' + anyCase(RETIRED[0]).slice(4) + '[_-]?' + anyCase(RETIRED[1]) + '(?![a-z]|[Oo]bject|OBJECT)', 'g'),
  new RegExp(WORD_START + RETIRED_LOWER + '(?!pad|play|object|s?(?![a-z]))(?=[a-z])', 'g'),
  new RegExp(WORD_START + RETIRED_LOWER + 's?(?![a-z])', 'g'),
  new RegExp(WORD_START + RETIRED[0].toLowerCase() + RETIRED[1] + '(?![A-Za-z])', 'g'),
  new RegExp('\\b(' + RETIRED.join(' ') + '|' + RETIRED.join(' ').toUpperCase() + ')\\s+MCP\\b', 'g'),
];

function checkProductName() {
  try {
    const json = JSON.parse(fs.readFileSync(path.join(ctx.pkg, 'package.json'), 'utf8'));
    if (json.displayName !== PRODUCT_NAME) fail('product-name', 'package.json displayName is "' + json.displayName + '", not "' + PRODUCT_NAME + '"');
  } catch { /* checkPackageJson reports that */ }
  scan('product-name', RETIRED_NAMES.map((regex) => ({ name: 'retired name', regex })));
}

// ── release mode: checks that only make sense on the built public tree ────────
function checkNoGitHistory() {
  (function walkAll(dir) {
    for (const e of fs.readdirSync(dir, { withFileTypes: true })) {
      const p = path.join(dir, e.name);
      if (/^\.git(modules)?$/i.test(e.name)) { fail('git-history', rel(p)); continue; }
      if (e.isDirectory()) walkAll(p);
    }
  })(ctx.root);
}

function checkNeverShipAbsent() {
  for (const file of ctx.files) if (isNeverShip(file)) fail('never-ship', file);
}

function checkRootLicence() {
  const rootCopy = path.join(ctx.root, 'LICENSE.md');
  const packageCopy = path.join(ctx.pkg, 'LICENSE.md');
  if (!fs.existsSync(rootCopy)) { fail('licence-file', 'LICENSE.md is missing at the tree root'); return; }
  if (!fs.existsSync(packageCopy)) { fail('licence-file', PACKAGE + '/LICENSE.md is missing'); return; }
  if (!fs.readFileSync(rootCopy).equals(fs.readFileSync(packageCopy))) fail('licence-file', 'LICENSE.md differs from ' + PACKAGE + '/LICENSE.md');
}

// The public repository's CI runs the tree's own copy of this script, so it has to
// pass there too: with no internal terms, and only the exceptions that ship.
function checkTreeOwnHygiene() {
  const own = path.join(ctx.root, 'ci', 'hygiene.js');
  if (!fs.existsSync(own)) { fail('tree-hygiene', 'ci/hygiene.js is missing from the tree'); return; }
  const run = spawnSync(process.execPath, [own], { cwd: ctx.root, encoding: 'utf8', timeout: 10 * 60 * 1000 });
  if (run.status === 0) return;
  const output = ((run.stdout || '') + (run.stderr || '')).split(/\r?\n/).filter((line) => line.trim() && !line.startsWith('PASS'));
  fail('tree-hygiene', 'the tree\'s own ci/hygiene.js fails' + (run.error ? ' (' + run.error.message + ')' : '') + ':\n    '
    + output.slice(0, 20).join('\n    ') + (output.length > 20 ? '\n    ... and ' + (output.length - 20) + ' more lines' : ''));
}

// ── run ───────────────────────────────────────────────────────────────────────
const CHECKS = [
  ['line endings', checkLineEndings],
  ['trailing whitespace', checkTrailingWhitespace],
  ['tab indentation', checkNoTabIndent],
  ['Unity .meta coverage', checkMetaCoverage],
  ['package.json shape', checkPackageJson],
  ['licence header on every source file', checkLicenseHeaders],
  ['no NUL bytes', checkNoNulBytes],
  ['the README installs the current version', checkReadmePin],
  ['only text files and allowed binaries', checkFileKinds],
  ['git archive exports every file', checkArchiveAttributes],
  ['no internal hostnames or addresses', checkInternalAddresses],
  ['no secrets the secret scanner misses', checkSecrets],
  ['no internal names', checkInternalNames],
  ['the chosen product name throughout', checkProductName],
];

const RELEASE_CHECKS = [
  ['no git history', checkNoGitHistory],
  ['no internal-only files', checkNeverShipAbsent],
  ['LICENSE.md at the root', checkRootLicence],
  ['the tree passes its own hygiene check', checkTreeOwnHygiene],
];

// Runs every check on root and returns what each found. configRoot holds the header
// template, the internal terms and the exceptions; it is this repository unless a
// test passes another.
function runChecks({ root = REPO, configRoot = REPO, release = false } = {}) {
  ctx = { root, configRoot, release, pkg: path.join(root, PACKAGE), files: headerRules.listFiles(root), notes: [] };
  failures = [];
  const results = [];
  const run = (label, check) => {
    const before = failures.length;
    check();
    results.push({ label, failures: failures.slice(before) });
  };
  run('exceptions are well formed', () => {
    ctx.exceptions = [
      ...parsePublicExceptions(readConfigLines(PUBLIC_EXCEPTIONS) || []),
      ...parsePrivateExceptions(readConfigLines(INTERNAL_TERMS) || []),
    ];
  });
  for (const [label, check] of release ? [...CHECKS, ...RELEASE_CHECKS] : CHECKS) run(label, check);
  run('every exception is used', checkExceptionsUsed);
  return { results, notes: ctx.notes };
}

const USAGE = 'usage: node ci/hygiene.js [--release <tree>]';

function parseArgs(args) {
  if (args.length === 0) return { root: REPO, release: false };
  if (args.length === 2 && args[0] === '--release') return { root: path.resolve(args[1]), release: true };
  return null;
}

function main(args) {
  const options = parseArgs(args);
  if (!options) { console.error(USAGE); return 2; }
  if (!fs.existsSync(options.root) || !fs.statSync(options.root).isDirectory()) {
    console.error('not a folder: ' + options.root + '\n' + USAGE);
    return 2;
  }
  console.log('Checking ' + options.root + (options.release ? ' as a release tree' : '') + '\n');
  const { results, notes } = runChecks(options);
  for (const { label, failures: found } of results) {
    console.log((found.length ? 'FAIL  ' : 'PASS  ') + label + (found.length ? '  (' + found.length + ')' : ''));
  }
  for (const note of notes) console.log('NOTE  ' + note);
  const all = results.flatMap((r) => r.failures);
  if (all.length) {
    console.log('\n' + all.length + ' failure(s):');
    const shown = all.slice(0, 60);
    for (const f of shown) console.log('  ' + f);
    if (all.length > shown.length) console.log('  ... and ' + (all.length - shown.length) + ' more');
    return 1;
  }
  console.log('\nAll hygiene checks passed.');
  return 0;
}

module.exports = { runChecks, NEVER_SHIP };

if (require.main === module) process.exit(main(process.argv.slice(2)));
