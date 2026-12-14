# Subcore Eval Results (claude-code / compare)

## Comparison Summary (`with-subcore` vs `without-subcore`)

| Metric | with-subcore | without-subcore |
| --- | --- | --- |
| Pass Rate | 4/5 (80.0%) | 3/5 (60.0%) |
| Total Tokens | 1,231,626 | 655,042 |
| Median Tool Calls | 12.0 | 3.0 |
| Total Wall Time (s) | 265.99 | 153.13 |
| Median Wall Time (s) | 39.35 | 28.49 |
| Skill Trigger Recall | 71.4% | 0.0% |
| Skill Trigger Precision | 100.0% | 100.0% |

## Per-Task Results

| Task | Mode | Pass | Wall (s) | Tokens (in/out/cache/total) | Tool Calls | Skill Status | Triggered Skills | Expected Skills |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 11-ui-settings-window | with-subcore | PASS | 27.14 | 14/3110/172099/175223 | 9 | missed | subcore:ui | ui, saving |
| 11-ui-settings-window | without-subcore | PASS | 22.50 | 6/2576/47843/50425 | 2 | missed | - | ui, saving |
| 12-localization-keyed | with-subcore | FAIL | 39.35 | 10/1983/127073/129066 | 6 | hit | subcore:localization | localization |
| 12-localization-keyed | without-subcore | FAIL | 28.49 | 12/3238/132930/136180 | 6 | missed | - | localization |
| 13-jobs-driver | with-subcore | PASS | 33.90 | 12/3246/180801/184059 | 12 | hit | subcore:jobs | jobs |
| 13-jobs-driver | without-subcore | PASS | 41.67 | 8/2999/94856/97863 | 3 | missed | - | jobs |
| 14-docs-starlight | with-subcore | PASS | 79.94 | 24/5989/449432/455445 | 22 | hit | subcore:docs | docs |
| 14-docs-starlight | without-subcore | PASS | 43.15 | 22/4713/323965/328700 | 11 | missed | - | docs |
| 15-perf-audit | with-subcore | PASS | 85.65 | 16/5540/282277/287833 | 21 | missed | subcore:performance | performance, comps |
| 15-perf-audit | without-subcore | FAIL | 17.32 | 4/903/40967/41874 | 3 | missed | - | performance, comps |
