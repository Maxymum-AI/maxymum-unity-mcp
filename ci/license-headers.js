#!/usr/bin/env node
// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

/*
 * Header upkeep for every source file: C#, JavaScript, shader, PowerShell, shell and
 * batch files, and every git hook. MARKERS below is the list.
 *
 * The header text lives in ci/license-header.txt and nowhere else, written with //.
 * A PowerShell or shell file gets the same lines with #, a batch file with @REM. Every
 * EARLIER wording is read back from that file's own git history, which is what lets a
 * header change roll out by replacing the old header instead of stacking a new one.
 *
 *   node ci/license-headers.js            add or update headers in place
 *   node ci/license-headers.js --check    report only, exit 1 if anything would change
 *   node ci/license-headers.js --staged   pre-commit mode, see .githooks/pre-commit
 *   node ci/license-headers.js --all      list every file in the report
 *
 * Per file, looking only at the comments above the first line of code:
 *   1. it starts with the current header   -> left alone (exactly one blank line after it)
 *   2. it starts with an earlier header    -> replaced by the current one
 *   3. it mentions a copyright or licence
 *      but matches no known header         -> NOT touched; reported for a person to look at
 *   4. anything else                       -> the header is added at the very top
 * A "#!" first line stays first, and the header goes directly below it. A header is
 * only ever ADDED once rule 3 has established there is none already, and a file
 * holding a known header, or any other copyright notice, anywhere but the top is
 * reported rather than fixed. So running this twice, or from two hooks, can never
 * leave a file with two headers.
 *
 * Each file keeps its BOM and its line endings. A file that is not valid UTF-8, holds a
 * NUL byte, or mixes CRLF and LF is reported and never written, because a wrong decode
 * would corrupt it in a way no diff shows.
 *
 * No dependencies: Node's standard library and git.
 */
'use strict';
const fs = require('fs');
const path = require('path');
const { execFileSync } = require('child_process');

const REPO = path.resolve(__dirname, '..');
const TEMPLATE = 'ci/license-header.txt';
const EXCLUDE = 'ci/license-header-exclude.txt';
const HOOKS = '.githooks/';
const BOM = Buffer.from([0xef, 0xbb, 0xbf]);

// The comment marker each kind of source file takes, by lower-case extension. @REM
// rather than REM, so a batch file does not echo its own header before "@echo off".
const MARKERS = {
  '.cs': '//', '.js': '//', '.mjs': '//', '.cjs': '//', '.ts': '//', '.tsx': '//',
  '.shader': '//', '.hlsl': '//', '.cginc': '//', '.compute': '//',
  '.ps1': '#', '.psm1': '#', '.psd1': '#', '.sh': '#', '.py': '#',
  '.bat': '@REM', '.cmd': '@REM',
};

// Wording that makes a leading comment look like SOMEONE's licence notice, such as a
// vendor's grant that names no copyright. Broad on purpose: a false positive costs a
// look by hand, a false negative stamps our header over someone else's code.
const LICENCE_WORDS = /copyright|licen[cs]|spdx|all rights reserved|©|\(c\)\s*\d/i;

// A signed PowerShell script; any edit, a header included, breaks the signature.
const SIGNATURE = /^#\s*SIG\s*#\s*Begin signature block/m;

// A copyright notice or licence grant on a comment line: a copyright with a year, an
// SPDX line, or wording that grants a licence. Found anywhere below the top, it means the
// file already carries someone's notice, so nothing is added. A comment that only talks
// about licences ("shows the copyright sign") does not count.
const NOTICE = /copyright\s*(©|\(c\))?\s*\d{4}|spdx-license-identifier\s*:|all rights reserved|licensed (to|under)|licen[cs]es? this file/i;
const COMMENT_START = /^(\/\/|\/\*|\*|#|<#|@?rem\b|::)/i;

// ── git ───────────────────────────────────────────────────────────────────────
function git(root, args, asBuffer) {
  return execFileSync('git', args, {
    cwd: root,
    encoding: asBuffer ? 'buffer' : 'utf8',
    stdio: ['ignore', 'pipe', 'ignore'],
    maxBuffer: 64 * 1024 * 1024,
  });
}

function gitList(root, args) {
  try { return git(root, args).split('\0').map((s) => s.trim()).filter(Boolean); }
  catch { return []; }
}

// The header
function parseTemplate(text) {
  const lines = text.replace(/^﻿/, '').split(/\r?\n/).map((l) => l.trimEnd());
  while (lines.length && lines[lines.length - 1] === '') lines.pop();
  if (!lines.length) throw new Error('is empty');
  const bad = lines.find((l) => !l.startsWith('//'));
  if (bad !== undefined) throw new Error('has a line that is not a // comment: ' + JSON.stringify(bad));
  return lines;
}

// Reads the current header from configRoot, and every earlier one from its git history.
function loadHeaders(configRoot = REPO) {
  let current;
  try { current = parseTemplate(fs.readFileSync(path.join(configRoot, TEMPLATE), 'utf8')); }
  catch (e) { throw new Error(TEMPLATE + ' ' + e.message); }

  // A shallow CI checkout, or a tree with no git at all, sees no history. That costs
  // nothing: --check reports an outdated header either way (as "earlier header" with
  // history, as "needs a person" without).
  const revs = gitList(configRoot, ['log', '--format=%H%x00', '--', TEMPLATE]).map((sha) => sha + ':' + TEMPLATE);
  revs.push(':' + TEMPLATE);
  const seen = new Set([current.join('\n')]);
  const previous = [];
  for (const rev of revs) {
    let lines;
    try { lines = parseTemplate(git(configRoot, ['show', rev])); } catch { continue; }
    const key = lines.join('\n');
    if (seen.has(key)) continue;
    seen.add(key);
    previous.push(lines);
  }
  return { current, previous };
}

// Rewrites header lines written with // into the comment marker of another file type.
function withMarker(lines, marker) {
  return marker === '//' ? lines : lines.map((line) => marker + line.slice(2));
}

// ── which files ───────────────────────────────────────────────────────────────
// A git hook is a script with no extension (or .sh); anything else under .githooks/,
// such as a README, is not.
function markerFor(rel) {
  const extension = path.posix.extname(rel).toLowerCase();
  const documentation = /^(readme|licen[cs]e|changelog)$/i.test(path.posix.basename(rel, extension));
  if (rel.startsWith(HOOKS) && (extension === '' || extension === '.sh') && !documentation) return '#';
  return MARKERS[extension] || null;
}

// Build output from ci/'s own dotnet builds and installed packages are not ours.
const isGenerated = (rel) => /^(ci\/)?(obj|bin)\//i.test(rel) || /(^|\/)node_modules\//.test(rel);

function isSourceFile(rel) {
  return markerFor(rel) !== null && !isGenerated(rel);
}

function loadExcludes(configRoot = REPO) {
  const p = path.join(configRoot, EXCLUDE);
  if (!fs.existsSync(p)) return () => false;
  const entries = fs.readFileSync(p, 'utf8').split(/\r?\n/)
    .map((l) => l.trim()).filter((l) => l && !l.startsWith('#'));
  return (rel) => entries.some((e) => (e.endsWith('/') ? rel.startsWith(e) : rel === e));
}

// Every path under root that ci/hygiene.js and this script look at, repo-relative with
// forward slashes. In a git checkout that is what git tracks, so .git/ and ignored
// local files are never read. A tree without its own git is walked, .git excepted, and
// a link is listed but never followed.
function listFiles(root = REPO) {
  if (isGitTopLevel(root)) {
    return git(root, ['ls-files', '-z']).split('\0').filter((file) => file && existsOrIsLink(path.join(root, file)));
  }
  const out = [];
  (function walk(dir) {
    for (const entry of fs.readdirSync(path.join(root, dir), { withFileTypes: true })) {
      const rel = dir ? dir + '/' + entry.name : entry.name;
      if (entry.name === '.git') continue;
      if (entry.isDirectory() && !entry.isSymbolicLink()) walk(rel);
      else out.push(rel);
    }
  })('');
  return out.sort();
}

// True for a dangling link too, which existsSync would hide.
function existsOrIsLink(file) {
  try { fs.lstatSync(file); return true; } catch { return false; }
}

function isGitTopLevel(root) {
  try {
    // Real paths on both sides: git answers with the long form of a Windows short name.
    return fs.realpathSync.native(git(root, ['rev-parse', '--show-toplevel']).trim()) === fs.realpathSync.native(root);
  } catch {
    return false;
  }
}

// Every source file under root. Tilde folders count: Samples~ is code a user imports
// into their own project, so it is ours and carries our licence.
function sourceFiles(root = REPO) {
  return listFiles(root).filter((rel) => isSourceFile(rel) && fs.lstatSync(path.join(root, rel)).isFile());
}

// Classifying one file
const startsAt = (lines, at, header) =>
  header.every((h, i) => at + i < lines.length && lines[at + i].trimEnd() === h);

const startsTrimmedAt = (lines, at, header) =>
  header.every((h, i) => at + i < lines.length && lines[at + i].trim() === h);

function isCommentLine(trimmed, marker) {
  if (marker === '//') return trimmed.startsWith('//');
  if (marker === '#') return trimmed.startsWith('#') && !trimmed.startsWith('#>');
  return /^@?rem(\s|$)/i.test(trimmed) || trimmed.startsWith('::');
}

// Index of the first line of CODE at or after `from`: everything before it is blank
// lines and comments. Preprocessor lines (#if, #nullable) count as code in C#, so the
// header goes above them.
function preambleEnd(lines, marker, from) {
  const blockOpen = marker === '//' ? '/*' : '<#';
  const blockClose = marker === '//' ? '*/' : '#>';
  let inBlock = false;
  for (let i = from; i < lines.length; i++) {
    const t = lines[i].trim();
    if (inBlock) { if (t.includes(blockClose)) inBlock = false; continue; }
    if (t === '' || isCommentLine(t, marker)) continue;
    if (marker !== '@REM' && t.startsWith(blockOpen)) { inBlock = !t.includes(blockClose, 2); continue; }
    return i;
  }
  return lines.length;
}

function classify(buf, headers, marker = '//') {
  const hasBom = buf.length >= 3 && buf.subarray(0, 3).equals(BOM);
  // UTF-16 text without a BOM decodes as valid UTF-8 full of NULs, so NUL is refused too.
  if (buf.includes(0)) return { state: 'unreadable' };
  let text;
  try { text = new TextDecoder('utf-8', { fatal: true }).decode(hasBom ? buf.subarray(3) : buf); }
  catch { return { state: 'unreadable' }; }

  const crlf = (text.match(/\r\n/g) || []).length;
  const lf = (text.match(/\n/g) || []).length - crlf;
  const loneCr = (text.match(/\r(?!\n)/g) || []).length;
  if ((crlf && lf) || loneCr) return { state: 'mixed' };
  if (SIGNATURE.test(text)) return { state: 'review' };
  const eol = crlf ? '\r\n' : '\n';
  const lines = text.split(eol);

  const shebang = lines[0].startsWith('#!') ? [lines[0]] : [];
  const from = shebang.length;
  const end = preambleEnd(lines, marker, from);
  let at = from;
  while (at < end && lines[at].trim() === '') at++;

  const current = withMarker(headers.current, marker);
  const known = [current, ...headers.previous.map((h) => withMarker(h, marker))];
  const matches = known.filter((h) => startsAt(lines, at, h));
  // Longest wins, so a header that extends another is matched whole and leaves no tail behind.
  const top = matches.sort((a, b) => b.length - a.length)[0];

  // A known header anywhere except that top match is a second copy: an agent pasted
  // one mid-file, or one was added below code, indented or not. So is any other
  // copyright notice on a comment line. Adding or replacing here is exactly how a file
  // ends up with two, so it goes to a person instead.
  const topEnd = top ? at + top.length : at;
  for (let i = 0; i < lines.length; i++) {
    if (i >= at && i < topEnd) continue;
    const trimmed = lines[i].trim();
    if (known.some((h) => trimmed === h[0] && startsTrimmedAt(lines, i, h))) return { state: 'duplicate', line: i + 1 };
    if (COMMENT_START.test(trimmed) && NOTICE.test(trimmed)) return { state: 'duplicate', line: i + 1 };
  }

  let state, bodyStart;
  if (top === current) { state = 'current'; bodyStart = at + top.length; }
  else if (top) { state = 'previous'; bodyStart = at + top.length; }
  else if (LICENCE_WORDS.test(lines.slice(from, end).join('\n'))) return { state: 'review' };
  else { state = 'missing'; bodyStart = at; }

  const rest = lines.slice(bodyStart);
  while (rest.length && rest[0].trim() === '') rest.shift();
  const out = [...shebang, ...current, '', ...rest].join(eol);
  if (state === 'current' && out === text) return { state: 'ok' };
  if (state === 'current') state = 'spacing';
  return { state, output: Buffer.concat([hasBom ? BOM : Buffer.alloc(0), Buffer.from(out, 'utf8')]) };
}

// Classifies one file under root, the way every mode and ci/hygiene.js do it.
function classifyFile(root, rel, headers) {
  const buf = fs.readFileSync(path.join(root, rel));
  return classify(buf, headers, markerForContent(rel, buf));
}

// A hook written in Node ("#!/usr/bin/env node") takes // comments, not #.
function markerForContent(rel, buf) {
  const marker = markerFor(rel);
  const firstLine = buf.subarray(0, 200).toString('utf8').split(/\r?\n/)[0];
  return marker === '#' && /^#!.*\bnode\b/.test(firstLine) ? '//' : marker;
}

// ── reporting ─────────────────────────────────────────────────────────────────
const FIXABLE = new Set(['missing', 'previous', 'spacing']);
const LABELS = {
  ok: ['up to date', 'up to date'],
  missing: ['header would be added', 'header added'],
  previous: ['earlier header would be replaced', 'earlier header replaced'],
  spacing: ['blank line after the header would be fixed', 'blank line after the header fixed'],
  review: ['NEEDS A PERSON: licence-like comment matching no known header, or a signed script', null],
  duplicate: ['NEEDS A PERSON: a header or copyright notice appears below the top', null],
  mixed: ['NEEDS A PERSON: mixed CRLF/LF line endings, not touched', null],
  unreadable: ['NEEDS A PERSON: not valid UTF-8 text, not touched', null],
};

function report(results, applied, listLimit) {
  const by = {};
  for (const r of results) (by[r.state] = by[r.state] || []).push(r);
  for (const state of Object.keys(LABELS)) {
    const list = by[state];
    if (!list) continue;
    const label = (applied && LABELS[state][1]) || LABELS[state][0];
    console.log(String(list.length).padStart(5) + '  ' + label);
    if (state === 'ok') continue;
    for (const r of list.slice(0, listLimit)) console.log('         ' + r.rel + (r.line ? ':' + r.line : ''));
    if (list.length > listLimit) console.log('         ... and ' + (list.length - listLimit) + ' more (--all lists every file)');
  }
}

const needsPerson = (r) => !FIXABLE.has(r.state) && r.state !== 'ok';

// Modes
function runAll(write, listLimit) {
  const headers = loadHeaders();
  const excluded = loadExcludes();
  const files = sourceFiles();
  const results = [];
  let skipped = 0;
  for (const rel of files) {
    if (excluded(rel)) { skipped++; continue; }
    const r = classifyFile(REPO, rel, headers);
    r.rel = rel;
    if (write && FIXABLE.has(r.state)) fs.writeFileSync(path.join(REPO, rel), r.output);
    results.push(r);
  }
  console.log(files.length + ' source files' + (skipped ? ', ' + skipped + ' excluded' : '')
    + '; ' + headers.previous.length + ' earlier header version(s) known from git history\n');
  report(results, write, listLimit);
  if (write) return results.some(needsPerson) ? 1 : 0;
  return results.some((r) => r.state !== 'ok') ? 1 : 0;
}

// Fixes and restages each staged file whose working copy matches the index. Restaging a partly
// staged file would commit its unstaged hunks, so those are only checked.
function runStaged() {
  const headers = loadHeaders();
  const excluded = loadExcludes();
  const staged = gitList(REPO, ['diff', '--cached', '--name-only', '--diff-filter=ACMR', '-z'])
    .filter((rel) => isSourceFile(rel) && !excluded(rel));
  if (!staged.length) return 0;
  const unstaged = new Set(gitList(REPO, ['diff', '--name-only', '-z']));

  const problems = [];
  const fixed = [];
  for (const rel of staged) {
    // A link is never written through: the header would land in the file it points at.
    if (fs.lstatSync(path.join(REPO, rel)).isSymbolicLink()) continue;
    if (unstaged.has(rel)) {
      const stagedCopy = git(REPO, ['show', ':' + rel], true);
      const r = classify(stagedCopy, headers, markerForContent(rel, stagedCopy));
      if (r.state !== 'ok') problems.push(rel + ' is partly staged and its staged copy needs attention ('
        + r.state + '). Run: node ci/license-headers.js, then stage the file again.');
      continue;
    }
    const r = classifyFile(REPO, rel, headers);
    if (FIXABLE.has(r.state)) { fs.writeFileSync(path.join(REPO, rel), r.output); fixed.push(rel); }
    else if (r.state !== 'ok') problems.push(rel + (r.line ? ':' + r.line : '') + ': ' + LABELS[r.state][0]);
  }
  if (fixed.length) {
    git(REPO, ['add', '--', ...fixed]);
    console.log('license headers: updated and re-staged ' + fixed.length + ' file(s)');
  }
  if (problems.length) {
    console.error('license headers: commit refused\n  ' + problems.join('\n  '));
    return 1;
  }
  return 0;
}

// ci/hygiene.js runs the same classification as one of its checks.
module.exports = {
  REPO, LABELS, loadHeaders, loadExcludes, listFiles, sourceFiles, isSourceFile, markerFor, classify, classifyFile,
};

if (require.main === module) {
  const args = process.argv.slice(2);
  const limit = args.includes('--all') ? Infinity : 40;
  try {
    process.exit(args.includes('--staged') ? runStaged() : runAll(!args.includes('--check'), limit));
  } catch (e) {
    console.error('license headers: ' + e.message);
    process.exit(2);
  }
}
