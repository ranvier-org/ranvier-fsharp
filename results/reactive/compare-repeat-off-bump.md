# Benchmark comparison

Runs: `off-bump` and `repeat`. Latencies are nearest-rank percentiles over steps that did not fail.

## large-body

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | 34.2 | 45.8 | 12006.3 | 1.00 | 12.65 | 668.9 | 5328.5 | 0 | 0 |
| repeat | ranvier | 36.0 | 42.6 | 11509.5 | 1.00 | 12.65 | 675.0 | 5329.7 | 0 | 0 |

## large-cold

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | - | - | 10788.3 | - | - | 647.5 | 4666.7 | 0 | 0 |

## large-references

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | - | - | 7546.9 | - | - | 765.2 | 8383.9 | 0 | 0 |

Request p50 ms

| Run | Server | textDocument/references |
| --- | --- | --- |
| off-bump | ranvier | 5.4 |

## large-requests

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | - | - | 11396.5 | - | - | 659.3 | 4845.5 | 0 | 0 |
| repeat | ranvier | - | - | 7575.8 | - | - | 653.0 | 4823.1 | 0 | 0 |

Request p50 ms

| Run | Server | textDocument/completion | textDocument/definition | textDocument/hover |
| --- | --- | --- | --- | --- |
| off-bump | ranvier | 6.1 | 2.2 | 5.6 |
| repeat | ranvier | 6.2 | 1.7 | 4.1 |

## large-signature

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | 22.5 | 54.6 | 10470.7 | 1.00 | 2.30 | 717.5 | 7762.0 | 0 | 0 |

## mid-body

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | 31.8 | 79.6 | 7529.2 | 1.00 | 2.80 | 439.8 | 2803.9 | 0 | 0 |
| repeat | ranvier | 32.6 | 92.7 | 4978.6 | 1.00 | 2.80 | 434.3 | 2796.1 | 0 | 0 |

## mid-cold

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | - | - | 5014.7 | - | - | 406.6 | 2075.3 | 0 | 0 |

## mid-crossproject

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | 24.1 | 80.5 | 5016.6 | 1.00 | 87.00 | 681.2 | 18079.4 | 0 | 0 |

## mid-eof-then-insert

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | 38.2 | 118.3 | 4952.2 | 1.00 | 2.30 | 454.2 | 2851.5 | 0 | 0 |

## mid-lineinsert

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | 38.8 | 121.0 | 4903.9 | 1.00 | 3.60 | 427.5 | 2456.3 | 0 | 0 |

## mid-openmany

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | - | - | 5177.5 | - | - | 450.3 | 2526.3 | 0 | 0 |

## mid-openmany-edits

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | 99.6 | 455.1 | 12335.4 | 1.00 | 67.24 | 1031.6 | 13549.7 | 0 | 0 |

## mid-references

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | - | - | 4915.2 | - | - | 461.3 | 3400.6 | 0 | 0 |

Request p50 ms

| Run | Server | textDocument/references |
| --- | --- | --- |
| off-bump | ranvier | 6.6 |

## mid-requests

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | - | - | 5007.0 | - | - | 461.9 | 3074.3 | 0 | 0 |
| repeat | ranvier | - | - | 4868.5 | - | - | 462.8 | 3072.6 | 0 | 0 |

Request p50 ms

| Run | Server | textDocument/completion | textDocument/definition | textDocument/hover |
| --- | --- | --- | --- | --- |
| off-bump | ranvier | 8.1 | 2.6 | 14.7 |
| repeat | ranvier | 9.3 | 3.1 | 12.5 |

## mid-signature

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | 43.7 | 139.7 | 4960.5 | 1.00 | 6.60 | 558.1 | 6537.2 | 0 | 0 |

## mid-signed-body

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | 31.5 | 83.7 | 4844.7 | 1.00 | 5.30 | 451.4 | 2777.9 | 0 | 0 |

## small-body

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | 33.0 | 79.2 | 7495.8 | 1.00 | 1.75 | 280.8 | 2813.9 | 0 | 0 |
| repeat | ranvier | 35.5 | 61.9 | 5875.8 | 1.00 | 1.75 | 280.8 | 2780.1 | 0 | 0 |

## small-cold

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | - | - | 5667.8 | - | - | 238.7 | 1947.3 | 0 | 0 |

## small-openmany

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | - | - | 9027.3 | - | - | 335.1 | 3830.5 | 0 | 0 |

## small-references

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | - | - | 6129.5 | - | - | 336.7 | 3894.5 | 0 | 0 |

Request p50 ms

| Run | Server | textDocument/references |
| --- | --- | --- |
| off-bump | ranvier | 5.8 |

## small-requests

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | - | - | 7505.5 | - | - | 266.1 | 2182.7 | 0 | 0 |
| repeat | ranvier | - | - | 5848.4 | - | - | 264.4 | 2181.0 | 0 | 0 |

Request p50 ms

| Run | Server | textDocument/completion | textDocument/definition | textDocument/hover |
| --- | --- | --- | --- | --- |
| off-bump | ranvier | 6.6 | 5.0 | 15.2 |
| repeat | ranvier | 5.8 | 4.6 | 17.9 |

## small-signature

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | 32.2 | 67.5 | 7686.9 | 1.00 | 2.50 | 377.7 | 9474.9 | 0 | 0 |
