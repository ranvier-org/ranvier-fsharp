# Benchmark comparison

Runs: `off-bump` and `off-head`. Latencies are nearest-rank percentiles over steps that did not fail.

## large-body

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | 34.2 | 45.8 | 12006.3 | 1.00 | 12.65 | 668.9 | 5328.5 | 0 | 0 |
| off-head | ranvier | 34.0 | 50.8 | 10971.0 | 1.00 | 12.65 | 676.5 | 5328.7 | 0 | 0 |

## large-cold

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | - | - | 10788.3 | - | - | 647.5 | 4666.7 | 0 | 0 |
| off-head | ranvier | - | - | 7659.9 | - | - | 646.0 | 4656.5 | 0 | 0 |

## large-references

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | - | - | 7546.9 | - | - | 765.2 | 8383.9 | 0 | 0 |
| off-head | ranvier | - | - | 11049.9 | - | - | 803.7 | 8505.6 | 0 | 0 |

Request p50 ms

| Run | Server | textDocument/references |
| --- | --- | --- |
| off-bump | ranvier | 5.4 |
| off-head | ranvier | 3.4 |

## large-requests

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | - | - | 11396.5 | - | - | 659.3 | 4845.5 | 0 | 0 |
| off-head | ranvier | - | - | 10735.9 | - | - | 666.9 | 4844.7 | 0 | 0 |

Request p50 ms

| Run | Server | textDocument/completion | textDocument/definition | textDocument/hover |
| --- | --- | --- | --- | --- |
| off-bump | ranvier | 6.1 | 2.2 | 5.6 |
| off-head | ranvier | 6.2 | 2.0 | 5.0 |

## large-signature

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | 22.5 | 54.6 | 10470.7 | 1.00 | 2.30 | 717.5 | 7762.0 | 0 | 0 |
| off-head | ranvier | 22.5 | 51.9 | 10740.0 | 1.00 | 2.30 | 710.1 | 7765.7 | 0 | 0 |

## mid-body

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | 31.8 | 79.6 | 7529.2 | 1.00 | 2.80 | 439.8 | 2803.9 | 0 | 0 |
| off-head | ranvier | 31.3 | 68.2 | 5034.0 | 1.00 | 2.80 | 437.5 | 2788.5 | 0 | 0 |

## mid-cold

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | - | - | 5014.7 | - | - | 406.6 | 2075.3 | 0 | 0 |
| off-head | ranvier | - | - | 4902.8 | - | - | 422.4 | 2076.6 | 0 | 0 |

## mid-crossproject

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | 24.1 | 80.5 | 5016.6 | 1.00 | 87.00 | 681.2 | 18079.4 | 0 | 0 |
| off-head | ranvier | 25.7 | 66.6 | 5000.5 | 1.00 | 87.00 | 724.1 | 18056.0 | 0 | 0 |

## mid-eof-then-insert

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | 38.2 | 118.3 | 4952.2 | 1.00 | 2.30 | 454.2 | 2851.5 | 0 | 0 |
| off-head | ranvier | 38.2 | 115.0 | 4929.7 | 1.00 | 2.30 | 455.8 | 2853.6 | 0 | 0 |

## mid-lineinsert

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | 38.8 | 121.0 | 4903.9 | 1.00 | 3.60 | 427.5 | 2456.3 | 0 | 0 |
| off-head | ranvier | 37.2 | 124.5 | 4919.2 | 1.00 | 3.60 | 431.0 | 2463.0 | 0 | 0 |

## mid-openmany

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | - | - | 5177.5 | - | - | 450.3 | 2526.3 | 0 | 0 |
| off-head | ranvier | - | - | 5223.2 | - | - | 448.8 | 2531.0 | 0 | 0 |

## mid-openmany-edits

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | 99.6 | 455.1 | 12335.4 | 1.00 | 67.24 | 1031.6 | 13549.7 | 0 | 0 |
| off-head | ranvier | 100.4 | 411.5 | 10822.6 | 1.00 | 67.24 | 957.3 | 13540.2 | 0 | 0 |

## mid-references

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | - | - | 4915.2 | - | - | 461.3 | 3400.6 | 0 | 0 |
| off-head | ranvier | - | - | 4984.3 | - | - | 467.9 | 3397.5 | 0 | 0 |

Request p50 ms

| Run | Server | textDocument/references |
| --- | --- | --- |
| off-bump | ranvier | 6.6 |
| off-head | ranvier | 7.2 |

## mid-requests

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | - | - | 5007.0 | - | - | 461.9 | 3074.3 | 0 | 0 |
| off-head | ranvier | - | - | 4932.4 | - | - | 459.5 | 3074.3 | 0 | 0 |

Request p50 ms

| Run | Server | textDocument/completion | textDocument/definition | textDocument/hover |
| --- | --- | --- | --- | --- |
| off-bump | ranvier | 8.1 | 2.6 | 14.7 |
| off-head | ranvier | 8.3 | 2.3 | 13.0 |

## mid-signature

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | 43.7 | 139.7 | 4960.5 | 1.00 | 6.60 | 558.1 | 6537.2 | 0 | 0 |
| off-head | ranvier | 41.5 | 139.2 | 4936.2 | 1.00 | 6.60 | 577.0 | 6539.5 | 0 | 0 |

## mid-signed-body

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | 31.5 | 83.7 | 4844.7 | 1.00 | 5.30 | 451.4 | 2777.9 | 0 | 0 |
| off-head | ranvier | 30.5 | 82.4 | 4759.2 | 1.00 | 5.30 | 441.9 | 2772.7 | 0 | 0 |

## small-body

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | 33.0 | 79.2 | 7495.8 | 1.00 | 1.75 | 280.8 | 2813.9 | 0 | 0 |
| off-head | ranvier | 34.4 | 70.0 | 7385.0 | 1.00 | 1.75 | 282.0 | 2814.3 | 0 | 0 |

## small-cold

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | - | - | 5667.8 | - | - | 238.7 | 1947.3 | 0 | 0 |
| off-head | ranvier | - | - | 5959.3 | - | - | 246.9 | 1980.7 | 0 | 0 |

## small-openmany

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | - | - | 9027.3 | - | - | 335.1 | 3830.5 | 0 | 0 |
| off-head | ranvier | - | - | 8227.7 | - | - | 331.5 | 3781.3 | 0 | 0 |

## small-references

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | - | - | 6129.5 | - | - | 336.7 | 3894.5 | 0 | 0 |
| off-head | ranvier | - | - | 7132.2 | - | - | 336.6 | 3895.2 | 0 | 0 |

Request p50 ms

| Run | Server | textDocument/references |
| --- | --- | --- |
| off-bump | ranvier | 5.8 |
| off-head | ranvier | 4.6 |

## small-requests

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | - | - | 7505.5 | - | - | 266.1 | 2182.7 | 0 | 0 |
| off-head | ranvier | - | - | 5712.5 | - | - | 264.6 | 2180.7 | 0 | 0 |

Request p50 ms

| Run | Server | textDocument/completion | textDocument/definition | textDocument/hover |
| --- | --- | --- | --- | --- |
| off-bump | ranvier | 6.6 | 5.0 | 15.2 |
| off-head | ranvier | 5.2 | 3.9 | 17.1 |

## small-signature

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-bump | ranvier | 32.2 | 67.5 | 7686.9 | 1.00 | 2.50 | 377.7 | 9474.9 | 0 | 0 |
| off-head | ranvier | 33.4 | 54.8 | 5772.9 | 1.00 | 2.50 | 371.7 | 9412.9 | 0 | 0 |
