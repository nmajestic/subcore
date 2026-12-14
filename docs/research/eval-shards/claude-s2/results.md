# Subcore Eval Results (claude-code / compare)

## Comparison Summary (`with-subcore` vs `without-subcore`)

| Metric | with-subcore | without-subcore |
| --- | --- | --- |
| Pass Rate | 3/5 (60.0%) | 2/5 (40.0%) |
| Total Tokens | 774,599 | 725,049 |
| Median Tool Calls | 14.0 | 0.0 |
| Total Wall Time (s) | 190.78 | 269.50 |
| Median Wall Time (s) | 29.52 | 0.88 |
| Skill Trigger Recall | 33.3% | 0.0% |
| Skill Trigger Precision | 100.0% | 100.0% |

## Per-Task Results

| Task | Mode | Pass | Wall (s) | Tokens (in/out/cache/total) | Tool Calls | Skill Status | Triggered Skills | Expected Skills |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 06-harmony-postfix | with-subcore | PASS | 49.70 | 16/4212/308867/313095 | 19 | hit | subcore:harmony | harmony |
| 06-harmony-postfix | without-subcore | PASS | 102.22 | 22/5139/357277/362438 | 11 | missed | - | harmony |
| 07-harmony-transpiler | with-subcore | PASS | 108.52 | 18/7094/315657/322769 | 21 | missed | subcore:harmony | harmony, source |
| 07-harmony-transpiler | without-subcore | PASS | 164.71 | 20/12073/350518/362611 | 10 | missed | - | harmony, source |
| 08-debug-broken-mod | with-subcore | PASS | 29.52 | 10/2623/136102/138735 | 14 | missed | subcore:harmony | loop, harmony |
| 08-debug-broken-mod | without-subcore | FAIL | 0.86 | 0/0/0/0 | 0 | missed | - | loop, harmony |
| 09-storyteller-scenario | with-subcore | FAIL | 1.58 | 0/0/0/0 | 0 | missed | - | scenario, storyteller |
| 09-storyteller-scenario | without-subcore | FAIL | 0.83 | 0/0/0/0 | 0 | missed | - | scenario, storyteller |
| 10-migrate-update | with-subcore | FAIL | 1.46 | 0/0/0/0 | 0 | missed | - | migrate, harmony |
| 10-migrate-update | without-subcore | FAIL | 0.88 | 0/0/0/0 | 0 | missed | - | migrate, harmony |
