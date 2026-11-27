# Accuracy probe 20260628_230640
commit `07c8c12`  reps=2  temp=0.0

## Leaderboard (sorted by PRIMARY accuracy)

| config | model | mode | PRIMARY | ID-set | ROT | SHIFT | lat | n |
|---|---|---|---|---|---|---|---|---|
| two_split_audit | claude-sonnet-4.6 | two_split | 17% | 42% | 33% | 42% | 15.61s | 12 |
| composite_prod | claude-sonnet-4.6 | composite | 0% | 17% | 25% | 17% | 15.27s | 12 |
| concat_baseline | claude-sonnet-4.6 | concat | 0% | 8% | 0% | 17% | 14.89s | 12 |
| concat_2img_sys | claude-sonnet-4.6 | concat | 0% | 25% | 0% | 17% | 15.5s | 12 |

## Per-case PRIMARY pass-rate

| config | 136_step2 | 659_step3 | 720_step4 | 758_step5 | 811_step6 | 888_step16 |
|---|---|---|---|---|---|---|
| composite_prod | 0% | 0% | 0% | 0% | 0% | 0% |
| concat_baseline | 0% | 0% | 0% | 0% | 0% | 0% |
| concat_2img_sys | 0% | 0% | 0% | 0% | 0% | 0% |
| two_split_audit | 0% | 0% | 100% | 0% | 0% | 0% |