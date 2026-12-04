# Maxymum Unity MCP

An MCP server that runs inside the Unity Editor. Claude Code, VS Code with GitHub Copilot,
Codex and other MCP clients use it to work in your open project. It has about 600 tools for
scenes, GameObjects, assets, prefabs, scripts, tests, builds and more.

It is a plain Unity package, with nothing else to install. The server starts with the editor
and writes its connection details into your project's client config files. By default it asks
you before a client changes files or settings.

MAXYMUM maintains this package. It is not affiliated with Unity Technologies and is separate
from Unity's own MCP server.

## Orb Rush demo

See Maxymum Unity MCP in action in the Orb Rush Unity project.

https://github.com/user-attachments/assets/2497bb3a-0d3b-48af-9e60-51c42a5e5c50

## Requirements

- Unity 6000.0.85f2 or newer
- Git 2.14.0 or newer, on your `PATH`
- An MCP client that connects over Streamable HTTP

## Quick start

1. In Unity, open **Window > Package Manager**. Click **+**, choose
   **Install package from git URL** and paste:

   ```text
   https://github.com/Maxymum-AI/maxymum-unity-mcp.git?path=/com.maxymum.mcp#v0.14.0
   ```

   The Console prints `[Maxymum MCP] Server listening on port 3100` once the server is up.

2. Start Claude Code in the project folder, the one that holds `Assets/`. Approve the
   `maxymum-unity` server when it asks.

   ```bash
   cd path/to/your-unity-project
   claude
   ```

3. Ask for something:

   ```text
   List the GameObjects in the open scene, then create a folder named Generated under Assets.
   ```

   The read runs straight away. Before the folder is created, the server asks you to approve.

## Other clients

The server writes its connection details into `.mcp.json`, `.vscode/mcp.json` and
`.codex/config.toml` at the project root. Start your client from the project folder while Unity
is open.

Claude Code and VS Code start a small relay, which the editor builds with the Mono inside Unity.
The relay keeps the client connected while Unity recompiles, reloads, changes port or restarts. A
call sent during a reload waits and runs once Unity is back. Codex always connects over HTTP.
[The package README](com.maxymum.mcp/README.md) says how to connect over HTTP instead.

- **VS Code with GitHub Copilot:** open the project folder and trust the workspace. VS Code
  sends at most 128 tools per request, so turn off the ones you don't need under
  **Chat: Open Customizations** › **Tools**.
- **Codex:** trust the project. Codex reads `.codex/config.toml` only in trusted projects.
- **Anything else:** copy the `url` from `.codex/config.toml`. Writes need a client that supports
  MCP elicitation.

Keep these files out of version control, since they hold your machine's port and Unity paths:

```gitignore
.mcp.json
.vscode/mcp.json
.codex/config.toml
```

## Approval

Before a client's write runs, the server shows an approval prompt in your client. If you
decline or don't answer within 10 minutes, nothing changes. Reads run without asking, and so
do edits a single undo reverts, such as destroying a GameObject.

Claude Code in a terminal, Codex CLI and VS Code Copilot chat can show the prompt. The Claude
Code VS Code extension, `claude -p`, `codex exec` and Copilot in Autopilot cannot, so the
server refuses their writes.

## Checkpoints

The server keeps Git snapshots of `Assets/`, `ProjectSettings/` and `Packages/` outside your
project. Ask your client to run `checkpoint_create` once before your first change. After that
the server takes checkpoints by itself, when a session starts and before the first write
after a pause. Each one saves your open scenes first.

`checkpoint_restore` discards every change since the checkpoint, yours included. It saves the
current state as a checkpoint first, so you can undo the restore.

## Security

The server listens on `127.0.0.1` without a token, so any program on your machine can connect.
`script_evaluate` runs C# inside the editor with no sandbox. Use the package only on a machine
you trust, and keep approval on.

The package sends no telemetry. The asset search tools send your search text to GitHub and
Sketchfab.

## Add your own tools

Put `[McpTool]` on a static method in an `Editor` folder. After the next domain reload the
server serves it as `greet_hello`. Reconnect your client to see it.

```csharp
using Maxymum.Mcp;

[McpToolGroup("Greet")]
internal static class GreetTools
{
    [McpTool("Say hello to someone by name.")]
    public static string Hello(string name) => $"Hello, {name}!";
}
```

Add `RequiresApproval = true` to a tool that changes the project.

## Bugs and contributing

For help with setup or using the plugin, [join us on Discord](https://discord.gg/vb42dBa8aG).

Open an issue at <https://github.com/Maxymum-AI/maxymum-unity-mcp/issues/new/choose>. Give
the package version, the Unity version and your MCP client. [CONTRIBUTING.md](CONTRIBUTING.md)
says how to send a pull request.

## Licence

Maxymum Unity MCP is fair source, licensed under the Functional Source License 1.1, MIT Future
License (FSL-1.1-MIT), copyright 2026 MAXYMUM B.V. You may use, change and share it for any
purpose except offering it to others in a commercial product or service that competes with it.
Two years after we release a version, that version is also available under the MIT license.
[LICENSE.md](LICENSE.md) holds the full terms.
