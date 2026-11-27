# Accuracy probe 20260628_222832
commit `07c8c12`  reps=2  temp=0.0

## Leaderboard (sorted by PRIMARY accuracy)

| config | model | mode | PRIMARY | ID-set | ROT | SHIFT | lat | n |
|---|---|---|---|---|---|---|---|---|
| two_split_sonnet | claude-sonnet-4.6 | two_split | 33% | 58% | 33% | 33% | 16.19s | 12 |
| two_split_audit | claude-sonnet-4.6 | two_split | 25% | 50% | 33% | 42% | 15.59s | 12 |
| composite_opus | claude-opus-4.8 | composite | 17% | 25% | 25% | 25% | 9.08s | 12 |
| composite_gpt | gpt-5.5 | composite | 17% | 17% | 17% | 33% | 25.22s | 12 |
| two_clean_audit | claude-sonnet-4.6 | two_clean | 8% | 33% | 25% | 25% | 16.0s | 12 |
| two_split_opus | claude-opus-4.8 | two_split | 8% | 17% | 17% | 25% | 8.57s | 12 |
| two_split_gpt | gpt-5.5 | two_split | 8% | 8% | 8% | 25% | 31.11s | 12 |
| composite_prod | claude-sonnet-4.6 | composite | 0% | 0% | 8% | 17% | 15.35s | 12 |
| rect_prod | claude-sonnet-4.6 | rect | 0% | 17% | 33% | 0% | 16.27s | 6 |
| two_split_gemini | gemini-2.5-pro | two_split | 0% | 0% | 0% | 17% | 26.21s | 12 |
| composite_sonnet | claude-sonnet-4.6 | composite | 0% | 0% | 8% | 17% | 15.03s | 12 |
| composite_gemini | gemini-2.5-pro | composite | 0% | 0% | 0% | 17% | 17.73s | 12 |

## Per-case PRIMARY pass-rate

| config | 136_step2 | 659_step3 | 720_step4 | 758_step5 | 811_step6 | 888_step16 |
|---|---|---|---|---|---|---|
| composite_prod | 0% | 0% | 0% | 0% | 0% | 0% |
| two_split_audit | 50% | 0% | 100% | 0% | 0% | 0% |
| two_clean_audit | 0% | 0% | 50% | 0% | 0% | 0% |
| rect_prod | 0% | 0% | 0% | 0% | 0% | 0% |
| two_split_sonnet | 100% | 0% | 100% | 0% | 0% | 0% |
| two_split_opus | 0% | 0% | 50% | 0% | 0% | 0% |
| two_split_gemini | 0% | 0% | 0% | 0% | 0% | 0% |
| two_split_gpt | 50% | 0% | 0% | 0% | 0% | 0% |
| composite_sonnet | 0% | 0% | 0% | 0% | 0% | 0% |
| composite_opus | 50% | 0% | 0% | 50% | 0% | 0% |
| composite_gemini | 0% | 0% | 0% | 0% | 0% | 0% |
| composite_gpt | 100% | 0% | 0% | 0% | 0% | 0% |