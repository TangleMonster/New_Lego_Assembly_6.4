# ASR model benchmark — combined results

English-only; FSC=Fluent Speech Commands test (phrases, read WER), GSC=Google Speech Commands test (isolated words, read kwHit).
Accuracy: GPU float16 beam=5. Latency: CPU int8 beam=1 (production config), FSC.

| model | FSC WER% | FSC CER% | GSC kwHit% | CPU p50 ms | CPU p95 ms | CPU RTF |
|---|---|---|---|---|---|---|
| medium.en | 2.08 | 1.11 | 88.29 | 5991 | 6899 | 2.414 |
| small.en ← recommended (knee) | 2.54 | 1.40 | 88.57 | 2215 | 2451 | 0.885 |
| small ← current prod (multi) | 2.90 | 1.51 | 87.43 | 2258 | 2429 | 0.891 |
| distil-medium.en | 3.46 | 1.95 | 89.71 | 4989 | 5311 | 1.978 |
| base.en | 4.33 | 2.19 | 86.57 | 831 | 919 | 0.328 |
| base | 5.03 | 2.58 | 85.00 |   -   |   -   |   -   |
| distil-small.en | 5.55 | 2.42 | 87.14 | 2032 | 2229 | 0.808 |
| tiny.en | 6.06 | 3.00 | 85.71 | 454 | 500 | 0.186 |
| vosk-small-en | 9.53 | 4.74 | 80.43 | 842 | 1048 | 0.335 |
