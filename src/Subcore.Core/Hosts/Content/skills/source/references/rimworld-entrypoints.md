# Common RimWorld 1.7 C# Entry Points

Use these starting targets with `subcore_src` (`type`, `subtypes`, `overrides`, `callers`, `refs`, `source`) instead of guessing file paths.

## Ticking & Simulation Loop

| Area | Key Types & Members | Suggested Query |
| --- | --- | --- |
| Global tick pump | `Verse.TickManager.DoSingleTick`, `Verse.TickList.Tick` | `callees` on `Verse.TickManager.DoSingleTick` |
| Map & world ticks | `Verse.Map.MapPreTick`, `Verse.Map.MapPostTick`, `RimWorld.Planet.World.WorldTick` | `callees` or `callers` |
| Thing & Pawn ticks | `Verse.Thing.Tick`, `Verse.Thing.TickRare`, `Verse.Thing.TickLong`, `Verse.Pawn.Tick` | `overrides` or `source` |
| Map/Game/World components | `Verse.MapComponent`, `Verse.GameComponent`, `RimWorld.Planet.WorldComponent` | `subtypes` or `type` |

## ThingComps & Mod Extensions

| Area | Key Types & Members | Suggested Query |
| --- | --- | --- |
| Component lifecycle | `Verse.ThingComp` (`CompTick`, `CompTickRare`, `PostSpawnSetup`, `PostExposeData`, `CompInspectStringExtra`, `CompGetGizmosExtra`) | `type` on `Verse.ThingComp`, `overrides` on `Verse.ThingComp.CompTick` |
| Comp properties | `Verse.CompProperties` (`compClass`, `ConfigErrors`) | `subtypes` on `Verse.CompProperties` |
| Def extensions | `Verse.DefModExtension`, `Verse.Def.GetModExtension` | `subtypes` on `Verse.DefModExtension` |

## AI, Jobs, Toils & ThinkNodes

| Area | Key Types & Members | Suggested Query |
| --- | --- | --- |
| Job selection | `Verse.AI.ThinkNode`, `Verse.AI.ThinkNode_JobGiver`, `RimWorld.WorkGiver_Scanner` | `subtypes` with `namespace_filter` |
| Job execution | `Verse.AI.JobDriver` (`TryMakePreToilReservations`, `MakeNewToils`), `Verse.AI.Toil`, `Verse.AI.Pawn_JobTracker` | `subtypes` on `Verse.AI.JobDriver`, `type` on `Verse.AI.Pawn_JobTracker` |
| Pawn damage & death | `Verse.Thing.TakeDamage`, `Verse.Pawn.Kill`, `Verse.DamageWorker` | `callers` on `Verse.Pawn.Kill`, `subtypes` on `Verse.DamageWorker` |

## UI Windows, Tabs & Gizmos

| Area | Key Types & Members | Suggested Query |
| --- | --- | --- |
| Windows & dialogs | `Verse.Window` (`DoWindowContents`, `PreOpen`, `PostClose`), `Verse.WindowStack` | `subtypes` on `Verse.Window`, `type` on `Verse.Window` |
| Inspect tabs | `Verse.InspectTabBase`, `RimWorld.ITab` (`FillTab`, `IsVisible`) | `subtypes` on `RimWorld.ITab` |
| Main tabs & gizmos | `RimWorld.MainTabWindow`, `Verse.Command`, `Verse.Command_Action`, `Verse.Gizmo` | `subtypes` or `type` |
| Mod settings | `Verse.Mod` (`DoSettingsWindowContents`, `SettingsCategory`), `Verse.ModSettings` | `type` on `Verse.Mod` |

## Saving, Defs & Storytellers

| Area | Key Types & Members | Suggested Query |
| --- | --- | --- |
| Save/load serialization | `Verse.IExposable` (`ExposeData`), `Verse.Scribe`, `Verse.Scribe_Values`, `Verse.Scribe_Deep`, `Verse.Scribe_References` | `subtypes` on `Verse.IExposable` (narrow with `namespace_filter`) |
| Def loading & cross-refs | `Verse.Def`, `Verse.ThingDef`, `Verse.DefDatabase`1`, `Verse.PlayDataLoader` | `refs` on def fields, `type` on `Verse.Def` |
| Storytellers & incidents | `RimWorld.StorytellerComp`, `RimWorld.IncidentWorker` (`CanFireNowSub`, `TryExecuteWorker`) | `subtypes` on `RimWorld.StorytellerComp` or `RimWorld.IncidentWorker` |
