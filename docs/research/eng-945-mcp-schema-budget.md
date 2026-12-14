# ENG-945: MCP Schema & Instructions Token Budget

Measured over real `StdioClientTransport` against `subcore-mcp.dll` (`ModelContextProtocol` 2.4.1) in `Schema_and_instructions_stay_within_token_budget` (`tests/Subcore.Tests/McpToolTests.cs`).

Token estimate uses `ceil(utf8_bytes / 4)`.

## v0.4.0 Baseline

| Component | UTF-8 Bytes | Est. Tokens | Budget Limit |
| --- | ---: | ---: | ---: |
| `subcore_config` | 1110 | 278 | - |
| `subcore_dev` | 1977 | 495 | - |
| `subcore_log` | 722 | 181 | - |
| `subcore_status` | 494 | 124 | - |
| **Tools array total** (`ListToolsAsync`) | **4308** | **1077** | **< 8192 bytes** |
| **Prompts array total** (`ListPromptsAsync`: `test`) | **366** | **92** | - |
| **Server instructions** (`ServerInstructions`) | **507** | **127** | **< 1024 bytes** |
| **Combined total** | **5181** | **1296** | - |

## v0.5.0

| Component | UTF-8 Bytes | Est. Tokens | Budget Limit |
| --- | ---: | ---: | ---: |
| `subcore_config` | 1110 | 278 | - |
| `subcore_dev` | 1977 | 495 | - |
| `subcore_log` | 722 | 181 | - |
| `subcore_src` | 1499 | 375 | - |
| `subcore_status` | 509 | 128 | - |
| **Tools array total** (`ListToolsAsync`) | **5823** | **1456** | **< 8192 bytes** |
| **Prompts array total** (`ListPromptsAsync`: `test`) | **366** | **92** | - |
| **Server instructions** (`ServerInstructions`) | **666** | **167** | **< 1024 bytes** |
| **Combined total** | **6855** | **1714** | - |

## v0.6.0

| Component | UTF-8 Bytes | Est. Tokens | Budget Limit |
| --- | ---: | ---: | ---: |
| `subcore_config` | 1110 | 278 | - |
| `subcore_def` | 1149 | 288 | - |
| `subcore_dev` | 1977 | 495 | - |
| `subcore_log` | 722 | 181 | - |
| `subcore_src` | 1499 | 375 | - |
| `subcore_status` | 509 | 128 | - |
| `subcore_verify` | 634 | 159 | - |
| **Tools array total** (`ListToolsAsync`) | **7608** | **1902** | **< 8192 bytes** |
| **Prompts array total** (`ListPromptsAsync`: `test`) | **366** | **92** | - |
| **Server instructions** (`ServerInstructions`) | **809** | **203** | **< 1024 bytes** |
| **Combined total** | **8783** | **2196** | - |

## v0.7.0

| Component | UTF-8 Bytes | Est. Tokens | Budget Limit |
| --- | ---: | ---: | ---: |
| `subcore_config` | 901 | 226 | - |
| `subcore_def` | 999 | 250 | - |
| `subcore_dev` | 1557 | 390 | - |
| `subcore_harmony` | 1328 | 332 | - |
| `subcore_log` | 613 | 154 | - |
| `subcore_src` | 1193 | 299 | - |
| `subcore_status` | 509 | 128 | - |
| `subcore_verify` | 634 | 159 | - |
| **Tools array total** (`ListToolsAsync`) | **7743** | **1936** | **< 8192 bytes** |
| **Prompts array total** (`ListPromptsAsync`: `test`) | **366** | **92** | - |
| **Server instructions** (`ServerInstructions`) | **914** | **229** | **< 1024 bytes** |
| **Combined total** | **9023** | **2256** | - |

## Version Tracking

| Version | Tools Bytes | Prompts Bytes | Instructions Bytes | Combined Bytes | Est. Tokens | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| v0.4.0 | 4308 | 366 | 507 | 5181 | 1296 | Initial 4-tool dev loop surface (`subcore_status`, `subcore_dev`, `subcore_log`, `subcore_config`) + `test` prompt |
| v0.5.0 | 5823 | 366 | 666 | 6855 | 1714 | Added `subcore_src` read-only symbol graph & decompiled source tool + updated server instructions |
| v0.6.0 | 7608 | 366 | 809 | 8783 | 2196 | Added `subcore_def` and `subcore_verify` read-only XML def & patch verification tools + updated server instructions |
| v0.7.0 | 7743 | 366 | 914 | 9023 | 2256 | Added `subcore_harmony` read-only Harmony 3.0 tool (`il`, `patch_new`, `patch_check`, `conflicts`, `transpile_match`), tightened tool descriptions, and updated server instructions |
| v0.8.0 | - | - | - | - | - | Pending |
| v0.9.0 | - | - | - | - | - | Pending |
| v0.10.0 | - | - | - | - | - | Pending |
