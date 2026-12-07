# Security

## What we support

Security fixes go into the latest release only.

## What is in scope

The server listens on 127.0.0.1 by default, and accepts connections from other machines only
when remote access is switched on. Problems in that listener, its authentication, the approval of tool calls and the
files the package writes into a project are in scope. A problem that needs a program already
running on the user's machine, with the user's rights, is not, because such a program can
already change the project directly.

## How to report a vulnerability

Do not open a public issue. Email sec@maxymum.ai with the package version, the Unity version and the steps to reproduce the problem.
