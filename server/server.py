"""Revit MCP server: lets Claude run C# inside a running Revit through the Revit MCP Bridge add-in.

Run:  uv run server.py   (Claude Desktop starts it for you once it's in claude_desktop_config.json)

Works with every Revit that has the add-in loaded (2019 to 2027 and later). Each running Revit writes its
port and token to %APPDATA%\\RevitMcpBridge\\<year>, and this server finds them there.
"""
import json
import os
import socket

try:  # MCP Python SDK 2.x name
    from mcp.server import MCPServer
except ImportError:  # SDK 1.x name
    from mcp.server.fastmcp import FastMCP as MCPServer

mcp = MCPServer("revit", instructions=(
    "Call revit_status first. It lists each open Revit, its year and which C# version its scripts accept. "
    "Then use revit_exec_csharp to read or change the model with the Revit API. Read before you write, "
    "open your own Transaction for changes, call Quiet(t) on it so Revit never blocks on a dialog, and "
    "report what changed. If two Revit versions are open, pass revit_year."))

ROOT = os.path.join(os.environ.get("APPDATA", ""), "RevitMcpBridge")


def _bridges():
    """Bridges that left a port file: {year: (port, token)}."""
    found = {}
    if os.path.isdir(ROOT):
        for year in sorted(os.listdir(ROOT)):
            d = os.path.join(ROOT, year)
            try:
                with open(os.path.join(d, "port.txt")) as f:
                    port = int(f.read().strip())
                with open(os.path.join(d, "token.txt")) as f:
                    found[year] = (port, f.read().strip())
            except (OSError, ValueError):
                continue
    return found


def _send(port, token, msg, timeout):
    msg = dict(msg, token=token)
    with socket.create_connection(("127.0.0.1", port), timeout=min(timeout, 5)) as s:
        s.settimeout(timeout)
        s.sendall((json.dumps(msg) + "\n").encode("utf-8"))
        buf = b""
        while not buf.endswith(b"\n"):
            chunk = s.recv(65536)
            if not chunk:
                break
            buf += chunk
    return json.loads(buf.decode("utf-8"))


NOT_RUNNING = ("No Revit with the Revit MCP Bridge add-in is running. Open Revit and, the first time, choose "
               "'Always Load' when Revit asks about the add-in. If you never saw that question, run the installer again.")


def _live():
    """Bridges that answer right now: {year: (port, token, status)}."""
    live = {}
    for year, (port, token) in _bridges().items():
        try:
            st = _send(port, token, {"op": "status"}, 5)
            if "error" not in st:
                live[year] = (port, token, st)
        except (OSError, ValueError):
            continue
    return live


def _call(msg, timeout, revit_year=None):
    live = _live()
    if not live:
        return {"error": NOT_RUNNING}
    if revit_year:
        year = str(revit_year)
        if year not in live:
            return {"error": f"Revit {year} is not running with the bridge. Running now: {', '.join(live)}."}
    elif len(live) == 1:
        year = next(iter(live))
    else:
        return {"error": f"More than one Revit is open ({', '.join(live)}). Pass revit_year to choose one."}
    port, token, _ = live[year]
    try:
        return _send(port, token, msg, timeout)
    except socket.timeout:
        return {"error": "Revit did not answer in time. It may be busy or showing a dialog. Check Revit, then try again."}
    except (OSError, ValueError) as ex:
        return {"error": f"Lost the connection to Revit {year} ({ex})."}


@mcp.tool()
def revit_status() -> dict:
    """Check the connection: every open Revit that has the bridge, its version and year, the C# version its
    scripts accept, and queued or running jobs. Call this first."""
    live = _live()
    if not live:
        return {"error": NOT_RUNNING}
    return {"revit": [st for _, _, st in live.values()]}


@mcp.tool()
def revit_exec_csharp(code: str, args: dict | None = None, members: str | None = None,
                      usings: list[str] | None = None, wait: float = 50, revit_year: str | None = None) -> dict:
    """Run C# inside the live Revit process in the Revit API context.
    `code` is the BODY of:
        public static object Run(UIApplication uiapp, Document doc, Dictionary<string,object> args, StringBuilder log)
    doc is the active document (null if none is open). Return numbers, strings, lists or dictionaries;
    an ElementId comes back as its integer value and an XYZ as [x, y, z]. Write progress with log.AppendLine(...).
    `members` is optional extra code placed in the same class (helper methods, nested classes).
    Already imported: System, System.Collections(.Generic), System.Linq, System.Text, System.IO, Autodesk.Revit.DB
    (.Architecture, .Structure), Autodesk.Revit.UI, Autodesk.Revit.ApplicationServices. Add more with `usings`.
    Helpers: S/D/I/B/L(args, key[, default]) read an argument as string/double/long/bool/list;
    Pv(element, "Parameter name") reads an instance or type parameter as text;
    Quiet(transaction) makes Revit drop warnings and roll back on errors instead of showing a dialog that would
    freeze the bridge, and returns an object whose .Messages lists what happened.
    Changes need a Transaction that you open and commit. Revit's internal units are feet.
    Revit 2024 and older compile scripts as C# 5 (revit_status says which): no ?. , no $"" strings, no 'out var'.
    If the work is not finished within `wait` seconds the reply is {pending: true, job: id}; poll with revit_job."""
    return _call({"op": "exec", "code": code, "args": args or {}, "members": members, "usings": usings or [],
                  "wait": wait}, wait + 15, revit_year)


@mcp.tool()
def revit_job(job: str, revit_year: str | None = None) -> dict:
    """State, log and (when finished) result of a revit_exec_csharp job that was still running."""
    return _call({"op": "job", "job": job}, 15, revit_year)


if __name__ == "__main__":
    mcp.run()
