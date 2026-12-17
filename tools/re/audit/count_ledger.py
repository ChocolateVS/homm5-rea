#!/usr/bin/env python3
"""Counts the rows and statuses of a hand-kept audit ledger (docs/rules/AUDIT_ADVENTURE.md and friends) by the
method its header states, so the header line can be reproduced:
  every table line except the `| Item` header lines and the `|---` separators is a row (so the two tables whose
  header is not `| Item ...` count their header line as a row, as the hand counts did);
  only its Status cell is read: the column headed `Status` in the table's header line (the line above its `|---`),
  else the last cell; at its top level (text inside parentheses, nested too, is ignored);
  ledgers whose Status is not the last column (AUDIT_AI, AUDIT_COMBAT: `| Area | Status | ...`) do not count their header
  lines as rows, and a table headed `| Status | Count |` is the summary table, not counted;
  each of FIXED, MATCH, GAP, UNVERIFIED and N/A that occurs there as a word counts once (`GAP-details` is a label).
Usage: tools/re/audit/count_ledger.py [LEDGER.md ...]   (default: docs/rules/AUDIT_ADVENTURE.md of this checkout)
       --rows STATUS  also lists the line numbers of the rows whose top-level Status has STATUS
                      (--rows GAP-details: the rows that mention GAP-detail(s) anywhere: residual gaps of FIXED rows)."""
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
    col, summary, det = -1, False, []
    for n, line in enumerate(lines):
        if not line.startswith('|'): col, summary = -1, False; continue
        if line.startswith('|---'): continue
        if n + 1 < len(lines) and lines[n + 1].startswith('|---'):
            # a table's header line: its layout
            hc = cells(line); col = hc.index('Status') if 'Status' in hc and hc.index('Status') != len(hc) - 1 else -1
            summary = bool(hc) and hc[0] == 'Status'
            if col != -1 or summary: continue
        if line.startswith('| Item'): continue   # table header
        if summary: continue
        rows += 1
        cl = cells(line)
        if re.search(r'GAP-details?\b', line): det.append(n + 1)
        st = top_level(cl[col] if -len(cl) <= col < len(cl) else '')
        for k in KEYS:
            if re.search(r'(?<![A-Z_/])' + re.escape(k) + r'(?![A-Z_/-])', st):
                c[k] += 1
                if k == want: hits.append(n + 1)
    return rows, c, hits, det

if __name__ == '__main__':
    args, want = sys.argv[1:], None
    if '--rows' in args: i = args.index('--rows'); want = args[i + 1]; del args[i:i + 2]
    if not args: args = [os.path.join(os.path.dirname(os.path.abspath(__file__)), '../../../docs/rules/AUDIT_ADVENTURE.md')]
    for p in args:
        rows, c, hits, det = count(p, want)
        print(f'{os.path.basename(p)}: {rows} rows — ' + ', '.join(f'{c[k]} {k}' for k in KEYS)
              + (f' ({len(det)} rows carry GAP-details)' if det else ''))
        if want: print(f'{want}: lines ' + ' '.join(map(str, det if want == 'GAP-details' else hits)))
