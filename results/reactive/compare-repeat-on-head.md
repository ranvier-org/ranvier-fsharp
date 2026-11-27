# Benchmark comparison

Runs: `on-head` and `repeat`. Latencies are nearest-rank percentiles over steps that did not fail.

## large-body

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| on-head | ranvier-reactive | 35.0 | 43.7 | 10937.4 | 1.00 | 12.65 | 676.6 | 5330.2 | 0 | 0 |
| repeat | ranvier-reactive | 35.7 | 44.4 | 11349.5 | 1.00 | 12.65 | 673.8 | 5328.7 | 0 | 0 |

## large-cold

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| on-head | ranvier-reactive | - | - | 11270.1 | - | - | 650.0 | 4668.7 | 0 | 0 |

## large-references

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| on-head | ranvier-reactive | - | - | 11068.8 | - | - | 754.9 | 8481.6 | 0 | 0 |

Request p50 ms

| Run | Server | textDocument/references |
| --- | --- | --- |
| on-head | ranvier-reactive | 5.7 |

## large-requests

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| on-head | ranvier-reactive | - | - | 10329.5 | - | - | 645.4 | 4843.1 | 0 | 0 |
| repeat | ranvier-reactive | - | - | 7883.5 | - | - | 599.4 | 4828.2 | 0 | 0 |

Request p50 ms

| Run | Server | textDocument/completion | textDocument/definition | textDocument/hover |
| --- | --- | --- | --- | --- |
| on-head | ranvier-reactive | 6.5 | 2.1 | 3.7 |
| repeat | ranvier-reactive | 6.9 | 2.0 | 3.3 |

## large-signature

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| on-head | ranvier-reactive | 23.2 | 49.5 | 11134.2 | 1.00 | 2.30 | 705.2 | 7758.9 | 0 | 0 |

## mid-body

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| on-head | ranvier-reactive | 32.6 | 96.2 | 4926.4 | 1.00 | 2.80 | 437.9 | 2799.0 | 0 | 0 |
| repeat | ranvier-reactive | 31.7 | 95.3 | 4926.6 | 1.00 | 2.80 | 435.8 | 2796.5 | 0 | 0 |

## mid-cold

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| on-head | ranvier-reactive | - | - | 4860.8 | - | - | 410.2 | 2073.3 | 0 | 0 |

## mid-crossproject

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| on-head | ranvier-reactive | 23.6 | 145.7 | 7164.4 | 1.00 | 87.00 | 700.7 | 18062.3 | 0 | 0 |

## mid-eof-then-insert

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| on-head | ranvier-reactive | 37.0 | 115.5 | 4844.4 | 1.00 | 2.30 | 451.4 | 2852.1 | 0 | 0 |

## mid-lineinsert

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| on-head | ranvier-reactive | 38.3 | 124.3 | 4910.6 | 1.00 | 3.60 | 431.5 | 2460.3 | 0 | 0 |

## mid-openmany

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| on-head | ranvier-reactive | - | - | 5165.4 | - | - | 439.0 | 2526.3 | 0 | 0 |

## mid-openmany-edits

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| on-head | ranvier-reactive | 99.0 | 462.9 | 10918.4 | 1.00 | 67.24 | 956.9 | 13532.4 | 0 | 0 |

## mid-references

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| on-head | ranvier-reactive | - | - | 4838.7 | - | - | 468.3 | 3391.1 | 0 | 0 |

Request p50 ms

| Run | Server | textDocument/references |
| --- | --- | --- |
| on-head | ranvier-reactive | 7.5 |

## mid-requests

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| on-head | ranvier-reactive | - | - | 4961.5 | - | - | 460.1 | 3077.3 | 0 | 0 |
| repeat | ranvier-reactive | - | - | 4885.3 | - | - | 455.5 | 3069.4 | 0 | 0 |

Request p50 ms

| Run | Server | textDocument/completion | textDocument/definition | textDocument/hover |
| --- | --- | --- | --- | --- |
| on-head | ranvier-reactive | 9.5 | 3.3 | 12.0 |
| repeat | ranvier-reactive | 8.9 | 3.1 | 18.1 |

## mid-signature

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| on-head | ranvier-reactive | 43.3 | 135.7 | 7242.2 | 1.00 | 6.60 | 591.1 | 6550.4 | 0 | 0 |

## mid-signed-body

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| on-head | ranvier-reactive | 30.0 | 81.1 | 4760.5 | 1.00 | 5.30 | 435.4 | 2778.0 | 0 | 0 |

## small-body

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| on-head | ranvier-reactive | 32.1 | 65.3 | 6190.7 | 1.00 | 1.75 | 279.5 | 2813.7 | 0 | 0 |
| repeat | ranvier-reactive | 33.2 | 60.2 | 5795.2 | 1.00 | 1.75 | 283.3 | 2812.8 | 0 | 0 |

## small-cold

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| on-head | ranvier-reactive | - | - | 5905.8 | - | - | 247.9 | 1980.4 | 0 | 0 |

## small-openmany

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| on-head | ranvier-reactive | - | - | 7839.3 | - | - | 331.9 | 3782.3 | 0 | 0 |

## small-references

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| on-head | ranvier-reactive | - | - | 5966.4 | - | - | 345.7 | 3865.4 | 0 | 0 |

Request p50 ms

| Run | Server | textDocument/references |
| --- | --- | --- |
| on-head | ranvier-reactive | 5.1 |

## small-requests

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| on-head | ranvier-reactive | - | - | 6411.6 | - | - | 265.3 | 2182.4 | 0 | 0 |
| repeat | ranvier-reactive | - | - | 5827.5 | - | - | 265.1 | 2180.9 | 0 | 0 |

Request p50 ms

| Run | Server | textDocument/completion | textDocument/definition | textDocument/hover |
| --- | --- | --- | --- | --- |
| on-head | ranvier-reactive | 5.5 | 4.6 | 17.4 |
| repeat | ranvier-reactive | 3.9 | 4.0 | 18.0 |

## small-signature

| Run | Server | Edit p50 ms | Edit p95 ms | Cold ms | Publishes/edit | Decls/edit | Peak MB | Allocated MB | Oracle diffs | Failed steps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| on-head | ranvier-reactive | 32.0 | 58.6 | 7197.6 | 1.00 | 2.50 | 396.0 | 9443.8 | 0 | 0 |
