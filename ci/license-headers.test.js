// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

// Run with: node --test ci/license-headers.test.js
'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('fs');
const os = require('os');
const path = require('path');
const { spawnSync } = require('child_process');
const { classify, classifyFile, sourceFiles } = require('./license-headers');

const HEADERS = {
  current: ['// Copyright 2026 Example', '// Licensed under the terms in LICENSE.md.'],
  previous: [['// Copyright 2025 Example', '// Old terms.']],
};

const text = (result) => result.output.toString('utf8');
const NEEDS_A_PERSON = new Set(['review', 'duplicate']);

const created = [];
test.after(() => { for (const folder of created) fs.rmSync(folder, { recursive: true, force: true }); });

function makeFolder(files) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'headers-'));
  created.push(root);
  for (const [file, content] of Object.entries(files)) {
    fs.mkdirSync(path.dirname(path.join(root, file)), { recursive: true });
    fs.writeFileSync(path.join(root, file), content);
  }
  return root;
}

test('a C# file with no header gets one at the top', () => {
  const result = classify(Buffer.from('namespace Example {}\n'), HEADERS, '//');
  assert.equal(result.state, 'missing');
  assert.equal(text(result), HEADERS.current.join('\n') + '\n\nnamespace Example {}\n');
});

test('a file with the current header is left alone, so a second run changes nothing', () => {
  const first = classify(Buffer.from('namespace Example {}\n'), HEADERS, '//');
  assert.equal(classify(first.output, HEADERS, '//').state, 'ok');
});

test('an earlier header is replaced, not stacked', () => {
  const result = classify(Buffer.from(HEADERS.previous[0].join('\n') + '\n\nclass A {}\n'), HEADERS, '//');
  assert.equal(result.state, 'previous');
  assert.equal(text(result), HEADERS.current.join('\n') + '\n\nclass A {}\n');
});

test('a node script keeps its shebang first and still runs', () => {
  const result = classify(Buffer.from('#!/usr/bin/env node\nconsole.log(1);\n'), HEADERS, '//');
  assert.equal(result.state, 'missing');
  assert.ok(text(result).startsWith('#!/usr/bin/env node\n' + HEADERS.current[0] + '\n'));
  const root = makeFolder({ 'script.js': result.output });
  assert.equal(spawnSync(process.execPath, ['--check', path.join(root, 'script.js')]).status, 0);
});

test('a shell script gets the header with # below its shebang', () => {
  const result = classify(Buffer.from('#!/bin/sh\n# Runs the checks.\necho hi\n'), HEADERS, '#');
  assert.equal(result.state, 'missing');
  assert.equal(text(result).split('\n')[1], '# Copyright 2026 Example');
});

test('a batch file gets the header with @REM and keeps CRLF', () => {
  const result = classify(Buffer.from('@echo off\r\necho hi\r\n'), HEADERS, '@REM');
  assert.equal(result.state, 'missing');
  assert.ok(text(result).startsWith('@REM Copyright 2026 Example\r\n@REM Licensed'));
  assert.ok(!/[^\r]\n/.test(text(result)));
});

test('a leading comment that mentions a license goes to a person', () => {
  const result = classify(Buffer.from('/*\n * Licensed under the Apache License, Version 2.0.\n */\nconst a = 1;\n'), HEADERS, '//');
  assert.ok(NEEDS_A_PERSON.has(result.state), result.state);
});

test('a BOM is kept', () => {
  const bom = Buffer.from([0xef, 0xbb, 0xbf]);
  const result = classify(Buffer.concat([bom, Buffer.from('param()\n')]), HEADERS, '#');
  assert.ok(result.output.subarray(0, 3).equals(bom));
});

test('an indented copy of the header below code goes to a person, not a second header', () => {
  const source = 'namespace Example\n{\n    ' + HEADERS.current.join('\n    ') + '\n    class A {}\n}\n';
  assert.equal(classify(Buffer.from(source), HEADERS, '//').state, 'duplicate');
});

test('another copyright notice below code goes to a person, not a second header', () => {
  const notice = 'Copy' + 'right 2025 Someone. All rights reserved.';
  assert.equal(classify(Buffer.from('using System;\n// ' + notice + '\n\nclass B {}\n'), HEADERS, '//').state, 'duplicate');
  assert.equal(classify(Buffer.from('@echo off\r\nREM ' + notice + '\r\n'), HEADERS, '@REM').state, 'duplicate');
});

test('a comment below the header that only talks about licenses is fine', () => {
  const source = HEADERS.current.join('\n') + '\n\nclass P {\n    // Shows the copyright (c) sign in the about box.\n'
    + '    // Newtonsoft is released under the MIT License.\n}\n';
  assert.equal(classify(Buffer.from(source), HEADERS, '//').state, 'ok');
});

test('a leading comment that only names the product gets a header', () => {
  assert.equal(classify(Buffer.from('// Tool registration for Maxymum Unity MCP.\nclass A {}\n'), HEADERS, '//').state, 'missing');
});

test('a third-party notice without the word copyright goes to a person', () => {
  const notice = '// Licensed to the .NET Foundation under one or more agreements.\n'
    + '// The .NET Foundation licenses this file to you under the MIT license.\n';
  assert.ok(NEEDS_A_PERSON.has(classify(Buffer.from(notice + 'class A {}\n'), HEADERS, '//').state));
  const below = '#if UNITY_EDITOR\n// Licensed under the MIT License by Some Vendor.\nclass A {}\n#endif\n';
  assert.ok(NEEDS_A_PERSON.has(classify(Buffer.from(below), HEADERS, '//').state));
});

test('a file with lone CR line endings, or a signed script, is never written', () => {
  assert.equal(classify(Buffer.from('class A {}\rclass B {}\r'), HEADERS, '//').state, 'mixed');
  assert.equal(classify(Buffer.from('param()\n# SIG # Begin signature block\n# abc\n'), HEADERS, '#').state, 'review');
});

test('a hook written in Node gets // comments, and a README beside the hooks is not a source file', () => {
  const root = makeFolder({ '.githooks/pre-push': '#!/usr/bin/env node\nconsole.log(1);\n', '.githooks/README.md': '# Hooks\n' });
  assert.deepEqual(sourceFiles(root), ['.githooks/pre-push']);
  const result = classifyFile(root, '.githooks/pre-push', HEADERS);
  assert.equal(text(result).split('\n')[1], HEADERS.current[0]);
});

test('a file holding NUL bytes, such as UTF-16 without a BOM, is never written', () => {
  assert.equal(classify(Buffer.from('class A {}\n', 'utf16le'), HEADERS, '//').state, 'unreadable');
});

test('source files are found by type in any case, in dot folders too, and build output is skipped', () => {
  const root = makeFolder({
    'ci/check.js': '', 'ci/obj/Generated.cs': '', 'tool.ps1': '', 'run.bat': '', 'Upper.CS': '',
    'tools/build.sh': '', 'tools/build.cmd': '', 'Runtime/Outline.shader': '', 'Editor/bin/Gen.cs': '',
    '.githooks/pre-commit': '', '.githooks/pre-push': '', '.github/workflow.js': '', 'notes.md': '',
  });
  assert.deepEqual(sourceFiles(root), [
    '.githooks/pre-commit', '.githooks/pre-push', '.github/workflow.js', 'Editor/bin/Gen.cs',
    'Runtime/Outline.shader', 'Upper.CS', 'ci/check.js', 'run.bat', 'tool.ps1', 'tools/build.cmd', 'tools/build.sh',
  ]);
});
