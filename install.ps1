# Revit MCP installer for Claude Desktop (Windows).
# Run it by double-clicking install.bat, or with the one-line command in the README.
# It installs uv if missing, puts the bridge add-in into every Revit version on this PC,
# installs the small MCP server and adds it to Claude Desktop's config (with a backup).
$ErrorActionPreference = 'Stop'
$Name    = 'revit'
$Repo    = 'Abdelrahman-Eissawy/revit-mcp'
$Branch  = 'main'
$Target  = Join-Path $env:USERPROFILE 'mcp-servers\revit-mcp'

function Step($text) { Write-Host "`n== $text" -ForegroundColor Cyan }

# 1. uv (sets up Python and the packages)
Step 'Checking uv'
$uvCmd = Get-Command uv -ErrorAction SilentlyContinue
if ($uvCmd) { $uv = $uvCmd.Source }
else {
    Write-Host 'uv not found. Installing it from astral.sh ...'
    Invoke-RestMethod https://astral.sh/uv/install.ps1 | Invoke-Expression
    $uv = Join-Path $env:USERPROFILE '.local\bin\uv.exe'
    if (-not (Test-Path $uv)) { throw 'uv was installed but uv.exe was not found. Close this window, open a new one and run the installer again.' }
}
Write-Host "uv: $uv"

# 2. Files: from this folder if the script sits next to them, otherwise downloaded from GitHub
Step "Copying the files to $Target"
New-Item -ItemType Directory -Force -Path $Target | Out-Null
$here = if ($PSScriptRoot) { $PSScriptRoot } else { '' }
if ($here -and (Test-Path (Join-Path $here 'dist'))) { $src = $here }
else {
    $zip = Join-Path $env:TEMP 'revit-mcp.zip'
    $tmp = Join-Path $env:TEMP 'revit-mcp-unzip'
    Invoke-WebRequest "https://github.com/$Repo/archive/refs/heads/$Branch.zip" -OutFile $zip -UseBasicParsing
    if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
    Expand-Archive $zip -DestinationPath $tmp
    $src = (Get-ChildItem $tmp -Directory | Select-Object -First 1).FullName
}
if ((Resolve-Path $src).Path.TrimEnd('\') -ne (Resolve-Path $Target).Path.TrimEnd('\')) {
    Copy-Item (Join-Path $src 'server'), (Join-Path $src 'dist') -Destination $Target -Recurse -Force
}
# Files that came from the internet are marked "blocked", and Revit refuses to load blocked add-ins.
try { Get-ChildItem $Target -Recurse -File | Unblock-File -ErrorAction SilentlyContinue } catch { }

# 3. Python packages
Step 'Installing Python packages (mcp)'
& $uv sync --directory (Join-Path $Target 'server')
if ($LASTEXITCODE -ne 0) { throw 'uv sync failed. Read the message above, then run the installer again.' }

# 4. The add-in, into every Revit found on this PC
Step 'Installing the bridge add-in into Revit'
$addinsRoot = Join-Path $env:APPDATA 'Autodesk\Revit\Addins'
$years = @()
foreach ($y in 2019..2032) {
    $has = (Test-Path "C:\Program Files\Autodesk\Revit $y\Revit.exe") -or (Test-Path "C:\ProgramData\Autodesk\RVT $y") -or (Test-Path (Join-Path $addinsRoot "$y"))
    if ($has) { $years += $y }
}
if ($years.Count -eq 0) { Write-Host 'No Revit was found on this PC. Install Revit, then run this installer again.' -ForegroundColor Yellow }
$manifest = @'
<?xml version="1.0" encoding="utf-8"?>
<RevitAddIns>
  <AddIn Type="Application">
    <Name>Revit MCP Bridge</Name>
    <Assembly>RevitMcpBridge\RevitMcpBridge.dll</Assembly>
    <AddInId>6F0C2B7E-41D3-4E0A-9B5C-3A7D1E8F2C94</AddInId>
    <FullClassName>RevitMcpBridge.App</FullClassName>
    <VendorId>AEMCP</VendorId>
    <VendorDescription>Revit MCP Bridge, github.com/Abdelrahman-Eissawy/revit-mcp</VendorDescription>
  </AddIn>
</RevitAddIns>
'@
$locked = @()
foreach ($y in $years) {
    $flavor = if ($y -le 2024) { 'net48' } elseif ($y -le 2026) { 'net8' } else { 'net10' }
    $dest = Join-Path $addinsRoot "$y\RevitMcpBridge"
    try {
        New-Item -ItemType Directory -Force -Path $dest | Out-Null
        Copy-Item (Join-Path $Target "dist\$flavor\*") -Destination $dest -Force
        [IO.File]::WriteAllText((Join-Path $addinsRoot "$y\RevitMcpBridge.addin"), $manifest, (New-Object Text.UTF8Encoding($false)))
        Write-Host "Revit $y : installed"
    } catch {
        $locked += $y
        Write-Host "Revit $y : could not copy the add-in. Close Revit $y and run the installer again." -ForegroundColor Yellow
    }
}

# 5. Claude Desktop config. The Microsoft Store / MSIX build keeps its own copy, so both places are updated.
Step 'Adding the server to Claude Desktop'
$configs = @((Join-Path $env:APPDATA 'Claude\claude_desktop_config.json'))
Get-ChildItem (Join-Path $env:LOCALAPPDATA 'Packages') -Directory -Filter 'Claude_*' -ErrorAction SilentlyContinue | ForEach-Object {
    $configs += (Join-Path $_.FullName 'LocalCache\Roaming\Claude\claude_desktop_config.json')
}
$entry = [pscustomobject]@{ command = $uv; args = @('--directory', (Join-Path $Target 'server'), 'run', 'server.py') }
$done = 0
foreach ($path in $configs) {
    $dir = Split-Path $path
    if (-not (Test-Path $dir)) { continue }   # that build of Claude Desktop isn't installed
    $cfg = [pscustomobject]@{}
    if (Test-Path $path) {
        $raw = [IO.File]::ReadAllText($path)
        if ($raw.Trim()) {
            try { $cfg = $raw | ConvertFrom-Json } catch { throw "Could not read $path (it is not valid JSON). Fix or delete it, then run the installer again." }
            Copy-Item $path "$path.backup-$(Get-Date -Format yyyyMMdd-HHmmss)"
        }
    }
    if (-not $cfg.PSObject.Properties['mcpServers']) { $cfg | Add-Member -NotePropertyName mcpServers -NotePropertyValue ([pscustomobject]@{}) }
    if ($cfg.mcpServers.PSObject.Properties[$Name]) { $cfg.mcpServers.PSObject.Properties.Remove($Name) }
    $cfg.mcpServers | Add-Member -NotePropertyName $Name -NotePropertyValue $entry
    [IO.File]::WriteAllText($path, ($cfg | ConvertTo-Json -Depth 32), (New-Object Text.UTF8Encoding($false)))
    Write-Host "Updated $path"
    $done++
}
if ($done -eq 0) {
    Write-Host 'Claude Desktop was not found on this PC. Install it from https://claude.ai/download, open it once, then run this installer again.' -ForegroundColor Yellow
    exit 1
}

Step 'Done'
Write-Host '1) Close Revit if it is open, then start it. The first time, Revit asks about "Revit MCP Bridge": choose Always Load.'
Write-Host '2) Quit Claude Desktop fully (right-click its icon near the clock, Quit) and open it again.'
Write-Host '3) In a Claude chat, ask: "Check the Revit connection."'
