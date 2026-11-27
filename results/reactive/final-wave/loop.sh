#!/usr/bin/env bash
# The final wave's edit loop (report.md §8): 3 alternating runs each, option on and off, N measured App.fs body edits
# per run, a pause after each hover. S is the scratchpad holding the rvloop build and the AstroShowcase copy.
# usage: loop.sh <out.csv> [edits] [pauseMs]
S="${S:?set S to the scratchpad}"
out="$1"; edits="${2:-40}"; pause="${3:-200}"
rm -f "$out"
run=1
for pair in 1 2 3; do
  for mode in on off; do
    timeout 600 "$S/fw/rvloop/bin/Release/net10.0/rvloop.exe" "$mode" "$S/astro" "$out" "$run" "$edits" "$pause" 2>&1 | grep "edits;"
    run=$((run+1))
  done
done
