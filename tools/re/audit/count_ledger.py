#!/usr/bin/env python3
"""Counts the rows and statuses of a hand-kept audit ledger (docs/rules/AUDIT_ADVENTURE.md and friends) by the
method its header states, so the header line can be reproduced:
  every table line except the `| Item` header lines and the `|---` separators is a row (so the two tables whose
  header is not `| Item ...` count their header line as a row, as the hand counts did);
  only its last cell (Status) is read, at its top level (text inside parentheses, nested too, is ignored);
  each of FIXED, MATCH, GAP, UNVERIFIED and N/A that occurs there as a word counts once (`GAP-details` is a label).
Usage: tools/re/audit/count_ledger.py [LEDGER.md ...]   (default: docs/rules/AUDIT_ADVENTURE.md of this checkout)
       --rows STATUS  also lists the line numbers of the rows whose top-level Status has STATUS."""
import os, re, sys

KEYS = ('FIXED', 'MATCH', 'GAP', 'UNVERIFIED', 'N/A')

def top_level(text):
    out, depth = [], 0
    for ch in text:
        if ch == '(': depth += 1
        elif ch == ')': depth = max(0, depth - 1)
        elif depth == 0: out.append(ch)
    return ''.join(out)

def cells(line):
    # split on | that is not escaped (\|) and not inside `code`
    parts, cur, code, i = [], [], False, 0
    while i < len(line):
        ch = line[i]
        if ch == '\\' and i + 1 < len(line): cur.append(line[i:i + 2]); i += 2; continue
        if ch == '`': code = not code
        if ch == '|' and not code: parts.append(''.join(cur)); cur = []
        else: cur.append(ch)
        i += 1
    parts.append(''.join(cur))
    return [p.strip() for p in parts[1:-1]] if line.rstrip().endswith('|') else [p.strip() for p in parts[1:]]

def count(path, want=None):
    lines = open(path, encoding='utf-8').read().splitlines()
    rows, c, hits = 0, dict.fromkeys(KEYS, 0), []
    for n, line in enumerate(lines):
        if not line.startswith('|') or line.startswith('|---'): continue
        if line.startswith('| Item'): continue   # table header
        rows += 1
        st = top_level(cells(line)[-1])
        for k in KEYS:
            if re.search(r'(?<![A-Z_/])' + re.escape(k) + r'(?![A-Z_/-])', st):
                c[k] += 1
                if k == want: hits.append(n + 1)
    return rows, c, hits

if __name__ == '__main__':
    args, want = sys.argv[1:], None
    if '--rows' in args: i = args.index('--rows'); want = args[i + 1]; del args[i:i + 2]
    if not args: args = [os.path.join(os.path.dirname(os.path.abspath(__file__)), '../../../docs/rules/AUDIT_ADVENTURE.md')]
    for p in args:
        rows, c, hits = count(p, want)
        print(f'{os.path.basename(p)}: {rows} rows — ' + ', '.join(f'{c[k]} {k}' for k in KEYS))
        if want: print(f'{want}: lines ' + ' '.join(map(str, hits)))
