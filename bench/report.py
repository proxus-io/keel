#!/usr/bin/env python3
"""Markdown tables from bench/results/http-<label>-<host>.json (bench/run-http.sh) for bench/RESULTS.md.

  python3 bench/report.py hosts <label>                 JIT vs AOT, per concurrency: p50/p95/p99 ms and req/s
  python3 bench/report.py compare <before> <after> <host>  before/after p50/p95 (c=1) and req/s (c=16) per call
"""
import json
import os
import sys

RESULTS = os.path.join(os.path.dirname(os.path.abspath(__file__)), "results")


def load(label, host):
    with open(os.path.join(RESULTS, f"http-{label}-{host}.json"), encoding="utf-8") as f:
        data = json.load(f)
    return {(r["caller"], r["scenario"], r["concurrency"]): r for r in data["results"]}, data


def keys(results):
    seen = []
    for (caller, scenario, _) in results:
        if (caller, scenario) not in seen:
            seen.append((caller, scenario))
    return seen


def fmt(v):
    return f"{v:.2f}" if v < 100 else f"{v:.0f}"


def hosts(label):
    jit, _ = load(label, "jit")
    aot, _ = load(label, "aot")
    for c in sorted({k[2] for k in jit}):
        print(f"\nConcurrency {c} (n = {next(r['count'] for k, r in jit.items() if k[2] == c)} per call)\n")
        print("| caller | call | JIT p50 | JIT p95 | JIT p99 | JIT req/s | AOT p50 | AOT p95 | AOT p99 | AOT req/s | errors |")
        print("|---|---|--:|--:|--:|--:|--:|--:|--:|--:|--:|")
        for caller, scenario in keys(jit):
            j, a = jit[(caller, scenario, c)], aot.get((caller, scenario, c))
            if a is None:
                continue
            print(f"| {caller} | {scenario} | {fmt(j['p50'])} | {fmt(j['p95'])} | {fmt(j['p99'])} | {j['rps']:.0f} "
                  f"| {fmt(a['p50'])} | {fmt(a['p95'])} | {fmt(a['p99'])} | {a['rps']:.0f} | {j['errors'] + a['errors'] + j.get('warmupErrors', 0) + a.get('warmupErrors', 0)} |")


def compare(before, after, host):
    b, _ = load(before, host)
    a, _ = load(after, host)
    print(f"\n{host.upper()}: {before} → {after}\n")
    print("| caller | call | p50 c=1 | p95 c=1 | p99 c=1 | req/s c=16 |")
    print("|---|---|--:|--:|--:|--:|")
    for caller, scenario in keys(a):
        x1, y1 = b.get((caller, scenario, 1)), a.get((caller, scenario, 1))
        x16, y16 = b.get((caller, scenario, 16)), a.get((caller, scenario, 16))
        if not (x1 and y1 and x16 and y16):
            continue
        print(f"| {caller} | {scenario} | {fmt(x1['p50'])} → {fmt(y1['p50'])} | {fmt(x1['p95'])} → {fmt(y1['p95'])} "
              f"| {fmt(x1['p99'])} → {fmt(y1['p99'])} | {x16['rps']:.0f} → {y16['rps']:.0f} |")


if __name__ == "__main__":
    if len(sys.argv) == 3 and sys.argv[1] == "hosts":
        hosts(sys.argv[2])
    elif len(sys.argv) == 5 and sys.argv[1] == "compare":
        compare(sys.argv[2], sys.argv[3], sys.argv[4])
    else:
        print(__doc__)
        sys.exit(2)
