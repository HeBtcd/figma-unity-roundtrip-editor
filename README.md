# figma-unity-roundtrip-editor

Unity Editor UI and in-process host for Figma-to-Unity UI generation and non-destructive roundtrip sync, powered by [`HeBtcd/roundtrip-core`](https://github.com/HeBtcd/roundtrip-core).

## Architecture

- **Reconciliation kernel (in-process)**: `unity/Editor/Core/RoundtripCore/` vendors the zero-dependency C# reference implementation from `HeBtcd/roundtrip-core` (pinned commit and per-file SHA-256 checksums in [`roundtrip-core.json`](./roundtrip-core.json)). No Node sync sidecar is required.
- **Unity integration**: `unity/Editor/{Adapters,Frontend,UI,RoundtripWindow.cs}` handles `design.json` ingestion, `GlobalObjectId` sampling, Companions, transactional prefab writes/rollbacks, and the interactive Editor window.
- **Preview renderer**: `render/figma-render.mjs` renders deterministic previews independently of Unity serialization.
- **Import boundary**: `figma-adapter` (declared in `package.json`) expands Figma exports into canonical `f2u-design/2` `design.json` (fail-closed validation, no Node sidecar fallback) at import time.

## Install in Unity

Add the `unity/` folder as a local UPM package (`com.roundtrip`, Unity 2022.3+, requires `com.unity.ugui` 1.0.0 and `com.unity.textmeshpro` 3.0.9).

## Verify

```bash
npm run check:editor
npm run render:selftest
```
