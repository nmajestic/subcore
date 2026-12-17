# RimWorld 1.7 Localization (`Keyed`, `DefInjected`, `Strings`, `GrammarResolver`)

## Translation Folder Layout

Place all English source strings under `Languages/English/`:

- **`Languages/English/Keyed/*.xml`**: UI labels, messages, alerts, and C# string keys inside `<LanguageData><MyMod_Key>...</MyMod_Key></LanguageData>`.
- **`Languages/English/DefInjected/<DefType>/*.xml`**: overrides for def fields (`label`, `description`, `jobString`, `stages[0].label`) keyed by `<DefName.fieldPath>`.
- **`Languages/English/Strings/*.txt`**: line-delimited word/name lists consumed by `RulePackDef` or name generators.

## C# String & Grammar Rules

1. Check which def fields require translation (`[MustTranslate]` vs `[NoTranslate]`) via `subcore_def(action="fields", target="<DefType>")`.
2. In C#, call `"MyMod_Key".Translate(...)` returning `TaggedString`; pass named arguments (`NamedArgument`) when formatting pawn names or quantities so translators can reorder placeholders.
3. Never hardcode English prose in C# UI, letters, or inspect strings; prefix keys with your mod identifier to prevent collisions with vanilla or other mods.
4. For procedural text (tales, battle logs, faction names), use `RulePackDef` and `GrammarResolver`. Inspect `subcore_src(action="type", target="Verse.Grammar.GrammarResolver")` for symbol rules and `GrammarRequest` setup.

## Verification

1. Run `subcore_verify(action="lint")` to catch missing translation keys, malformed XML, or untranslated `[MustTranslate]` fields.
2. Check `subcore_log` after launching with dev-mode translation checks enabled to confirm zero missing-key warnings.
