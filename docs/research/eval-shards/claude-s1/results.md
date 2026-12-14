# Subcore Eval Results (claude-code / compare)

## Comparison Summary (`with-subcore` vs `without-subcore`)

| Metric | with-subcore | without-subcore |
| --- | --- | --- |
| Pass Rate | 2/5 (40.0%) | 1/5 (20.0%) |
| Total Tokens | 411,107 | 140,197 |
| Median Tool Calls | 0.0 | 0.0 |
| Total Wall Time (s) | 122.08 | 426.12 |
| Median Wall Time (s) | 1.58 | 0.98 |
| Skill Trigger Recall | 28.6% | 0.0% |
| Skill Trigger Precision | 100.0% | 100.0% |

## Per-Task Results

| Task | Mode | Pass | Wall (s) | Tokens (in/out/cache/total) | Tool Calls | Skill Status | Triggered Skills | Expected Skills |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 01-beginner-food-item | with-subcore | PASS | 93.85 | 14/4168/238623/242805 | 15 | missed | subcore:tutorial | tutorial, defs |
| 01-beginner-food-item | without-subcore | FAIL | 300.03 | 0/0/0/0 | 0 | missed | - | tutorial, defs |
| 02-beginner-cheaper-patch | with-subcore | PASS | 23.62 | 12/1615/166675/168302 | 8 | hit | subcore:patches | patches |
| 02-beginner-cheaper-patch | without-subcore | PASS | 123.20 | 12/3630/136555/140197 | 6 | missed | - | patches |
| 03-defs-conditional-patch | with-subcore | FAIL | 1.58 | 0/0/0/0 | 0 | missed | - | patches |
| 03-defs-conditional-patch | without-subcore | FAIL | 0.98 | 0/0/0/0 | 0 | missed | - | patches |
| 04-defs-fix-broken | with-subcore | FAIL | 1.55 | 0/0/0/0 | 0 | missed | - | defs |
| 04-defs-fix-broken | without-subcore | FAIL | 0.92 | 0/0/0/0 | 0 | missed | - | defs |
| 05-csharp-thingcomp | with-subcore | FAIL | 1.48 | 0/0/0/0 | 0 | missed | - | comps, saving |
| 05-csharp-thingcomp | without-subcore | FAIL | 0.98 | 0/0/0/0 | 0 | missed | - | comps, saving |
