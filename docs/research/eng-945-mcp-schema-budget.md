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

## Version Tracking

| Version | Tools Bytes | Prompts Bytes | Instructions Bytes | Combined Bytes | Est. Tokens | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| v0.4.0 | 4308 | 366 | 507 | 5181 | 1296 | Initial 4-tool dev loop surface (`subcore_status`, `subcore_dev`, `subcore_log`, `subcore_config`) + `test` prompt |
| v0.5.0 | - | - | - | - | - | Pending |
| v0.6.0 | - | - | - | - | - | Pending |
| v0.7.0 | - | - | - | - | - | Pending |
| v0.8.0 | - | - | - | - | - | Pending |
| v0.9.0 | - | - | - | - | - | Pending |
| v0.10.0 | - | - | - | - | - | Pending |
