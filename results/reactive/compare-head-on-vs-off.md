# Benchmark comparison

Runs: `off-head` and `on-head`. Latencies are nearest-rank percentiles over steps that did not fail.

## large-body

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-head | ranvier | 34.0 | 50.8 | 10971.0 | 1.00 | 12.65 | 676.5 | 5328.7 | 0 | 0 |
| on-head | ranvier-reactive | 35.0 | 43.7 | 10937.4 | 1.00 | 12.65 | 676.6 | 5330.2 | 0 | 0 |

## large-cold

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-head | ranvier | - | - | 7659.9 | - | - | 646.0 | 4656.5 | 0 | 0 |
| on-head | ranvier-reactive | - | - | 11270.1 | - | - | 650.0 | 4668.7 | 0 | 0 |

## large-references

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-head | ranvier | - | - | 11049.9 | - | - | 803.7 | 8505.6 | 0 | 0 |
| on-head | ranvier-reactive | - | - | 11068.8 | - | - | 754.9 | 8481.6 | 0 | 0 |

Request p50 ms

| Run | Server | textDocument/references |
| --- | --- | --- |
| off-head | ranvier | 3.4 |
| on-head | ranvier-reactive | 5.7 |

## large-requests

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-head | ranvier | - | - | 10735.9 | - | - | 666.9 | 4844.7 | 0 | 0 |
| on-head | ranvier-reactive | - | - | 10329.5 | - | - | 645.4 | 4843.1 | 0 | 0 |

Request p50 ms

| Run | Server | textDocument/completion | textDocument/definition | textDocument/hover |
| --- | --- | --- | --- | --- |
| off-head | ranvier | 6.2 | 2.0 | 5.0 |
| on-head | ranvier-reactive | 6.5 | 2.1 | 3.7 |

## large-signature

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-head | ranvier | 22.5 | 51.9 | 10740.0 | 1.00 | 2.30 | 710.1 | 7765.7 | 0 | 0 |
| on-head | ranvier-reactive | 23.2 | 49.5 | 11134.2 | 1.00 | 2.30 | 705.2 | 7758.9 | 0 | 0 |

## mid-body

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-head | ranvier | 31.3 | 68.2 | 5034.0 | 1.00 | 2.80 | 437.5 | 2788.5 | 0 | 0 |
| on-head | ranvier-reactive | 32.6 | 96.2 | 4926.4 | 1.00 | 2.80 | 437.9 | 2799.0 | 0 | 0 |

## mid-cold

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-head | ranvier | - | - | 4902.8 | - | - | 422.4 | 2076.6 | 0 | 0 |
| on-head | ranvier-reactive | - | - | 4860.8 | - | - | 410.2 | 2073.3 | 0 | 0 |

## mid-crossproject

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-head | ranvier | 25.7 | 66.6 | 5000.5 | 1.00 | 87.00 | 724.1 | 18056.0 | 0 | 0 |
| on-head | ranvier-reactive | 23.6 | 145.7 | 7164.4 | 1.00 | 87.00 | 700.7 | 18062.3 | 0 | 0 |

## mid-eof-then-insert

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-head | ranvier | 38.2 | 115.0 | 4929.7 | 1.00 | 2.30 | 455.8 | 2853.6 | 0 | 0 |
| on-head | ranvier-reactive | 37.0 | 115.5 | 4844.4 | 1.00 | 2.30 | 451.4 | 2852.1 | 0 | 0 |

## mid-lineinsert

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-head | ranvier | 37.2 | 124.5 | 4919.2 | 1.00 | 3.60 | 431.0 | 2463.0 | 0 | 0 |
| on-head | ranvier-reactive | 38.3 | 124.3 | 4910.6 | 1.00 | 3.60 | 431.5 | 2460.3 | 0 | 0 |

## mid-openmany

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-head | ranvier | - | - | 5223.2 | - | - | 448.8 | 2531.0 | 0 | 0 |
| on-head | ranvier-reactive | - | - | 5165.4 | - | - | 439.0 | 2526.3 | 0 | 0 |

## mid-openmany-edits

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-head | ranvier | 100.4 | 411.5 | 10822.6 | 1.00 | 67.24 | 957.3 | 13540.2 | 0 | 0 |
| on-head | ranvier-reactive | 99.0 | 462.9 | 10918.4 | 1.00 | 67.24 | 956.9 | 13532.4 | 0 | 0 |

## mid-references

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-head | ranvier | - | - | 4984.3 | - | - | 467.9 | 3397.5 | 0 | 0 |
| on-head | ranvier-reactive | - | - | 4838.7 | - | - | 468.3 | 3391.1 | 0 | 0 |

Request p50 ms

| Run | Server | textDocument/references |
| --- | --- | --- |
| off-head | ranvier | 7.2 |
| on-head | ranvier-reactive | 7.5 |

## mid-requests

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-head | ranvier | - | - | 4932.4 | - | - | 459.5 | 3074.3 | 0 | 0 |
| on-head | ranvier-reactive | - | - | 4961.5 | - | - | 460.1 | 3077.3 | 0 | 0 |

Request p50 ms

| Run | Server | textDocument/completion | textDocument/definition | textDocument/hover |
| --- | --- | --- | --- | --- |
| off-head | ranvier | 8.3 | 2.3 | 13.0 |
| on-head | ranvier-reactive | 9.5 | 3.3 | 12.0 |

## mid-signature

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-head | ranvier | 41.5 | 139.2 | 4936.2 | 1.00 | 6.60 | 577.0 | 6539.5 | 0 | 0 |
| on-head | ranvier-reactive | 43.3 | 135.7 | 7242.2 | 1.00 | 6.60 | 591.1 | 6550.4 | 0 | 0 |

## mid-signed-body

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-head | ranvier | 30.5 | 82.4 | 4759.2 | 1.00 | 5.30 | 441.9 | 2772.7 | 0 | 0 |
| on-head | ranvier-reactive | 30.0 | 81.1 | 4760.5 | 1.00 | 5.30 | 435.4 | 2778.0 | 0 | 0 |

## small-body

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-head | ranvier | 34.4 | 70.0 | 7385.0 | 1.00 | 1.75 | 282.0 | 2814.3 | 0 | 0 |
| on-head | ranvier-reactive | 32.1 | 65.3 | 6190.7 | 1.00 | 1.75 | 279.5 | 2813.7 | 0 | 0 |

## small-cold

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-head | ranvier | - | - | 5959.3 | - | - | 246.9 | 1980.7 | 0 | 0 |
| on-head | ranvier-reactive | - | - | 5905.8 | - | - | 247.9 | 1980.4 | 0 | 0 |

## small-openmany

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-head | ranvier | - | - | 8227.7 | - | - | 331.5 | 3781.3 | 0 | 0 |
| on-head | ranvier-reactive | - | - | 7839.3 | - | - | 331.9 | 3782.3 | 0 | 0 |

## small-references

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-head | ranvier | - | - | 7132.2 | - | - | 336.6 | 3895.2 | 0 | 0 |
| on-head | ranvier-reactive | - | - | 5966.4 | - | - | 345.7 | 3865.4 | 0 | 0 |

Request p50 ms

| Run | Server | textDocument/references |
| --- | --- | --- |
| off-head | ranvier | 4.6 |
| on-head | ranvier-reactive | 5.1 |

## small-requests

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-head | ranvier | - | - | 5712.5 | - | - | 264.6 | 2180.7 | 0 | 0 |
| on-head | ranvier-reactive | - | - | 6411.6 | - | - | 265.3 | 2182.4 | 0 | 0 |

Request p50 ms

| Run | Server | textDocument/completion | textDocument/definition | textDocument/hover |
| --- | --- | --- | --- | --- |
| off-head | ranvier | 5.2 | 3.9 | 17.1 |
| on-head | ranvier-reactive | 5.5 | 4.6 | 17.4 |

## small-signature

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| off-head | ranvier | 33.4 | 54.8 | 5772.9 | 1.00 | 2.50 | 371.7 | 9412.9 | 0 | 0 |
| on-head | ranvier-reactive | 32.0 | 58.6 | 7197.6 | 1.00 | 2.50 | 396.0 | 9443.8 | 0 | 0 |
