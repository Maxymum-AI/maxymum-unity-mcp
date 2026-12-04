// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

const { createHash } = require('node:crypto');
const { readFileSync } = require('node:fs');
const { join } = require('node:path');

const ledgerMarker = '<!-- maxymum-cla-signatures -->';
const noticeMarker = '<!-- maxymum-cla-status -->';
const botLogin = 'github-actions[bot]';

async function contributors(github, repo, pull) {
  const users = new Map([[pull.user.id, pull.user.login]]);
  let cursor = null;
  do {
    const result = await github.graphql(`
      query ($owner: String!, $repo: String!, $number: Int!, $cursor: String) {
        repository(owner: $owner, name: $repo) {
          pullRequest(number: $number) {
            commits(first: 50, after: $cursor) {
              pageInfo { hasNextPage endCursor }
              nodes { commit { oid authors(first: 20) {
                pageInfo { hasNextPage }
                nodes { user { databaseId login } }
              } } }
            }
          }
        }
      }`, { ...repo, number: pull.number, cursor });
    const commits = result.repository.pullRequest.commits;
    for (const { commit } of commits.nodes) {
      if (commit.authors.pageInfo.hasNextPage) {
        throw new Error(`Commit ${commit.oid} has more than 20 authors. Split it before rechecking the CLA.`);
      }
      for (const { user } of commit.authors.nodes) {
        if (!user?.databaseId) {
          throw new Error(`An author of ${commit.oid} has no linked GitHub account. Use an email linked to their account.`);
        }
        users.set(user.databaseId, user.login);
      }
    }
    cursor = commits.pageInfo.hasNextPage ? commits.pageInfo.endCursor : null;
  } while (cursor);
  return users;
}

function isWrittenByWorkflowBot(item) {
  return item.user?.type === 'Bot' && item.user.login === botLogin;
}

// Only an issue the workflow itself opened counts, so a contributor cannot plant a register.
async function findRegister(github, repo) {
  const pages = github.paginate.iterator(github.rest.issues.listForRepo, {
    ...repo, state: 'all', sort: 'created', direction: 'asc', per_page: 100,
  });
  for await (const { data: issues } of pages) {
    const register = issues.find(issue =>
      !issue.pull_request && isWrittenByWorkflowBot(issue) && issue.body?.includes(ledgerMarker));
    if (register) return register;
  }
  return null;
}

async function ensureRegister({ github, context }) {
  const repo = context.repo;
  if (await findRegister(github, repo)) return;
  await github.rest.issues.create({
    ...repo,
    title: 'CLA signature register',
    body: `${ledgerMarker}\nThe CLA workflow records every signature here. Do not edit or close this issue.`,
  });
}

async function runCla({ github, context }) {
  const repo = context.repo;
  const { data: pull } = await github.rest.pulls.get({ ...repo, pull_number: context.issue.number });
  if (pull.state !== 'open' || pull.base.ref !== 'main') return;

  const repositoryUrl = `${context.serverUrl}/${repo.owner}/${repo.repo}`;
  const statusUrl = `${repositoryUrl}/actions/runs/${context.runId}`;
  const status = (state, description) => github.rest.repos.createCommitStatus({
    ...repo, sha: pull.head.sha, state, description, context: 'MAXYMUM CLA', target_url: statusUrl,
  });
  const listComments = (issue_number) => github.paginate(github.rest.issues.listComments, {
    ...repo, issue_number, per_page: 100,
  });

  try {
    const register = await findRegister(github, repo);
    if (!register) {
      throw new Error('The CLA signature register does not exist. A push to main creates it.');
    }
    const issueNumber = register.number;
    const agreement = readFileSync(join(__dirname, '..', '..', 'CLA.md'));
    const version = createHash('sha256').update(agreement).digest('hex');
    const receiptPrefix = `MAXYMUM CLA receipt ${version} `;
    const acceptance = `I have read and agree to the MAXYMUM Unity MCP CLA (${version.slice(0, 12)}).`;
    const agreementUrl = `${repositoryUrl}/blob/${process.env.CLA_WORKFLOW_SHA}/CLA.md`;
    const users = await contributors(github, repo, pull);
    const recorded = new Set((await listComments(issueNumber))
      .filter(comment => isWrittenByWorkflowBot(comment) && comment.body?.startsWith(receiptPrefix))
      .map(comment => Number(comment.body.slice(receiptPrefix.length).split('\n', 1)[0])));
    const comments = await listComments(pull.number);

    // Re-read the PR comments so close-in-time signatures still count if GitHub
    // replaces an older queued run in this pull request's concurrency group.
    for (const comment of comments) {
      const signerId = comment.user?.id;
      if (comment.body?.trim() !== acceptance || !users.has(signerId) || recorded.has(signerId)) continue;
      await github.rest.issues.createComment({
        ...repo, issue_number: issueNumber,
        body: `${receiptPrefix}${signerId}\n\nGitHub account: \`${comment.user.login}\`\nAcceptance: ${comment.html_url}\nSigned: ${comment.updated_at}\nAgreement: ${agreementUrl}`,
      });
      recorded.add(signerId);
    }

    const missing = [...users].filter(([id]) => !recorded.has(id)).map(([, login]) => `\`${login}\``);
    const notice = comments.find(comment => isWrittenByWorkflowBot(comment) && comment.body?.startsWith(noticeMarker));
    const body = missing.length
      ? `${noticeMarker}\nThe [MAXYMUM Unity MCP CLA](${agreementUrl}) needs a signature from ${missing.join(', ')}. After reading the agreement, post this exact text as a new comment on this pull request:\n\n\`${acceptance}\``
      : `${noticeMarker}\nAll contributors on this pull request have signed the [MAXYMUM Unity MCP CLA](${agreementUrl}).`;
    if (notice && notice.body !== body) {
      await github.rest.issues.updateComment({ ...repo, comment_id: notice.id, body });
    } else if (!notice && missing.length) {
      await github.rest.issues.createComment({ ...repo, issue_number: pull.number, body });
    }
    await status(missing.length ? 'failure' : 'success', missing.length ? 'Contributor signatures needed' : 'All contributors have signed');
  } catch (error) {
    await status('error', 'CLA could not be verified. See the workflow log.');
    throw error;
  }
}

module.exports = { runCla, ensureRegister };
