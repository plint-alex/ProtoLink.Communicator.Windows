# Local Folder Tree Spike (THA1)

Minimal **Windows-only** WPF app: local folder roots, expand/collapse subfolders, **SQLite relative-path store**, **local-first paint**, **serial periodic refresh**, **live Cloud metadata** for mapped roots (Soft Ready fixture remains for offline / unmapped tests), **LBS1 BytePlan apply on fixture only**, a **right children panel**, and **Local / Cloud / Combined look tabs**.

Extends LSS1 (`0.2.0-lss1`) + LFS1 (`0.3.x-lfs1`) + LDB1 (`0.4.0-ldb1`) + LCO1 (`0.5.0-lco1`) + SRP1 + LBS1 (`0.6.0-lbs1`). No Communicator SyncEngine remint; Android/web OOS.

**Version:** `0.7.0-tha1`

## Persist path

SQLite DB (roots + item metadata keyed by `rootId` + relative path):

`%LocalAppData%\ProtoLink\LocalFolderTreeSpike\store.db`

Example: `C:\Users\<you>\AppData\Local\ProtoLink\LocalFolderTreeSpike\store.db`

One-shot migrate: if legacy `state.json` exists beside the DB and the DB has no roots yet, contents are imported then the JSON file is deleted. The spike no longer writes JSON.

Cold start restores roots and **paints saved local statuses from the DB before any cloud phase**. Children panel and chrome lookups query SQLite by parent relative path (indexed). Periodic refresh (15s) and **Refresh now** run: local scan → cloud reconcile → **byte-plan apply on Soft Ready fixture only**; a new update does not start while the previous is running (`SerialUpdateGuard`).

## Live Cloud (THA1)

When Communicator login works (`%LocalAppData%\ProtoLinkCommunicator\token.dat`) **and** the loaded root is covered by `cloud-sync-mappings.json` (exact map or nested subtree), Cloud look lists **live** names / size / hash from `GetEntities` + `Files/getFile`. Soft Ready fixture is **not** used for those mapped roots.

Live reconcile **marks** Add/Update/Remove for Combined honesty. It does **not** apply those plans (mapped trees stay untouched). Unmapped / unsigned roots keep the Soft Ready fixture + LBS1 apply.

Missing local root: keep the root, Incomplete gray, soft-fail that item, continue the pass (NFR-SYNC-1 spirit).

Headless compare dump:

```powershell
LocalFolderTreeSpike.exe --inventory "$env:TEMP\tha1-inventory.txt" "D:\Cloud\User_Test_1" "D:\- Projects\Protolink.ru\Deploy"
```

## Look tabs (LCO1 held)

| Tab | What you see |
|-----|----------------|
| **Local** | Local-present inventory only (hides cloud-only Add rows). No sync-status / BytePlan invent. |
| **Cloud** | Cloud-present inventory only (hides local-only Remove rows; hides rows before cloud meta). Size/hash are live Cloud values. |
| **Combined** | Full union with LFS1 sync statuses + BytePlan honesty while debt exists. |

Switching looks keeps expand + selection when the same path still exists (SRP1 soft). Shared tree + children chrome; filter is projection-only (`LookFilter` / `ChildrenProjector`).

## Status chrome (FTM1 / MQI1 spirit) — Combined look

| Chrome | Color | Rule |
|--------|-------|------|
| Incomplete | gray `#8E8E8E` | children or cloud meta not yet known; Incomplete kids demote Mapped parent |
| Mapped | green `#43A047` | completely known/synced only — never invented |
| MappedNotSynced | red | known debt (Update / local-vs-cloud) |
| Local / Cloud | yellow / blue | Remove / Add byte plans |

## Byte plan (LBS1 apply — fixture only)

After local paint + scan, Soft Ready disposable cloud fixture **marks** files Add / Update / Remove, then **applies** them in the same serial update. Live Cloud mapped roots skip apply.

| Plan | Apply |
|------|--------|
| **Add** | Write Soft Ready payload (create parent dirs); set size/hash; clear plan → Mapped |
| **Update** | Replace local bytes with Soft Ready payload; refresh size/hash; clear plan |
| **Remove** | Delete local file (missing → soft-fail continue + drop row) |

Soft-fail per item and continue (NFR-SYNC-1 spirit). Soft Ready debt is **idempotent**: Update only while first non-demo file still differs from the Soft Ready body; Add only while `_lfs1_cloud_only.txt` is missing; Remove only targets `_lbs1_remove_me.txt` when present (drop that leaf in the folder to exercise Remove live).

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

1. Click **Add folder…** and pick a local directory (persisted to SQLite; Incomplete gray until scan+cloud).
2. Use **Local** / **Cloud** / **Combined** look tabs to switch inventory projection.
3. Expand tree nodes (status dot = sync chrome on Combined only; neutral on Local/Cloud).
4. Select a folder → right panel follows the active look filter. Cloud look Size/Hash are live when the root is mapped and login works.
5. Wait for the timer or click **Refresh now** — mapped roots read live Cloud; unmapped roots keep Soft Ready marks then apply. Overlapping updates are skipped.
6. **Non-destructive refresh:** Refresh / 15s timer keep expand paths **and** TreeView selection (children panel stays on that folder).

### Soft Ready demo leaves (unmapped / offline only)

| Leaf | Role |
|------|------|
| `_lfs1_cloud_only.txt` | Soft Ready **Add** (created once) |
| first non-demo file | Soft Ready **Update** once (rewritten to Soft Ready body) |
| `_lbs1_remove_me.txt` | Soft Ready **Remove** when present |

## Scope

- **In:** multi-root local tree, SQLite relative store, local-first paint order, serial refresh, live Cloud metadata for mapped roots, Soft Ready BytePlan mark+apply on fixture, children panel, preserve expand+selection on refresh, Local/Cloud/Combined look tabs.
- **Out:** full SyncEngine, Communicator chrome remint, Android/web, OPEN LCO2 Communicator look port.
