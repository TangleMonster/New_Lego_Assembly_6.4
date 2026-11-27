# Chat eval 20260704_005451
judge = anthropic/claude-sonnet-4.6, questions = 10, reps = 1

| model | judge 1-5 | style | lang | halluc | lat | err |
|---|---|---|---|---|---|---|
| anthropic/claude-sonnet-4.6 | 4.7 | 100% | 100% | 0% | 3.64s | 0 |
| z-ai/glm-4.6v | 4.4 | 90% | 100% | 0% | 6.58s | 0 |
| bytedance-seed/seed-2.0-lite | 4.3 | 100% | 100% | 10% | 6.35s | 0 |
| qwen/qwen3-vl-235b-a22b-instruct | 4.0 | 90% | 100% | 10% | 2.46s | 0 |
| qwen/qwen3-vl-30b-a3b-instruct | 4.0 | 100% | 100% | 20% | 2.0s | 0 |
| moonshotai/kimi-k2.6 | 3.6 | 80% | 100% | 10% | 7.28s | 0 |
| stepfun/step-3.7-flash | 2.6 | 50% | 90% | 10% | 7.04s | 0 |