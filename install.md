# Install DCC Buddy for Unity Editor

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/dcc-buddy-unity-icon-dark.svg">
  <img align="right" src="docs/assets/dcc-buddy-unity-icon.svg" width="32" height="32" alt="">
</picture>

This runbook is the contract for agent-driven installation on Windows, macOS, and Linux.
The installer plans by default and uses stable exit codes: `0` success, `10` preflight,
`20` acquire, `30` install, `40` verify, and `50` restart required.

## Standard CLI

Install and update the official `dccmcp` CLI first. It is the standard front door
for installing DCC Buddy adapters and checking their live status; `dcc-mcp-cli`
remains a compatibility alias for existing automation.

Linux and macOS:

```bash
curl -fL https://raw.githubusercontent.com/dcc-mcp/dcc-mcp-cli/main/scripts/install-cli.sh -o install-cli.sh
cat install-cli.sh
sh ./install-cli.sh
```

Windows PowerShell:

```powershell
Invoke-WebRequest https://raw.githubusercontent.com/dcc-mcp/dcc-mcp-cli/main/scripts/install-cli.ps1 -OutFile .\install-cli.ps1
Get-Content -Raw .\install-cli.ps1
& .\install-cli.ps1
```

## Requirements

- Unity Editor 2018.4.25f1 or newer (including supported Tuanjie `2022.3.*t*` releases)
- The .NET 4.x Equivalent scripting runtime when using Unity 2018.4
- Python 3.9 or newer with `dcc-mcp-core>=0.22.2,<1.0.0`
- A Unity project containing `Assets/` and `ProjectSettings/ProjectVersion.txt`

The installer supports Windows, macOS, and Linux. Use `--dcc-path` when Unity Hub is in a
nonstandard location and `--python` when the adapter belongs to a different interpreter.
Interpreter selection is `--python`, then `DCC_MCP_INSTALL_PYTHON`, then the interpreter running
the command.

## Supported versions

The minimum host version is Unity `2018.4.25f1`. The project version is checked before any write.
Unity alpha/beta releases below that exact floor are rejected. Tuanjie `t` releases are compared
at the same stability level as Unity final releases.

## Agent quick path

Check the CLI, install the adapter package with the standard front door, then
plan and execute the host-side project change:

```bash
dccmcp doctor
dccmcp install --dcc-type unity --json
dccmcp install --dcc-type unity --execute --json
dcc-mcp-unity install --project /path/to/UnityProject --json --dry-run
dcc-mcp-unity install --project /path/to/UnityProject --json --yes
```

The first `dccmcp install` call only prints an auditable plan and changes
nothing; `--execute` installs the adapter package and emits an Install SOP
result with stable exit codes and executable `next_steps[]`. The Core executor
leaves registration deferred to the Unity sidecar, which registers the instance
after the project reopens; follow the returned `confirm-readiness` step before
relying on discovery. The host-specific `dcc-mcp-unity install` command stages
the Unity Editor package in the selected project. Both the adapter package and
the staged Editor package are required for a discovered, usable adapter.

The JSON schema contains `schema_version`, status and versions, selected host/interpreter,
`steps[]`, executable `next_steps[]`, `receipt_path`, and the verify-to-usable verdict. A completed
copy can return `50` until Unity has reloaded the package; execute the returned `next_steps[]` and
run `verify` again.

## Host-side fallback

Use this path only when the standard CLI is unavailable or the Unity project
already owns its Python environment. It does not install the adapter package
through the standard front door, so discovery through the CLI is not configured:

```bash
python -m pip install dcc-mcp-unity
dcc-mcp-unity install --project /path/to/UnityProject --yes
```

Once the CLI is available, install the adapter package for discovery:

```bash
dccmcp install --dcc-type unity --execute --json
```

The package is staged and swapped into `Packages/com.dcc-mcp.unity`; an existing package is kept
as a rollback candidate until the new package and receipt are durable. The receipt is written to
`.dcc-mcp/receipts/unity.json` and records file digests, versions, interpreter, and touched paths.
Re-running the command converges without rewriting an already-current install.

The legacy command remains available during migration:

```bash
dcc-mcp-unity-install /path/to/UnityProject
```

Open or restart the project after installation. Confirm registration with
`dccmcp list`. If `DCC_MCP_UNITY_SIDECAR_PATH` is not configured, start
`dcc-mcp-unity` in a terminal.

## Verify

```bash
dcc-mcp-unity status --project /path/to/UnityProject --json
dcc-mcp-unity verify --project /path/to/UnityProject --json
```

`verify` checks the installed files against the receipt, imports the adapter in the selected
Python interpreter, and probes a registered Unity sidecar. Only a successful live probe produces
`directly_usable: true`; copied files alone are not reported as usable.
Use `dccmcp wait-ready --dcc-type unity` to wait for the registered adapter after Unity reloads.

## Upgrade

```bash
python -m pip install --upgrade dcc-mcp-unity
dcc-mcp-unity upgrade --project /path/to/UnityProject --json --dry-run
dcc-mcp-unity upgrade --project /path/to/UnityProject --json --yes
```

The upgrade uses the same staged transaction and restores both the previous package and previous
receipt when committing the replacement fails. Close Unity and retry if the command returns `50`.

## Uninstall

```bash
dcc-mcp-unity uninstall --project /path/to/UnityProject --json --dry-run
dcc-mcp-unity uninstall --project /path/to/UnityProject --json --yes
python -m pip uninstall dcc-mcp-unity
```

Uninstall consumes the receipt and removes only its exact package path. It is idempotent when both
the package and receipt are absent, and refuses to delete an unreceipted directory. After stopping
the sidecar, remove stale Unity adapter registrations with `dcc-mcp-cli unregister --dcc-type unity`
if your Core version exposes that command. Stale standalone pid files use the project hash and live
under the operating-system temporary directory; a dead-owner file is reclaimed on the next start.

## Troubleshooting

- **Exit `10`, not a Unity project or unsupported version:** pass the project root, not `Assets/`,
  and inspect `ProjectSettings/ProjectVersion.txt`.
- **Exit `40`, artifact/import failure:** run `status --json`; use `upgrade --yes` to repair a
  partial or modified package, and ensure `--python` names the interpreter containing the adapter.
- **Exit `40`, readiness failure:** open the project, wait for compilation, start the sidecar, and
  inspect `dccmcp list` before rerunning `verify`.
- **Exit `50`, restart required:** close every Unity process using the project and repeat the exact
  command. The installer does not delete a loaded tree.
- **Bridge connection failure:** keep `DCC_MCP_UNITY_BRIDGE_PORT` and
  `DCC_MCP_UNITY_BRIDGE_URL` consistent. The default is `ws://127.0.0.1:3852`.
- **Editor bootstrap failure:** inspect `Library/DccMcp/bootstrap-errors.jsonl`. Startup hooks append
  structured stage, exception type, message, and timestamp records there.
- **Concurrent Editors:** use one adapter and a unique bridge port/URL pair per Editor process.

Optional runtime controls are `DCC_MCP_UNITY_PORT`, `DCC_MCP_UNITY_BRIDGE_TIMEOUT`, and
`DCC_MCP_UNITY_ALLOW_SOURCE_WRITES=1`. Tool arguments cannot enable source writes.
