# Local Folder Tree Spike (LTA1)

Minimal **Windows-only** WPF app: add local folder roots and expand/collapse **subfolders from disk**. No SyncEngine, Cloud, Api, Map, Notes, or Messenger.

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

1. Click **Add folder…** and pick a local directory.
2. The root appears in the tree.
3. Expand a node to load real disk subfolders (lazy, on expand).

## Scope

- **In:** multi-root local tree, expand/collapse, offline disk read.
- **Out (v1):** sync, cloud, files pane, status colors, Android/web.
