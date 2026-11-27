# Accuracy probe 20260629_003644
commit `07c8c12`  reps=3  temp=0.0

## Leaderboard (sorted by PRODUCT accuracy)

| config | model | mode | PRODUCT | id_recall | strict PRIMARY | ID-set | lat | n |
|---|---|---|---|---|---|---|---|---|
| two_split_v2_old | claude-sonnet-4.6 | two_split | 33% | 50% | 17% | 33% | 15.8s | 18 |
| two_split_v3_new | claude-sonnet-4.6 | two_split | 28% | 44% | 22% | 33% | 15.59s | 18 |
| composite_v_new | claude-sonnet-4.6 | composite | 6% | 6% | 0% | 0% | 4.12s | 18 |

## Per-case PRODUCT pass-rate

| config | 136_step2 | 659_step3 | 720_step4 | 758_step5 | 811_step6 | 888_step16 |
|---|---|---|---|---|---|---|
| two_split_v2_old | 100% | 0% | 100% | 0% | 0% | 0% |
| two_split_v3_new | 33% | 0% | 100% | 0% | 0% | 33% |
| composite_v_new | 33% | 0% | 0% | 0% | 0% | 0% |