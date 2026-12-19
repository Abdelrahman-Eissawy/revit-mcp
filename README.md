# Revit MCP

An MCP server that lets Claude work inside a running Revit. Claude writes Revit API code, a small bridge add-in runs it in your open model, and the result comes back to the chat. That covers anything the Revit API can do: query elements and parameters, check a model against rules, create walls, floors and families, fill parameters, build schedules and sheets.

One install covers every Revit on your PC, from 2019 to 2027.

## What you need

- Windows 10 or 11
- Revit 2019 or newer
- [Claude Desktop](https://claude.ai/download)

## Install

**Option 1: one command.** Close Revit, open PowerShell and paste:

```powershell
powershell -ExecutionPolicy ByPass -c "irm https://raw.githubusercontent.com/Abdelrahman-Eissawy/revit-mcp/main/install.ps1 | iex"
```

**Option 2: double-click.** Click **Code > Download ZIP** on this page, unzip it, close Revit, and double-click `install.bat`.

Both do the same thing:

1. Install [uv](https://docs.astral.sh/uv/) if you don't have it (it sets up Python for you).
2. Copy the files to `C:\Users\<you>\mcp-servers\revit-mcp`.
3. Put the bridge add-in into every Revit version found on your PC (`%APPDATA%\Autodesk\Revit\Addins\<year>`).
4. Add the server to Claude Desktop's `claude_desktop_config.json`. Your old config is backed up next to it first.

Then:

1. Start Revit. The first time, Revit asks about **Revit MCP Bridge** because the add-in is not signed. Choose **Always Load**.
2. Quit Claude Desktop fully (right-click its icon near the clock and choose Quit) and open it again.

## Try it

Open a model and ask:

> Check the Revit connection. Then list every door with its level, width and fire rating, and tell me which ones have no fire rating.

> Find all rooms with no number, and all rooms smaller than 4 m². Don't change anything, just report.

## Tools

| Tool | What it does |
|---|---|
| `revit_status` | Lists each open Revit that has the bridge, its version, and which C# version its scripts accept |
| `revit_exec_csharp` | Runs C# inside Revit in the API context and returns the result |
| `revit_job` | Gets the result of a long run that was still working |

Scripts get `uiapp`, the active `doc`, and a few helpers. `Quiet(transaction)` is the important one: it makes Revit drop warnings and roll back on errors instead of showing a dialog, because a dialog would freeze the bridge until someone clicks it.

## Which Revit versions

| Revit | Runs on | Add-in build | Script language |
|---|---|---|---|
| 2019 to 2024 | .NET Framework 4.8 | `dist/net48` | C# 5 (built-in compiler, nothing extra shipped) |
| 2025, 2026 | .NET 8 | `dist/net8` | Modern C# (Roslyn) |
| 2027 | .NET 10 | `dist/net10` | Modern C# (Roslyn) |

The installer picks the right build for each year. Two Revit versions can be open at the same time; Claude then says which one it means with `revit_year`.

## Safety

- The bridge listens on `127.0.0.1` only, so nothing outside your PC can reach it, and every request needs a token stored in your own user profile (`%APPDATA%\RevitMcpBridge`).
- Claude can change your model. Work on a copy or a detached model first, ask it to report before it changes anything, and check the result. You sign the model, not the AI.
- Everything Claude does in one transaction is one undo step in Revit.

## Build it yourself

The compiled add-in is in `dist`. To rebuild it you need the .NET 10 SDK:

```
cd src/RevitMcpBridge
dotnet build -c Release -p:Flavor=net48 -o ../../dist/net48
dotnet build -c Release -p:Flavor=net8  -o ../../dist/net8
dotnet build -c Release -p:Flavor=net10 -o ../../dist/net10
```

The Revit API references come from the `Nice3point.Revit.Api` NuGet packages, so you don't need Revit installed to build.

## Uninstall

Delete `RevitMcpBridge.addin` and the `RevitMcpBridge` folder from `%APPDATA%\Autodesk\Revit\Addins\<year>`, remove the `"revit"` entry from `claude_desktop_config.json`, and delete `C:\Users\<you>\mcp-servers\revit-mcp`.

## License

MIT
