# RimWorld 1.7 XML PatchOperations & XPath Reference

Patch files live in `Patches/*.xml` inside `<Patch>...</Patch>` and contain `<Operation Class="PatchOperation...">` elements.

## All 13 Vanilla `PatchOperation` Classes

| Class | Purpose | Required Child Elements | Optional / Notes |
| --- | --- | --- | --- |
| `PatchOperationAdd` | Append/prepend child nodes inside matched node(s) | `<xpath>`, `<value>` | `<order>` (`Append` default, or `Prepend`) |
| `PatchOperationReplace` | Replace matched node(s) with `<value>` contents | `<xpath>`, `<value>` | `<value>` replaces the matched node itself |
| `PatchOperationRemove` | Delete matched node(s) | `<xpath>` | Fails if XPath matches 0 nodes |
| `PatchOperationInsert` | Insert `<value>` as sibling before/after matched node | `<xpath>`, `<value>` | `<order>` (`Prepend` = before, `Append` = after) |
| `PatchOperationAddModExtension` | Add `<modExtensions>` (creating it if absent) | `<xpath>`, `<value>` | `<value>` holds `<li Class="...">` items |
| `PatchOperationSetName` | Rename matched XML element tag(s) | `<xpath>`, `<name>` | Changes tag name, keeps children/attributes |
| `PatchOperationAttributeAdd` | Add attribute if not already present | `<xpath>`, `<attribute>`, `<value>` | `<value>` is plain text |
| `PatchOperationAttributeSet` | Set or overwrite attribute value | `<xpath>`, `<attribute>`, `<value>` | Creates attribute if missing |
| `PatchOperationAttributeRemove` | Remove attribute from matched node(s) | `<xpath>`, `<attribute>` | Succeeds only if attribute existed |
| `PatchOperationSequence` | Run `<operations>` list in order; stops on first failure | `<operations>` (`<li>` ops) | Rollback does **not** occur on partial failure |
| `PatchOperationConditional` | Branch on whether `<xpath>` matches >= 1 node | `<xpath>`, `<match>` and/or `<nomatch>` | Great for adding missing tags vs. replacing existing ones |
| `PatchOperationTest` | Assert `<xpath>` matches >= 1 node without modifying XML | `<xpath>` | Useful inside `Sequence` |
| `PatchOperationFindMod` | Branch on whether listed mod(s) are active | `<mods>` (`<li>Name</li>`), `<match>`/`<nomatch>` | Matches if **any** listed mod is active |

## `success` Attribute Modes

Every `PatchOperation` supports `success="Normal|Always|Invert|Never"` on `<Operation>`:
- `Normal` (default): succeeds when the operation applies.
- `Always`: always reports success even if XPath matched 0 nodes (useful for optional tweaks).
- `Invert`: succeeds only when the operation fails (e.g. asserting a node is absent).
- `Never`: always reports failure.

## `FindMod` vs. `MayRequire` (Critical Distinction)

- **`PatchOperationFindMod`** matches a mod's **display `<name>`** from `About.xml` (e.g. `<li>Biotech</li>`, `<li>Royalty</li>`).
- **`MayRequire` / `MayRequireAnyOf`** XML attributes match lowercase **`packageId`** (e.g. `MayRequire="Ludeon.RimWorld.Biotech"`).

Mixing these up is a common silent failure!

## Common XPath Pitfalls & Fixes

1. **Patching an inherited field not written on the child def:**
   XPath runs **before** `ParentName` inheritance. If `Wall` inherits `<costStuffCount>` or `<statBases>` from `BuildingBase`, an XPath targeting `Defs/ThingDef[defName="Wall"]/statBases/...` will match 0 nodes if `statBases` is only on `BuildingBase`.
   - **Fix:** Use `PatchOperationConditional` on the child (`<match>` replaces, `<nomatch>` adds the missing container/tag), or patch the `Name="..."` parent directly if all children should change.
2. **Missing `Defs/` prefix or wrong casing:**
   XPath is case-sensitive. Always start from `Defs/` (e.g. `Defs/ThingDef[defName="Wall"]/costStuffCount`). Watch `defName`, `ThingDef`, `statBases`, `costList`.
3. **Overly broad XPaths:**
   `Defs/ThingDef/statBases` matches hundreds of defs. Always scope with `[defName="..."]` or `[parent::*]` predicates and check match counts in `subcore_verify(action="patch_test")`.
4. **Duplicating or omitting `<value>` wrappers:**
   - `PatchOperationReplace` replaces the **matched node itself**, so `<value>` must include the outer tag:
     ```xml
     <Operation Class="PatchOperationReplace">
       <xpath>Defs/ThingDef[defName="Wall"]/costStuffCount</xpath>
       <value><costStuffCount>3</costStuffCount></value>
     </Operation>
     ```
   - `PatchOperationAdd` appends **children inside** the matched node, so `<xpath>` targets the parent container (`.../statBases`) and `<value>` holds the child tag (`<WorkToBuild>100</WorkToBuild>`).
