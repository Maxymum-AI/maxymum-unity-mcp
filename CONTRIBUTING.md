# Contributing to Maxymum Unity MCP

Thank you for helping. Bug reports, feature requests and pull requests are all welcome.

## Bugs and feature requests

Open an issue at <https://github.com/Maxymum-AI/maxymum-unity-mcp/issues/new/choose>. For a bug,
give the package version, the Unity version, your MCP client and the steps that show the problem.
Search the open issues first, in case someone has already reported it.

## Response times

The MAXYMUM development team reads every issue and pull request, and gives a first reply within
5 working days.

## Pull requests

Before we can review a pull request, you need to sign the MAXYMUM Contributor License Agreement.
The CLA check on your first pull request links to it. You sign it once, and it covers every
pull request after that.

Keep a pull request to one change, and say what it fixes or adds. Run the checks CI runs before
you push:

```
node ci/hygiene.js
node --test ci/hygiene.test.js ci/license-headers.test.js
```

A change to C# should also pass the package's EditMode tests in a Unity project that lists
`com.maxymum.mcp` under `testables` in its `Packages/manifest.json`.

## How an accepted pull request lands

We do not merge pull requests on GitHub. This repository is published from our own repository,
and each release replaces its contents. Once we accept your pull request, we apply the change
there, and it ships in the next release. We then close your pull request with a link to that
release.

## Licence

Maxymum Unity MCP is fair source, licensed under the Functional Source License 1.1, MIT Future
License (FSL-1.1-MIT). Your contribution is published under the same licence.
