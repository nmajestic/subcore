# Fixture mods

Small original mods that Subcore's tests run against. Each one is laid out like a separate mod
repo and does not inherit Subcore's build settings.

| Folder | What it covers |
| --- | --- |
| `XmlOnly` | Defs, a patch and a language file. No code, so building it is a no-op. |
| `CSharp` | One assembly, no Harmony. |
| `Harmony` | One assembly with a Harmony postfix. Needs the Harmony mod in game. |
| `MultiProject` | `Api`, `Core` and main mod assemblies plus a test project, in their own solution. |
| `Storyteller` | Custom `StorytellerDef`, `StorytellerComp`, UI `Window`, and `Scenarios/pacing.yaml`. |

Rules:

- They compile against reference packages pinned to exact versions, never against game DLLs.
- Only the mod's own assemblies may end up in `1.7/Assemblies/`. `Subcore.Tests` checks this.
- They contain no game content. Where a def needs a texture, it points at a path the game provides.
