# Accuracy probe 20260704_domestic
commit `07c8c12`  reps=2  temp=0.0

## Leaderboard (sorted by PRODUCT accuracy)

| config | model | mode | PRODUCT | id_recall | strict PRIMARY | ID-set | lat | n |
|---|---|---|---|---|---|---|---|---|
| ts_ernie45vl | ernie-4.5-vl-424b-a47b | two_split | 50% | 67% | 0% | 33% | 14.43s | 12 |
| ts_seed20lite | seed-2.0-lite | two_split | 33% | 83% | 33% | 42% | 27.01s | 12 |
| ts_sonnet46 | claude-sonnet-4.6 | two_split | 17% | 25% | 17% | 25% | 15.64s | 12 |
| ts_qwen3vl235 | qwen3-vl-235b-a22b-instruct | two_split | 17% | 17% | 0% | 0% | 7.98s | 12 |
| ts_qwen3vl30 | qwen3-vl-30b-a3b-instruct | two_split | 0% | 0% | 0% | 0% | 4.03s | 12 |
| ts_glm46v | glm-4.6v | two_split | 0% | 0% | 0% | 0% | 75.81s | 12 |
| ts_kimik26 | kimi-k2.6 | two_split | 0% | 0% | 0% | 0% | 55.94s | 12 |
| ts_step37f | step-3.7-flash | two_split | 0% | 0% | 0% | 0% | 21.52s | 12 |
| ts_minimaxm3 | minimax-m3 | two_split | 0% | 0% | 0% | 0% | 158.38s | 12 |

## Per-case PRODUCT pass-rate

| config | 136_step2 | 659_step3 | 720_step4 | 758_step5 | 811_step6 | 888_step16 |
|---|---|---|---|---|---|---|
| ts_sonnet46 | 0% | 0% | 100% | 0% | 0% | 0% |
| ts_qwen3vl235 | 0% | 0% | 100% | 0% | 0% | 0% |
| ts_qwen3vl30 | 0% | 0% | 0% | 0% | 0% | 0% |
| ts_glm46v | 0% | 0% | 0% | 0% | 0% | 0% |
| ts_seed20lite | 100% | 0% | 0% | 100% | 0% | 0% |
| ts_kimik26 | 0% | 0% | 0% | 0% | 0% | 0% |
| ts_step37f | 0% | 0% | 0% | 0% | 0% | 0% |
| ts_ernie45vl | 0% | 0% | 100% | 100% | 0% | 100% |
| ts_minimaxm3 | 0% | 0% | 0% | 0% | 0% | 0% |