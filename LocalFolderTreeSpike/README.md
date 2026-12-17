# Local Folder Tree Spike (LFS1)

Minimal **Windows-only** WPF app: local folder roots, expand/collapse subfolders, **persisted local state + statuses**, **local-first paint**, **serial periodic refresh**, **Soft Ready cloud fixture reconcile** with byte-plan Add/Update/Remove markers, and a **right children panel**.

Extends LSS1 (`0.2.0-lss1`). No Communicator SyncEngine remint; Android/web OOS.

**Version:** `0.3.1-lfs1`

## Persist path

State JSON (roots + item metadata + chrome/byte-plan):

`%LocalAppData%\ProtoLink\LocalFolderTreeSpike\state.json`

Example: `C:\Users\<you>\AppData\Local\ProtoLink\LocalFolderTreeSpike\state.json`

Cold start restores roots and **paints saved local statuses before any cloud phase**. Periodic refresh (15s) and **Refresh now** run: local scan → cloud fixture reconcile; a new update does not start while the previous is running (`SerialUpdateGuard`).

## Status chrome (FTM1 / MQI1 spirit)

| Chrome | Color | Rule |
|--------|-------|------|
| Incomplete | gray `#8E8E8E` | children or cloud meta not yet known; Incomplete kids demote Mapped parent |
| Mapped | green `#43A047` | completely known/synced only — never invented |
| MappedNotSynced | red | known debt (Update / local-vs-cloud) |
| Local / Cloud | yellow / blue | Remove / Add byte plans |

## Byte plan

After local paint + scan, Soft Ready disposable cloud fixture marks files **Add** / **Update** / **Remove** (visible in Status bar count + Children panel **BytePlan** column).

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

1. Click **Add folder…** and pick a local directory (persisted; Incomplete gray until scan+cloud).
2. Expand tree nodes (status dot = chrome color).
3. Select a folder → right panel: name, **Status**, **BytePlan**, size, hash, stateUpdatedAt.
4. Wait for the timer or click **Refresh now** — overlapping updates are skipped.
5. **Non-destructive refresh:** Refresh / 15s timer keep expand paths **and** TreeView selection (children panel stays on that folder). `Roots.Clear` no longer wipes `_selectedFolderPath`; selection restores via `FolderNode.IsSelected` + `TreeSelectionPreserve` (SRP1 / tip `0.3.1-lfs1`).

### Status meanings (dot colors)

| Label | Color | Meaning |
|-------|-------|---------|
| Incomplete | gray | kids or cloud meta not known yet |
| Mapped | green | completely known + synced — **not** “local-only” |
| MappedNotSynced | red | known sync debt (Update / local≠cloud); Soft Ready fixture invents debt so root often rolls up red |
| Local | yellow | local-only / Remove plan (on disk, not in cloud) |
| Cloud | blue | cloud-only / Add plan |

Size + hash appear on **file** rows in the Children panel (folders show `—`). Soft Ready fixture marks intentional Update/Add/Remove — red root is expected demo debt, not a “local-only” bug.

## Scope

- **In:** multi-root local tree, persist/restore statuses, local-first paint order, serial refresh, Soft Ready cloud fixture byte plans, children panel, preserve expand+selection on refresh.
- **Out:** full SyncEngine, Communicator chrome remint, Android/web.

