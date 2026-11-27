# Chat eval 20260704_011015
judge = anthropic/claude-sonnet-4.6, questions = 10, reps = 1

| model | judge 1-5 | style | lang | halluc | lat | err |
|---|---|---|---|---|---|---|
| anthropic/claude-sonnet-4.6 | 4.6 | 100% | 100% | 0% | 5.56s | 0 |
| z-ai/glm-4.6v | 4.4 | 90% | 100% | 0% | 7.85s | 0 |
| bytedance-seed/seed-2.0-lite | 4.1 | 100% | 100% | 10% | 7.24s | 0 |
| qwen/qwen3-vl-235b-a22b-instruct | 4.0 | 90% | 100% | 20% | 2.24s | 0 |
| qwen/qwen3-vl-30b-a3b-instruct | 4.0 | 100% | 100% | 20% | 2.0s | 0 |
| moonshotai/kimi-k2.6 | 3.1 | 60% | 100% | 0% | 7.0s | 0 |
| stepfun/step-3.7-flash | 2.5 | 40% | 90% | 0% | 6.34s | 0 |