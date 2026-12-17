# Local Folder Tree Spike (LSS1)

Minimal **Windows-only** WPF app: local folder roots, expand/collapse subfolders, **persisted local state**, **serial periodic refresh**, and a **right children panel** (name / size / hash / stateUpdatedAt). No SyncEngine, Cloud, Api, Map, Notes, or Messenger.

**Version:** `0.2.0-lss1` (extends CLOSED LTA1 `0.1.0-lta1`).

## Persist path

State JSON (roots + item metadata):

`%LocalAppData%\ProtoLink\LocalFolderTreeSpike\state.json`

Example: `C:\Users\<you>\AppData\Local\ProtoLink\LocalFolderTreeSpike\state.json`

Cold start restores roots from this file without re-picking folders. Periodic refresh (15s) and **Refresh now** re-scan disk; a new update does not start while the previous is running.

## Run

From repo root (`ProtoLink.Communicator.Windows`):

```powershell
dotnet run --project LocalFolderTreeSpike
```

Or build then start the exe:

```powershell
dotnet build LocalFolderTreeSpike\LocalFolderTreeSpike.csproj -c Debug
Start-Process "LocalFolderTreeSpike\bin\Debug\net10.0-windows\LocalFolderTreeSpike.exe"
```

## Use

1. Click **Add folder…** and pick a local directory (persisted immediately; scan fills metadata).
2. Expand tree nodes for subfolders (lazy disk load).
3. Select a folder → right panel lists **direct children** (files + folders) with name, size, hash, stateUpdatedAt.
4. Wait for the timer or click **Refresh now** — overlapping updates are skipped.

## Scope

- **In:** multi-root local tree, persist/restore, serial refresh, children panel columns.
- **Out:** sync, cloud, Communicator chrome, Android/web.
