# RimWorld 1.7 Performance & Tick Budget Discipline

## Tick Budgets & Hot Paths

RimWorld targets **60 TPS** (**16.6 ms/tick** total across simulation and rendering at 1x, and tighter at 3x/4x). Every unnecessary per-tick allocation or scan degrades colony TPS:

- **Avoid hot-path Harmony patches**: never patch `Tick()`, `Draw()`, `DrawAt()`, or `NeedInterval()` unless strictly required and gated by fast early returns.
- **Prefer coarse intervals**: use `CompTickRare()` (250 ticks) or `CompTickLong()` (2000 ticks), or gate work in `MapComponentTick` / `GameComponentTick` with `GenTicks.TicksGame % interval == 0` or `thing.IsHashIntervalTick(interval)`.

## Caching & Allocation Discipline

- **Zero per-tick LINQ / GC pressure**: avoid `.Where()`, `.Select()`, `.ToList()`, `foreach` over allocating enumerators, and string concatenation inside `Tick` or `Draw` paths.
- **Reuse buffers**: pre-allocate `List<T>` scratch buffers and iterate with `for` loops in hot paths.
- **Cache expensive lookups**: cache `ThingComp` lookups (`GetComp<T>()`), `MapComponent` references (`map.GetComponent<T>()`), and `DefDatabase` queries in `PostSpawnSetup` or static readonly fields.

## Measurement & Profiling Workflow

1. Inspect vanilla hot-path callers before patching with `subcore_src(action="callers", target="<Type.Method>")`.
2. Measure baseline and post-change frame/tick times in a live colony using `subcore_link_read(action="perf")`.
3. Run a deterministic `subcore_scenario` benchmark and compare `mean_tps` and `min_tps` before and after your change.
4. If `min_tps` drops or GC spikes appear, move work to `CompTickRare` / `CompTickLong` or cache results across ticks.
