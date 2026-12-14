# subcore

Agentic development kit for RimWorld 1.7 modding on Linux.

## Docs

- [v0.1.0 findings](docs/findings/v0.1.0.md): what the research spike found about RimWorld 1.7 on
  Linux, and how it shapes the rest of the plan. Start here.
- [Research docs](docs/research/) and [Harmony 3.0 notes](docs/harmony/harmony-3.md): the evidence
  behind the findings, one doc per research issue.

## Development

Needs the .NET 10 SDK. Building and testing does not need RimWorld.

```
dotnet format --verify-no-changes
dotnet build -c Release -warnaserror
dotnet test -c Release
```

CI runs the same three commands on every push and pull request.

| Folder | Contents |
| --- | --- |
| `src/Subcore.Core` | Shared logic. The other two are thin front ends over it. |
| `src/Subcore.Cli` | The `subcore` command line. |
| `src/Subcore.Mcp` | The MCP server. |
| `tests/Subcore.Tests` | Unit tests, plus the smoke test below. |
| `tests/Harmony3Facts` | Checks that the documented Harmony 3 facts still hold. |
| `fixtures/` | Small original mods the tests run against. See [fixtures/README.md](fixtures/README.md). |

The smoke test needs a RimWorld 1.7 install, so it only runs on request and never in CI:

```
SUBCORE_GAME_DIR=/path/to/RimWorld dotnet test tests/Subcore.Tests --filter TestCategory=Smoke
```
