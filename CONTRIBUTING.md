# Contributing to MAXYMUM Unity MCP

Thanks for your interest in improving MAXYMUM Unity MCP. We welcome bug reports, feature ideas, documentation fixes and pull requests.

## Bugs and feature requests

Open an issue at <https://github.com/Maxymum-AI/maxymum-unity-mcp/issues/new/choose>. For a bug, give the package version, the Unity version, your MCP client and the steps that show the problem. Search the open issues first, in case someone has already reported it.

## Contributor License Agreement (CLA)

Before we can accept your first pull request, you need to sign the [MAXYMUM Unity MCP — Contributor License Agreement](CLA.md). You only need to sign each version once. Your signature covers future contributions under that version.

The CLA bot will post a link to the agreement and the exact acceptance text to use. Read the agreement, then post that text as a new comment on the pull request while signed in to your GitHub account. If the pull request includes commits by other contributors, each contributor needs to sign. The `MAXYMUM CLA` check updates after the bot records the signatures.

### Why we ask for a CLA

This project is fair source, published under the [Functional Source License 1.1, MIT Future License (FSL-1.1-MIT)](LICENSE.md). Your contribution is published under the same license. MAXYMUM develops and maintains the project as part of a commercial product, and we need to be able to use, license and ship every part of the codebase in the same way, including contributed code.

The FSL covers how *we* license the project to *you*. It does not cover the other direction: on its own, it would not give us the rights we need over code you contribute. The CLA fills that gap.

In short, by signing the CLA:

- **You keep the copyright** in your contributions. You can keep using your own code however you like.
- **You give MAXYMUM a broad license** to use, modify, distribute and relicense your contributions, including in commercial products and under licenses other than the FSL.
- **You confirm** that the code is yours to contribute, and that your employer is fine with it if they have rights in your work.

If you contribute on behalf of your employer, your employer needs to sign our Corporate CLA first. Contact us at legal@maxymum.ai to arrange this.

If you have questions about the CLA, open an issue or email info@maxymum.ai before submitting your pull request.

## How to contribute

1. **Check existing issues** before starting. For larger changes, open an issue first so we can agree on the approach.
2. **Fork the repository** and create a branch from `main`.
3. **Make your changes**, following the code style already in the project. Add or update tests where it makes sense.
4. **Run the checks CI runs** before you push:

       node ci/hygiene.js
       node --test ci/hygiene.test.js ci/license-headers.test.js

   A change to C# should also pass the package's EditMode tests in a Unity project that lists `com.maxymum.mcp` under `testables` in its `Packages/manifest.json`.
5. **Open a pull request** with a clear description of what you changed and why. Keep a pull request to one change, and link the related issue if there is one.
6. **Sign the CLA** when the bot asks (first pull request only).

We review pull requests as time allows. We may ask for changes, and we may decline contributions that do not fit the project's direction.

## How an accepted pull request lands

We do not merge pull requests on GitHub. This repository is published from our own repository, and each release replaces its contents. Once we accept your pull request, we apply the change there, and it ships in the next release. We then close your pull request with a link to that release.

## Third-party code

Please only submit code you wrote yourself. If your change needs code from another project, mention it in the pull request, including its source and license, and we will decide how to handle it.

## Reporting security issues

Do not open a public issue for security vulnerabilities. Email sec@maxymum.ai instead.
