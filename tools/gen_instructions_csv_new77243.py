# -*- coding: utf-8 -*-
"""Regenerate server/instructions_77243.csv from the curated mapping workbook
(steps_mapping_77243_system_official_braille_v4.xlsx, column braille_text_viewpoint).
One row per nav stop, new official-steps structure (76 top steps / 190 stops)."""
import sys, re, csv
sys.stdout = open(sys.stdout.fileno(), mode='w', encoding='utf-8', errors='replace', buffering=1)
from openpyxl import load_workbook

SRC = r"steps_mapping_77243_system_official_braille_v4.xlsx"
OUT = r"server\instructions_77243.csv"

SPECIAL_TOKEN = {'____flexiblesubmodel__rope__copy__10': 'flexrope_Black',
                 'u9053': 'u9053_Black'}
SPECIAL_DESC = {'flexrope': 'bendable bar 8L (halo hoop)',
                'u9053': 'hose coupling',
                '75c08': '8L flexible hose'}


def parse_token(tok):
    m = re.match(r"(.+?)_(\d+)$", tok)
    if m and "_" in m.group(1):
        tok = m.group(1)
    if "_" in tok:
        pid, color = tok.split("_", 1)
    else:
        pid, color = tok, ""
    return pid, color


ws = load_workbook(SRC)['mapping']
rows_out = []
for r in ws.iter_rows(min_row=2, values_only=True):
    gs, kind, top, node, pieces, align, official, bkeys, jtxt, ktxt = r[:10]
    step = int(top.split('_')[1])
    piece_list = [p.strip() for p in (pieces or '').split(',') if p.strip()]
    # descriptor per piece from the align column ('name = color desc')
    desc_by_piece = {}
    for line in (align or '').split('\n'):
        if '=' not in line:
            continue
        name, d = line.split('=', 1)
        desc_by_piece[name.strip()] = d.strip()
    tokens, groups, order = [], {}, []
    for p in piece_list:
        tok = SPECIAL_TOKEN.get(p, p)
        tokens.append(tok)
        pid, color = parse_token(tok)
        if pid not in groups:
            d = desc_by_piece.get(p, '')
            # strip the leading lowercase color from the align descriptor
            if color and d.lower().startswith(color.lower() + ' '):
                d = d[len(color) + 1:]
            d = SPECIAL_DESC.get(pid, d).replace(' w/ ', ' with ')
            groups[pid] = {'color': color, 'desc': d, 'qty': 0}
            order.append(pid)
        groups[pid]['qty'] += 1
    segs = []
    for pid in order:
        g = groups[pid]
        seg = (g['color'] + ' ' if g['color'] else '') + (g['desc'] or pid) + f" x{g['qty']}"
        segs.append(seg.strip())
    rows_out.append({
        'step': step,
        'node': node,
        'part_ids': ';'.join(tokens),
        'parts_en': '; '.join(segs),
        'instruction_en': (ktxt or '').replace('\n', ' ').strip(),
    })

with open(OUT, 'w', encoding='utf-8-sig', newline='') as f:
    w = csv.DictWriter(f, fieldnames=['step', 'node', 'part_ids', 'parts_en', 'instruction_en'])
    w.writeheader()
    for row in rows_out:
        w.writerow(row)
print(f"wrote {OUT}: {len(rows_out)} rows, {len({r['step'] for r in rows_out})} top steps")
empty = [r['node'] for r in rows_out if not r['instruction_en']]
print("rows without instruction:", empty or 'none')
