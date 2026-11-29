# Benchmark comparison

Runs: `off-e08da77` and `off-bump`. Latencies are nearest-rank percentiles over steps that did not fail.

## large-body

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-e08da77 | ranvier | 32.6 | 43.3 | 14398.8 | 1.00 | 12.65 | 673.3 | 5564.3 | 0 | 0 |
| off-bump | ranvier | 34.2 | 45.8 | 12006.3 | 1.00 | 12.65 | 668.9 | 5328.5 | 0 | 0 |

## large-cold

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-e08da77 | ranvier | - | - | 11772.0 | - | - | 629.8 | 4665.0 | 0 | 0 |
| off-bump | ranvier | - | - | 10788.3 | - | - | 647.5 | 4666.7 | 0 | 0 |

## large-references

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-e08da77 | ranvier | - | - | 10828.2 | - | - | 763.0 | 8508.6 | 0 | 0 |
| off-bump | ranvier | - | - | 7546.9 | - | - | 765.2 | 8383.9 | 0 | 0 |

Request p50 ms

| Run | Server | textDocument/references |
| --- | --- | --- |
| off-e08da77 | ranvier | 5.5 |
| off-bump | ranvier | 5.4 |

## large-requests

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-e08da77 | ranvier | - | - | 11286.2 | - | - | 660.6 | 4841.4 | 0 | 0 |
| off-bump | ranvier | - | - | 11396.5 | - | - | 659.3 | 4845.5 | 0 | 0 |

Request p50 ms

| Run | Server | textDocument/completion | textDocument/definition | textDocument/hover |
| --- | --- | --- | --- | --- |
| off-e08da77 | ranvier | 7.4 | 2.2 | 3.1 |
| off-bump | ranvier | 6.1 | 2.2 | 5.6 |

## large-signature

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-e08da77 | ranvier | 20.4 | 46.1 | 11272.5 | 1.00 | 2.30 | 710.4 | 7761.2 | 0 | 0 |
| off-bump | ranvier | 22.5 | 54.6 | 10470.7 | 1.00 | 2.30 | 717.5 | 7762.0 | 0 | 0 |

## mid-body

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-e08da77 | ranvier | 32.0 | 85.4 | 8607.5 | 1.00 | 2.80 | 472.6 | 2902.9 | 0 | 0 |
| off-bump | ranvier | 31.8 | 79.6 | 7529.2 | 1.00 | 2.80 | 439.8 | 2803.9 | 0 | 0 |

## mid-cold

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-e08da77 | ranvier | - | - | 4888.8 | - | - | 403.0 | 2073.4 | 0 | 0 |
| off-bump | ranvier | - | - | 5014.7 | - | - | 406.6 | 2075.3 | 0 | 0 |

## mid-crossproject

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-e08da77 | ranvier | 26.6 | 69.1 | 4990.4 | 1.00 | 87.00 | 705.8 | 18075.5 | 0 | 0 |
| off-bump | ranvier | 24.1 | 80.5 | 5016.6 | 1.00 | 87.00 | 681.2 | 18079.4 | 0 | 0 |

## mid-eof-then-insert

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-e08da77 | ranvier | 38.0 | 109.9 | 4830.0 | 1.00 | 2.30 | 450.7 | 2849.4 | 0 | 0 |
| off-bump | ranvier | 38.2 | 118.3 | 4952.2 | 1.00 | 2.30 | 454.2 | 2851.5 | 0 | 0 |

## mid-lineinsert

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-e08da77 | ranvier | 38.2 | 128.4 | 4905.2 | 1.00 | 3.60 | 446.2 | 2460.7 | 0 | 0 |
| off-bump | ranvier | 38.8 | 121.0 | 4903.9 | 1.00 | 3.60 | 427.5 | 2456.3 | 0 | 0 |

## mid-openmany

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-e08da77 | ranvier | - | - | 5214.8 | - | - | 440.4 | 2527.1 | 0 | 0 |
| off-bump | ranvier | - | - | 5177.5 | - | - | 450.3 | 2526.3 | 0 | 0 |

## mid-openmany-edits

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-e08da77 | ranvier | 102.6 | 477.8 | 14121.5 | 1.00 | 67.24 | 1010.7 | 13926.4 | 0 | 0 |
| off-bump | ranvier | 99.6 | 455.1 | 12335.4 | 1.00 | 67.24 | 1031.6 | 13549.7 | 0 | 0 |

## mid-references

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-e08da77 | ranvier | - | - | 4932.7 | - | - | 489.8 | 3396.1 | 0 | 0 |
| off-bump | ranvier | - | - | 4915.2 | - | - | 461.3 | 3400.6 | 0 | 0 |

Request p50 ms

| Run | Server | textDocument/references |
| --- | --- | --- |
| off-e08da77 | ranvier | 7.9 |
| off-bump | ranvier | 6.6 |

## mid-requests

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-e08da77 | ranvier | - | - | 4929.1 | - | - | 469.8 | 3074.7 | 0 | 0 |
| off-bump | ranvier | - | - | 5007.0 | - | - | 461.9 | 3074.3 | 0 | 0 |

Request p50 ms

| Run | Server | textDocument/completion | textDocument/definition | textDocument/hover |
| --- | --- | --- | --- | --- |
| off-e08da77 | ranvier | 7.7 | 2.6 | 15.3 |
| off-bump | ranvier | 8.1 | 2.6 | 14.7 |

## mid-signature

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-e08da77 | ranvier | 41.7 | 146.5 | 4917.8 | 1.00 | 6.60 | 567.8 | 6538.0 | 0 | 0 |
| off-bump | ranvier | 43.7 | 139.7 | 4960.5 | 1.00 | 6.60 | 558.1 | 6537.2 | 0 | 0 |

## mid-signed-body

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-e08da77 | ranvier | 31.2 | 81.5 | 4793.4 | 1.00 | 5.30 | 439.1 | 2768.5 | 0 | 0 |
| off-bump | ranvier | 31.5 | 83.7 | 4844.7 | 1.00 | 5.30 | 451.4 | 2777.9 | 0 | 0 |

## small-body

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-e08da77 | ranvier | 34.4 | 67.5 | 7250.9 | 1.00 | 1.75 | 279.6 | 2812.5 | 0 | 0 |
| off-bump | ranvier | 33.0 | 79.2 | 7495.8 | 1.00 | 1.75 | 280.8 | 2813.9 | 0 | 0 |

## small-cold

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-e08da77 | ranvier | - | - | 6390.8 | - | - | 237.6 | 1979.2 | 0 | 0 |
| off-bump | ranvier | - | - | 5667.8 | - | - | 238.7 | 1947.3 | 0 | 0 |

## small-openmany

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-e08da77 | ranvier | - | - | 8132.3 | - | - | 329.7 | 3783.5 | 0 | 0 |
| off-bump | ranvier | - | - | 9027.3 | - | - | 335.1 | 3830.5 | 0 | 0 |

## small-references

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-e08da77 | ranvier | - | - | 5975.2 | - | - | 343.9 | 3861.5 | 0 | 0 |
| off-bump | ranvier | - | - | 6129.5 | - | - | 336.7 | 3894.5 | 0 | 0 |

Request p50 ms

| Run | Server | textDocument/references |
| --- | --- | --- |
| off-e08da77 | ranvier | 5.1 |
| off-bump | ranvier | 5.8 |

## small-requests

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-e08da77 | ranvier | - | - | 6169.8 | - | - | 257.4 | 2181.3 | 0 | 0 |
| off-bump | ranvier | - | - | 7505.5 | - | - | 266.1 | 2182.7 | 0 | 0 |

Request p50 ms

| Run | Server | textDocument/completion | textDocument/definition | textDocument/hover |
| --- | --- | --- | --- | --- |
| off-e08da77 | ranvier | 4.7 | 4.5 | 17.8 |
| off-bump | ranvier | 6.6 | 5.0 | 15.2 |

## small-signature

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-e08da77 | ranvier | 31.6 | 57.4 | 5613.0 | 1.00 | 2.50 | 383.2 | 9411.0 | 0 | 0 |
| off-bump | ranvier | 32.2 | 67.5 | 7686.9 | 1.00 | 2.50 | 377.7 | 9474.9 | 0 | 0 |
