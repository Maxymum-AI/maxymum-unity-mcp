# Maxymum Unity MCP

A Unity 6 MCP server that exposes the editor to any MCP client, such as Claude Code, Codex or
anything else that speaks the protocol. It serves 500+ tools covering scenes, assets, prefabs,
builds, tests and more. It supports the full protocol (elicitation, notifications, progress,
resources). Put `[McpTool]` on a static method and the server serves it.

Every editor runs its own server and writes its own client config, so a client opened in a project
connects to that project's editor. Several editors and several sessions work side by side. The
server survives domain reloads and runs headless in CI. Transactional batches and Git backed
checkpoints make a client's mistakes reversible.

## Requirements

| | |
|---|---|
| Unity | **6000.0.85f2 or newer** |
| `com.unity.nuget.newtonsoft-json` | declared as a dependency, so Unity installs it for you |
| `com.unity.ugui` | ships with Unity, so **nothing to do** unless yours was removed |

**About uGUI.** Unity installs `com.unity.ugui` in every standard project template. The row above
explains the compile errors a project without it gets. The UI tools (`ui_*`) use `UnityEngine.UI`
and `UnityEngine.EventSystems`, which that package provides. Without it the package fails to
compile with errors like
`The type or namespace name 'UI' does not exist in the namespace 'UnityEngine'`.
Add it back through `Window ▸ Package Management ▸ Package Manager ▸ Unity Registry ▸ Unity UI`,
or add this line to your project's `Packages/manifest.json`.

```json
"com.unity.ugui": "2.5.0",
```

## Installing

Keep this folder somewhere permanent. Unity reads it for as long as the package is installed, so a
copy in a folder you later clear out breaks the project. Then pick one of two ways.

**A. Put it in the project** (best for a project you share). Copy this folder into your project's
`Packages/` folder, so that this file exists.

```
<your project>/Packages/com.maxymum.mcp/package.json
```

Unity picks it up on the next refresh. You add nothing to any manifest. A package inside
`Packages/` is embedded and resolves by path, so it travels with the project for everyone who
clones it.

**B. Install from disk** (best for one copy shared by several projects). Open
`Window ▸ Package Management ▸ Package Manager`, click the `+` button at the top left, choose
`Install package from disk…`, and select this folder's `package.json`.

> This records an **absolute** path in `Packages/manifest.json`, so it resolves only on your
> machine. Use A for a project you share.

## After installing

The server starts on load. The console shows `[Maxymum MCP] Server listening on port N with M tools.` when
it is up. The server writes its connection details into your project folder, so a client opened
there is already connected.

| file | client |
|---|---|
| `.mcp.json` | Claude Code |
| `.vscode/mcp.json` | VS Code |
| `.codex/config.toml` | Codex, which reads it only after you mark the project as trusted in Codex |

The Claude Code and VS Code files start a relay, a small program the editor builds once with the Mono
inside Unity. The relay keeps the client connected while Unity reloads, restarts or changes port. Its
entry holds no port, so it stays when the server stops. Until the relay is built, and for Codex always,
the entry is the server's HTTP address. Set `_clientsConnectDirectly` to 1 to use the HTTP address in
every file.

The server rewrites all three whenever the port or token changes, and removes an HTTP `maxymum-unity`
entry when it stops. It leaves everything else in those files alone, including your other servers. If a
file cannot be edited safely, the server does not touch it. The console then says what to change by
hand, and stays quiet once the file holds the right entry. That covers invalid JSON, a JSON file
with comments, and a `maxymum-unity` entry or `mcp_servers` table written in a TOML form the server
does not manage.

The port can differ between machines and runs. A relay entry holds the paths of your Unity install
and your project folder, which differ between machines too. With remote access on, the HTTP entries
also hold your auth token. So add all three to your `.gitignore` instead of committing them.

**Skills** install into your skills folder on first load. The server also offers them over MCP
(`mcp_list_skills`, `mcp_read_skill`), so a connected client can read them without touching your
disk.

**Samples.** Four samples each show one protocol feature (tools, annotations, notifications,
elicitation). Install them from the package's page in the Package Manager.

## Settings

Settings are data in two assets in your project's `ProjectSettings/` folder. To change one, edit
the field in the asset and reload the editor. A domain reload or a restart both work. Reloading the
editor is also how you restart the server.

`ProjectSettings/McpServerSettings.asset`

| field | what it does |
|---|---|
| `_port` | The port the server listens on. Default 3100. When it is taken, the server tries the next 19 |
| `_autoStart` | 1 starts the server when the editor loads |
| `_serverName` | The display name the server reports to clients, as its title |
| `_allowedOrigins` | Browser origins accepted in addition to localhost |
| `_allowRemoteAccess` | 1 accepts connections from other machines, which must send the bearer token |
| `_clientsConnectDirectly` | 1 points the Claude Code and VS Code files at the HTTP address instead of the relay |
| `_externalApprovalLevel` | 1 (the default) asks before a client's write runs. 0 runs writes unasked. See Approval |
| `_externalCheckpointGapSeconds` | After this many quiet seconds, a client's next approved write takes a checkpoint first |
| `_enabledGroups` | The tool groups the server offers. Empty means all of them |
| `_disabledTools` | Tools the server does not offer, even when their group is enabled |
| `_alwaysAllowedTools` | Tools that run without asking |
| `_alwaysAllowUndoableTools` | 1 lets tools that one undo reverts run without asking |
| `_useDotnetCompile` | 1 checks compiles through the .NET SDK when it is installed, which is faster |
| `_autoCheckpointOnSessionStart` | 1 takes a checkpoint when a client session starts |
| `_checkpointRetention` | How many automatic checkpoints to keep. Named checkpoints are never pruned |
| `_checkpointMaxStoreMb` | The size cap of the checkpoint store in MB. 0 means no cap |
| `_checkpointRetentionDays` | Automatic checkpoints older than this are dropped. 0 means no age limit |
| `_assetStorePackagePageUrl` | The Asset Store page URL the asset store tools build links from |
| `_freeAssetSources` | The sites the asset search tools query, each with its search URL |

`ProjectSettings/MaxymumMcpSettings.asset`

| field | what it does |
|---|---|
| `_loggingVerbose` | 1 logs server detail to the console. 0 logs only errors |
| `_loggingLogRequests` | 1 logs every incoming request |

A client can change the enabled tool groups while the editor runs, with the `mcp_set_toolset`
tool. Two values live outside these assets.

- The remote access token is in `Library/McpAuthToken`. Delete the file and reload the editor to
  get a new one.
- The GitHub token the search tools use is plain text in `Library/MaxymumMcp/GitHubAccessToken`.

## Approval

Approval is on by default. When a client calls a tool that changes the project, the server asks
you before it runs. The question goes out as an MCP elicitation, so your client shows it. Only an
answer that allows the call runs it. Declining, dismissing the prompt or leaving it unanswered
refuses the call, and nothing changes.

The prompt names the tool and its arguments. For most tools it also offers "Always allow this tool
in this project", which adds the tool to `_alwaysAllowedTools` for everyone who uses the project.
An `asset_delete` of the whole `Assets` folder asks you to type DELETE.

Some tools never ask. `asset_refresh`, the `play_*` tools and `editor_step` run unasked. Tools whose
change one undo reverts also run unasked while `_alwaysAllowUndoableTools` is on.

Clients differ in whether they can show the prompt.

| client | shows the prompt |
|---|---|
| Claude Code in a terminal | yes |
| Codex CLI | yes |
| Claude Code VS Code extension | no |
| Claude Desktop | no |
| `claude -p` and `codex exec` | no |

A client that cannot show the prompt has its writes refused while approval is on. The error names
`_externalApprovalLevel`. To let such a client write, set `_externalApprovalLevel: 0` in
`ProjectSettings/McpServerSettings.asset` and reload the editor. Writes then run unasked, so do
this only where you trust the client.

## Extending it

```csharp
[McpToolGroup("Greet")]
internal static class GreetTools
{
    [McpTool("Say hello to someone by name.")]
    public static string Hello(string name) => $"Hello, {name}!";
}
```

That is the whole registration. The server discovers the tool by reflection, names it
`greet_hello` (lower_snake_case, from the group and method), generates its schema from the
signature, and serves it to every connected client on the next domain reload. Add
`RequiresApproval = true` for anything destructive.
