# External FileSystem Providers (Protocol v1)

This fork extends AssetRipper with a generic, language-agnostic **External FileSystem Provider** interface. Any external script or executable (Python, Node.js, Go, Rust, etc.) can inspect loaded game paths and return per-file streaming decryption or redirection rules — without modifying or recompiling AssetRipper and without bundling third-party decryptor code into this GPLv3 repository.

## Security Model

- AssetRipper **only** executes providers explicitly listed in `external_providers.json` (or managed through the **View → External Providers** Web UI page).
- It **never** automatically discovers or runs scripts located inside game folders.
- Config file path:
  1. `ASSETRIPPER_EXTERNAL_PROVIDERS` environment variable (if set), or
  2. `<AssetRipper executable directory>/external_providers.json`.
- Each provider is executed with a configurable timeout (`1–600` seconds, default `120`). Failures and timeouts are logged as warnings and fall back gracefully without crashing AssetRipper.

## Configuration File Schema (`external_providers.json`)

```json
{
  "version": 1,
  "providers": [
    {
      "id": "my-provider",
      "name": "My Bundle Provider",
      "enabled": true,
      "command": "node",
      "args": ["D:\\path\\to\\provider.mjs"],
      "workingDirectory": null,
      "timeoutSeconds": 120
    }
  ]
}
```

## Stdin / Stdout JSON Contract

### Request (sent on `stdin`, UTF-8)

```json
{
  "protocolVersion": 1,
  "paths": ["D:\\Games\\ExampleUnityGame"]
}
```

### Response (printed on `stdout`, UTF-8)

- Write progress/diagnostic logs to `stderr`, **never** `stdout`.
- If your provider does not apply to the given paths, return immediately:

```json
{ "matched": false }
```

- If matched, return per-file transform rules (first matching provider wins per normalized file path):

```json
{
  "matched": true,
  "provider": "example-provider",
  "message": "Detected 3 obfuscated bundles",
  "files": [
    {
      "path": "D:\\Games\\ExampleUnityGame\\Data\\StreamingAssets\\a.bundle",
      "transform": "strip_prefix",
      "offset": 16
    },
    {
      "path": "D:\\Games\\ExampleUnityGame\\Data\\StreamingAssets\\b.bundle",
      "transform": "xor",
      "keyHex": "deadbeef",
      "maxBytes": 256
    },
    {
      "path": "D:\\Games\\ExampleUnityGame\\Data\\StreamingAssets\\c.bundle",
      "transform": "aes_ctr",
      "keyHex": "00112233445566778899aabbccddeeff",
      "ivHex": "ffeeddccbbaa99887766554433221100",
      "counterEndian": "big"
    },
    {
      "path": "D:\\Games\\ExampleUnityGame\\Data\\StreamingAssets\\d.bundle",
      "transform": "aes_ctr_seekable",
      "keyHex": "<32-byte-hex>"
    },
    {
      "path": "D:\\Games\\ExampleUnityGame\\Data\\StreamingAssets\\e.bundle",
      "transform": "redirect",
      "targetPath": "C:\\Temp\\decrypted_e.bundle"
    }
  ]
}
```

## Built-in Transforms

| `transform` | Parameters | Behavior |
|---|---|---|
| `strip_prefix` | `offset` (int64 ≥ 0) | Zero-copy view starting at byte `offset` (skips fake headers). |
| `xor` | `keyHex` (non-empty hex), optional `maxBytes` (int64 ≥ 0) | Repeating-key XOR, optionally limited to the first `maxBytes` bytes. |
| `aes_ctr` | `keyHex` (16/24/32-byte hex), `ivHex` (16-byte hex), optional `counterEndian` (`"big"` \| `"little"`, default `"big"`) | Random-access standard AES-CTR (hardware AES-NI accelerated). |
| `aes_ctr_seekable` | `keyHex` (16/24/32-byte hex) **or** (`password` + `salt`, optional `iterations` default `1000`) | Random-access AES-CTR with 1-based little-endian 64-bit block counter (PBKDF2-SHA1 key derivation when using `password` + `salt`, right-padded with `'0'` to length 8). |
| `redirect` | `targetPath` (file path) | Escape hatch for non-seekable encryption (CBC, custom compression/containers): transparently reads from an externally decrypted file. |

## Starter Template (Python)

```python
import json
import sys

req = json.load(sys.stdin)
paths = req.get("paths", [])

# TODO: inspect paths quickly; return matched=False if not applicable.
print(json.dumps({
    "matched": False,
    "provider": "my-python-provider"
}))
```

## Starter Template (Node.js ESM)

```js
let raw = ''
for await (const chunk of process.stdin) raw += chunk
const req = JSON.parse(raw)

// TODO: inspect req.paths quickly; return matched: false if not applicable.
process.stdout.write(JSON.stringify({
  matched: false,
  provider: 'my-node-provider',
}) + '\n')
```

## Managing Providers in the Web UI

Start AssetRipper and navigate to **View → External Providers** (`/ExternalProviders`) to:

- View the active `external_providers.json` path and status of each registered provider
- Add, enable/disable, or remove providers
- Test a single provider against a game folder path and inspect elapsed time, transform breakdown, and `stderr` logs
